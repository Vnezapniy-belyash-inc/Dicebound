using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

public sealed partial class ScenePropEditor : MonoBehaviour
{
    private enum Gesture { None, Select, Move, Resize, Rotate }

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
    private Vector2 _startPointer, _startScreen, _currentScreen, _placementPointer;
    private readonly HashSet<int> _selection = new();
    private int _rangeAnchor = -1;
    private bool _gestureMoved, _extendSelection, _showPlacementPreview;
    private SceneProps _gestureState;
    private SceneProp[] _movePreview, _repeatSet;

    private bool HasPlacement => _placement != null || _repeatSet != null;
    private static bool ControlHeld => Keyboard.current?.ctrlKey.isPressed == true;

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

    private void Commit(SceneProp[] objects, ScenePropImage newImage = null, string undoLabel = null)
    {
        if (!IsMaster) return;
        var used = objects.Select(prop => prop.imageId).ToHashSet();
        var images = _state.images.Where(image => used.Contains(image.id)).ToList();
        if (newImage != null && images.All(image => image.id != newImage.id)) images.Add(newImage);
        var state = new SceneProps { objects = objects, images = images.ToArray() };
        try
        {
            state.Validate();
            var previous = _state;
            Apply(state, PrepareTextures(state, reuse: true));
            Publish();
            if (undoLabel != null)
            {
                GameMasterUndo.Record(undoLabel, () =>
                {
                    if (this == null || !ReferenceEquals(_state, state))
                        throw new InvalidOperationException("Состав объектов карты изменился.");
                    var textures = PrepareTextures(previous, reuse: true);
                    CancelGesture();
                    ClearSelection();
                    Apply(previous, textures);
                    Publish();
                    RefreshInspector();
                });
            }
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
        CancelGesture();
        _placement = null;
        _repeatSet = null;
        _showPlacementPreview = false;
        ClearSelection();
        _panel?.SetActive(false);
        GameplayInputGate.MarkToolExit();
    }

    private void Update()
    {
        UpdateNetwork();
        if (!_editing) return;
        if (!IsMaster) { Close(); return; }
        if (FogManager.IsManualEditing || FogManager.Instance?.Preview == true ||
            MeasurementTool.Instance?.IsLocalActive == true)
        {
            Close();
            return;
        }
        var mouse = Mouse.current;
        if (GameplayInputGate.AllowsKeyboardHotkeys && (Keyboard.current?.escapeKey.wasPressedThisFrame == true ||
            HasPlacement && mouse?.rightButton.wasPressedThisFrame == true))
        {
            if (HasPlacement) CancelPlacement();
            else if (_gesture == Gesture.None) Close();
            else
            {
                CancelGesture();
                RefreshInspector();
            }
            GameplayInputGate.MarkToolExit();
            return;
        }
        _showPlacementPreview = false;
        if (mouse == null) return;
        if (_gesture != Gesture.None && !ReferenceEquals(_gestureState, _state))
        {
            CancelGesture();
            ClearSelection();
            RefreshInspector();
        }
        if (!GameplayInputGate.AllowsWorldPointerInput)
        {
            if (!mouse.leftButton.isPressed) CancelGesture();
            return;
        }
        var camera = Camera.main;
        if (camera == null) return;
        Vector2 screen = mouse.position.ReadValue();
        Ray ray = camera.ScreenPointToRay(screen);
        if (!new Plane(Vector3.up, new Vector3(0, SurfaceY, 0)).Raycast(ray, out float distance)) return;
        Vector3 local = Quaternion.Inverse(AnchorRotation) * (ray.GetPoint(distance) - AnchorPosition) / MapScale;
        var pointer = new Vector2(local.x, local.z);

        _placementPointer = pointer;
        _showPlacementPreview = _repeatSet != null;
        if (mouse.leftButton.wasPressedThisFrame) BeginGesture(camera, screen, pointer);
        if (_gesture == Gesture.None) return;
        _currentScreen = screen;
        _gestureMoved |= (screen - _startScreen).sqrMagnitude >= 16;
        if (_gestureMoved) PreviewGesture(pointer);
        if (!mouse.leftButton.isPressed) FinishGesture(camera);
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
        if (_repeatSet != null)
        {
            PlaceRepeatSet(pointer);
            return;
        }

        _gestureState = _state;
        _startScreen = _currentScreen = screen;
        _startPointer = pointer;
        _gestureMoved = false;
        _extendSelection = ControlHeld;

        if (!_extendSelection && _selection.Count == 1 && Selected != null)
        {
            if (NearHandle(camera, screen, Selected, true)) _gesture = Gesture.Rotate;
            else if (NearHandle(camera, screen, Selected, false)) _gesture = Gesture.Resize;
            if (_gesture != Gesture.None)
            {
                _preview = Copy(Selected);
                return;
            }
        }

        int hit = Array.FindLastIndex(_state.objects, prop => Contains(prop, pointer));
        if (hit < 0)
        {
            _gesture = Gesture.Select;
            return;
        }

        if (_extendSelection)
        {
            SelectObject(hit, true, false);
            return;
        }

        if (!_selection.Contains(hit)) SelectObject(hit, false, false);
        _selected = hit;
        _gesture = Gesture.Move;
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
            _movePreview = (SceneProp[])_gestureState.objects.Clone();
            foreach (int index in _selection)
            {
                var copy = Copy(_gestureState.objects[index]);
                copy.position += change;
                _movePreview[index] = copy;
            }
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

    private void FinishGesture(Camera camera)
    {
        var mode = _gesture;
        bool moved = _gestureMoved;
        var objects = _movePreview;
        var preview = _preview;
        CancelGesture();

        if (mode == Gesture.Select)
        {
            if (!_extendSelection) ClearSelection();
            if (moved)
            {
                Rect frame = SelectionFrame;
                for (int i = 0; i < _state.objects.Length; i++)
                {
                    Vector3 center = camera.WorldToScreenPoint(World(_state.objects[i].position));
                    if (center.z > 0 && center.x >= frame.xMin && center.x <= frame.xMax &&
                        center.y >= frame.yMin && center.y <= frame.yMax)
                        _selection.Add(i);
                }
                if (_selection.Count != 0) _rangeAnchor = _selected = _selection.Min();
            }
            RefreshInspector();
        }
        else if (mode == Gesture.Move)
        {
            if (objects != null && _selection.Any(i => objects[i].position != _state.objects[i].position))
                Commit(objects, undoLabel: "перемещение объектов карты");
            else if (!moved)
                SelectObject(_selected, false, false);
        }
        else if (moved && preview != null && Selected != null &&
            (preview.size != Selected.size || preview.angle != Selected.angle))
        {
            objects = (SceneProp[])_state.objects.Clone();
            objects[_selected] = preview;
            Commit(objects);
        }
    }

    private Rect SelectionFrame => Rect.MinMaxRect(
        Mathf.Min(_startScreen.x, _currentScreen.x), Mathf.Min(_startScreen.y, _currentScreen.y),
        Mathf.Max(_startScreen.x, _currentScreen.x), Mathf.Max(_startScreen.y, _currentScreen.y));

    private void SelectObject(int index, bool toggle, bool range)
    {
        if (range && _rangeAnchor >= 0)
        {
            _selection.Clear();
            for (int i = Mathf.Min(index, _rangeAnchor); i <= Mathf.Max(index, _rangeAnchor); i++)
                _selection.Add(i);
        }
        else
        {
            if (!toggle) _selection.Clear();
            if (!toggle || !_selection.Remove(index)) _selection.Add(index);
            _rangeAnchor = _selection.Contains(index) ? index : -1;
        }
        _selected = _selection.Contains(index) ? index : _selection.Count == 0 ? -1 : _selection.Min();
        RefreshInspector();
    }

    private void ClearSelection()
    {
        _selection.Clear();
        _selected = _rangeAnchor = -1;
    }

    private void CancelGesture()
    {
        _gesture = Gesture.None;
        _gestureState = null;
        _preview = null;
        _movePreview = null;
    }

    private void OnApplicationFocus(bool focused)
    {
        if (!focused) CancelGesture();
    }

    private void StartRepeatSet()
    {
        Vector2 origin = Selected.position;
        _repeatSet = _selection.OrderBy(i => i).Select(i =>
        {
            var copy = Copy(_state.objects[i]);
            copy.position -= origin;
            return copy;
        }).ToArray();
        _placement = null;
        RefreshInspector();
    }

    private void PlaceRepeatSet(Vector2 pointer)
    {
        if (_repeatSet.Any(prop => !_textures.ContainsKey(prop.imageId)))
        {
            CancelPlacement();
            return;
        }
        if (_state.objects.Length + _repeatSet.Length > SceneProps.MaxObjects)
        {
            Notify("На карте недостаточно места для всего набора.");
            return;
        }
        var copies = _repeatSet.Select(prop =>
        {
            var copy = Copy(prop);
            copy.position += pointer;
            return copy;
        });
        Commit(_state.objects.Concat(copies).ToArray(), undoLabel: "копирование набора объектов");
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
            var prop = _movePreview != null ? _movePreview[i]
                : i == _selected && _preview != null ? _preview : _state.objects[i];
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
