using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

public partial class NetworkDiceManager
{
    private const string HandOffer = "DiceHandOffer1", HandRelease = "DiceHandRelease1";
    private const string SheetHandControl = "DiceSheetHandControl2";
    private int _nextHand, _pendingHand, _localHand;
    private ulong _thrower;
    private readonly DiceGesture _motion = new();
    private GameObject[] _ghosts;
    private bool _held, _busy;
    private float _expires;
    private Vector3 _point, _launch;
    private float _energy, _angle;

    private int _nextDrag, _sheetDrag;
    private DieType[] _sheetDragDice;
    private NetworkDice[] _localSheetDice;
    private int[] _localSheetGestures;
    private Vector3 _sheetPreviewPoint;
    private float _sheetPreviewAngle;
    private bool _sheetHandRequested;
    private float _nextSheetHandPose;
    private (Vector3 point, Vector3 velocity, float energy)? _earlyRelease;
    private Action _sheetDragReleased;
    private readonly Dictionary<ulong, SheetHand> _sheetHands = new();

    private sealed class SheetHand
    {
        internal int Request;
        internal float Expires;
        internal DieType[] Types;
        internal NetworkDice[] Dice;
    }

    internal int BeginSheetDrag(int mode) =>
        BeginSheetDrag(mode == 0 ? new[] { DieType.d20 } : new[] { DieType.d20, DieType.d20 });

    internal int BeginSheetDrag(DieType[] dice)
    {
        if (_localHand != 0 || NetworkManager.Singleton?.IsConnectedClient != true) return 0;
        dice = PhysicalSheetDice(dice);
        if (dice.Length is < 1 or > 40) return 0;
        if (++_nextDrag <= 0) _nextDrag = 1;
        _localHand = -1;
        _expires = Time.unscaledTime + 30;
        _sheetDragDice = dice;
        _localSheetDice = new NetworkDice[dice.Length];
        _localSheetGestures = new int[dice.Length];
        _held = true;
        return _sheetDrag = _nextDrag;
    }

    internal void CancelSheetDrag(int request)
    {
        if (request != 0 && _localHand == -1 && _sheetDrag == request) ClearHand();
    }

    internal void FinishSheetDrag(int request, Action roll)
    {
        if (request == 0 || _localHand != -1 || _sheetDrag != request) return;
        _sheetDragReleased = roll;
        TryReleaseSheetDrag();
    }

    internal void RegisterLocalSheetDie(int request, int slot, NetworkDice die)
    {
        if (request != _sheetDrag || _localSheetDice == null ||
            (uint)slot >= (uint)_localSheetDice.Length)
            return;
        int gesture = NetworkDraggable.NextGesture();
        if (!die.BeginDrag(gesture)) return;
        _localSheetDice[slot] = die;
        _localSheetGestures[slot] = gesture;
        die.SetDragPreview(gesture, SheetPreviewPosition(slot));
        TryReleaseSheetDrag();
    }

    private Vector3 SheetPreviewPosition(int slot) =>
        _sheetPreviewPoint + DiceMotion.Offset(slot, _localSheetDice.Length, _sheetPreviewAngle);

    private static DieType[] PhysicalSheetDice(DieType[] types)
    {
        if (Array.IndexOf(types, DieType.d100) < 0) return types;
        var physical = new System.Collections.Generic.List<DieType>(types.Length);
        foreach (var type in types)
        {
            physical.Add(type);
            if (type == DieType.d100) physical.Add(DieType.d10);
        }
        return physical.ToArray();
    }

    private void RequestSheetHand(Vector3 point, float angle)
    {
        var nm = NetworkManager.Singleton;
        if (_sheetHandRequested || nm?.IsConnectedClient != true || !FitsSheetHand(_sheetDragDice.Length, point, angle)) return;
        _sheetHandRequested = true;
        if (nm.IsHost)
        {
            CreateSheetHand(nm.LocalClientId, _sheetDrag, _sheetDragDice, point, angle);
            return;
        }
        using var writer = new FastBufferWriter(24 + _sheetDragDice.Length * sizeof(int), Unity.Collections.Allocator.Temp);
        writer.WriteValueSafe(_sheetDrag);
        writer.WriteValueSafe(point);
        writer.WriteValueSafe(angle);
        writer.WriteValueSafe(_sheetDragDice.Length);
        foreach (var type in _sheetDragDice) writer.WriteValueSafe((int)type);
        nm.CustomMessagingManager.SendNamedMessage(SheetHandControl,
            NetworkManager.ServerClientId, writer, NetworkDelivery.ReliableFragmentedSequenced);
    }

    private void SendSheetHandCancel(int request)
    {
        var nm = NetworkManager.Singleton;
        if (nm?.IsConnectedClient != true || nm.CustomMessagingManager == null) return;
        if (nm.IsHost) { RemoveSheetHand(nm.LocalClientId, request); return; }
        using var writer = new FastBufferWriter(sizeof(int), Unity.Collections.Allocator.Temp);
        writer.WriteValueSafe(request);
        nm.CustomMessagingManager.SendNamedMessage(SheetHandControl, NetworkManager.ServerClientId, writer,
            NetworkDelivery.ReliableFragmentedSequenced);
    }

    private void ReceiveSheetHandControl(ulong player, FastBufferReader reader)
    {
        if (!reader.TryBeginRead(sizeof(int))) return;
        reader.ReadValueSafe(out int request);
        if (reader.Position == reader.Length) { RemoveSheetHand(player, request); return; }
        if (!reader.TryBeginRead(20)) return;
        reader.ReadValueSafe(out Vector3 point);
        reader.ReadValueSafe(out float angle);
        reader.ReadValueSafe(out int count);
        if (count is < 1 or > 40 || !reader.TryBeginRead(count * sizeof(int))) return;
        var types = new DieType[count];
        for (int i = 0; i < count; ++i)
        {
            reader.ReadValueSafe(out int type);
            if (!Enum.IsDefined(typeof(DieType), type)) return;
            types[i] = (DieType)type;
        }
        CreateSheetHand(player, request, types, point, angle);
    }

    private static bool FitsSheetHand(int count, Vector3 point, float angle)
    {
        if (!(point.sqrMagnitude < 1e8f && angle >= 0 && angle <= 360)) return false;
        var grid = FindAnyObjectByType<GridManager>();
        if (!grid) return false;
        for (int i = 0; i < count; ++i)
            if (!grid.IsPointOnMap(point + DiceMotion.Offset(i, count, angle))) return false;
        return true;
    }

    private void CreateSheetHand(ulong player, int request, DieType[] types, Vector3 point, float angle)
    {
        var nm = NetworkManager.Singleton;
        if (nm?.IsHost != true || request <= 0 || !nm.ConnectedClients.ContainsKey(player) ||
            (player != NetworkManager.ServerClientId && PlayerRegistry.Instance?.IsRegisteredPlayer(player) != true) ||
            _sheetHands.ContainsKey(player) ||
            !FitsSheetHand(types.Length, point, angle) || !HasDiceRoom(player, types.Length)) return;
        point.y = DiceMotion.Height;
        var hand = new SheetHand
        {
            Request = request, Types = types, Expires = Time.unscaledTime + 30,
            Dice = new NetworkDice[types.Length]
        };
        _sheetHands.Add(player, hand);
        for (int i = 0; i < types.Length; ++i)
        {
            var spawned = DoSpawn(types[i], point + DiceMotion.Offset(i, types.Length, angle), player, true, request, i);
            if (spawned == null || !spawned.TryGetComponent(out NetworkDice die) || !die.IsReady)
            {
                if (spawned != null && spawned.IsSpawned) spawned.Despawn();
                RemoveSheetHand(player, request);
                return;
            }
            hand.Dice[i] = die;
            if (player == nm.LocalClientId) RegisterLocalSheetDie(request, i, die);
        }
    }

    private void RemoveSheetHand(ulong player, int request)
    {
        if (!_sheetHands.TryGetValue(player, out var hand) || hand.Request != request) return;
        _sheetHands.Remove(player);
        foreach (var die in hand.Dice)
            if (die != null && die.IsSpawned) die.NetworkObject.Despawn();
    }

    private void ExpireSheetHands()
    {
        if (!_sheetHands.Values.Any(hand => Time.unscaledTime >= hand.Expires)) return;
        foreach (var entry in _sheetHands.ToArray())
            if (Time.unscaledTime >= entry.Value.Expires) RemoveSheetHand(entry.Key, entry.Value.Request);
    }

    private void Offer(ulong player, int id, DieType[] types, float seconds)
    {
        if (player == NetworkManager.ServerClientId)
        {
            ShowHand(id, types, seconds);
            return;
        }
        using var writer = new FastBufferWriter(256, Unity.Collections.Allocator.Temp);
        writer.WriteValueSafe(id);
        writer.WriteValueSafe(seconds);
        writer.WriteValueSafe(types?.Length ?? 0);
        if (types != null)
            foreach (var type in types) writer.WriteValueSafe((int)type);
        NetworkManager.Singleton.CustomMessagingManager.SendNamedMessage(HandOffer, player, writer);
    }

    private void ReceiveOffer(ulong sender, FastBufferReader reader)
    {
        if (sender != NetworkManager.ServerClientId || NetworkManager.Singleton.IsServer ||
            !reader.TryBeginRead(12)) return;
        reader.ReadValueSafe(out int id);
        reader.ReadValueSafe(out float seconds);
        reader.ReadValueSafe(out int count);
        if (count < 0 || count > 40 || !reader.TryBeginRead(4 * count)) return;
        var types = new DieType[count];
        for (int i = 0; i < count; ++i)
        {
            reader.ReadValueSafe(out int value);
            if (!Enum.IsDefined(typeof(DieType), value)) return;
            types[i] = (DieType)value;
        }
        ShowHand(id, types, seconds);
    }

    private void ShowHand(int id, DieType[] types, float seconds)
    {
        if (types == null || types.Length == 0)
        {
            if (_localHand == id) ClearHand();
            return;
        }
        ClearHand();
        _localHand = id;
        _expires = Time.unscaledTime + seconds;
        _ghosts = new GameObject[types.Length];
        for (int i = 0; i < types.Length; i++)
        {
            var ghost = _ghosts[i] = new GameObject("Held " + types[i]);
            var die = ghost.AddComponent<Dice>();
            die.Initialize(types[i]);
            ghost.GetComponent<MeshRenderer>().sharedMaterial.color = PlayerColors.GetColor(NetworkManager.Singleton.LocalClientId);
            ghost.GetComponent<Collider>().enabled = false;
            die.Rigidbody.isKinematic = true;
            ghost.transform.rotation = UnityEngine.Random.rotation;
            ghost.SetActive(false);
        }
        if (id > 0) DiceUI.Instance?.ShowToolNotice("Зажмите ЛКМ над столом, встряхните и отпустите. Esc — отмена.");
    }

    private void ClearHand(bool sheetLaunched = false)
    {
        if (_localHand == -1 && !sheetLaunched)
        {
            if (_localSheetDice != null)
                for (int i = 0; i < _localSheetDice.Length; i++)
                    if (_localSheetDice[i] != null) _localSheetDice[i].HideHeldPreview(_localSheetGestures[i]);
            if (_sheetHandRequested) SendSheetHandCancel(_sheetDrag);
        }
        _sheetDrag = 0;
        _sheetDragDice = null;
        _localSheetDice = null;
        _localSheetGestures = null;
        _sheetHandRequested = false;
        _nextSheetHandPose = 0;
        _sheetDragReleased = null;
        _earlyRelease = null;
        _localHand = 0;
        _held = false;
        _motion.Reset();
        if (_ghosts == null) return;
        foreach (var ghost in _ghosts)
            if (ghost)
            {
                ghost.SetActive(false);
                Destroy(ghost);
            }
        _ghosts = null;
    }

    private void TickHand()
    {
        if (_localHand == 0) return;
        if (Time.unscaledTime >= _expires || NetworkManager.Singleton?.IsConnectedClient != true)
        {
            if (_localHand == -1) DiceUI.Instance?.ShowToolNotice("Бросок недоступен. Повторите проверку.");
            ClearHand();
            return;
        }
        if (GameplayInputGate.AllowsKeyboardHotkeys && Keyboard.current?.escapeKey.wasPressedThisFrame == true)
        {
            GameplayInputGate.MarkToolExit();
            Submit(Vector3.zero, Vector3.zero, -1);
            return;
        }
        if (!GameplayInputGate.AllowsWorldPointerInput)
        {
            if (_sheetDrag != 0)
            {
                if (!_earlyRelease.HasValue && Mouse.current?.leftButton.isPressed != true)
                    Submit(Vector3.zero, Vector3.zero, -1);
            }
            else _held = false;
            if (_ghosts != null) foreach (var ghost in _ghosts) ghost.SetActive(false);
        }
    }

    internal bool HandleHand(Camera camera, Mouse mouse, Keyboard keyboard)
    {
        if (_localHand == 0) return false;
        if (keyboard?.escapeKey.wasPressedThisFrame == true)
        {
            GameplayInputGate.MarkToolExit();
            Submit(Vector3.zero, Vector3.zero, -1);
            return true;
        }
        if (_earlyRelease.HasValue) return true;
        var ray = camera.ScreenPointToRay(mouse.position.ReadValue());
        if (!new Plane(Vector3.up, -DiceMotion.Height).Raycast(ray, out float distance)) return true;
        Vector3 point = ray.GetPoint(distance);
        if (mouse.leftButton.wasPressedThisFrame)
        {
            _held = true;
            _motion.Reset();
        }
        if (_held && (mouse.leftButton.isPressed || mouse.delta.ReadValue() != Vector2.zero))
            _motion.Sample(DiceDragHandler.ScreenMotion(camera, mouse), Time.unscaledDeltaTime);
        if (_sheetDrag != 0)
        {
            float turn = _motion.Shake * 480 * Time.unscaledDeltaTime;
            _sheetPreviewPoint = point;
            _sheetPreviewAngle = _motion.Angle % 360;
            RequestSheetHand(point, _sheetPreviewAngle);
            bool publish = Time.unscaledTime >= _nextSheetHandPose;
            if (publish) _nextSheetHandPose = Time.unscaledTime + .05f;
            for (int i = 0; i < _localSheetDice.Length; i++)
            {
                var die = _localSheetDice[i];
                int gesture = _localSheetGestures[i];
                if (die == null || !die.IsLocalDragActive(gesture)) continue;
                var position = SheetPreviewPosition(i);
                die.SetDragPreview(gesture, position);
                die.ShakePreview(turn);
                if (publish) die.MoveDrag(gesture, position);
            }
        }
        else for (int i = 0; i < _ghosts.Length; ++i)
        {
            var ghost = _ghosts[i];
            ghost.SetActive(true);
            ghost.transform.position = point + DiceMotion.Offset(i, _ghosts.Length, _motion.Angle);

            float turn = _motion.Shake * (480 + 37 * (i % 5)) * Time.unscaledDeltaTime;
            ghost.transform.Rotate(.7f * turn, .3f * turn, turn, Space.World);
        }
        if (_held && mouse.leftButton.wasReleasedThisFrame)
        {
            var grid = FindAnyObjectByType<GridManager>();
            if (_sheetDrag != 0 && (!_sheetHandRequested || !FitsSheetHand(_sheetDragDice.Length, point, _motion.Angle % 360)))
            {
                Submit(Vector3.zero, Vector3.zero, -1);
                DiceUI.Instance?.ShowToolNotice("Перенесите все кубики на стол и повторите бросок.");
                return true;
            }
            if (_sheetDrag == 0 && grid)
                foreach (var ghost in _ghosts)
                    if (!grid.IsPointOnMap(ghost.transform.position))
                    {
                        if (_sheetDrag != 0) Submit(Vector3.zero, Vector3.zero, -1);
                        else _held = false;
                        DiceUI.Instance?.ShowToolNotice("Перенесите все кубики на стол и повторите бросок.");
                        return true;
                    }
            var velocity = _motion.Release(out float energy);
            Submit(point, velocity, energy);
        }
        return true;
    }

    private void Submit(Vector3 point, Vector3 speed, float energy)
    {
        float angle = _motion.Angle % 360;
        int id = _localHand;
        if (id == -1)
        {
            if (energy < 0) { ClearHand(); return; }
            _earlyRelease = (point, speed, energy);
            _expires = Time.unscaledTime + 4;
            TryReleaseSheetDrag();
            return;
        }
        ClearHand();
        SendRelease(id, point, speed, energy, angle);
    }

    private void TryReleaseSheetDrag()
    {
        if (_sheetDragReleased == null || !_earlyRelease.HasValue || _localSheetDice == null) return;
        for (int i = 0; i < _localSheetDice.Length; i++)
            if (_localSheetDice[i] == null || !_localSheetDice[i].IsLocalDragActive(_localSheetGestures[i])) return;

        var (point, velocity, energy) = _earlyRelease.Value;
        float angle = _motion.Angle % 360;
        var roll = _sheetDragReleased;
        for (int i = 0; i < _localSheetDice.Length; i++)
        {
            Vector3 position = point + DiceMotion.Offset(i, _localSheetDice.Length, angle);
            DiceDragHandler.ThrowNetworkDie(_localSheetDice[i], _localSheetGestures[i], position, velocity, energy);
        }
        ClearHand(sheetLaunched: true);
        roll();
    }

    private void SendRelease(int id, Vector3 point, Vector3 speed, float energy, float angle)
    {
        var nm = NetworkManager.Singleton;
        if (nm.IsHost) AcceptRelease(nm.LocalClientId, id, point, speed, energy, angle);
        else
        {
            using var writer = new FastBufferWriter(36, Unity.Collections.Allocator.Temp);
            writer.WriteValueSafe(id);
            writer.WriteValueSafe(point);
            writer.WriteValueSafe(speed);
            writer.WriteValueSafe(energy);
            writer.WriteValueSafe(angle);
            nm.CustomMessagingManager.SendNamedMessage(HandRelease, NetworkManager.ServerClientId, writer);
        }
    }

    private void ReceiveRelease(ulong sender, FastBufferReader reader)
    {
        if (!reader.TryBeginRead(36)) return;
        reader.ReadValueSafe(out int id);
        reader.ReadValueSafe(out Vector3 point);
        reader.ReadValueSafe(out Vector3 velocity);
        reader.ReadValueSafe(out float energy);
        reader.ReadValueSafe(out float angle);
        AcceptRelease(sender, id, point, velocity, energy, angle);
    }

    private static bool ValidHandDrop(Vector3 point, Vector3 velocity, float energy, float angle) =>
        point.sqrMagnitude < 1e8f && new Vector2(velocity.x, velocity.z).sqrMagnitude <=
        DiceMotion.MaxHorizontalSpeed * DiceMotion.MaxHorizontalSpeed &&
        velocity.y >= 0 && velocity.y <= DiceMotion.MaxLiftSpeed && energy >= -1 && energy <= 1 && angle >= 0 && angle <= 360;

    private void AcceptRelease(ulong sender, int id, Vector3 point, Vector3 velocity, float energy, float angle)
    {
        if (sender != _thrower || id == 0 || id != _pendingHand || !ValidHandDrop(point, velocity, energy, angle)) return;
        _pendingHand = 0;
        _angle = angle;
        _point = new Vector3(point.x, DiceMotion.Height, point.z);
        _launch = velocity;
        _energy = energy;
    }

    internal bool RollLssDice(DieType[] types, ulong player, DateTimeOffset deadline,
        Func<bool> stillValid, Action<int[]> finished, bool initiative = false, int dragId = 0)
    {
        if (dragId == 0 && _busy || types == null || types.Length < 1 || types.Length > 40 ||
            NetworkManager.Singleton?.IsHost != true || dicePrefab == null || DateTimeOffset.UtcNow >= deadline ||
            !NetworkManager.Singleton.ConnectedClients.ContainsKey(player)) return false;
        // LSS counts each d100 as one logical result but the player throws two dice.
        if (Array.IndexOf(types, DieType.d100) >= 0)
        {
            var logical = types;
            types = PhysicalSheetDice(logical);
            if (types.Length > 40) return false;
            var complete = finished;
            finished = values =>
            {
                if (values == null) { complete(null); return; }
                var results = new int[logical.Length];
                int at = 0;
                for (int i = 0; i < logical.Length; ++i)
                {
                    int value = values[at++];
                    results[i] = logical[i] == DieType.d100
                        ? DiceLabelSetup.Percentile(value, values[at++]) : value;
                }
                complete(results);
            };
        }
        SheetHand held = null;
        if (dragId != 0)
        {
            if (!_sheetHands.TryGetValue(player, out held) || held.Request != dragId ||
                Time.unscaledTime >= held.Expires || !held.Types.SequenceEqual(types) ||
                held.Dice.Any(die => die == null || !die.IsSpawned)) return false;
            _sheetHands.Remove(player);
        }
        else if (!HasDiceRoom(player, types.Length)) return false;
        if (held == null) _busy = true;
        StartCoroutine(RollInHand(types, player, deadline, stillValid, finished, initiative, held));
        return true;
    }

    private IEnumerator RollInHand(DieType[] types, ulong player, DateTimeOffset deadline,
        Func<bool> stillValid, Action<int[]> finished, bool initiative, SheetHand held)
    {
        var dice = held?.Dice ?? new NetworkDice[types.Length];
        int[] faces = null;
        int id = held == null ? ++_nextHand : 0;
        var nm = NetworkManager.Singleton;
        bool Valid() => nm && nm.IsHost && nm.ConnectedClients.ContainsKey(player) &&
            DateTimeOffset.UtcNow < deadline && ((initiative && dice[0] != null) || stillValid());
        try
        {
            // A sheet drag has already sent the normal per-die release. Only collect its results here.
            if (held == null)
            {
                _thrower = player;
                _pendingHand = id;
                _energy = -1;
                Offer(player, id, types, (float)(deadline - DateTimeOffset.UtcNow).TotalSeconds);
                while (_pendingHand == id && Valid()) yield return null;
                if (_energy < 0 || !Valid() || !HasDiceRoom(player, types.Length)) yield break;
                var grid = FindAnyObjectByType<GridManager>();
                for (int i = 0; i < types.Length; i++)
                {
                    var position = _point + DiceMotion.Offset(i, types.Length, _angle);
                    if (grid && !grid.IsPointOnMap(position)) yield break;
                    var spawned = DoSpawn(types[i], position, player, true);
                    dice[i] = spawned != null ? spawned.GetComponent<NetworkDice>() : null;
                    if (dice[i] == null || !dice[i].IsReady)
                    {
                        if (spawned != null && spawned.IsSpawned) spawned.Despawn();
                        yield break;
                    }
                }
                foreach (var die in dice) die.LaunchFromHand(player, _launch, _energy, !initiative);
            }
            var results = new int[dice.Length];
            Array.Fill(results, -1);
            int remaining = results.Length;
            while (Valid())
            {
                for (int i = 0; i < dice.Length; i++)
                {
                    var die = dice[i];
                    if (die == null || !die.IsSpawned) yield break;
                    if (results[i] != -1 || !die.HasResult) continue;
                    results[i] = die.DieType == DieType.d10 && die.Result == 0 ? 10 : die.Result;
                    remaining--;
                }
                if (remaining == 0) { faces = results; yield break; }
                yield return null;
            }
        }
        finally
        {
            if (held == null)
            {
                if (_pendingHand == id && nm && nm.IsHost && nm.ConnectedClients.ContainsKey(player))
                    Offer(player, id, null, 0);
                _pendingHand = 0;
                _busy = false;
            }
            if (faces == null && nm && nm.IsServer)
                foreach (var die in dice)
                    if (die != null && die.IsSpawned) die.NetworkObject.Despawn();
            finished(faces);
        }
    }
}
