using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
#if UNITY_WEBGL && !UNITY_EDITOR
using System.Runtime.InteropServices;
using UnityEngine.Scripting;
#endif
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

public sealed partial class ScenePropEditor
{
    private sealed class CatalogEntry
    {
        public string Id, Name, File, Resource;
    }

    private readonly List<CatalogEntry> _catalog = new();
    private static string CatalogPath => Path.Combine(Application.persistentDataPath, "MapObjects");
    private GameObject _panel;
    private RectTransform _panelFrame, _panelContent;
    private Canvas _panelCanvas;
    private Vector2 _placementImageSize;
    private bool _showSceneObjects;

    private void OpenPanel()
    {
        if (_panel == null)
        {
            _panel = new GameObject("Редактор объектов", typeof(RectTransform), typeof(Canvas), typeof(GraphicRaycaster));
            _panel.transform.SetParent(transform, false);
            _panelCanvas = _panel.GetComponent<Canvas>();
            _panelCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _panelCanvas.sortingOrder = 44;
            _panelFrame = AtlasUi.Panel(_panel.transform, "Объекты", AtlasUi.Paper);
            _panelFrame.anchorMin = _panelFrame.anchorMax = _panelFrame.pivot = new Vector2(1, 1);
            _panelContent = AtlasUi.Scroll(_panelFrame, "ObjectEditorScroll", out var scroll, 10);
            AtlasUi.Fill((RectTransform)scroll.transform);
        }
        LoadCatalog();
        _panel.SetActive(true);
        RefreshInspector();
    }

    private void LayoutPanel()
    {
        if (!_editing || _panelFrame == null) return;
        float scale = Mathf.Clamp(LocalUiScale.Value, .8f, 1.6f);
        _panelCanvas.scaleFactor = scale;
        float top = Mathf.Max(56, DiceUI.Instance?.MapOverlayTopPixels ?? 0) / scale;
        float available = Screen.width / scale;
        _panelFrame.sizeDelta = new Vector2(Mathf.Min(324, available * .7f),
            Mathf.Clamp(Screen.height / scale - top - 18, 0, 572));
        _panelFrame.anchoredPosition = new Vector2(-12, -top);
    }

    private void RefreshInspector()
    {
        if (_panel == null || !_editing) return;
        AtlasUi.Clear(_panelContent);
        var heading = AtlasUi.Row(_panelContent, "Заголовок", 35);
        AtlasUi.Text(heading, "Объекты карты", 20, title: true);
        AtlasUi.Width(AtlasUi.Button(heading, "×", Close, height: 34), 34);
        var tabs = AtlasUi.Row(_panelContent, "Вкладки", 34);
        AtlasUi.Button(tabs, "Каталог", () => ShowObjects(false), primary: !_showSceneObjects, height: 34);
        AtlasUi.Button(tabs, $"На карте ({_state.objects.Length})", () => ShowObjects(true), primary: _showSceneObjects, height: 34);
        if (HasPlacement)
        {
            AtlasUi.Text(_panelContent, "ЛКМ ставит копию. ПКМ или Esc завершает расстановку.", 13, height: 40);
            AtlasUi.Button(_panelContent, "Выбор и перемещение", CancelPlacement, height: 34);
        }
        else if (Selected == null)
            AtlasUi.Text(_panelContent, "Выберите картинку или щёлкните по объекту на карте.", 13, height: 38);
        else
        {
            if (_selection.Count == 1) BuildInspector();
            else AtlasUi.Text(_panelContent, $"Выбрано объектов: {_selection.Count}", height: 28);
            AtlasUi.Button(_panelContent, "Повторить набор", StartRepeatSet, height: 34);
        }

        if (_showSceneObjects)
        {
            for (int i = _state.objects.Length - 1; i >= 0; i--)
            {
                int index = i;
                var button = AtlasUi.Button(_panelContent, $"{i + 1}. {NameOf(_state.objects[i])}",
                    () =>
                    {
                        _placement = null;
                        _repeatSet = null;
                        SelectObject(index, ControlHeld, Keyboard.current?.shiftKey.isPressed == true);
                    }, primary: _selection.Contains(index), height: 36);
                button.GetComponentInChildren<Text>().horizontalOverflow = HorizontalWrapMode.Wrap;
            }
            return;
        }
        AtlasUi.Button(_panelContent, "Добавить PNG…", PickPng, height: 34);
        foreach (var entry in _catalog)
        {
            var row = AtlasUi.Row(_panelContent, "Картинка", 42);
            var button = AtlasUi.Button(row, entry.Name, () => Choose(entry), primary: _placement?.id == entry.Id, height: 42);
            if (entry.Resource != null)
            {
                var label = button.GetComponentInChildren<Text>();
                AtlasUi.Fill(label.rectTransform, 46, 3, 10, 3);
                var preview = AtlasUi.Node(button.transform, "Миниатюра").gameObject.AddComponent<RawImage>();
                preview.texture = Resources.Load<Texture2D>(entry.Resource);
                preview.raycastTarget = false;
                AtlasUi.Place(preview.rectTransform, 8, 4, 33, 33);
                if (preview.texture != null)
                {
                    var fit = preview.gameObject.AddComponent<AspectRatioFitter>();
                    fit.aspectMode = AspectRatioFitter.AspectMode.FitInParent;
                    fit.aspectRatio = (float)preview.texture.width / preview.texture.height;
                    var frame = AtlasUi.Node(button.transform, "Рамка миниатюры");
                    AtlasUi.Place(frame, 8, 4, 33, 33);
                    preview.transform.SetParent(frame, false);
                }
            }
            if (entry.File != null)
                AtlasUi.Width(AtlasUi.Button(row, "×", () => RemoveFromCatalog(entry), height: 34), 34);
        }
    }

    private void ShowObjects(bool onMap)
    {
        _showSceneObjects = onMap;
        RefreshInspector();
    }

    private void BuildInspector()
    {
        var prop = Selected;
        AtlasUi.Text(_panelContent, NameOf(prop), 15, title: true, height: 25);
        AtlasUi.Button(_panelContent, _keepRatio ? "Размер · пропорционально" : "Размер · свободно",
            () => { _keepRatio = !_keepRatio; RefreshInspector(); }, height: 32);
        var fields = AtlasUi.Row(_panelContent, "Трансформация", 56, 5);
        AddField(fields, "Ширина", prop.size.x, value => SetDimension(value, true));
        AddField(fields, "Высота", prop.size.y, value => SetDimension(value, false));
        AddField(fields, "Угол °", prop.angle, value => Edit(copy => copy.angle = Mathf.Repeat(value % 360, 360)));
        var layers = AtlasUi.Row(_panelContent, "Слой", 32, 5);
        AtlasUi.Button(layers, "Ниже", () => ShiftLayer(-1), height: 32).interactable = _selected > 0;
        AtlasUi.Button(layers, "Выше", () => ShiftLayer(1), height: 32).interactable = _selected < _state.objects.Length - 1;
        AtlasUi.Button(layers, "Удалить", RemoveSelected, height: 32, danger: true);
    }

    private static void AddField(Transform row, string label, float value, Action<float> changed)
    {
        var column = AtlasUi.Column(row, label, 0, 0);
        AtlasUi.Text(column, label, 12, height: 19);
        string original = value.ToString("0.###", CultureInfo.InvariantCulture);
        var input = AtlasUi.Input(column, original, label, height: 32);
        input.onEndEdit.AddListener(text =>
        {
            if (text == original) return;
            if (float.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) &&
                SceneValidation.Finite(number)) changed(number);
            else input.SetTextWithoutNotify(original);
        });
    }

    private void SetDimension(float value, bool width)
    {
        Edit(prop =>
        {
            if (_keepRatio)
            {
                float scale = ClampSize(value) / (width ? prop.size.x : prop.size.y);
                var resized = prop.size * Mathf.Clamp(scale, SceneProps.MinSize / Mathf.Min(prop.size.x, prop.size.y),
                    SceneProps.MaxSize / Mathf.Max(prop.size.x, prop.size.y));
                prop.size = new Vector2(ClampSize(resized.x), ClampSize(resized.y));
            }
            else if (width) prop.size.x = ClampSize(value);
            else prop.size.y = ClampSize(value);
        });
    }

    private string NameOf(SceneProp prop) => Array.Find(_state.images, image => image.id == prop.imageId).name;

    private void Edit(Action<SceneProp> change)
    {
        if (!_editing || Selected == null) return;
        var objects = (SceneProp[])_state.objects.Clone();
        objects[_selected] = Copy(Selected);
        change(objects[_selected]);
        Commit(objects);
    }

    private void ShiftLayer(int step)
    {
        int next = _selected + step;
        if (Selected == null || next < 0 || next >= _state.objects.Length) return;
        var objects = (SceneProp[])_state.objects.Clone();
        (objects[_selected], objects[next]) = (objects[next], objects[_selected]);
        ClearSelection();
        _selection.Add(next);
        _rangeAnchor = _selected = next;
        Commit(objects);
    }

    private void RemoveSelected()
    {
        if (Selected == null) return;
        var objects = new List<SceneProp>(_state.objects);
        objects.RemoveAt(_selected);
        ClearSelection();
        Commit(objects.ToArray());
    }

    private void LoadCatalog()
    {
        _catalog.Clear();
        AddBuiltIn("00000000000000000000000000000001", "Бочка", "Barrel");
        AddBuiltIn("00000000000000000000000000000002", "Телега", "Cart");
        AddBuiltIn("00000000000000000000000000000003", "Ящик", "Crate");
        try
        {
            if (!Directory.Exists(CatalogPath)) return;
            var files = Directory.GetFiles(CatalogPath, "*.png");
            Array.Sort(files, StringComparer.CurrentCultureIgnoreCase);
            foreach (string file in files)
            {
                string entry = Path.GetFileNameWithoutExtension(file);
                if (entry.Length > 33 && entry[32] == '_' && Guid.TryParseExact(entry[..32], "N", out _))
                    _catalog.Add(new CatalogEntry { Id = entry[..32], Name = entry[33..], File = file });
            }
        }
        catch (Exception ex) { Notify(ex.Message); }
    }

    private void AddBuiltIn(string id, string name, string resource) =>
        _catalog.Add(new CatalogEntry { Id = id, Name = name, Resource = "MapObjects/" + resource });

    private static byte[] ReadPng(string path)
    {
        var info = new FileInfo(path);
        if (info.Length <= 0 || info.Length > SceneProps.MaxImageBytes) throw new FormatException("Выберите PNG до 2 МБ.");
        return File.ReadAllBytes(path);
    }

    private void PickPng()
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        PickDiceboundMapObjectPng(gameObject.name, SceneProps.MaxImageBytes);
#else
        SimpleFileBrowser.FileBrowser.ShowLoadDialog(paths =>
        {
            if (paths.Length > 0) ImportPng(paths[0], paths[0]);
        }, null, SimpleFileBrowser.FileBrowser.PickMode.Files, false, null, null,
            "Выберите PNG объекта", "Добавить", showImagePreview: true);
#endif
    }

#if UNITY_WEBGL && !UNITY_EDITOR
    [DllImport("__Internal")] private static extern void PickDiceboundMapObjectPng(string receiver, int maxBytes);
    [DllImport("__Internal")] private static extern void SyncDiceboundMapObjectCatalog();
    private const string BrowserUpload = "/tmp/dicebound-map-object.png";

    [Preserve]
    public void ReceiveBrowserMapObjectPng(string fileName)
    {
        if (string.IsNullOrEmpty(fileName))
        {
            Notify("Не удалось открыть PNG. Выберите файл до 2 МБ.");
            return;
        }
        try { ImportPng(BrowserUpload, fileName); }
        finally { File.Delete(BrowserUpload); }
    }
#endif

    private static void SyncCatalog()
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        SyncDiceboundMapObjectCatalog();
#endif
    }

    private void ImportPng(string path, string originalName)
    {
        if (!IsMaster || !_editing) return;
        try
        {
            var bytes = ReadPng(path);
            var texture = SceneProps.LoadPng(bytes);
            Destroy(texture);
            string name = Path.GetFileNameWithoutExtension(originalName).Trim();
            if (string.IsNullOrWhiteSpace(name)) name = "Картинка";
            if (name.Length > 96) name = name[..96];
            string id = Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(CatalogPath);
            string file = Path.Combine(CatalogPath, id + "_" + name + ".png");
            File.WriteAllBytes(file, bytes);
            SyncCatalog();
            var entry = new CatalogEntry { Id = id, Name = name, File = file };
            _catalog.Add(entry);
            Choose(entry);
        }
        catch (Exception ex) { Notify(ex.Message); }
    }

    private void Choose(CatalogEntry entry)
    {
        if (_placement?.id == entry.Id)
        {
            CancelPlacement();
            return;
        }
        try
        {
            byte[] bytes = entry.Resource == null ? ReadPng(entry.File) : null;
            var texture = bytes != null ? SceneProps.LoadPng(bytes) :
                Resources.Load<Texture2D>(entry.Resource);
            if (texture == null) throw new FormatException("Картинка объекта не найдена.");
            try
            {
                var existing = Array.Find(_state.images, image => image.id == entry.Id);
                bytes ??= texture.EncodeToPNG();
                _placement = existing ?? new ScenePropImage { id = entry.Id, name = entry.Name, png = Convert.ToBase64String(bytes) };
                _placementImageSize = new Vector2(texture.width, texture.height);
                ClearSelection();
                _repeatSet = null;
            }
            finally { if (entry.Resource == null) Destroy(texture); }
            RefreshInspector();
        }
        catch (Exception ex) { Notify(ex.Message); }
    }

    private void CancelPlacement()
    {
        _placement = null;
        _repeatSet = null;
        _showPlacementPreview = false;
        RefreshInspector();
    }

    private void RemoveFromCatalog(CatalogEntry entry)
    {
        DiceUI.Instance?.ConfirmAction("Удалить PNG из каталога?", entry.Name, () =>
        {
            if (!IsMaster || !_editing) return;
            try
            {
                File.Delete(entry.File);
                SyncCatalog();
                _catalog.Remove(entry);
                if (_placement?.id == entry.Id) _placement = null;
                RefreshInspector();
            }
            catch (Exception ex) { Notify(ex.Message); }
        });
    }

    private void ReleaseCatalog() { if (_panel != null) Destroy(_panel); }

    private Vector3 ScreenPoint(Camera camera, SceneProp prop, Vector2 offset) =>
        camera.WorldToScreenPoint(World(prop.position + Rotate(offset, prop.angle)));

    private Vector3 Handle(Camera camera, SceneProp prop, bool rotate)
    {
        if (!rotate) return ScreenPoint(camera, prop, prop.size / 2);
        Vector3 top = ScreenPoint(camera, prop, new Vector2(0, -prop.size.y / 2));
        Vector3 center = ScreenPoint(camera, prop, Vector2.zero);
        return top + (top - center).normalized * 26;
    }

    private bool NearHandle(Camera camera, Vector2 mouse, SceneProp prop, bool rotate)
    {
        Vector3 handle = Handle(camera, prop, rotate);
        return handle.z > 0 && Vector2.Distance(mouse, handle) <= 12;
    }

    private void OnGUI()
    {
        if (Event.current.type != EventType.Repaint || !_editing || !GameplayInputGate.AllowsImGuiOverlays) return;
        var camera = Camera.main;
        if (camera == null) return;

        Color old = GUI.color;
        try
        {
            if (_gesture == Gesture.Select && _gestureMoved)
            {
                Rect frame = SelectionFrame;
                GUI.color = new Color(.78f, .64f, .4f, .18f);
                GUI.DrawTexture(new Rect(frame.xMin, Screen.height - frame.yMax, frame.width, frame.height),
                    Texture2D.whiteTexture);
                GUI.color = AtlasUi.Copper;
                DrawFrame(new Vector2(frame.xMin, frame.yMin), new Vector2(frame.xMax, frame.yMin),
                    new Vector2(frame.xMax, frame.yMax), new Vector2(frame.xMin, frame.yMax));
            }

            foreach (int index in _selection)
            {
                if (index >= _state.objects.Length) continue;
                if (_movePreview != null)
                {
                    GUI.color = new Color(1f, 1f, 1f, .45f);
                    DrawPropFrame(camera, _state.objects[index], Vector2.zero, false);
                }

                GUI.color = new Color(.99f, .83f, .44f);
                var prop = _movePreview != null ? _movePreview[index]
                    : index == _selected && _preview != null ? _preview : _state.objects[index];
                DrawPropFrame(camera, prop, Vector2.zero, _selection.Count == 1 && !HasPlacement);
            }
            if (_showPlacementPreview && _repeatSet != null)
            {
                GUI.color = new Color(.70f, .94f, .81f, .9f);
                foreach (var prop in _repeatSet) DrawPropFrame(camera, prop, _placementPointer, false);
            }
        }
        finally { GUI.color = old; }
    }

    private void DrawPropFrame(Camera camera, SceneProp prop, Vector2 offset, bool handles)
    {
        Vector2 half = prop.size / 2;
        Vector3 Point(float x, float y) =>
            camera.WorldToScreenPoint(World(prop.position + offset + Rotate(new Vector2(x, y), prop.angle)));
        Vector3 a = Point(-half.x, half.y);
        Vector3 b = Point(half.x, half.y);
        Vector3 c = Point(half.x, -half.y);
        Vector3 d = Point(-half.x, -half.y);
        if (a.z <= 0 || b.z <= 0 || c.z <= 0 || d.z <= 0) return;
        DrawFrame(a, b, c, d);
        if (!handles) return;
        Vector3 resize = Handle(camera, prop, false);
        Vector3 rotate = Handle(camera, prop, true);
        Line((a + b) / 2, rotate);
        GUI.DrawTexture(new Rect(resize.x - 6, Screen.height - resize.y - 6, 12, 12), Texture2D.whiteTexture);
        GUI.DrawTexture(new Rect(rotate.x - 6, Screen.height - rotate.y - 6, 12, 12), Texture2D.whiteTexture);
    }

    private static void DrawFrame(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
    {
        Line(a, b);
        Line(b, c);
        Line(c, d);
        Line(d, a);
    }

    private static void Line(Vector2 from, Vector2 to)
    {
        from.y = Screen.height - from.y;
        to.y = Screen.height - to.y;
        var matrix = GUI.matrix;
        Vector2 direction = to - from;
        GUIUtility.RotateAroundPivot(Mathf.Atan2(direction.y, direction.x) * Mathf.Rad2Deg, from);
        GUI.DrawTexture(new Rect(from.x, from.y, direction.magnitude, 2), Texture2D.whiteTexture);
        GUI.matrix = matrix;
    }
}
