using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

public sealed partial class ScenePropEditor : MonoBehaviour
{
    private enum Gesture { None, Move, Resize, Rotate }

    public static ScenePropEditor Instance { get; private set; }
    public static bool IsEditing => Instance != null && Instance._editing;
    private static bool IsMaster => NetworkManager.Singleton?.IsHost == true;
    private const float PixelsPerUnit = 100;
    // The map mesh's U and V axes point toward local -X and -Z.
    private static readonly Quaternion MapSpriteRotation = Quaternion.Euler(90, 180, 0);
    private SceneProps _state = new();
    private Dictionary<string, Texture2D> _textures = new();
    private readonly List<SpriteRenderer> _renderers = new();
    private readonly Dictionary<string, Sprite> _sprites = new();
    private Material _material;
    private Transform _visuals;
    private bool _editing, _keepRatio = true;
    private int _selected = -1;
    private Gesture _gesture;
    private SceneProp _preview;
    private ScenePropImage _placement;
    private Vector2 _startPointer;

    private Transform Anchor => MapController.Instance != null ? MapController.Instance.transform : null;
    private float MapScale => Mathf.Max(.01f, MapController.Instance?.CurrentScale ?? 1);
    private float SurfaceY => (MapController.Instance?.mapPlane?.transform.position.y ?? 0) + .012f;
    private Quaternion AnchorRotation => Anchor != null ? Quaternion.Euler(0, Anchor.eulerAngles.y, 0) : Quaternion.identity;
    private Vector3 AnchorPosition => Anchor != null ? Anchor.position : Vector3.zero;

    private void Awake()
    {
        Instance = this;
        _visuals = new GameObject("Объекты карты").transform;
        _visuals.SetParent(transform, false);
        _material = new Material(Resources.Load<Shader>("DiceboundMapProp"));
    }

    private void OnDestroy()
    {
        UnregisterNetwork();
        Apply(new SceneProps(), new Dictionary<string, Texture2D>());
        ReleaseCatalog();
        Destroy(_material);
        if (Instance == this) Instance = null;
    }

    internal SceneProps Capture() => _state;

    internal Dictionary<string, Texture2D> PrepareTextures(SceneProps state, bool reuse = false)
    {
        var result = new Dictionary<string, Texture2D>();
        try
        {
            long pixels = 0;
            foreach (var image in state.images)
            {
                var previous = reuse ? _state.images.FirstOrDefault(entry => entry.id == image.id) : null;
                var texture = previous?.png == image.png && _textures.TryGetValue(image.id, out var cached)
                    ? cached : SceneProps.LoadPng(Convert.FromBase64String(image.png));
                result.Add(image.id, texture);
                pixels += (long)texture.width * texture.height;
                if (pixels > SceneProps.MaxPixels * 4L)
                    throw new FormatException("Суммарное разрешение картинок объектов превышает 32 млн пикселей.");
            }
            return result;
        }
        catch
        {
            foreach (var texture in result.Values)
                if (!_textures.ContainsValue(texture)) Destroy(texture);
            throw;
        }
    }

    internal void Restore(SceneProps state, Dictionary<string, Texture2D> textures)
    {
        Close();
        Apply(state, textures);
        Publish();
    }

    private void Apply(SceneProps state, Dictionary<string, Texture2D> textures)
    {
        bool sameImages = textures.Count == _textures.Count && textures.All(pair =>
            _textures.TryGetValue(pair.Key, out var texture) && texture == pair.Value);
        if (sameImages && state.objects.Length == _state.objects.Length &&
            state.objects.Select(prop => prop.imageId).SequenceEqual(_state.objects.Select(prop => prop.imageId)))
        {
            _state = state;
            UpdateVisuals();
            return;
        }
        foreach (var renderer in _renderers)
        {
            renderer.gameObject.SetActive(false);
            Destroy(renderer.gameObject);
        }
        _renderers.Clear();
        foreach (var sprite in _sprites.Values) Destroy(sprite);
        _sprites.Clear();
        foreach (var texture in _textures.Values)
            if (!textures.ContainsValue(texture)) Destroy(texture);
        _state = state;
        _textures = textures;
        foreach (var prop in state.objects)
        {
            if (!_sprites.TryGetValue(prop.imageId, out var sprite))
            {
                var texture = textures[prop.imageId];
                sprite = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height),
                    new Vector2(.5f, .5f), PixelsPerUnit, 0, SpriteMeshType.FullRect);
                _sprites.Add(prop.imageId, sprite);
            }
            var renderer = new GameObject("Объект карты").AddComponent<SpriteRenderer>();
            renderer.transform.SetParent(_visuals, false);
            renderer.sharedMaterial = _material;
            renderer.sprite = sprite;
            renderer.sortingOrder = _renderers.Count - SceneProps.MaxObjects;
            _renderers.Add(renderer);
        }
        UpdateVisuals();
    }

    private void Commit(SceneProp[] objects, ScenePropImage newImage = null)
    {
        if (!IsMaster) return;
        var used = objects.Select(prop => prop.imageId).ToHashSet();
        var images = _state.images.Where(image => used.Contains(image.id)).ToList();
        if (newImage != null && images.All(image => image.id != newImage.id)) images.Add(newImage);
        var state = new SceneProps { objects = objects, images = images.ToArray() };
        try
        {
            state.Validate();
            Apply(state, PrepareTextures(state, reuse: true));
            Publish();
        }
        catch (Exception ex) { Notify(ex.Message); }
        RefreshInspector();
    }

    public void Open()
    {
        if (!IsMaster) return;
        DmPanelUI.Instance?.Hide();
        SceneEditor.Instance?.Deactivate();
        FogManager.Instance?.StopManual();
        if (FogManager.Instance?.Preview == true) FogManager.Instance.TogglePreview();
        MeasurementTool.Instance?.Deactivate();
        EffectPaintTool.Instance?.Deactivate();
        _editing = true;
        OpenPanel();
    }

    public void Close()
    {
        if (!_editing) return;
        _editing = false;
        _preview = null;
        _gesture = Gesture.None;
        _placement = null;
        _selected = -1;
        _panel?.SetActive(false);
        GameplayInputGate.MarkToolExit();
    }

    private void Update()
    {
        UpdateNetwork();
        if (!_editing || !IsMaster) return;
        if (FogManager.IsManualEditing || FogManager.Instance?.Preview == true ||
            MeasurementTool.Instance?.IsLocalActive == true)
        {
            Close();
            return;
        }
        var mouse = Mouse.current;
        if (GameplayInputGate.AllowsKeyboardHotkeys && (Keyboard.current?.escapeKey.wasPressedThisFrame == true ||
            _placement != null && mouse?.rightButton.wasPressedThisFrame == true))
        {
            if (_placement != null) CancelPlacement();
            else if (_gesture == Gesture.None) Close();
            else
            {
                _preview = null;
                _gesture = Gesture.None;
                RefreshInspector();
            }
            GameplayInputGate.MarkToolExit();
            return;
        }
        if (mouse == null) return;
        if (_gesture != Gesture.None && !mouse.leftButton.isPressed)
        {
            var objects = (SceneProp[])_state.objects.Clone();
            var before = objects[_selected];
            objects[_selected] = _preview;
            _preview = null;
            _gesture = Gesture.None;
            var after = objects[_selected];
            if (before.position != after.position || before.size != after.size || before.angle != after.angle)
                Commit(objects);
            return;
        }
        if (!GameplayInputGate.AllowsWorldPointerInput) return;
        var camera = Camera.main;
        if (camera == null) return;
        Vector2 screen = mouse.position.ReadValue();
        Ray ray = camera.ScreenPointToRay(screen);
        if (!new Plane(Vector3.up, new Vector3(0, SurfaceY, 0)).Raycast(ray, out float distance)) return;
        Vector3 local = Quaternion.Inverse(AnchorRotation) * (ray.GetPoint(distance) - AnchorPosition) / MapScale;
        var pointer = new Vector2(local.x, local.z);

        if (mouse.leftButton.wasPressedThisFrame) BeginGesture(camera, screen, pointer);
        if (_gesture != Gesture.None && _preview != null) PreviewGesture(pointer);
    }

    private void BeginGesture(Camera camera, Vector2 screen, Vector2 pointer)
    {
        if (_placement != null)
        {
            var image = _placement;
            float cellSize = FindAnyObjectByType<GridManager>()?.CellSize ?? 1f;
            Commit(_state.objects.Append(new SceneProp { imageId = image.id, position = pointer,
                size = SceneProps.SizeForPlacement(_placementImageSize, cellSize, MapScale) }).ToArray(), image);
            return;
        }
        _gesture = Gesture.None;
        if (Selected != null)
        {
            if (NearHandle(camera, screen, Selected, true)) _gesture = Gesture.Rotate;
            else if (NearHandle(camera, screen, Selected, false)) _gesture = Gesture.Resize;
        }
        if (_gesture == Gesture.None)
        {
            if (Selected == null || !Contains(Selected, pointer))
                _selected = Array.FindLastIndex(_state.objects, prop => Contains(prop, pointer));
            RefreshInspector();
            if (Selected == null) return;
            _gesture = Gesture.Move;
        }
        _startPointer = pointer;
        _preview = Copy(Selected);
    }

    private static bool Contains(SceneProp prop, Vector2 pointer)
    {
        Vector2 delta = Rotate(pointer - prop.position, -prop.angle);
        return Mathf.Abs(delta.x) <= prop.size.x / 2 && Mathf.Abs(delta.y) <= prop.size.y / 2;
    }

    private void PreviewGesture(Vector2 pointer)
    {
        var start = Selected;
        Vector2 change = pointer - _startPointer;
        if (_gesture == Gesture.Move)
        {
            Vector2 position = start.position + change;
            _preview.position = new Vector2(Mathf.Clamp(position.x, -10000, 10000), Mathf.Clamp(position.y, -10000, 10000));
        }
        else if (_gesture == Gesture.Rotate)
        {
            Vector2 from = _startPointer - start.position;
            Vector2 to = pointer - start.position;
            if (to.sqrMagnitude > .000001f) _preview.angle = Mathf.Repeat(start.angle + Vector2.SignedAngle(from, to), 360);
        }
        else if (_gesture == Gesture.Resize)
        {
            Vector2 size = start.size + 2 * Rotate(change, -start.angle);
            if (_keepRatio)
            {
                float scale = Vector2.Dot(size, start.size) / start.size.sqrMagnitude;
                scale = Mathf.Clamp(scale, SceneProps.MinSize / Mathf.Min(start.size.x, start.size.y),
                    SceneProps.MaxSize / Mathf.Max(start.size.x, start.size.y));
                var resized = start.size * scale;
                _preview.size = new Vector2(ClampSize(resized.x), ClampSize(resized.y));
            }
            else _preview.size = new Vector2(ClampSize(size.x), ClampSize(size.y));
        }
    }

    private static float ClampSize(float value) => Mathf.Clamp(value, SceneProps.MinSize, SceneProps.MaxSize);
    private static SceneProp Copy(SceneProp prop) =>
        new() { imageId = prop.imageId, position = prop.position, size = prop.size, angle = prop.angle };
    private SceneProp Selected => _selected >= 0 && _selected < _state.objects.Length ? _state.objects[_selected] : null;

    private Vector3 World(Vector2 point)
    {
        Vector3 world = AnchorPosition + AnchorRotation * new Vector3(point.x, 0, point.y) * MapScale;
        world.y = SurfaceY;
        return world;
    }

    private static Vector2 Rotate(Vector2 point, float angle)
    {
        float rad = angle * Mathf.Deg2Rad;
        float cos = Mathf.Cos(rad), sin = Mathf.Sin(rad);
        return new Vector2(point.x * cos - point.y * sin, point.x * sin + point.y * cos);
    }

    private void LateUpdate()
    {
        UpdateVisuals();
        LayoutPanel();
    }

    private void UpdateVisuals()
    {
        for (int i = 0; i < _renderers.Count; i++)
        {
            var prop = i == _selected && _preview != null ? _preview : _state.objects[i];
            var texture = _textures[prop.imageId];
            var target = _renderers[i].transform;
            Vector3 position = World(prop.position);
            target.SetPositionAndRotation(position, AnchorRotation * Quaternion.Euler(0, -prop.angle, 0) * MapSpriteRotation);
            target.localScale = new Vector3(prop.size.x * PixelsPerUnit / texture.width,
                prop.size.y * PixelsPerUnit / texture.height, 1) * MapScale;
        }
    }

    private static void Notify(string message) => DiceUI.Instance?.ShowToolNotice(message, TableNoticeKind.Warning);
}
