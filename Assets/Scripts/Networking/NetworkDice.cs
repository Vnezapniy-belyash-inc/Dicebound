using System;
using System.Collections.Generic;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Сетевой кубик. Сервер выдаёт право броска, бросающий считает его физику.
/// Тип: InitClientRpc + NetworkVariable для late-join.
/// </summary>
[RequireComponent(typeof(Rigidbody))]
[RequireComponent(typeof(NetworkObject))]
[RequireComponent(typeof(MeshFilter))]
[RequireComponent(typeof(MeshRenderer))]
[RequireComponent(typeof(MeshCollider))]
public class NetworkDice : NetworkDraggable, IDice
{
    private const float MaxLaunchSpeed = 30f;
    private const float MaxLaunchSpin = 28f;
    private const float ThrowSendInterval = 1f / 30f;
    private const float ThrowPlaybackDelay = .1f;
    private const float ThrowPacketTimeout = 3f;
    private const float MaxThrowDuration = 30f;

    private readonly struct ThrowPose
    {
        public readonly float Time;
        public readonly Vector3 Position;
        public readonly Quaternion Rotation;
        public readonly bool Final;

        public ThrowPose(float time, Vector3 position, Quaternion rotation, bool final)
        {
            Time = time;
            Position = position;
            Rotation = rotation;
            Final = final;
        }
    }
    // IDice
    public Rigidbody Rigidbody => _rb;
    public DieType DieType { get; private set; }
    public int Result { get; private set; } = -1;
    public bool IsRolling { get; set; }
    public bool HasResult { get; private set; }

    public event Action<NetworkDice> OnResultReady;

    [Header("Физика")]
    public float stopThreshold = 0.15f;

    [Header("Отображение")]
    public float textOffset = 0.02f;
    public int fontSize = 48;
    public Color textColor = Color.black;

    // Late-join: -1 = mesh not yet assigned
    private readonly NetworkVariable<int> _netDieType = new(
        -1, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    // Late-join: цвет синхронизируется автоматически
    private readonly NetworkVariable<Vector3> _netDiceColor = new(
        new Vector3(0.5f, 0.5f, 0.5f), NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    private readonly NetworkVariable<ulong> _netSpawnerClientId = new(
        ulong.MaxValue, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    public ulong SpawnerClientId => _netSpawnerClientId.Value;

    public bool IsSpawner =>
        NetworkManager.Singleton != null
        && SpawnerClientId != ulong.MaxValue
        && NetworkManager.Singleton.LocalClientId == SpawnerClientId;

    private Rigidbody _rb;
    private DieFaceData[] _faces;
    private MeshRenderer[] _faceRenderers;
    private Camera _cam;
    private float _settleTimer;
    private bool _didInit;
    public bool IsReady => IsSpawned && _didInit;
    private ulong _lastThrower;
    private NetworkDice _percentilePartner;
    private Rigidbody _localThrowBody;
    private int _localThrowGesture, _remoteThrowGesture;
    private float _localThrowStart, _nextThrowSend;
    private ulong _remoteThrowClient = NetworkDragLease.NoController;
    private float _remoteThrowStart, _lastThrowPacket, _playbackStart, _latestPoseTime;
    private bool _receivedFinalPose;
    private ThrowPose _playedPose;
    private readonly Queue<ThrowPose> _throwPoses = new();
    private bool HasRemoteThrow => _remoteThrowClient != NetworkDragLease.NoController;

    public void StartRoll()
    {
        IsRolling = true;
        HasResult = false;
        Result = -1;
        _settleTimer = 0f;
        _tableSlideTime = 0f;
    }

    /// <summary>Вызывается на сервере при спавне.</summary>
    public void Init(DieType type)
    {
        if (!IsServer) return;
        _netDieType.Value = (int)type;

        if (_netSpawnerClientId.Value == ulong.MaxValue)
            _netSpawnerClientId.Value = OwnerClientId;

        ServerRefreshPlayerColor();
        InitializeMesh(type);
        InitClientRpc((int)type);
    }

    /// <summary>Server: update spawner after reconnect ownership transfer.</summary>
    public void ServerUpdateSpawnerClientId(ulong clientId)
    {
        if (!IsServer) return;
        _netSpawnerClientId.Value = clientId;
    }

    /// <summary>Server: sync baked dice color from player registry to all clients.</summary>
    public void ServerRefreshPlayerColor()
    {
        if (!IsServer) return;

        ulong colorOwner = _netSpawnerClientId.Value != ulong.MaxValue
            ? _netSpawnerClientId.Value
            : OwnerClientId;
        Color c = PlayerRegistry.GetServerPlayerColor(colorOwner);
        var rgb = new Vector3(c.r, c.g, c.b);
        _netDiceColor.Value = rgb;
        ApplyDiceColor(rgb);
        RefreshColorClientRpc(rgb);
    }

    [Rpc(SendTo.Everyone)]
    private void RefreshColorClientRpc(Vector3 rgb)
    {
        ApplyDiceColor(rgb);
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        _rb = GetComponent<Rigidbody>();
        UpdatePhysicsAuthority();
        _heldInSheet.OnValueChanged += OnHeldInSheetChanged;
        if (_heldInSheet.Value != 0) OnHeldInSheetChanged(0, _heldInSheet.Value);

        ApplyDiceColor(_netDiceColor.Value);
        _netDiceColor.OnValueChanged += (old, val) => ApplyDiceColor(val);

        if (IsServer && _netSpawnerClientId.Value == ulong.MaxValue)
            _netSpawnerClientId.Value = OwnerClientId;

        TryInitializeMeshFromNetworkType(_netDieType.Value);
        _netDieType.OnValueChanged += (oldVal, newVal) => TryInitializeMeshFromNetworkType(newVal);

        StartCoroutine(DeferredMeshInit());
    }

    public override void OnNetworkDespawn()
    {
        _heldInSheet.OnValueChanged -= OnHeldInSheetChanged;
        if (_percentilePartner)
        {
            var other = _percentilePartner;
            _percentilePartner = other._percentilePartner = null;
            if (other.IsSpawned && other.HasResult && NetworkManager.IsListening)
                other.PublishResult();
        }
        _localThrowGesture = 0;
        _localThrowBody = null;
        _remoteThrowClient = NetworkDragLease.NoController;
        _throwPoses.Clear();
        IsRolling = false;
        base.OnNetworkDespawn();
    }

    private System.Collections.IEnumerator DeferredMeshInit()
    {
        for (int i = 0; i < 60 && !_didInit; i++)
        {
            TryInitializeMeshFromNetworkType(_netDieType.Value);
            if (_didInit) yield break;
            yield return null;
        }
    }

    private void TryInitializeMeshFromNetworkType(int typeInt)
    {
        if (_didInit || typeInt < 0) return;
        InitializeMesh((DieType)typeInt);
    }

    private void UpdatePhysicsAuthority()
    {
        if (_rb == null) _rb = GetComponent<Rigidbody>();
        if (_rb != null) _rb.isKinematic = !IsServer;
    }

    private void ApplyDiceColor(Vector3 rgb)
    {
        var renderer = GetComponent<MeshRenderer>();
        if (renderer == null) return;

        var color = new Color(rgb.x, rgb.y, rgb.z);
        renderer.material.SetColor("_BaseColor", color);
    }

    [Rpc(SendTo.NotServer)]
    private void InitClientRpc(int typeInt)
    {
        TryInitializeMeshFromNetworkType(typeInt);
    }

    /// <summary>Server: ensure reconnecting/late-join client builds mesh.</summary>
    public void ServerPushMeshToClient(ulong clientId)
    {
        if (!IsServer) return;
        int typeInt = _netDieType.Value;
        if (typeInt < 0) return;

        var rpcParams = new ClientRpcParams
        {
            Send = new ClientRpcSendParams { TargetClientIds = new[] { clientId } }
        };
        PushMeshClientRpc(typeInt, rpcParams);
    }

    [ClientRpc]
    private void PushMeshClientRpc(int typeInt, ClientRpcParams clientRpcParams = default)
    {
        TryInitializeMeshFromNetworkType(typeInt);
    }

    private void InitializeMesh(DieType type)
    {
        if (_didInit) return;
        DieType = type;

        var (mesh, faces) = DieMeshGenerator.Generate(type);
        _faces = faces;
        GetComponent<MeshFilter>().sharedMesh = DiceFinish.Visual(type, mesh, faces);

        var renderer = GetComponent<MeshRenderer>();
        Shader urpLit = Shader.Find("Universal Render Pipeline/Lit");
        if (urpLit != null)
        {
            Material mat = new Material(urpLit);
            mat.SetColor("_BaseColor", new Color(0.5f, 0.5f, 0.5f)); // серый
            mat.SetFloat("_Smoothness", .56f);
            mat.SetInt("_Cull", 2);
            renderer.material = mat;

            // Восстанавливаем цвет из NetworkVariable (если уже установлен)
            Vector3 savedColor = _netDiceColor.Value;
            if (savedColor != new Vector3(0.5f, 0.5f, 0.5f))
                mat.SetColor("_BaseColor", new Color(savedColor.x, savedColor.y, savedColor.z));
        }

        MeshCollider mc = GetComponent<MeshCollider>();
        mc.sharedMesh = mesh;
        mc.convex = true;
        DiceMotion.Configure(mc);

        _rb.useGravity = true;
        _rb.mass = 0.3f;
        _rb.angularDamping = 0.3f;
        DiceMotion.ConfigureSleep(_rb, type);
        _rb.linearDamping = 0.2f;

        CreateFaceLabels();
        gameObject.AddComponent<DiceHighlight>();
        gameObject.AddComponent<DiceContactShadow>();
        _cam = Camera.main;
        _didInit = true;

        ApplyDiceColor(_netDiceColor.Value);
        if (!IsServer && IsOwner && _heldInSheet.Value != 0)
            NetworkDiceManager.Instance?.RegisterLocalSheetDie((int)(_heldInSheet.Value >> 32), (int)(uint)_heldInSheet.Value, this);
    }

    private void CreateFaceLabels()
    {
        for (int i = transform.childCount - 1; i >= 0; i--)
        {
            Transform child = transform.GetChild(i);
            if (child.name.StartsWith("FaceLabel"))
                Destroy(child.gameObject);
        }

        _faceRenderers = DiceLabelSetup.Create(transform, DieType, _faces, textOffset, fontSize, textColor);
    }

    protected override bool CanStartLocalDrag => _localThrowBody == null && (_heldInSheet.Value == 0 || IsOwner);
    protected override bool CanStartServerDrag => _didInit && _rb != null && !HasRemoteThrow && !_percentilePartner &&
        (!_lssRoll || _heldInSheet.Value != 0);
    protected override bool CanClientStartDrag(ulong client) => _heldInSheet.Value == 0 || client == OwnerClientId;
    protected override bool CanCommitDrag(Vector3 position) => _heldInSheet.Value == 0 ||
        (FindAnyObjectByType<GridManager>() is GridManager grid && grid.IsPointOnMap(position));

    public void ThrowDrag(int gesture, Vector3 position, Vector3 velocity, Vector3 spin)
    {
        if (!IsSpawned || !IsLocalDragActive(gesture) || !ValidDragVector(position)
            || !ValidDragVector(velocity) || !ValidDragVector(spin)) return;
        velocity = Vector3.ClampMagnitude(velocity, MaxLaunchSpeed);
        spin = Vector3.ClampMagnitude(spin, MaxLaunchSpin);
        FinishDrag(gesture, position, velocity, spin, cancel: false);
        if (!IsServer) BeginLocalPhysicalThrow(gesture, position, velocity, spin);
    }

    private void BeginLocalPhysicalThrow(int gesture, Vector3 position, Vector3 velocity, Vector3 spin)
    {
        DragPreview.WaitForFinish(gesture);
        _localThrowBody = DragPreview.BeginPhysicalThrow(position, _rb, GetComponent<MeshCollider>());
        DiceMotion.ConfigureSleep(_localThrowBody, DieType);
        _localThrowBody.linearVelocity = velocity;
        _localThrowBody.angularVelocity = spin;
        _localThrowGesture = gesture;
        _localThrowStart = _nextThrowSend = Time.unscaledTime;
        StartRoll();
    }

    protected override void OnServerDragStarted()
    {
        IsRolling = false;
        _rb.interpolation = RigidbodyInterpolation.None;
        if (!_rb.isKinematic)
        {
            _rb.linearVelocity = Vector3.zero;
            _rb.angularVelocity = Vector3.zero;
        }
        _rb.isKinematic = true;
    }

    protected override void OnServerDragFinished(Vector3 velocity, Vector3 spin, bool cancel)
    {
        if (cancel)
        {
            OnServerDragAborted();
            return;
        }
        StartPhysicalThrowOnServer(FinishingDragClient, FinishingDragGesture, velocity, spin);
        if (_heldInSheet.Value != 0) _heldInSheet.Value = 0;
    }

    private void StartPhysicalThrowOnServer(ulong thrower, int remoteGesture, Vector3 velocity, Vector3 spin)
    {
        _lastThrower = thrower;
        StartRoll();
        if (remoteGesture != 0 && thrower != NetworkManager.LocalClientId)
        {
            _rb.isKinematic = true;
            _remoteThrowClient = thrower;
            _remoteThrowGesture = remoteGesture;
            _remoteThrowStart = _lastThrowPacket = Time.unscaledTime;
            _latestPoseTime = -1f;
            _receivedFinalPose = false;
            _throwPoses.Clear();
            _playedPose = new ThrowPose(0f, transform.position, transform.rotation, false);
            return;
        }
        _rb.isKinematic = false;
        _rb.interpolation = RigidbodyInterpolation.Interpolate;
        _rb.linearVelocity = Vector3.ClampMagnitude(velocity, MaxLaunchSpeed);
        _rb.angularVelocity = Vector3.ClampMagnitude(spin, MaxLaunchSpin);
    }

    protected override void OnServerDragAborted()
    {
        IsRolling = false;
        if (_heldInSheet.Value != 0) return;
        _rb.isKinematic = false;
        _rb.linearVelocity = Vector3.zero;
        _rb.angularVelocity = Vector3.zero;
    }

    private bool _lssRoll;
    private readonly NetworkVariable<ulong> _heldInSheet = new(0);

    internal void HoldInSheet(int request, int slot)
    {
        if (!IsServer) return;
        _lssRoll = true;
        _heldInSheet.Value = (ulong)(uint)request << 32 | (uint)slot;
    }

    private void OnHeldInSheetChanged(ulong previous, ulong current)
    {
        bool held = current != 0;
        if (TryGetComponent<Collider>(out var collider)) collider.enabled = !held && _localThrowBody == null;
        if (held && IsServer)
        {
            _rb.interpolation = RigidbodyInterpolation.None;
            _rb.isKinematic = true;
        }
    }

    internal void HideHeldPreview(int gesture)
    {
        if (IsLocalDragActive(gesture))
            DragPreview.DisplayTransform.gameObject.SetActive(false);
    }

    internal void LaunchFromHand(ulong player, Vector3 velocity, float energy, bool lss)
    {
        if (!IsServer || !_didInit) return;
        StartPhysicalThrowOnServer(player, 0, velocity, DiceMotion.Spin(velocity, energy));
        _lssRoll = lss;
        if (_heldInSheet.Value != 0) _heldInSheet.Value = 0;
    }

    internal void ShakePreview(float angle)
    {
        DragPreview.Tumble(angle);
        if (IsServer) _rb.rotation = DisplayTransform.rotation;
    }

    public override void OnDestroy()
    {
        if (_didInit) DiceFinish.Release(gameObject);
        base.OnDestroy();
    }

    private void FixedUpdate()
    {
        DiceMotion.Gravity(IsServer ? _rb : _localThrowBody, DieType);
    }

    private void Update()
    {
        UpdateDragState();

        if (!IsSpawned || !_didInit) return;
        if (!IsServer)
        {
            UpdateLocalThrow();
            return;
        }
        if (HasRemoteThrow)
        {
            UpdateRemoteThrow();
            return;
        }
        if (!IsRolling || HasResult) return;

        if (IsSettled(_rb)) DetermineResult();
    }

    private bool IsSettled(Rigidbody body)
    {
        bool stopped = body.linearVelocity.sqrMagnitude < stopThreshold * stopThreshold
            && body.angularVelocity.sqrMagnitude < stopThreshold * stopThreshold;
        _settleTimer = stopped ? _settleTimer + Time.deltaTime : 0f;
        return DiceMotion.ReadyToRead(DieType, _faces, body.rotation, _settleTimer) ||
            FinishPersistentTableSlide(body);
    }

    private float _tableSlideTime;

    private bool FinishPersistentTableSlide(Rigidbody body)
    {
        if (DieType != DieType.d20 || _faces == null || _faces.Length == 0) return false;
        var velocity = body.linearVelocity;
        var rotation = body.rotation;
        bool slow = Mathf.Abs(velocity.y) < .85f &&
            velocity.x * velocity.x + velocity.z * velocity.z < 2.56f &&
            body.angularVelocity.sqrMagnitude < 16f;
        var physics = body.gameObject.scene.GetPhysicsScene();
        RaycastHit support = default;
        bool onTable = slow && physics.Raycast(body.position, Vector3.down, out support, .62f,
            Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) &&
            support.rigidbody == null && support.normal.y > .97f;
        _tableSlideTime = onTable
            ? _tableSlideTime + Time.deltaTime
            : Mathf.Max(0, _tableSlideTime - Time.deltaTime * 2);
        if (!onTable) return false;
        if (_tableSlideTime < .85f)
        {
            float decay = Mathf.Exp(-2f * Time.deltaTime);
            body.linearVelocity = new Vector3(velocity.x * decay, velocity.y, velocity.z * decay);
            body.angularVelocity *= decay;
            return false;
        }

        // The small contact impulses sometimes keep a D20 sliding indefinitely. Finish on
        // its nearest face once it has spent sustained time moving slowly on the table.
        Vector3 top = rotation * _faces[0].normal;
        for (int i = 1; i < _faces.Length; i++)
        {
            Vector3 face = rotation * _faces[i].normal;
            if (face.y > top.y) top = face;
        }
        rotation = Quaternion.FromToRotation(top, Vector3.up) * rotation;
        Vector3 position = body.position;
        var mesh = body.GetComponent<MeshCollider>()?.sharedMesh;
        if (mesh != null)
        {
            float bottom = 0;
            Vector3 scale = body.transform.lossyScale;
            foreach (var vertex in mesh.vertices)
                bottom = Mathf.Min(bottom, (rotation * Vector3.Scale(vertex, scale)).y);
            position.y = support.point.y - bottom + .002f;
        }
        body.linearVelocity = Vector3.zero;
        body.angularVelocity = Vector3.zero;
        body.position = position;
        body.rotation = rotation;
        body.transform.SetPositionAndRotation(position, rotation);
        body.Sleep();
        return true;
    }

    private void UpdateLocalThrow()
    {
        if (_localThrowGesture == 0) return;
        if (_localThrowBody == null || !DragPreview.IsActive || DragPreview.Gesture != _localThrowGesture)
        {
            _localThrowGesture = 0;
            _localThrowBody = null;
            IsRolling = false;
            return;
        }

        float now = Time.unscaledTime;
        float elapsed = now - _localThrowStart;
        if (elapsed > MaxThrowDuration + ThrowPacketTimeout)
        {
            DragPreview.Stop();
            _localThrowGesture = 0;
            _localThrowBody = null;
            IsRolling = false;
            return;
        }
        if (!IsRolling) return;

        if (IsSettled(_localThrowBody) || elapsed >= MaxThrowDuration)
        {
            // The final pose is sent once the host has opened this throw's pose stream.
            if (_heldInSheet.Value != 0) return;
            Vector3 position = _localThrowBody.position;
            Quaternion rotation = _localThrowBody.rotation;
            _localThrowBody.isKinematic = true;
            _localThrowBody.interpolation = RigidbodyInterpolation.None;
            _localThrowBody.transform.SetPositionAndRotation(position, rotation);
            IsRolling = false;
            FinishPhysicalThrowRpc(_localThrowGesture, elapsed, position, rotation);
        }
        else if (now >= _nextThrowSend)
        {
            _nextThrowSend = Mathf.Max(now, _nextThrowSend + ThrowSendInterval);
            PhysicalThrowPoseRpc(_localThrowGesture, elapsed, _localThrowBody.transform.position,
                _localThrowBody.transform.rotation);
        }
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone, Delivery = RpcDelivery.Unreliable)]
    private void PhysicalThrowPoseRpc(int gesture, float elapsed, Vector3 position, Quaternion rotation,
        RpcParams rpcParams = default) =>
        ReceiveThrowPose(rpcParams.Receive.SenderClientId, gesture, new ThrowPose(elapsed, position, rotation, false));

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void FinishPhysicalThrowRpc(int gesture, float elapsed, Vector3 position, Quaternion rotation,
        RpcParams rpcParams = default) =>
        ReceiveThrowPose(rpcParams.Receive.SenderClientId, gesture, new ThrowPose(elapsed, position, rotation, true));

    private void ReceiveThrowPose(ulong sender, int gesture, ThrowPose pose)
    {
        float now = Time.unscaledTime;
        if (!HasRemoteThrow || sender != _remoteThrowClient || gesture != _remoteThrowGesture || _receivedFinalPose
            || !float.IsFinite(pose.Time) || pose.Time < 0f || pose.Time <= _latestPoseTime
            || pose.Time > now - _remoteThrowStart + ThrowPacketTimeout
            || !ValidDragVector(pose.Position)) return;
        Quaternion rotation = pose.Rotation;
        if (!(Mathf.Abs(Quaternion.Dot(rotation, rotation) - 1f) < .01f)) return;
        if (!pose.Final && (_throwPoses.Count >= 32 || pose.Time - _latestPoseTime < ThrowSendInterval * .5f)) return;

        if (_latestPoseTime < 0f) _playbackStart = now - pose.Time + ThrowPlaybackDelay;
        _lastThrowPacket = now;
        _latestPoseTime = pose.Time;
        _receivedFinalPose = pose.Final;
        _throwPoses.Enqueue(pose);
    }

    private void UpdateRemoteThrow()
    {
        float now = Time.unscaledTime;
        if (!_receivedFinalPose && (!NetworkManager.ConnectedClients.ContainsKey(_remoteThrowClient)
            || now - _lastThrowPacket > ThrowPacketTimeout
            || now - _remoteThrowStart > MaxThrowDuration + ThrowPacketTimeout))
        {
            ulong client = _remoteThrowClient;
            int gesture = _remoteThrowGesture;
            _remoteThrowClient = NetworkDragLease.NoController;
            _throwPoses.Clear();
            _rb.isKinematic = false;
            _rb.interpolation = RigidbodyInterpolation.Interpolate;
            if (NetworkManager.ConnectedClients.ContainsKey(client))
                RejectFinishRpc(gesture, RpcTarget.Single(client, RpcTargetUse.Temp));
            return;
        }

        if (_latestPoseTime < 0f) return;
        float time = now - _playbackStart;
        while (_throwPoses.Count > 0 && _throwPoses.Peek().Time <= time)
            _playedPose = _throwPoses.Dequeue();

        if (_throwPoses.TryPeek(out ThrowPose next))
        {
            float blend = Mathf.InverseLerp(_playedPose.Time, next.Time, time);
            transform.SetPositionAndRotation(Vector3.Lerp(_playedPose.Position, next.Position, blend),
                Quaternion.Slerp(_playedPose.Rotation, next.Rotation, blend));
            return;
        }

        transform.SetPositionAndRotation(_playedPose.Position, _playedPose.Rotation);
        if (!_playedPose.Final) return;

        ulong thrower = _remoteThrowClient;
        _remoteThrowClient = NetworkDragLease.NoController;
        var networkTransform = GetComponent<NetworkDragTransform>();
        networkTransform.Teleport(transform.position, transform.rotation, transform.localScale);
        if (NetworkManager.ConnectedClients.ContainsKey(thrower))
            CompletePhysicalThrowRpc(_remoteThrowGesture, NetworkManager.NetworkTickSystem.ServerTime.Tick,
                transform.position, transform.rotation, RpcTarget.Single(thrower, RpcTargetUse.Temp));
        DetermineResult();
    }

    [Rpc(SendTo.SpecifiedInParams)]
    private void CompletePhysicalThrowRpc(int gesture, int tick, Vector3 position, Quaternion rotation, RpcParams rpcParams = default) =>
        DragPreview.CompletePhysicalThrow(gesture, tick, position, rotation);

    private void LateUpdate() =>
        DiceLabelSetup.UpdateBackFaceVisibility(_faceRenderers, _faces, DisplayTransform, _cam);

    // Sent after both reliable drag finishes. Bind the exact two leases, never a time window.
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void PairPercentileRpc(int tensGesture, ulong unitsId, int unitsGesture, RpcParams rpc = default)
    {
        ulong sender = rpc.Receive.SenderClientId;
        if (DieType != DieType.d100 || !CanPair(sender, tensGesture) ||
            !NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(unitsId, out var obj) ||
            !obj.TryGetComponent<NetworkDice>(out var units) || units.DieType != DieType.d10 ||
            !units.CanPair(sender, unitsGesture)) return;
        _percentilePartner = units;
        units._percentilePartner = this;
    }

    private bool CanPair(ulong sender, int gesture) =>
        IsRolling && !_lssRoll && !_percentilePartner && _lastThrower == sender &&
        FinishingDragClient == sender && FinishingDragGesture == gesture;

    private void PublishResult()
    {
        var other = _percentilePartner;
        string nickname = PlayerColors.GetNickname(_lastThrower);
        if (!other)
        {
            BroadcastResultClientRpc(DieType.ToString(), Result, _lastThrower, nickname);
            return;
        }
        if (!other.HasResult) return;
        _percentilePartner = other._percentilePartner = null;
        int tens = DieType == DieType.d100 ? Result : other.Result;
        int units = DieType == DieType.d10 ? Result : other.Result;
        BroadcastResultClientRpc("d100", DiceLabelSetup.Percentile(tens, units), _lastThrower, nickname);
    }

    private void DetermineResult()
    {
        if (_faces == null || _faces.Length == 0) return;

        Result = DiceLabelSetup.ReadResult(DieType, _faces, transform.rotation);
        HasResult = true;
        IsRolling = false;

        if (!_lssRoll) PublishResult();
        _lssRoll = false;
        OnResultReady?.Invoke(this);
    }

    [Rpc(SendTo.Everyone)]
    private void BroadcastResultClientRpc(string dieType, int result, ulong throwerId, string ownerNickname)
    {
        Debug.Log($"[Dice] Player {throwerId} ({ownerNickname}) rolled {dieType}: {result}");
        DiceUI.Instance?.ShowResult(dieType, result, throwerId, ownerNickname);
    }
}
