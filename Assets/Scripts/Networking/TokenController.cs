using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Сетевой токен. Права: IsSpawner — свои; IsHost — любые (картинка, удаление, копирование).
/// Перемещение проходит через сервер; создатель и хост управляют меню.
/// </summary>
[RequireComponent(typeof(NetworkObject))]
public partial class TokenController : NetworkDraggable
{
    [Header("Portrait")]
    public GameObject portraitQuad; // Quad для картинки

    [Header("Appearance")]
    public Color defaultColor = new Color(0.4f, 0.45f, 0.55f);

    private readonly NetworkVariable<int> _tokenSkin = new(-1, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private int _initialSkin;
    private int _casinoSkin = int.MinValue;
    public int SavedSkinId => _tokenSkin.Value;

    private int EffectiveSkinId
    {
        get
        {
            if (_tokenSkin.Value >= 0) return _tokenSkin.Value;
            var session = MimicChestSession.Instance;
            return session != null && session.Skins.TryGetValue(ControllerClientId, out int previous) ? previous : 0;
        }
    }

    internal bool CanChooseSkin => NetworkManager != null &&
        NetworkPermissions.CanUploadTokenPortrait(NetworkManager.LocalClientId, this);

    internal int DisplayedSkinId => EffectiveSkinId;

    internal bool HasLocalSkin(int skinId) => skinId == 0 ||
        MimicChestSession.Instance?.LocalProfile?.unlocked.Contains(skinId) == true;

    internal void ChooseSkin(int skinId)
    {
        if (CanChooseSkin && HasLocalSkin(skinId)) SetTokenSkinRpc(skinId);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void SetTokenSkinRpc(int skinId, RpcParams rpcParams = default)
    {
        ulong sender = rpcParams.Receive.SenderClientId;
        if (!IsServer || !NetworkPermissions.CanUploadTokenPortrait(sender, this) ||
            MimicChestSkins.Find(skinId) == null ||
            (skinId != 0 && MimicChestSession.Instance?.HasUnlockedSkin(sender, skinId) != true)) return;
        _tokenSkin.Value = skinId;
    }

    internal void ServerApplySkin(int skinId)
    {
        if (IsServer && IsSpawned && MimicChestSkins.Find(skinId) != null) _tokenSkin.Value = skinId;
    }

    private void UpdateCasinoSkin()
    {
        int skinId = EffectiveSkinId;
        if (_casinoSkin == skinId || _bodyMaterial == null) return;
        var skin = MimicChestSkins.Find(skinId);
        var material = Resources.Load<Material>("TokenSkins/" + (skin?.material ?? "Wood"));
        if (material == null) return;
        _bodyMaterial.CopyPropertiesFromMaterial(material);
        UpdateDecorativeRing(skin?.ring ?? 0, skin?.texture);
        UpdateHandsOnWoodRing(skinId == MimicChestSkins.Hands);
        _casinoSkin = skinId;
        ApplyAppearance();
    }

    private GameObject _decorativeRing;
    private Mesh _ringMesh;
    private Material _ringMaterial;
    private Material _metalRingMaterial;
    private MeshFilter _handsOnWoodRing;

    private void CreateHandsOnWoodRing()
    {
        var material = Resources.Load<Material>("TokenSkins/HandsOnWood");
        if (material == null) return;
        var overlay = new GameObject("HandsOnWoodRing", typeof(MeshFilter), typeof(MeshRenderer));
        overlay.transform.SetParent(transform, false);
        var renderer = overlay.GetComponent<MeshRenderer>();
        renderer.sharedMaterial = material;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        _handsOnWoodRing = overlay.GetComponent<MeshFilter>();
        overlay.SetActive(false);
    }

    private void UpdateHandsOnWoodRing(bool visible)
    {
        if (_handsOnWoodRing == null) return;
        if (visible && _handsOnWoodRing.sharedMesh == null)
        {
            // The hands artwork has a 440-pixel body diameter on a 512-pixel canvas.
            const float edge = .5f * 512f / 440f;
            const float top = 1.02f;
            var mesh = new Mesh
            {
                name = "HandsOnWoodRingMesh",
                vertices = new[] {
                    new Vector3(-edge, top, -edge), new Vector3(-edge, top, edge),
                    new Vector3(edge, top, edge), new Vector3(edge, top, -edge)
                },
                uv = new[] { Vector2.zero, Vector2.up, Vector2.one, Vector2.right },
                triangles = new[] { 0, 1, 2, 0, 2, 3 }
            };
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            _handsOnWoodRing.sharedMesh = mesh;
        }
        _handsOnWoodRing.gameObject.SetActive(visible);
    }

    private void CreateDecorativeRing()
    {
        var source = Resources.Load<Material>("TokenSkins/CartoonRing");
        if (source == null) return;
        _decorativeRing = new GameObject("RewardRing", typeof(MeshFilter), typeof(MeshRenderer));
        _decorativeRing.transform.SetParent(transform, false);
        _ringMesh = new Mesh { name = "RewardRingMesh" };
        _ringMaterial = new Material(source);
        _metalRingMaterial = source;
        _decorativeRing.GetComponent<MeshFilter>().sharedMesh = _ringMesh;
        var renderer = _decorativeRing.GetComponent<MeshRenderer>();
        renderer.sharedMaterial = _ringMaterial;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        _decorativeRing.SetActive(false);
    }
    private void UpdateDecorativeRing(int tier, Texture2D artwork)
    {
        if (_decorativeRing == null) return;
        _decorativeRing.SetActive(tier > 0 || artwork != null);
        if (tier == 0 && artwork == null) return;
        _ringMaterial.CopyPropertiesFromMaterial(_metalRingMaterial);
        if (artwork != null)
        {
            _ringMaterial.SetTexture("_BaseMap", artwork);
            _ringMaterial.SetTexture("_BumpMap", null);
            _ringMaterial.SetTexture("_EmissionMap", null);
            _ringMaterial.DisableKeyword("_NORMALMAP");
            _ringMaterial.DisableKeyword("_EMISSION");
            _ringMaterial.SetFloat("_Metallic", .1f);
            _ringMaterial.SetFloat("_Smoothness", .28f);
        }
        const int segments = 128;
        var vertices = new Vector3[(segments + 1) * 2];
        var uv = new Vector2[vertices.Length];
        var triangles = new int[segments * 6];
        int tile = tier - 1;
        var center = new Vector2(tile % 2 == 0 ? .245f : .735f, tile < 2 ? .755f : .265f);
        for (int i = 0; i <= segments; i++)
        {
            float angle = i * Mathf.PI * 2 / segments;
            var direction = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
            for (int edge = 0; edge < 2; edge++)
            {
                float radius = edge == 0 ? .397f : .502f;
                vertices[i * 2 + edge] = new Vector3(direction.x * radius, 1.018f, direction.y * radius);
                uv[i * 2 + edge] = artwork != null
                    ? Vector2.one * .5f + direction * (radius / .502f * .5f)
                    : center + direction * (edge == 0 ? .158f : .239f);
            }
            if (i == segments) continue;
            int t = i * 6, v = i * 2;
            triangles[t] = v; triangles[t+1] = v+2; triangles[t+2] = v+1;
            triangles[t+3] = v+1; triangles[t+4] = v+2; triangles[t+5] = v+3;
        }
        _ringMesh.Clear(); _ringMesh.vertices = vertices; _ringMesh.uv = uv;
        _ringMesh.triangles = triangles; _ringMesh.RecalculateNormals(); _ringMesh.RecalculateBounds();
    }
    private Material _bodyMaterial;
    private Material _portraitMaterial;
    private Texture2D _portraitTexture;
    private Vector2Int _currentCell = new(-1, -1);
    private TokenAppearance _appearance;
    private Bounds _labelBounds;
    private GridManager _labelGrid;
    private bool _isHovered;
    private bool _hasInitialServerState;
    private ulong _initialCreator;
    private bool _initialHero;
    private bool _initialHidden;
    private string _initialName;
    private string _nameBase;
    private int _initialVision;
    private ulong _initialController = ulong.MaxValue;
    private bool _initialShared;
    public string SavedOwnerNickname { get; private set; }
    private Vector3 _dragStartCommitted;
    private bool? _lastFogVisible;
    private readonly NetworkVariable<Vector3> _netCommitted = new(Vector3.zero, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<ulong> _netController = new(ulong.MaxValue, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<bool> _netSharedMove = new(false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    public Vector3 CommittedPosition => _netCommitted.Value;
    public ulong ControllerClientId => _netController.Value;
    public bool EveryoneCanMove => _netSharedMove.Value;
    public bool TryGetScreenRect(Camera camera, out Rect rect)
        => ProjectScreenBounds(camera, portraitQuad != null ? portraitQuad.GetComponent<Renderer>() : null, out rect);

    internal bool TryGetSelectionRect(Camera camera, out Rect rect) =>
        ProjectScreenBounds(camera, GetComponent<Renderer>(), out rect) || TryGetScreenRect(camera, out rect);

    private bool ProjectScreenBounds(Camera camera, Renderer renderer, out Rect rect)
    {
        rect = default;
        if (camera == null || renderer == null) return false;
        var bounds = renderer.bounds;
        Vector2 min = new(float.PositiveInfinity, float.PositiveInfinity), max = new(float.NegativeInfinity, float.NegativeInfinity);
        for (int i = 0; i < 8; i++)
        {
            var p = bounds.center + Vector3.Scale(bounds.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
            var s = camera.WorldToScreenPoint(p + DisplayPosition - transform.position);
            if (s.z <= 0) return false;
            var point = new Vector2(s.x, Screen.height - s.y);
            min = Vector2.Min(min, point); max = Vector2.Max(max, point);
        }
        rect = Rect.MinMaxRect(min.x, min.y, max.x, max.y);
        return rect.width > 1 && rect.height > 1;
    }
    private string _localSceneId = Guid.NewGuid().ToString("N");
    private readonly NetworkVariable<FixedString512Bytes> _netSceneId = new(
        default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    public string SceneId
    {
        get => _netSceneId.Value.IsEmpty ? _localSceneId : _netSceneId.Value.ToString();
        private set => _localSceneId = value;
    }
    private readonly NetworkVariable<FixedString128Bytes> _netName = new(new FixedString128Bytes(""),
        NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    public const int MaxVisionFeet = 1000;
    private readonly NetworkVariable<bool> _netHero = new(false,
        NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<bool> _netHidden = new(false,
        NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<int> _netVisionFeet = new(0,
        NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<int> _netVisibleCurrentHp = new(-1,
        NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<int> _netVisibleMaxHp = new(-1,
        NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<int> _netArmorClass = new(-1,
        NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<FixedString4096Bytes> _netVisibleConditions = new(
        new FixedString4096Bytes(""), NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<FixedString4096Bytes> _netPublicStatBlock = new(
        new FixedString4096Bytes(""), NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);
    private MasterTokenData _masterData = new() { armorClass = 10, hideHp = true, hideConditions = true };

    public bool IsHero => _netHero.Value;
    private readonly NetworkVariable<FixedString128Bytes> _lssName = new();
    private readonly NetworkVariable<byte> _lssFields = new();
    public bool HasLssCharacter => !_lssName.Value.IsEmpty;

    internal void ServerSetLssLabel(string name, bool hp = false, bool armor = false)
    {
        if (!IsServer || !IsSpawned) return;
        _lssName.Value = name == null ? default : new FixedString128Bytes(TokenNameRegistry.Normalize(name));
        _lssFields.Value = (byte)((hp ? 1 : 0) | (armor ? 2 : 0));
    }

    public string TokenName => _netName.Value.IsEmpty ? (IsHero ? "Герой" : "Токен") : _netName.Value.ToString();
    public string NameBase => string.IsNullOrEmpty(_nameBase) ? TokenName : _nameBase;
    public bool IsHidden => _netHidden.Value;
    public int VisionFeet => _netVisionFeet.Value;
    private bool ShowMasterStats => IsServer && FogManager.Instance?.ShowingPlayerView != true;
    public int VisibleCurrentHp => IsServer ? _masterData.currentHp : _netVisibleCurrentHp.Value;
    public int VisibleMaxHp => IsServer ? _masterData.maxHp : _netVisibleMaxHp.Value;
    public int DisplayedCurrentHp => ShowMasterStats ? _masterData.currentHp : _netVisibleCurrentHp.Value;
    public int DisplayedMaxHp => ShowMasterStats ? _masterData.maxHp : _netVisibleMaxHp.Value;
    public int NetworkVisibleCurrentHp => _netVisibleCurrentHp.Value;
    public int ArmorClass => IsServer ? _masterData.armorClass : _netArmorClass.Value;
    public int DisplayedArmorClass => ShowMasterStats ? _masterData.armorClass : _netArmorClass.Value;
    public int NetworkVisibleArmorClass => _netArmorClass.Value;
    public string[] VisibleConditionIds => ShowMasterStats ? (string[])_masterData.conditionIds.Clone()
        : string.IsNullOrEmpty(_netVisibleConditions.Value.ToString())
            ? Array.Empty<string>() : _netVisibleConditions.Value.ToString().Split('|');
    public string PublicStatBlockJson => _netPublicStatBlock.Value.ToString();
    public bool IsVisibleToLocalPlayer => FogManager.Instance != null && FogManager.Instance.ShowingPlayerView
        ? FogManager.Instance.CanSeeToken(NetworkManager.LocalClientId, this, IsHost && FogManager.Instance.Preview) : !IsHidden || IsHost;
    protected override bool CanStartLocalDrag => IsVisibleToLocalPlayer && CanControlClient(NetworkManager.LocalClientId)
        && !(IsHost && FogManager.Instance?.Preview == true);
    protected override bool CanClientStartDrag(ulong client) =>
        CanControlClient(client) && (NetworkPermissions.IsHostClient(client)
            || !HostSceneCurtain.IsCurtainDown && HostSceneCurtain.Instance?.IsClientSynchronizing(client) != true)
        && (FogManager.Instance == null || FogManager.Instance.CanSeeToken(client, this));
    public bool CanControlClient(ulong client) => NetworkPermissions.IsHostClient(client)
        || !IsHidden && (ControllerClientId == client || EveryoneCanMove);

    /// <summary>Called by the host before NetworkShow can send an initial snapshot.</summary>
    public void InitializeServerState(ulong creator, bool hero, bool hidden, string tokenName, string nameBase,
        int vision = 0, string sceneId = null, ulong? controller = null, bool shared = false, string savedOwner = null, int skinId = 0)
    {
        if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer || IsSpawned) return;
        // Apply in OnNetworkSpawn, after NGO initializes variable serializers/permissions.
        // TokenManager spawns without observers and queues NetworkShow only after this callback.
        _hasInitialServerState = true;
        _initialCreator = creator;
        _initialHero = hero;
        _initialHidden = hidden;
        _initialName = tokenName;
        _nameBase = nameBase;
        _initialVision = vision;
        _initialSkin = skinId;
        _initialController = controller ?? creator; _initialShared = shared; SavedOwnerNickname = savedOwner;
        if (!string.IsNullOrEmpty(sceneId)) SceneId = sceneId;
    }

    private NetworkVariable<Vector3> _netColor = new(Vector3.one,
        NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    private readonly NetworkVariable<ulong> _netSpawnerClientId = new(
        ulong.MaxValue, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    public ulong SpawnerClientId => _netSpawnerClientId.Value;

    public bool IsSpawner =>
        NetworkManager != null
        && ControllerClientId != ulong.MaxValue
        && NetworkManager.LocalClientId == ControllerClientId;

    public static TokenController Instance { get; private set; }

    private void Awake()
    {
        var mesh = GetComponent<MeshFilter>()?.sharedMesh;
        _labelBounds = mesh != null ? mesh.bounds : new Bounds(Vector3.zero, Vector3.one);
        _bodyMaterial = GetComponent<MeshRenderer>()?.material;

        if (portraitQuad != null)
        {
            var mr = portraitQuad.GetComponent<MeshRenderer>();
            if (mr != null)
            {
                _portraitMaterial = mr.material;
                _portraitMaterial.color = Color.white;
            }
        }
        CreateDecorativeRing();
        CreateHandsOnWoodRing();
        _appearance = new TokenAppearance(transform);
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        // Применить цвет при спавне (для late-join)
        _netColor.OnValueChanged += OnColorChanged;
        _netHidden.OnValueChanged += OnHiddenChanged;
        _netVisionFeet.OnValueChanged += OnVisionChanged;
        ApplyColor(_netColor.Value);

        if (IsServer)
        {
            _netMovementPolicy.Value = (int)SceneFileStore.MovementPolicy;
            _netSceneId.Value = new FixedString512Bytes(_localSceneId);
            bool initialized = _hasInitialServerState;
            if (_hasInitialServerState)
            {
                _netSpawnerClientId.Value = _initialCreator;
                _netHero.Value = _initialHero;
                _netHidden.Value = _initialHidden;
                _netVisionFeet.Value = _initialVision;
                _netName.Value = new FixedString128Bytes(_initialName);
                _tokenSkin.Value = _initialSkin;
                _netController.Value = _initialController; _netSharedMove.Value = _initialShared;
                _hasInitialServerState = false;
            }
            if (_netSpawnerClientId.Value == ulong.MaxValue)
                _netSpawnerClientId.Value = OwnerClientId;
            if (!initialized && _netController.Value == ulong.MaxValue && string.IsNullOrEmpty(SavedOwnerNickname))
                _netController.Value = _netSpawnerClientId.Value;
            _netCommitted.Value = transform.position;
            PublishMasterData();
            ServerRefreshPlayerColor();
        }

        TokenImageSync.EnsureInstance();
        TokenImageSync.TryApplyPending(this);
        ApplyAppearance();
        StartCoroutine(RegisterCellAfterSpawn());
        FogManager.Instance?.MarkDirty();
    }

    private System.Collections.IEnumerator RegisterCellAfterSpawn()
    {
        // NetworkTransform's initial position is available after the spawn frame.
        yield return null;
        if (!IsSpawned || IsHidden || _currentCell.x >= 0) yield break;
        var gm = FindAnyObjectByType<GridManager>();
        if (gm == null) yield break;
        Vector2Int cell = gm.GetGridPosition(transform.position);
        if (gm.OccupyCell(cell)) _currentCell = cell;
    }

    /// <summary>Rebuild local snap occupancy after the map changes its grid bounds.</summary>
    public static void RebuildCellOccupancy()
    {
        var gm = FindAnyObjectByType<GridManager>();
        if (gm == null) return;
        gm.ClearOccupiedCells();
        foreach (var token in FindObjectsByType<TokenController>(FindObjectsInactive.Exclude))
        {
            if (token == null || !token.IsSpawned) continue;
            token._currentCell = new Vector2Int(-1, -1);
            if (token.IsHidden) continue;
            Vector2Int cell = gm.GetGridPosition(token.transform.position);
            if (gm.OccupyCell(cell)) token._currentCell = cell;
        }
    }

    /// <summary>Server: update spawner after reconnect ownership transfer.</summary>
    public void ServerUpdateSpawnerClientId(ulong clientId)
    {
        if (!IsServer) return;
        ulong previous = _netSpawnerClientId.Value;
        _netSpawnerClientId.Value = clientId;
        if (_netController.Value == previous) _netController.Value = clientId;
    }

    /// <summary>Server: sync baked token color from player registry to all clients.</summary>
    public void ServerRefreshPlayerColor()
    {
        if (!IsServer) return;

        Color c = PlayerRegistry.GetServerPlayerColor(
            _netSpawnerClientId.Value != ulong.MaxValue ? _netSpawnerClientId.Value : OwnerClientId);
        var rgb = new Vector3(c.r, c.g, c.b);
        _netColor.Value = rgb;
        ApplyColor(rgb);
        RefreshColorClientRpc(rgb);
    }

    [Rpc(SendTo.Everyone)]
    private void RefreshColorClientRpc(Vector3 rgb)
    {
        ApplyColor(rgb);
    }

    private void ApplyColor(Vector3 rgb)
    {
        if (_portraitMaterial != null && _portraitTexture == null)
            _portraitMaterial.color = new Color(rgb.x, rgb.y, rgb.z, 1f);
        ApplyAppearance();
    }

    private void OnColorChanged(Vector3 previous, Vector3 current) => ApplyColor(current);
    private void OnVisionChanged(int previous, int current)
    {
        _visionInput = current.ToString();
        _visionError = null;
        FogManager.Instance?.MarkDirty();
    }
    private void OnHiddenChanged(bool previous, bool current)
    {
        var grid = FindAnyObjectByType<GridManager>();
        if (grid != null)
        {
            grid.ReleaseCell(_currentCell);
            _currentCell = new Vector2Int(-1, -1);
            // Revealing must not push either token away from an intentionally shared cell.
            if (!current)
            {
                Vector2Int cell = grid.GetGridPosition(transform.position);
                if (grid.OccupyCell(cell)) _currentCell = cell;
            }
        }
        ApplyAppearance();
        FogManager.Instance?.MarkDirty();
    }

    private void ApplyAppearance() => ApplyAppearance(IsVisibleToLocalPlayer);

    internal void RefreshFogAppearance() => RefreshFogAppearance(IsVisibleToLocalPlayer);

    private void RefreshFogAppearance(bool visible)
    {
        if (_lastFogVisible != visible) ApplyAppearance(visible);
    }

    private void ApplyAppearance(bool visible)
    {
        if (!visible)
        {
            CloseMenu();
            GetComponent<NetworkDragPreview>()?.Stop();
        }
        _lastFogVisible = visible;
        _appearance?.ApplyWithFog(IsHidden, IsHost, visible);
    }

    public static TokenController FindSceneToken(string id)
        => FindSceneTokenForManager(id, Unity.Netcode.NetworkManager.Singleton);

    public static TokenController FindSceneTokenForManager(string id, NetworkManager manager)
    {
        foreach (var token in FindObjectsByType<TokenController>(FindObjectsInactive.Exclude))
            if (token.IsSpawned && token.SceneId == id && (manager == null || token.NetworkManager == manager)) return token;
        return null;
    }
    public void AssignController(ulong client)
    {
        if (!IsServer || !IsHost || client != ulong.MaxValue && !NetworkManager.ConnectedClients.ContainsKey(client)) return;
        string id = SceneId; ulong previous = ControllerClientId; string previousName = SavedOwnerNickname;
        GameMasterUndo.Record("назначение токена", () => { var token = FindSceneToken(id); if (token != null) {
            ulong target = previous == ulong.MaxValue || NetworkManager.ConnectedClients.ContainsKey(previous) ? previous : ulong.MaxValue;
            token.AssignController(target); token.SavedOwnerNickname = previousName;
        } });
        AbortServerDrag(); _netController.Value = client;
        SavedOwnerNickname = client != ulong.MaxValue && client != NetworkManager.ServerClientId ? PlayerColors.GetNickname(client) : null;
        FogManager.Instance?.MarkDirty();
    }
    public void SetEveryoneCanMove(bool shared)
    {
        if (!IsServer || !IsHost) return;
        string id = SceneId; bool previous = EveryoneCanMove;
        GameMasterUndo.Record("права перемещения", () => FindSceneToken(id)?.SetEveryoneCanMove(previous));
        AbortServerDrag(); _netSharedMove.Value = shared;
    }
    public void SetHero(bool hero)
    {
        if (!IsServer || !IsHost || IsHero == hero) return;
        string id = SceneId; bool previous = IsHero;
        GameMasterUndo.Record("статус героя", () => FindSceneToken(id)?.SetHero(previous));
        _netHero.Value = hero; FogManager.Instance?.MarkDirty();
    }
    public void ServerRestoreAssignment(ulong client)
    {
        if (IsServer) { _netController.Value = client; _netSpawnerClientId.Value = client; }
    }

    public void ServerReassignController(ulong previous, ulong current)
    {
        if (!IsServer || ControllerClientId != previous) return;
        AbortServerDrag();
        _netController.Value = current;
        FogManager.Instance?.MarkDirty();
    }

    public MasterTokenData CaptureMasterData()
    {
        if (!IsServer) return null;
        return new MasterTokenData
        {
            tokenId = SceneId,
            currentHp = _masterData.currentHp,
            maxHp = _masterData.maxHp,
            armorClass = _masterData.armorClass,
            hideHp = _masterData.hideHp,
            hideArmorClass = _masterData.hideArmorClass,
            hideConditions = _masterData.hideConditions,
            conditionIds = (string[])_masterData.conditionIds.Clone(),
            statBlockId = _masterData.statBlockId
        };
    }

    public void ServerApplyMasterData(MasterTokenData data)
    {
        if (!IsServer) return;
        _masterData = data == null
            ? new MasterTokenData { tokenId = SceneId, armorClass = 10, hideHp = true, hideConditions = true }
            : new MasterTokenData
            {
                tokenId = SceneId,
                currentHp = Mathf.Clamp(data.currentHp, 0, 999999),
                maxHp = Mathf.Clamp(data.maxHp, 0, 999999),
                armorClass = Mathf.Clamp(data.armorClass, 0, 999),
                hideHp = data.hideHp,
                hideArmorClass = data.hideArmorClass,
                hideConditions = data.hideConditions,
                conditionIds = data.conditionIds == null ? Array.Empty<string>() : (string[])data.conditionIds.Clone(),
                statBlockId = data.statBlockId
            };
        _masterData.currentHp = Mathf.Min(_masterData.currentHp, _masterData.maxHp);
        _masterCurrentHpInput = _masterData.currentHp.ToString();
        _masterMaxHpInput = _masterData.maxHp.ToString();
        _masterArmorClassInput = _masterData.armorClass.ToString();
        _masterStatBlockInput = _masterData.statBlockId ?? "";
        PublishMasterData();
        PublishPublicStatBlock();
    }

    public bool ServerSetHealth(int current, int maximum, bool recordUndo = true)
    {
        if (!IsServer || current < 0 || current > 999999 || maximum < 0 || maximum > 999999
            || current > maximum) return false;
        if (_masterData.currentHp == current && _masterData.maxHp == maximum) return true;
        if (recordUndo)
        {
            int previousCurrent = _masterData.currentHp;
            int previousMaximum = _masterData.maxHp;
            string tokenId = SceneId;
            GameMasterUndo.Record("ХП токена", () => FindSceneToken(tokenId)?.ServerSetHealth(previousCurrent, previousMaximum, false));
        }
        _masterData.currentHp = current;
        _masterData.maxHp = maximum;
        PublishMasterData();
        return true;
    }

    public bool ServerSetArmorClass(int armorClass, bool recordUndo = true)
    {
        if (!IsServer || armorClass < 0 || armorClass > 999) return false;
        if (_masterData.armorClass == armorClass) return true;
        if (recordUndo)
        {
            int previous = _masterData.armorClass;
            string tokenId = SceneId;
            GameMasterUndo.Record("КД токена", () => FindSceneToken(tokenId)?.ServerSetArmorClass(previous, false));
        }
        _masterData.armorClass = armorClass;
        PublishMasterData();
        return true;
    }

    public bool ServerSetStatBlock(string statBlockId)
    {
        if (!IsServer) return false;
        string id = string.IsNullOrWhiteSpace(statBlockId) ? null : statBlockId.Trim();
        if (id != null && (id.Length > 64 || id.Contains("|") || id.Contains(","))) return false;
        var block = id == null ? null : Array.Find(SceneFileStore.GetStatBlocks(), item => item != null && item.id == id);
        if (id != null && (block == null || block.armorClass < 0 || block.armorClass > 999
            || block.hitPoints < 0 || block.hitPoints > 999999)) return false;
        // Re-selecting a template or editing its library entry must not heal a combatant.
        if (_masterData.statBlockId == id) return true;
        var previous = CaptureMasterData();
        string tokenId = SceneId;
        GameMasterUndo.Record("статблок и параметры токена", () => FindSceneToken(tokenId)?.ServerApplyMasterData(previous));
        _masterData.statBlockId = id;
        if (block != null)
        {
            _masterData.armorClass = block.armorClass;
            _masterData.currentHp = _masterData.maxHp = block.hitPoints;
        }
        PublishMasterData();
        _masterCurrentHpInput = _masterData.currentHp.ToString();
        _masterMaxHpInput = _masterData.maxHp.ToString();
        _masterArmorClassInput = _masterData.armorClass.ToString();
        return true;
    }

    public void RefreshPublicStatBlock()
    {
        if (IsServer) PublishPublicStatBlock();
    }

    private void PublishPublicStatBlock()
    {
        if (!IsServer) return;
        if (_masterData == null || string.IsNullOrEmpty(_masterData.statBlockId))
        {
            _netPublicStatBlock.Value = new FixedString4096Bytes("");
            return;
        }
        var block = Array.Find(SceneFileStore.GetStatBlocks(), item => item != null && item.id == _masterData.statBlockId);
        if (block == null || block.publicFieldsMask == 0)
        {
            _netPublicStatBlock.Value = new FixedString4096Bytes("");
            return;
        }

        int mask = block.publicFieldsMask;
        if (_masterData.hideHp) mask &= ~StatBlockPublicFields.HitPoints;
        if (_masterData.hideArmorClass) mask &= ~StatBlockPublicFields.ArmorClass;
        var view = new PublicStatBlockView { visibleFields = mask };
        if ((mask & StatBlockPublicFields.Name) != 0) view.name = block.name;
        if ((mask & StatBlockPublicFields.Size) != 0) view.size = block.size;
        if ((mask & StatBlockPublicFields.CreatureType) != 0) view.creatureType = block.creatureType;
        if ((mask & StatBlockPublicFields.Alignment) != 0) view.alignment = block.alignment;
        if ((mask & StatBlockPublicFields.ArmorClass) != 0) view.armorClass = block.armorClass;
        if ((mask & StatBlockPublicFields.HitPoints) != 0) view.hitPoints = block.hitPoints;
        if ((mask & StatBlockPublicFields.Speed) != 0) view.speed = block.speed;
        if ((mask & StatBlockPublicFields.Abilities) != 0)
        {
            view.strength = block.strength; view.dexterity = block.dexterity; view.constitution = block.constitution;
            view.intelligence = block.intelligence; view.wisdom = block.wisdom; view.charisma = block.charisma;
        }
        if ((mask & StatBlockPublicFields.ChallengeRating) != 0) view.challengeRating = block.challengeRating;
        if ((mask & StatBlockPublicFields.Description) != 0) view.description = block.description ?? string.Empty;
        if ((mask & StatBlockPublicFields.Actions) != 0)
        {
            int length = Mathf.Min(block.actions?.Length ?? 0, 24);
            view.actions = new StatBlockPublicAction[length];
            for (int i = 0; i < length; i++)
            {
                var action = block.actions[i];
                view.actions[i] = new StatBlockPublicAction
                {
                    name = ClampPublicText(action?.name, 96),
                    description = ClampPublicText(action?.description, 320)
                };
            }
            view.truncated = block.actions != null && block.actions.Length > length;
        }

        string json = JsonUtility.ToJson(view);
        const int maxBytes = 3000;
        while (Encoding.UTF8.GetByteCount(json) > maxBytes)
        {
            if (view.actions != null && view.actions.Length > 0)
            {
                Array.Resize(ref view.actions, view.actions.Length - 1);
                view.truncated = true;
            }
            else if (!string.IsNullOrEmpty(view.description))
            {
                int newLength = Mathf.Max(0, view.description.Length - 128);
                view.description = view.description.Substring(0, newLength);
                view.truncated = true;
            }
            else
            {
                _netPublicStatBlock.Value = new FixedString4096Bytes("");
                return;
            }
            json = JsonUtility.ToJson(view);
        }
        _netPublicStatBlock.Value = new FixedString4096Bytes(json);
    }

    private static string ClampPublicText(string value, int maxLength)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        return value.Length <= maxLength ? value : value.Substring(0, maxLength);
    }

    public void ServerSetMasterVisibility(bool hideHp, bool hideConditions)
    {
        if (!IsServer) return;
        if (_masterData.hideHp == hideHp && _masterData.hideConditions == hideConditions) return;
        bool previousHideHp = _masterData.hideHp;
        bool previousHideConditions = _masterData.hideConditions;
        string tokenId = SceneId;
        GameMasterUndo.Record("видимость параметров токена", () =>
            FindSceneToken(tokenId)?.ServerSetMasterVisibility(previousHideHp, previousHideConditions));
        _masterData.hideHp = hideHp;
        _masterData.hideConditions = hideConditions;
        PublishMasterData();
    }

    public void ServerSetArmorClassVisibility(bool hidden, bool recordUndo = true)
    {
        if (!IsServer || _masterData.hideArmorClass == hidden) return;
        bool previous = _masterData.hideArmorClass;
        string tokenId = SceneId;
        if (recordUndo) GameMasterUndo.Record("видимость КД токена", () =>
            FindSceneToken(tokenId)?.ServerSetArmorClassVisibility(previous, false));
        _masterData.hideArmorClass = hidden;
        PublishMasterData();
    }

    public bool ServerToggleCondition(string conditionId)
    {
        if (!IsServer || string.IsNullOrWhiteSpace(conditionId) || conditionId.Length > 64
            || conditionId.Contains("|")) return false;
        var previous = (string[])(_masterData.conditionIds ?? Array.Empty<string>()).Clone();
        var conditions = new System.Collections.Generic.List<string>(previous);
        int existing = conditions.IndexOf(conditionId);
        if (existing >= 0) conditions.RemoveAt(existing);
        else
        {
            if (conditions.Count >= 64) return false;
            conditions.Add(conditionId);
        }
        string encoded = string.Join("|", conditions);
        if (Encoding.UTF8.GetByteCount(encoded) > FixedString4096Bytes.UTF8MaxLengthInBytes) return false;
        string tokenId = SceneId;
        GameMasterUndo.Record("состояние токена", () => FindSceneToken(tokenId)?.ServerSetConditions(previous));
        _masterData.conditionIds = conditions.ToArray();
        PublishMasterData();
        return true;
    }

    private void ServerSetConditions(string[] conditionIds)
    {
        if (!IsServer) return;
        _masterData.conditionIds = conditionIds == null ? Array.Empty<string>() : (string[])conditionIds.Clone();
        PublishMasterData();
    }

    private void PublishMasterData()
    {
        if (!IsServer || _masterData == null) return;
        _netVisibleCurrentHp.Value = _masterData.hideHp ? -1 : _masterData.currentHp;
        _netVisibleMaxHp.Value = _masterData.hideHp ? -1 : _masterData.maxHp;
        _netArmorClass.Value = _masterData.hideArmorClass ? -1 : _masterData.armorClass;
        string conditions = _masterData.hideConditions || _masterData.conditionIds == null
            ? string.Empty : string.Join("|", _masterData.conditionIds);
        _netVisibleConditions.Value = new FixedString4096Bytes(conditions);
        PublishPublicStatBlock();
        InitiativeTracker.Instance?.RefreshToken(SceneId);
    }

    public void RequestSetHidden(bool hidden)
    {
        if (!IsSpawned || !IsHost) return;
        SetHiddenServerRpc(hidden);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void SetHiddenServerRpc(bool hidden, RpcParams rpcParams = default)
    {
        if (!NetworkPermissions.IsHostClient(rpcParams.Receive.SenderClientId)) return;
        if (_netHidden.Value == hidden) return;
        string id = SceneId; bool previous = IsHidden; var memory = FogManager.Instance?.Capture(true);
        GameMasterUndo.Record("скрытие токена", () => { FindSceneToken(id)?.RequestSetHidden(previous); if (memory != null) FogManager.Instance?.Restore(memory, false); });
        // Remove a player's lease before hiding; subsequent stale moves/finishes cannot move this token.
        if (hidden && DragLease.IsHeld && !NetworkPermissions.IsHostClient(DragLease.Controller))
            AbortServerDrag();
        _netHidden.Value = hidden;
    }

    public void RequestSetVision(int feet)
    {
        if (!IsSpawned || !IsHost || feet < 0 || feet > MaxVisionFeet) return;
        SetVisionServerRpc(feet);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void SetVisionServerRpc(int feet, RpcParams rpcParams = default)
    {
        if (!NetworkPermissions.IsHostClient(rpcParams.Receive.SenderClientId)
            || feet < 0 || feet > MaxVisionFeet) return;
        if (_netVisionFeet.Value == feet) return;
        string id = SceneId; int previous = VisionFeet; var memory = FogManager.Instance?.Capture(true);
        GameMasterUndo.Record("зрение токена", () => { FindSceneToken(id)?.RequestSetVision(previous); if (memory != null) FogManager.Instance?.Restore(memory, false); });
        _netVisionFeet.Value = feet;
    }

    protected override bool ReplicateDragPreview(ulong client) => NetworkPermissions.IsHostClient(client);
    protected override void OnServerDragStarted() { ClearMovementRequest("Предыдущее перемещение отменено."); _dragStartCommitted = CommittedPosition; }

    protected override void OnServerDragFinished(Vector3 velocity, Vector3 spin, bool cancel)
    {
        if (cancel) { RestorePosition(_dragStartCommitted); return; }
        if (ReviewPlayerMovement(FinishingDragClient, transform.position)) return;
        SnapAuthoritative();
        if (!cancel && (_dragStartCommitted - transform.position).sqrMagnitude > 0.000001f && NetworkPermissions.IsHostClient(FinishingDragClient))
        {
            string id = SceneId; Vector3 previous = _dragStartCommitted; var memory = FogManager.Instance?.Capture(true);
            GameMasterUndo.Record("перемещение токена", () => { FindSceneToken(id)?.RestorePosition(previous); if (memory != null) FogManager.Instance?.Restore(memory, false); });
        }
        _netCommitted.Value = transform.position; FogManager.Instance?.MarkDirty();
    }

    protected override void OnServerDragAborted()
    {
        RestorePosition(CommittedPosition);
    }

    public void RestorePosition(Vector3 position)
    {
        if (!IsServer) return;
        AbortServerDrag(); transform.position = position; _netCommitted.Value = position;
        GetComponent<NetworkDragTransform>().Teleport(position, transform.rotation, transform.localScale);
        SnapResultClientRpc(position); FogManager.Instance?.MarkDirty();
    }

    private void Update()
    {
        if (_rightClickToken == this && (Mouse.current == null ||
            (Mouse.current.position.ReadValue() - _rightClickPoint).sqrMagnitude > 25f))
            _rightClickToken = null;
        if (IsSpawned) TickBoardRoute();
        UpdateCasinoSkin();
        UpdateDragState();
        UpdateMovementRequest();
        UpdateTokenPointer();
        UpdateKeyboardMovement();
        if (_showMenu && Keyboard.current?.escapeKey.wasPressedThisFrame == true) CloseMenu();
        if (_showMenu && (SceneEditor.IsEditing || FogManager.IsManualEditing || !IsVisibleToLocalPlayer || !GameplayInputGate.AllowsImGuiOverlays)) CloseMenu();
    }

    /// <summary>Загружает картинку на токен (создатель или хост).</summary>
    public void LoadImage(byte[] jpgData)
    {
        if (!IsVisibleToLocalPlayer || (!IsSpawner && !IsHost) || jpgData == null || jpgData.Length == 0) return;
        if (jpgData.Length > TokenImageSync.MaxPortraitBytes)
        {
            DiceUI.Instance?.ShowToolNotice("Изображение токена слишком большое (максимум 2 МБ).", TableNoticeKind.Warning);
            return;
        }

        byte[] previousImage = !IsServer ? GetPortraitJpg() : null;
        if (!ApplyImageLocal(jpgData)) return;
        if (!IsSpawned) return;

        TokenImageSync.EnsureInstance();
        ulong netId = NetworkObjectId;

        if (IsServer)
        {
            TokenImageSync.BroadcastImage(netId, jpgData);
        }
        else
            TokenImageSync.UploadToServer(netId, jpgData, previousImage);
    }

    public void RestoreImageLocal(byte[] previousImage)
    {
        if (previousImage != null && previousImage.Length > 0)
        {
            ApplyImageLocal(previousImage);
            return;
        }
        if (_portraitTexture != null) Destroy(_portraitTexture);
        _portraitTexture = null;
        if (_portraitMaterial == null) return;
        _portraitMaterial.mainTexture = null;
        var color = _netColor.Value;
        _portraitMaterial.color = new Color(color.x, color.y, color.z, 1f);
        ApplyAppearance();
    }

    /// <summary>Клиент получает картинку от создателя.</summary>
    public bool ApplyImageLocal(byte[] pngData)
    {
        if (pngData == null || pngData.Length == 0) return false;

        Texture2D tex = new Texture2D(2, 2);
        if (!tex.LoadImage(pngData))
        {
            Destroy(tex);
            Debug.LogError("[Token] Failed to load image");
            return false;
        }

        if (_portraitTexture != null)
            Destroy(_portraitTexture);
        _portraitTexture = tex;

        if (_portraitMaterial != null)
        {
            _portraitMaterial.mainTexture = tex;
            _portraitMaterial.color = Color.white;
            Debug.Log($"[Token] Image applied: {tex.width}x{tex.height}");
        }
        ApplyAppearance();
        return true;
    }

    // ═══ Снап к сетке ═══

    /// <summary>Снап при создании токена на сервере.</summary>
    public void SnapToGrid()
    {
        if (IsServer) { SnapAuthoritative(); _netCommitted.Value = transform.position; FogManager.Instance?.MarkDirty(); }
    }

    private void SnapAuthoritative()
    {
        var gm = FindAnyObjectByType<GridManager>();
        if (gm == null) return;

        Vector2Int desired = gm.GetGridPosition(transform.position);
        if (desired.x < 0) return;

        Vector2Int previous = _currentCell;
        gm.ReleaseCell(_currentCell);
        _currentCell = new Vector2Int(-1, -1);
        Vector2Int target = IsHidden ? desired : gm.FindNearestFreeCell(desired, maxRadius: 3);
        if (!IsHidden && !gm.TryOccupyCell(target))
        {
            // A full neighbourhood must not place two tokens in the same cell.
            if (!gm.OccupyCell(previous)) return;
            target = previous;
        }
        if (!IsHidden) _currentCell = target;

        Vector3 snapped = gm.GetCellCenter(target.x, target.y, transform.position.y);
        transform.position = snapped;
        if (IsSpawned) SnapResultClientRpc(snapped);
    }

    [Rpc(SendTo.Everyone)]
    private void SnapResultClientRpc(Vector3 snappedPos)
    {
        var gm = FindAnyObjectByType<GridManager>();
        if (gm != null)
        {
            gm.ReleaseCell(_currentCell);
            _currentCell = new Vector2Int(-1, -1);
            Vector2Int cell = gm.GetGridPosition(snappedPos);
            if (!IsHidden && gm.OccupyCell(cell))
            {
                _currentCell = cell;
            }
        }
        // Transform delivery (including interpolation reset) belongs to NetworkDragTransform.
    }

    // ═══ Удаление ═══

    /// <summary>Запросить удаление токена (владелец или хост).</summary>
    public void RequestDespawn()
    {
        if (!IsSpawned) return;
        if (!IsVisibleToLocalPlayer) return;
        if (!IsSpawner && !IsHost) return;
        RequestDespawnServerRpc();
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void RequestDespawnServerRpc(RpcParams rpcParams = default)
    {
        ulong sender = rpcParams.Receive.SenderClientId;
        if (NetworkPermissions.CanUploadTokenPortrait(sender, this))
        {
            if (NetworkPermissions.IsHostClient(sender)) RecordDeletion();
            GetComponent<NetworkObject>().Despawn();
        }
    }

    public void RecordDeletion()
    {
        var grid = FindAnyObjectByType<GridManager>(); if (grid == null) return;
        var data = SceneFileStore.CaptureToken(this, grid);
        var masterData = CaptureMasterData();
        GameMasterUndo.Record("удаление токена", () => {
            var token = TokenManager.Instance?.RestoreSceneToken(data, grid, masterData);
            if (token != null && !string.IsNullOrEmpty(data.portrait)) token.LoadImage(Convert.FromBase64String(data.portrait));
        });
    }

    public override void OnNetworkDespawn()
    {
        ResetBoardRoute();
        _locateUntil = 0;
        HideTokenLabel();
        if (IsServer) InitiativeTracker.Instance?.RemoveToken(SceneId);
        _netColor.OnValueChanged -= OnColorChanged;
        _netHidden.OnValueChanged -= OnHiddenChanged;
        _netVisionFeet.OnValueChanged -= OnVisionChanged;
        CloseMenu();
        base.OnNetworkDespawn();
        FogManager.Instance?.MarkDirty();
        TokenImageSync.RemovePortrait(NetworkObjectId);

        var gm = FindAnyObjectByType<GridManager>();
        if (gm != null && _currentCell.x >= 0)
            gm.ReleaseCell(_currentCell);
        _currentCell = new(-1, -1);
    }

    public override void OnDestroy()
    {
        if (_labelPlate != null) Destroy(_labelPlate.gameObject);
        if (_conditionTooltip != null) Destroy(_conditionTooltip.gameObject);
        CloseMenu();
        _appearance?.Dispose();
        if (_ringMesh != null) Destroy(_ringMesh);
        if (_ringMaterial != null) Destroy(_ringMaterial);
        if (_handsOnWoodRing != null && _handsOnWoodRing.sharedMesh != null)
            Destroy(_handsOnWoodRing.sharedMesh);
        if (_bodyMaterial != null) Destroy(_bodyMaterial);
        if (_portraitMaterial != null) Destroy(_portraitMaterial);
        if (_portraitTexture != null) Destroy(_portraitTexture);
        var gm = FindAnyObjectByType<GridManager>();
        if (gm != null && _currentCell.x >= 0)
            gm.ReleaseCell(_currentCell);
        base.OnDestroy();
    }

    // ═══ Копирование ═══

    public void RequestCopy()
    {
        if (!IsSpawned) return;
        if (!IsVisibleToLocalPlayer) return;
        if (!IsSpawner && !IsHost) return;

        if (IsServer)
        {
            if (NetworkPermissions.CanCopyToken(NetworkManager.Singleton.LocalClientId, this))
                TokenManager.Instance?.CopyToken(this, NetworkManager.Singleton.LocalClientId);
        }
        else
        {
            RequestCopyServerRpc();
        }
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void RequestCopyServerRpc(RpcParams rpcParams = default)
    {
        ulong sender = rpcParams.Receive.SenderClientId;
        if (!NetworkPermissions.CanCopyToken(sender, this)) return;
        TokenManager.Instance?.CopyToken(this, sender);
    }

    public void RequestRename(string name)
    {
        if (!IsSpawned || !IsVisibleToLocalPlayer || (!IsSpawner && !IsHost)
            || string.IsNullOrWhiteSpace(name))
        {
            _renamePending = false;
            _renameStatus = "Имя не изменено. Проверьте имя и назначение токена у мастера.";
            DiceUI.Instance?.ShowToolNotice(_renameStatus, TableNoticeKind.Warning);
            return;
        }
        RequestRenameServerRpc(new FixedString128Bytes(TokenNameRegistry.Normalize(name)));
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void RequestRenameServerRpc(FixedString128Bytes name, RpcParams rpcParams = default)
    {
        ulong sender = rpcParams.Receive.SenderClientId;
        bool accepted = ServerRename(sender, name.ToString());
        RenameResultRpc(accepted, new FixedString128Bytes(TokenName), RpcTarget.Single(sender, RpcTargetUse.Temp));
    }

    [Rpc(SendTo.SpecifiedInParams)]
    private void RenameResultRpc(bool accepted, FixedString128Bytes actualName, RpcParams rpcParams = default)
    {
        _renamePending = false;
        if (accepted)
        {
            _nameInput = actualName.ToString();
            _renameStatus = "Имя сохранено: " + _nameInput;
        }
        else _renameStatus = "Нет прав на переименование. Попросите мастера назначить вам токен.";
        DiceUI.Instance?.ShowToolNotice(_renameStatus, accepted ? TableNoticeKind.Success : TableNoticeKind.Warning);
    }

    public bool ServerRename(ulong sender, string name)
    {
        if (!IsServer || !NetworkPermissions.CanUploadTokenPortrait(sender, this)
            || string.IsNullOrWhiteSpace(name) || TokenManager.Instance == null) return false;
        string basis = TokenNameRegistry.Normalize(name);
        if (basis == TokenName) return true;
        string previousName = TokenName, previousBase = NameBase;
        string allocated = TokenManager.Instance.AllocateRenamedTokenName(basis, this);
        if (allocated == TokenName && basis == NameBase) return true;
        if (NetworkPermissions.IsHostClient(sender))
        {
            string id = SceneId;
            GameMasterUndo.Record("имя токена", () => FindSceneToken(id)?.ApplyServerName(previousName, previousBase));
        }
        ApplyServerName(allocated, basis);
        return true;
    }

    private void ApplyServerName(string name, string basis)
    {
        if (!IsServer) return;
        _nameBase = basis;
        _netName.Value = new FixedString128Bytes(name);
    }

    // ═══ Контекстное меню (OnGUI) ═══

    private static TokenController _activeMenuToken;
    private bool _showMenu;
    private bool _showTokenSkins;
    private Rect _menuRect;
    private string _visionInput = "0";
    private string _visionError;
    private bool _visionEditing;
    private bool _masterEditing;
    private static int _menuClosedFrame = -1;
    private string _masterCurrentHpInput = "0", _masterMaxHpInput = "0", _masterArmorClassInput = "10";
    private string _masterStatBlockInput = "";
    private bool _statBlockPopup;
    private Vector2 _statBlockScroll;
    private Rect _statBlockPopupRect;
    private bool _showPublicStatBlock;
    private Vector2 _publicStatBlockScroll;
    private Rect _publicStatBlockRect;
    private bool _conditionsPopup;
    private Vector2 _conditionsScroll;
    private Rect _conditionsRect;
    private static int _pointerFrame = -1;
    private static TokenController _pointerToken;
    private string _nameInput = "";
    private bool _nameEditing;
    private bool _renamePending;
    private float _renameRequestedAt;
    private string _renameStatus;
    private Vector2 _tokenInfoScroll;
    private bool HasPublicStatBlock => !ShowMasterStats && !string.IsNullOrEmpty(PublicStatBlockJson);
    public bool CanEditMasterStats => ShowMasterStats;
    public void OpenAtlasDetails() => DiceUI.Instance?.AtlasTokenDetails(this);
    public void AtlasLoadPortrait() { if(NetworkPermissions.CanUploadTokenPortrait(NetworkManager.LocalClientId,this)) LoadImageDialog(); }

    /// <summary>The shared hover/menu projection; never reads private fields in player view.</summary>
    public string GetDisplayedTokenInfo()
    {
        if (!IsSpawned || !IsVisibleToLocalPlayer) return string.Empty;
        var info = new StringBuilder(TokenName);
        if (!ShowMasterStats)
            info.Append(IsHost ? "\nПредпросмотр · перемещение отключено" : CanControlClient(NetworkManager.LocalClientId)
                ? ControllerClientId == NetworkManager.LocalClientId ? "\nВаш токен · можно перетаскивать" : "\nОбщий токен · можно перетаскивать"
                : "\nПеремещает владелец или мастер");
        if (DisplayedCurrentHp >= 0 && DisplayedMaxHp > 0)
            info.Append($"\nХП: {DisplayedCurrentHp}/{DisplayedMaxHp}");
        if (DisplayedArmorClass >= 0) info.Append($"\nКД: {DisplayedArmorClass}");
        var conditions = VisibleConditionIds;
        if (conditions.Length > 0)
            info.Append("\nСостояния: " + string.Join(", ", Array.ConvertAll(conditions, TokenConditionCatalog.DisplayName)));
        if (ShowMasterStats)
        {
            var block = Array.Find(SceneFileStore.GetStatBlocks(), item => item != null && item.id == _masterData.statBlockId);
            if (block != null) info.Append("\nСтатблок: " + block.name);
        }
        else if (HasPublicStatBlock)
        {
            var view = JsonUtility.FromJson<PublicStatBlockView>(PublicStatBlockJson);
            if (view != null) info.Append("\nСтатблок: " + ((view.visibleFields & StatBlockPublicFields.Name) != 0
                ? view.name : "доступны открытые поля"));
        }
        return info.ToString();
    }

    public static bool IsMenuOpen => _activeMenuToken != null && _activeMenuToken._showMenu;
    public static bool IsMenuTextFocused => _activeMenuToken != null &&
        _activeMenuToken._showMenu && (_activeMenuToken._visionEditing || _activeMenuToken._nameEditing || _activeMenuToken._masterEditing);
    private Vector2 _menuScroll;
    private float _menuContentHeight;
    private float _hoverSince;
    private bool _wasHovered;
    private float MenuScale => Mathf.Min(LocalUiScale.Value, Mathf.Max(0.5f, (Screen.width - 8f) / 320f));
    private float MenuScreenWidth => Screen.width / MenuScale;
    private float MenuScreenHeight => Screen.height / MenuScale;
    public static bool IsPointerOverMenu
    {
        get
        {
            if (_menuClosedFrame == Time.frameCount) return true;
            if (_activeMenuToken == null || !_activeMenuToken._showMenu || Mouse.current == null) return false;
            Vector2 pointer = Mouse.current.position.ReadValue();
            pointer.y = Screen.height - pointer.y;
            pointer /= _activeMenuToken.MenuScale;
            return _activeMenuToken._menuRect.Contains(pointer)
                || _activeMenuToken._conditionsPopup && _activeMenuToken._conditionsRect.Contains(pointer)
                || _activeMenuToken._statBlockPopup && _activeMenuToken._statBlockPopupRect.Contains(pointer)
                || _activeMenuToken._showPublicStatBlock && _activeMenuToken._publicStatBlockRect.Contains(pointer);
        }
    }

    private void CloseMenu()
    {
        if (_showMenu) { _menuClosedFrame = Time.frameCount; GameplayInputGate.MarkToolExit(); }
        _showMenu = false;
        _showTokenSkins = false;
        _visionEditing = false;
        _masterEditing = false;
        _nameEditing = false;
        _conditionsPopup = false;
        _statBlockPopup = false;
        _showPublicStatBlock = false;
        if (_activeMenuToken == this) _activeMenuToken = null;
    }

    internal Texture2D PortraitTexture => _portraitTexture;

    public byte[] GetPortraitJpg()
    {
        if (_portraitTexture == null) return null;
        return _portraitTexture.EncodeToJPG(50);
    }

    // Poll once per frame, including while the pointer is stationary.
    private void UpdateTokenPointer()
    {
        _wasHovered = _isHovered;
        _isHovered = false;
        var camera = Camera.main;
        var mouse = Mouse.current;
        if (camera == null || mouse == null) return;
        if (_pointerFrame != Time.frameCount)
        {
            _pointerFrame = Time.frameCount;
            _pointerToken = null;
            Vector2 pointer = mouse.position.ReadValue();
            if (camera.pixelRect.Contains(pointer) && Physics.Raycast(camera.ScreenPointToRay(pointer),
                out RaycastHit hit, Mathf.Infinity, camera.cullingMask, QueryTriggerInteraction.Ignore))
                _pointerToken = hit.collider.GetComponentInParent<TokenController>();
        }
        if (_pointerToken != this) return;
        HandleTokenPointer();
    }

    private static TokenController _rightClickToken;
    private static Vector2 _rightClickPoint;

    private void HandleTokenPointer()
    {
        if (SceneEditor.IsEditing || FogManager.IsManualEditing) return;
        if (!IsSpawned || !IsVisibleToLocalPlayer) return;
        if (MeasurementTool.Instance != null && MeasurementTool.Instance.IsLocalActive) return;
        if (EffectPaintTool.Instance != null && EffectPaintTool.Instance.IsActive) return;

        if (!GameplayInputGate.AllowsWorldPointerInput) return;
        _isHovered = true;
        if (Mouse.current?.leftButton.wasPressedThisFrame == true && CanStartLocalDrag) _keyboardToken = this;
        if (!_wasHovered) _hoverSince = Time.unscaledTime;

        var mouse = Mouse.current;
        if(DiceUI.Instance?.AtlasInterfaceActive==true)
        {
            if (mouse != null && mouse.rightButton.wasPressedThisFrame)
            {
                _rightClickToken = this;
                _rightClickPoint = mouse.position.ReadValue();
            }
            if (mouse != null && mouse.rightButton.wasReleasedThisFrame && _rightClickToken == this)
            {
                _rightClickToken = null;
                Vector2 point = mouse.position.ReadValue();
                if ((point - _rightClickPoint).sqrMagnitude <= 25f)
                    DiceUI.Instance.OpenQuickToken(this, point);
            }
            return;
        }
        if (mouse != null && mouse.rightButton.wasPressedThisFrame &&
            GameplayInputGate.LastToolExitFrame != Time.frameCount)
        {
            // Закрыть предыдущее меню
            if (_activeMenuToken != null && _activeMenuToken != this)
                _activeMenuToken.CloseMenu();
            _activeMenuToken = this;

            _showMenu = true;
            _showTokenSkins = false;
            _nameInput = TokenName;
            _nameEditing = false;
            _renameStatus = null;
            _visionInput = VisionFeet.ToString();
            _visionError = null;
            _visionEditing = false;
            _masterCurrentHpInput = _masterData.currentHp.ToString();
            _masterMaxHpInput = _masterData.maxHp.ToString();
            _masterArmorClassInput = _masterData.armorClass.ToString();
            _masterStatBlockInput = _masterData.statBlockId ?? "";
            _conditionsPopup = false;
            _statBlockPopup = false;
            Vector2 mousePos = mouse.position.ReadValue();
            bool ownActions = IsSpawner && !(IsHost && !ShowMasterStats);
            float height = (ShowMasterStats ? 782 : 156 + (ownActions ? 184 : 0) + (HasPublicStatBlock ? 62 : 0)) + (CanChooseSkin ? 36 : 0);
            _menuScroll = Vector2.zero;
            _menuContentHeight = height;
            _menuRect = new Rect(
                mousePos.x,
                Screen.height - mousePos.y,
                280, height);
            _menuRect.x /= MenuScale;
            _menuRect.y /= MenuScale;
            ClampMenuToScreen();
        }
    }

    private static Action<byte[], string> _portraitSelection;

    private static TokenListHover _hoveredListRow;
    private static TokenController _locatedOutline;
    private float _locateUntil;

    internal static TokenController HoveredListOutline => _hoveredListRow != null ? _hoveredListRow.Target : null;
    internal static TokenController LocatedOutline => _locatedOutline != null &&
        Time.unscaledTime < _locatedOutline._locateUntil ? _locatedOutline : null;

    internal static void SetHoveredListRow(TokenListHover row) => _hoveredListRow = row;

    internal static void ClearHoveredListRow(TokenListHover row)
    {
        if (_hoveredListRow == row) _hoveredListRow = null;
    }

    internal void ShowLocateOutline(float duration)
    {
        _locateUntil = Time.unscaledTime + duration;
        if (duration > 0) _locatedOutline = this;
        else if (_locatedOutline == this) _locatedOutline = null;
    }

    private void LoadImageDialog()
    {
        if (_portraitSelection != null || !IsSpawned || !IsVisibleToLocalPlayer) return;
        var network = NetworkManager;
        if (network == null || !network.IsConnectedClient) return;
        ulong clientId = network.LocalClientId;
        if (!NetworkPermissions.CanUploadTokenPortrait(clientId, this)) return;

        ulong objectId = NetworkObjectId;
        string tokenId = SceneId;
        int sceneVersion = MapSync.Instance != null ? MapSync.Instance.LocalSceneVersion : -1;
        _portraitSelection = (data, error) =>
        {
            if (this == null || !IsSpawned || !IsVisibleToLocalPlayer || NetworkManager != network
                || !network.IsConnectedClient || network.LocalClientId != clientId
                || NetworkObjectId != objectId || SceneId != tokenId
                || (MapSync.Instance != null ? MapSync.Instance.LocalSceneVersion : -1) != sceneVersion
                || !NetworkPermissions.CanUploadTokenPortrait(clientId, this)) return;

            if (error != null)
            {
                ShowPortraitError(error);
                return;
            }

            try
            {
                byte[] jpg = PreparePortraitJpg(data);
                if (jpg == null || jpg.Length == 0)
                    ShowPortraitError("Не удалось прочитать изображение. Выберите исправный PNG или JPEG.");
                else
                    LoadImage(jpg);
            }
            catch (Exception)
            {
                ShowPortraitError("Не удалось обработать изображение. Выберите другой PNG или JPEG.");
            }
        };

#if UNITY_WEBGL && !UNITY_EDITOR
        PickDiceboundTokenPortrait(ReceiveBrowserPortrait, TokenImageSync.MaxPortraitBytes);
#else
        bool opened = SimpleFileBrowser.FileBrowser.ShowLoadDialog(
            paths =>
            {
                if (paths.Length == 0) { CompletePortraitSelection(null); return; }
                byte[] data;
                try { data = File.ReadAllBytes(paths[0]); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    CompletePortraitSelection(null, "Не удалось открыть файл. Выберите изображение ещё раз.");
                    return;
                }
                CompletePortraitSelection(data);
            },
            () => CompletePortraitSelection(null),
            SimpleFileBrowser.FileBrowser.PickMode.Files,
            false, null, null, "Выберите изображение токена", "Выбрать", showImagePreview: true);
        if (!opened) CompletePortraitSelection(null);
#endif
    }

    private static void CompletePortraitSelection(byte[] data, string error = null)
    {
        var complete = _portraitSelection;
        _portraitSelection = null;
        if (data != null || error != null) complete?.Invoke(data, error);
    }

    private static void ShowPortraitError(string message) =>
        DiceUI.Instance?.ShowToolNotice(message, TableNoticeKind.Warning);

#if UNITY_WEBGL && !UNITY_EDITOR
    private delegate void BrowserPortraitCallback(System.IntPtr pointer, int length);

    [System.Runtime.InteropServices.DllImport("__Internal")]
    private static extern void PickDiceboundTokenPortrait(BrowserPortraitCallback callback, int maxBytes);

    [AOT.MonoPInvokeCallback(typeof(BrowserPortraitCallback))]
    private static void ReceiveBrowserPortrait(System.IntPtr pointer, int length)
    {
        if (length == 0) { CompletePortraitSelection(null); return; }
        if (length == -2 || length > TokenImageSync.MaxPortraitBytes)
        {
            CompletePortraitSelection(null, "Изображение слишком большое. Выберите PNG или JPEG до 2 МБ.");
            return;
        }
        if (length < 0 || pointer == System.IntPtr.Zero)
        {
            CompletePortraitSelection(null, "Не удалось открыть файл. Выберите PNG или JPEG ещё раз.");
            return;
        }

        var data = new byte[length];
        System.Runtime.InteropServices.Marshal.Copy(pointer, data, 0, length);
        CompletePortraitSelection(data);
    }
#endif

    internal static byte[] PreparePortraitJpg(byte[] fileData, int maxEdge = 512, int quality = 75)
    {
        if (fileData == null || fileData.Length == 0) return null;

        var source = new Texture2D(2, 2);
        Texture2D resized = null;
        RenderTexture target = null;
        RenderTexture previous = RenderTexture.active;
        try
        {
            if (!source.LoadImage(fileData)) return null;
            int edge = Mathf.Max(source.width, source.height);
            if (edge <= maxEdge) return source.EncodeToJPG(quality);

            float scale = maxEdge / (float)edge;
            int width = Mathf.Max(1, Mathf.RoundToInt(source.width * scale));
            int height = Mathf.Max(1, Mathf.RoundToInt(source.height * scale));
            target = RenderTexture.GetTemporary(width, height);
            Graphics.Blit(source, target);
            resized = new Texture2D(width, height, TextureFormat.RGB24, false);
            RenderTexture.active = target;
            resized.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            resized.Apply();
            return resized.EncodeToJPG(quality);
        }
        finally
        {
            RenderTexture.active = previous;
            if (target != null) RenderTexture.ReleaseTemporary(target);
            if (resized != null) Destroy(resized);
            Destroy(source);
        }
    }

    private void OnGUI()
    {
        if (!GameplayInputGate.AllowsImGuiOverlays) return;
        if (!IsSpawned || !IsVisibleToLocalPlayer) return;
        Matrix4x4 previousMatrix = GUI.matrix;
        GUI.matrix = previousMatrix * Matrix4x4.Scale(new Vector3(MenuScale, MenuScale, 1));
        try { DrawTokenMenus(); }
        finally { GUI.matrix = previousMatrix; }
    }

    private void ClampMenuToScreen()
    {
        if (_menuContentHeight > 0) _menuRect.height = Mathf.Min(_menuContentHeight, MenuScreenHeight - 12);
        _menuRect.x = Mathf.Clamp(_menuRect.x, 4, Mathf.Max(4, MenuScreenWidth - _menuRect.width - 4));
        _menuRect.y = Mathf.Clamp(_menuRect.y, 4, Mathf.Max(4, MenuScreenHeight - _menuRect.height - 4));
    }

    private void DrawTokenMenus()
    {
        if (_showMenu)
        {
            bool own = IsSpawner && !(IsHost && !ShowMasterStats);
            _menuContentHeight = (ShowMasterStats ? 782 : 156 + (own ? 184 : 0) + (HasPublicStatBlock ? 62 : 0))
                + (CanChooseSkin ? 36 : 0);
            if (_showTokenSkins && CanChooseSkin)
                foreach (var skin in MimicChestSkins.All)
                    if (HasLocalSkin(skin.id)) _menuContentHeight += 34;
        }
        ClampMenuToScreen();
        if (MeasurementTool.Instance != null && MeasurementTool.Instance.IsLocalActive ||
            EffectPaintTool.Instance != null && EffectPaintTool.Instance.IsActive)
        {
            CloseMenu();
            return;
        }
        if (!_showMenu)
        {
            if (_activeMenuToken == null && _isHovered && Mouse.current != null
                && GameplayInputGate.AllowsWorldPointerInput && !SceneEditor.IsEditing && !FogManager.IsManualEditing)
                DrawTokenHover();
            return;
        }

        bool ownActions = IsSpawner && !(IsHost && !ShowMasterStats);
        bool canLoad = ownActions || ShowMasterStats;
        bool canCopy = ownActions || ShowMasterStats;
        bool canDelete = ownActions || ShowMasterStats;
        bool hasPublicStatBlock = HasPublicStatBlock;
        if (!ShowMasterStats) { _conditionsPopup = false; _statBlockPopup = false; }

        GUI.Box(_menuRect, "", VttUiSkin.ImGuiPanel);
        Rect screenMenu = _menuRect;
        _menuScroll = GUI.BeginScrollView(screenMenu, _menuScroll,
            new Rect(0, 0, 260, Mathf.Max(screenMenu.height, _menuContentHeight)));
        _menuRect = new Rect(0, 0, 260, _menuContentHeight);
        try
        {
            var titleStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 13,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleLeft
            };
            titleStyle.normal.textColor = VttUiSkin.Muted;
            var infoStyle = new GUIStyle(GUI.skin.label) { fontSize = 13, wordWrap = true, richText = false };
            infoStyle.normal.textColor = VttUiSkin.Text;
            string info = GetDisplayedTokenInfo();
            var infoViewport = new Rect(_menuRect.x + 10, _menuRect.y + 8, 240, 96);
            float infoHeight = Mathf.Max(96, infoStyle.CalcHeight(new GUIContent(info), 222));
            _tokenInfoScroll = GUI.BeginScrollView(infoViewport, _tokenInfoScroll, new Rect(0, 0, 222, infoHeight));
            GUI.Label(new Rect(0, 0, 222, infoHeight), info, infoStyle);
            GUI.EndScrollView();

            float y = _menuRect.y + 112f;
            if (CanChooseSkin)
            {
                if (GUI.Button(new Rect(10, y, 240, 30), "Скин · " + (MimicChestSkins.Find(EffectiveSkinId)?.name ?? "Дерево"), VttUiSkin.ImGuiButton))
                    _showTokenSkins = !_showTokenSkins;
                y += 36;
                if (_showTokenSkins)
                {
                    foreach (var skin in MimicChestSkins.All)
                    {
                        if (!HasLocalSkin(skin.id)) continue;
                        if (GUI.Button(new Rect(20, y, 230, 30), skin.name, VttUiSkin.ImGuiButton))
                        {
                            ChooseSkin(skin.id);
                            _showTokenSkins = false;
                        }
                        y += 34;
                    }
                }
            }
            if (ownActions || ShowMasterStats)
            {
                GUI.SetNextControlName("TokenNameInput");
                _nameInput = GUI.TextField(new Rect(_menuRect.x + 10, y, 156, 28), _nameInput, 128);
                _nameEditing = GUI.GetNameOfFocusedControl() == "TokenNameInput";
                bool submitName = GUI.Button(new Rect(_menuRect.x + 172, y, 78, 28), "Сохранить", VttUiSkin.ImGuiButton);
                if (_nameEditing && Event.current.type == EventType.KeyDown && (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter))
                {
                    submitName = true;
                    Event.current.Use();
                }
                if (submitName && !string.IsNullOrWhiteSpace(_nameInput))
                {
                    _renamePending = true;
                    _renameRequestedAt = Time.unscaledTime;
                    _renameStatus = "Сохраняем имя…";
                    RequestRename(_nameInput);
                    GUI.FocusControl(null);
                    _nameEditing = false;
                }
                y += 38;
                if (_renamePending && Time.unscaledTime - _renameRequestedAt > 8f)
                {
                    _renamePending = false;
                    _renameStatus = "Нет ответа от мастера. Попробуйте ещё раз.";
                    DiceUI.Instance?.ShowToolNotice(_renameStatus, TableNoticeKind.Error);
                }
                if (!string.IsNullOrEmpty(_renameStatus))
                {
                    GUI.Label(new Rect(_menuRect.x + 10, y, 240, 36), _renameStatus, infoStyle);
                }
                y += 38;
            }
            if (canLoad)
            {
                if (GUI.Button(new Rect(_menuRect.x + 10, y, 240, 30),
                    "Изображение…", VttUiSkin.ImGuiButton))
                {
                    LoadImageDialog();
                    CloseMenu();
                    return;
                }

                y += 36f;
            }

            if (canCopy && GUI.Button(new Rect(_menuRect.x + 10, y, 240, 30),
                "Копировать", VttUiSkin.ImGuiButton))
            {
                RequestCopy();
                CloseMenu();
                return;
            }

            if (canCopy)
                y += 36f;

            if (ShowMasterStats)
            {
                if (GUI.Button(new Rect(_menuRect.x + 10, y, 240, 30),
                    InitiativeTracker.Instance != null && InitiativeTracker.Instance.ContainsToken(SceneId)
                        ? "Уже в инициативе" : "Добавить в инициативу", VttUiSkin.ImGuiButton))
                {
                    InitiativeTracker.Instance?.AddToken(this);
                    CloseMenu();
                    return;
                }
                y += 36;
                if (GUI.Button(new Rect(_menuRect.x + 10, y, 240, 30),
                    IsHidden ? "Показать игрокам" : "Скрыть от игроков", VttUiSkin.ImGuiButton))
                    RequestSetHidden(!IsHidden);
                y += 36;
                GUI.Label(new Rect(_menuRect.x + 12, y, 230, 22), "Зрение токена · футы", titleStyle);
                y += 24;
                if (GUI.Button(new Rect(_menuRect.x + 10, y, 48, 30), "−5", VttUiSkin.ImGuiButton))
                    StepVision(-5);
                bool enter = _visionEditing && Event.current.type == EventType.KeyDown &&
                    (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter);
                GUI.SetNextControlName("TokenVisionFeet");
                _visionInput = GUI.TextField(new Rect(_menuRect.x + 64, y, 72, 30), _visionInput, 4);
                _visionEditing = GUI.GetNameOfFocusedControl() == "TokenVisionFeet";
                if (GUI.Button(new Rect(_menuRect.x + 142, y, 48, 30), "+5", VttUiSkin.ImGuiButton))
                    StepVision(5);
                if (GUI.Button(new Rect(_menuRect.x + 196, y, 54, 30), "OK", VttUiSkin.ImGuiButton) || enter)
                {
                    ApplyVisionInput();
                    if (enter) Event.current.Use();
                }
                y += 34;
                GUI.Label(new Rect(_menuRect.x + 12, y, 238, 22),
                    _visionError ?? $"0 — без зрения · до {MaxVisionFeet} футов", titleStyle);
                y += 26;
                GUI.Label(new Rect(_menuRect.x + 12, y, 238, 20), "ХП · максимум · КД", titleStyle);
                y += 20;
                GUI.SetNextControlName("TokenCurrentHp");
                _masterCurrentHpInput = GUI.TextField(new Rect(_menuRect.x + 10, y, 66, 28), _masterCurrentHpInput);
                GUI.SetNextControlName("TokenMaxHp");
                _masterMaxHpInput = GUI.TextField(new Rect(_menuRect.x + 82, y, 66, 28), _masterMaxHpInput);
                GUI.SetNextControlName("TokenArmorClass");
                _masterArmorClassInput = GUI.TextField(new Rect(_menuRect.x + 154, y, 42, 28), _masterArmorClassInput);
                if (GUI.Button(new Rect(_menuRect.x + 200, y, 50, 28), "OK", VttUiSkin.ImGuiButton))
                    ApplyMasterInputs();
                y += 32;
                bool hideHp = GUI.Toggle(new Rect(_menuRect.x + 10, y, 240, 22), _masterData.hideHp,
                    "Скрыть ХП от игроков");
                if (hideHp != _masterData.hideHp) ServerSetMasterVisibility(hideHp, _masterData.hideConditions);
                y += 22;
                bool hideConditions = GUI.Toggle(new Rect(_menuRect.x + 10, y, 240, 22), _masterData.hideConditions,
                    "Скрыть состояния от игроков");
                if (hideConditions != _masterData.hideConditions) ServerSetMasterVisibility(_masterData.hideHp, hideConditions);
                y += 22;
                bool hideArmorClass = GUI.Toggle(new Rect(_menuRect.x + 10, y, 240, 22), _masterData.hideArmorClass,
                    "Скрыть КД от игроков");
                if (hideArmorClass != _masterData.hideArmorClass) ServerSetArmorClassVisibility(hideArmorClass);
                y += 24;
                if (GUI.Button(new Rect(_menuRect.x + 10, y, 240, 28), "Состояния…", VttUiSkin.ImGuiButton))
                    _conditionsPopup = !_conditionsPopup;
                y += 32;
                var statBlock = Array.Find(SceneFileStore.GetStatBlocks(), item => item.id == _masterData.statBlockId);
                GUI.Label(new Rect(_menuRect.x + 12, y, 238, 20),
                    statBlock == null ? "Статблок не назначен" : "Статблок: " + statBlock.name, titleStyle);
                y += 20;
                GUI.SetNextControlName("TokenStatBlockId");
                _masterStatBlockInput = GUI.TextField(new Rect(_menuRect.x + 10, y, 180, 28), _masterStatBlockInput, 64);
                if (GUI.Button(new Rect(_menuRect.x + 196, y, 54, 28), "Список", VttUiSkin.ImGuiButton))
                    _statBlockPopup = !_statBlockPopup;
                if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Return
                    && GUI.GetNameOfFocusedControl() == "TokenStatBlockId")
                    ApplyStatBlockInput();
            }
            else if (hasPublicStatBlock)
            {
                if (GUI.Button(new Rect(_menuRect.x + 10, y, 240, 30),
                    _showPublicStatBlock ? "Скрыть статблок" : "Открыть статблок", VttUiSkin.ImGuiButton))
                    _showPublicStatBlock = !_showPublicStatBlock;
                y += 36;
            }
            else
                GUI.Label(new Rect(_menuRect.x + 12, y, 238, 22), $"Зрение: {VisionFeet} футов · задаёт мастер", titleStyle);
            y += 26;

            if (canDelete && GUI.Button(new Rect(_menuRect.x + 10, y, 240, 30),
                "Удалить токен", VttUiSkin.ImGuiDangerButton))
            {
                CloseMenu();
                DiceUI.Instance?.ConfirmAction($"Удалить «{TokenName}»?",
                    ShowMasterStats ? "Токен исчезнет у всех участников сессии. Действие можно отменить."
                        : "Токен исчезнет у всех участников сессии. Отменить удаление нельзя.",
                    RequestDespawn);
            }

            string focused = GUI.GetNameOfFocusedControl();
            _masterEditing = ShowMasterStats && (focused == "TokenCurrentHp" || focused == "TokenMaxHp" || focused == "TokenArmorClass" || focused == "TokenStatBlockId");
        }
        finally { GUI.EndScrollView(); _menuRect = screenMenu; }
        if (_conditionsPopup) DrawConditionPopup();
        if (_statBlockPopup) DrawStatBlockPopup();
        if (_showPublicStatBlock && hasPublicStatBlock) DrawPublicStatBlock();
        else if (_showPublicStatBlock) _showPublicStatBlock = false;

        if (Event.current.type == EventType.MouseDown && !_menuRect.Contains(Event.current.mousePosition)
            && (!_conditionsPopup || !_conditionsRect.Contains(Event.current.mousePosition))
            && (!_statBlockPopup || !_statBlockPopupRect.Contains(Event.current.mousePosition))
            && (!_showPublicStatBlock || !_publicStatBlockRect.Contains(Event.current.mousePosition)))
            CloseMenu();
    }

    private void DrawTokenHover()
    {
        if (!LocalControls.TokenHover || Time.unscaledTime - _hoverSince < 0.35f || IsLocalDragActiveAny()) return;
        string info = GetDisplayedTokenInfo();
        if (string.IsNullOrEmpty(info)) return;
        var permitted = VisibleConditionIds;
        if (permitted.Length > 3)
        {
            string full = "Состояния: " + string.Join(", ", Array.ConvertAll(permitted, TokenConditionCatalog.DisplayName));
            string brief = "Состояния: " + string.Join(", ", Array.ConvertAll(permitted[..3], TokenConditionCatalog.DisplayName)) + " и ещё " + (permitted.Length - 3);
            info = info.Replace(full, brief);
        }
        if (info.Length > 260) info = info.Substring(0, char.IsHighSurrogate(info[259]) ? 259 : 260) + "…";
        info += "\nПКМ — действия и подробности";
        var style = new GUIStyle(GUI.skin.label) { font = AtlasUi.Body, fontSize = 14, wordWrap = true, richText = false };
        style.normal.textColor = VttUiSkin.Text;
        float width = Mathf.Min(Mathf.Clamp(style.CalcSize(new GUIContent(info)).x + 20, 110, 300), MenuScreenWidth - 8);
        float height = Mathf.Min(MenuScreenHeight - 8, style.CalcHeight(new GUIContent(info), width - 20) + 20);
        Vector2 pointer = Mouse.current.position.ReadValue() / MenuScale;
        float x = pointer.x + 18;
        if (x + width > MenuScreenWidth - 4) x = pointer.x - width - 18;
        float y = MenuScreenHeight - pointer.y + 18;
        if (y + height > MenuScreenHeight - 4) y = MenuScreenHeight - pointer.y - height - 18;
        var rect = new Rect(Mathf.Clamp(x, 4, Mathf.Max(4, MenuScreenWidth - width - 4)),
            Mathf.Clamp(y, 4, Mathf.Max(4, MenuScreenHeight - height - 4)), width, height);
        GUI.Box(rect, "", VttUiSkin.ImGuiPanel);
        GUI.Label(new Rect(rect.x + 10, rect.y + 10, width - 20, height - 20), info, style);
    }

    private void DrawPublicStatBlock()
    {
        var data = JsonUtility.FromJson<PublicStatBlockView>(PublicStatBlockJson);
        if (data == null) { _showPublicStatBlock = false; return; }
        float width = Mathf.Min(340, MenuScreenWidth - 8);
        float height = Mathf.Min(440, MenuScreenHeight - 16);
        float x = _menuRect.xMax + 8;
        if (x + width > MenuScreenWidth) x = Mathf.Max(4, _menuRect.x - width - 8);
        float y = Mathf.Clamp(_menuRect.y, 4, Mathf.Max(4, MenuScreenHeight - height - 4));
        _publicStatBlockRect = new Rect(x, y, width, height);
        GUI.Box(_publicStatBlockRect, "Статблок", VttUiSkin.ImGuiPanel);
        var rows = new System.Collections.Generic.List<string>();
        if ((data.visibleFields & StatBlockPublicFields.Name) != 0) rows.Add(data.name);
        if ((data.visibleFields & StatBlockPublicFields.Size) != 0) rows.Add("Размер: " + data.size);
        if ((data.visibleFields & StatBlockPublicFields.CreatureType) != 0) rows.Add("Тип: " + data.creatureType);
        if ((data.visibleFields & StatBlockPublicFields.Alignment) != 0) rows.Add("Мировоззрение: " + data.alignment);
        if ((data.visibleFields & StatBlockPublicFields.ArmorClass) != 0) rows.Add("КД: " + data.armorClass);
        if ((data.visibleFields & StatBlockPublicFields.HitPoints) != 0) rows.Add("ХП: " + data.hitPoints);
        if ((data.visibleFields & StatBlockPublicFields.Speed) != 0) rows.Add("Скорость: " + data.speed);
        if ((data.visibleFields & StatBlockPublicFields.Abilities) != 0)
            rows.Add($"СИЛ {data.strength}  ЛОВ {data.dexterity}  ТЕЛ {data.constitution}\nИНТ {data.intelligence}  МДР {data.wisdom}  ХАР {data.charisma}");
        if ((data.visibleFields & StatBlockPublicFields.ChallengeRating) != 0) rows.Add("Опасность: " + data.challengeRating);
        if ((data.visibleFields & StatBlockPublicFields.Description) != 0) rows.Add(data.description);
        if ((data.visibleFields & StatBlockPublicFields.Actions) != 0)
            foreach (var action in data.actions ?? Array.Empty<StatBlockPublicAction>())
                rows.Add((action?.name ?? "Действие") + "\n" + (action?.description ?? ""));
        if (data.truncated) rows.Add("… текст статблока сокращён");
        var style = new GUIStyle(GUI.skin.label) { wordWrap = true, richText = false, fontSize = 14 };
        style.normal.textColor = VttUiSkin.Text;
        float textWidth = width - 42, contentHeight = 0;
        foreach (string row in rows) if (!string.IsNullOrEmpty(row)) contentHeight += style.CalcHeight(new GUIContent(row), textWidth) + 8;
        _publicStatBlockScroll = GUI.BeginScrollView(new Rect(x + 8, y + 30, width - 16, height - 38),
            _publicStatBlockScroll, new Rect(0, 0, textWidth, contentHeight));
        float cy = 0;
        foreach (string row in rows)
        {
            if (string.IsNullOrEmpty(row)) continue;
            float rowHeight = style.CalcHeight(new GUIContent(row), textWidth);
            GUI.Label(new Rect(0, cy, textWidth, rowHeight), row, style); cy += rowHeight + 8;
        }
        GUI.EndScrollView();
    }

    private void ApplyMasterInputs()
    {
        if (!int.TryParse(_masterCurrentHpInput, out int current)
            || !int.TryParse(_masterMaxHpInput, out int maximum)
            || !int.TryParse(_masterArmorClassInput, out int armorClass)
            || current < 0 || maximum < 0 || current > maximum
            || current > 999999 || maximum > 999999 || armorClass < 0 || armorClass > 999)
        {
            DiceUI.Instance?.ShowToolNotice("Проверьте ХП, максимум ХП и КД.", TableNoticeKind.Warning);
            return;
        }
        if (_masterData.currentHp != current || _masterData.maxHp != maximum || _masterData.armorClass != armorClass)
        {
            int previousCurrent = _masterData.currentHp;
            int previousMaximum = _masterData.maxHp;
            int previousArmorClass = _masterData.armorClass;
            string tokenId = SceneId;
            GameMasterUndo.Record("ХП и КД токена", () =>
            {
                var token = FindSceneToken(tokenId);
                if (token == null) return;
                token.ServerSetHealth(previousCurrent, previousMaximum, false);
                token.ServerSetArmorClass(previousArmorClass, false);
            });
            ServerSetHealth(current, maximum, false);
            ServerSetArmorClass(armorClass, false);
        }
        GUI.FocusControl(null);
    }

    private void ApplyStatBlockInput()
    {
        string id = _masterStatBlockInput.Trim();
        if (id.Length > 64 || id.Contains("|") || id.Contains(","))
        {
            DiceUI.Instance?.ShowToolNotice("Некорректный ID статблока.", TableNoticeKind.Warning);
            return;
        }
        if (!string.IsNullOrEmpty(id) && !SceneFileStore.HasStatBlock(id))
        {
            DiceUI.Instance?.ShowToolNotice("Такого статблока нет в каталоге кампании.", TableNoticeKind.Warning);
            return;
        }
        if (_masterData.statBlockId == id) return;
        ServerSetStatBlock(id);
        GUI.FocusControl(null);
    }

    private void DrawStatBlockPopup()
    {
        const float width = 280;
        float height = Mathf.Min(300, MenuScreenHeight - 16);
        float x = _menuRect.xMax + 8;
        if (x + width > MenuScreenWidth) x = Mathf.Max(4, _menuRect.x - width - 8);
        float y = Mathf.Clamp(_menuRect.y + 330, 4, Mathf.Max(4, MenuScreenHeight - height - 4));
        _statBlockPopupRect = new Rect(x, y, width, height);
        GUI.Box(_statBlockPopupRect, "Статблоки кампании", VttUiSkin.ImGuiPanel);
        var blocks = SceneFileStore.GetStatBlocks();
        float rowHeight = 30;
        float contentHeight = Mathf.Max(height - 44, (blocks.Length + 1) * rowHeight);
        var viewport = new Rect(_statBlockPopupRect.x + 8, _statBlockPopupRect.y + 30,
            width - 16, height - 38);
        var content = new Rect(0, 0, viewport.width - 16, contentHeight);
        _statBlockScroll = GUI.BeginScrollView(viewport, _statBlockScroll, content);
        if (GUI.Button(new Rect(0, 0, content.width, rowHeight), "Снять статблок", VttUiSkin.ImGuiButton))
        {
            _masterStatBlockInput = string.Empty;
            ApplyStatBlockInput();
            _statBlockPopup = false;
        }
        for (int i = 0; i < blocks.Length; i++)
        {
            var block = blocks[i];
            if (!GUI.Button(new Rect(0, (i + 1) * rowHeight, content.width, rowHeight),
                block.name + $" · КД {block.armorClass}, ХП {block.hitPoints}", VttUiSkin.ImGuiButton)) continue;
            _masterStatBlockInput = block.id;
            ApplyStatBlockInput();
            _statBlockPopup = false;
        }
        GUI.EndScrollView();
    }

    private void DrawConditionPopup()
    {
        int width = 260;
        float height = Mathf.Min(350, MenuScreenHeight - 16);
        float x = _menuRect.xMax + 8;
        if (x + width > MenuScreenWidth) x = Mathf.Max(4, _menuRect.x - width - 8);
        float y = Mathf.Clamp(_menuRect.y + 180, 4, Mathf.Max(4, MenuScreenHeight - height - 4));
        _conditionsRect = new Rect(x, y, width, height);
        GUI.Box(_conditionsRect, "Состояния", VttUiSkin.ImGuiPanel);
        var viewport = new Rect(_conditionsRect.x + 8, _conditionsRect.y + 28,
            _conditionsRect.width - 16, _conditionsRect.height - 36);
        var content = new Rect(0, 0, viewport.width - 18, TokenConditionCatalog.Ids.Length * 28);
        _conditionsScroll = GUI.BeginScrollView(viewport, _conditionsScroll, content);
        for (int i = 0; i < TokenConditionCatalog.Ids.Length; i++)
        {
            string id = TokenConditionCatalog.Ids[i];
            bool selected = Array.IndexOf(_masterData.conditionIds, id) >= 0;
            TokenConditionIcons.Draw(new Rect(0, i * 28 + 3, 20, 20), id);
            if (GUI.Button(new Rect(24, i * 28, content.width - 24, 26),
                (selected ? "✓  " : "　 ") + TokenConditionCatalog.DisplayName(id), VttUiSkin.ImGuiButton))
                ServerToggleCondition(id);
        }
        GUI.EndScrollView();
    }

    private void StepVision(int step)
    {
        int value = int.TryParse(_visionInput, out int draft) ? draft : VisionFeet;
        value = Mathf.Clamp(value + step, 0, MaxVisionFeet);
        _visionInput = value.ToString();
        _visionError = null;
        RequestSetVision(value);
        GUI.FocusControl(null);
        _visionEditing = false;
    }

    private void ApplyVisionInput()
    {
        if (!int.TryParse(_visionInput, out int feet) || feet < 0 || feet > MaxVisionFeet)
        {
            _visionError = $"Введите число от 0 до {MaxVisionFeet}";
            return;
        }
        RequestSetVision(feet);
        _visionError = null;
        GUI.FocusControl(null);
        _visionEditing = false;
    }

}
