using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

public partial class DiceUI
{
    private RectTransform _trayRoot, _trayPanel;
    private Button _trayToggle;
    private Button[] _trayItems = new Button[8];
    private bool _trayInside, _trayPinned;
    private float _trayOpenAt = float.PositiveInfinity;
    private float _trayCloseAt = float.PositiveInfinity;

    private void BuildDiceTray()
    {
        _trayRoot = AtlasUi.Node(_nativeRoot, "DiceTray");
        _trayRoot.anchorMin = _trayRoot.anchorMax = _trayRoot.pivot = Vector2.zero;
        _trayRoot.sizeDelta = new Vector2(60, 60);

        var circle = AtlasUi.Node(_trayRoot, "ToggleD20");
        AtlasUi.Fill(circle);
        var rim = circle.gameObject.AddComponent<Image>();
        VttUiSkin.Surface(rim, AtlasUi.Copper, 30, false);
        rim.type = Image.Type.Simple;
        var inner = AtlasUi.Node(circle, "Forest");
        AtlasUi.Fill(inner, 2, 2, 2, 2);
        var fill = inner.gameObject.AddComponent<Image>();
        VttUiSkin.Surface(fill, AtlasUi.Forest, 30, false);
        fill.type = Image.Type.Simple;
        fill.raycastTarget = false;
        var icon = AtlasUi.Node(inner, "D20");
        AtlasUi.Fill(icon, 6, 6, 6, 6);
        var face = icon.gameObject.AddComponent<AtlasGlyph>();
        face.key = "dicebound-d20";
        face.color = Color.white;
        face.raycastTarget = false;
        _trayToggle = circle.gameObject.AddComponent<Button>();
        _trayToggle.targetGraphic = rim;
        _trayToggle.onClick.AddListener(() =>
        {
            if (_trayPinned) CloseDiceTray();
            else if (!TrayBlocked) OpenDiceTray(true);
        });

        _trayPanel = AtlasUi.Panel(_trayRoot, "DiceChoices", AtlasUi.Forest);
        _trayPanel.anchorMin = _trayPanel.anchorMax = _trayPanel.pivot = Vector2.zero;
        var types = new[] { DieType.d4, DieType.d6, DieType.d8, DieType.d10,
            DieType.d100, DieType.d12, DieType.d20 };
        for (int i = 0; i < types.Length; ++i)
        {
            var type = types[i];
            _trayItems[i] = AtlasUi.DiceButton(_trayPanel, type, () =>
            {
                if (!TrayBlocked) SpawnDie(type);
            });
        }
        var clear = AtlasUi.TrayButton(_trayPanel, "ClearDice", OnDiceTrash);
        _trayItems[7] = clear;
        var trash = AtlasUi.Node(clear.transform, "Trash");
        trash.anchorMin = trash.anchorMax = new Vector2(.5f, .5f);
        trash.sizeDelta = new Vector2(40, 40);
        var image = trash.gameObject.AddComponent<RawImage>();
        image.texture = Resources.Load<Texture2D>("Atlas/Icons/trash");
        image.color = AtlasUi.Copper;
        image.raycastTarget = false;

        var events = _trayRoot.gameObject.AddComponent<EventTrigger>();
        var enter = new EventTrigger.Entry { eventID = EventTriggerType.PointerEnter };
        enter.callback.AddListener(_ =>
        {
            _trayInside = true;
            _trayCloseAt = float.PositiveInfinity;
            if (!_trayPanel.gameObject.activeSelf) _trayOpenAt = Time.unscaledTime + .45f;
        });
        events.triggers.Add(enter);
        var exit = new EventTrigger.Entry { eventID = EventTriggerType.PointerExit };
        exit.callback.AddListener(_ =>
        {
            _trayInside = false;
            _trayOpenAt = float.PositiveInfinity;
            _trayCloseAt = Time.unscaledTime + .25f;
        });
        events.triggers.Add(exit);
        CloseDiceTray();
    }

    private static bool TrayBlocked => GameplayInputGate.IsModalOpen ||
        GameplayInputGate.IsHostCurtainBlocking || HostSceneCurtain.IsLoadingScreenVisible;

    private void OpenDiceTray(bool pinned)
    {
        _trayPinned = pinned;
        _trayOpenAt = float.PositiveInfinity;
        _trayPanel.gameObject.SetActive(true);
        _trayToggle.image.color = AtlasUi.Light;
    }

    private void CloseDiceTray()
    {
        _trayPinned = false;
        _trayOpenAt = _trayCloseAt = float.PositiveInfinity;
        if (!_trayPanel) return;
        _trayPanel.gameObject.SetActive(false);
        _trayToggle.image.color = AtlasUi.Copper;
    }

    private void UpdateDiceTray()
    {
        if (TrayBlocked)
        {
            if (_trayPanel.gameObject.activeSelf) CloseDiceTray();
            return;
        }
        var mouse = Mouse.current;
        if (!_trayPanel.gameObject.activeSelf)
        {
            if (_trayInside && Time.unscaledTime >= _trayOpenAt && mouse != null && !mouse.leftButton.isPressed)
                OpenDiceTray(false);
            return;
        }
        if (Keyboard.current?.escapeKey.wasPressedThisFrame == true && !GameplayInputGate.IsTextInputFocused)
        {
            CloseDiceTray();
            GameplayInputGate.MarkToolExit();
        }
        else if (!_trayInside && ((!_trayPinned && Time.unscaledTime >= _trayCloseAt) ||
                 mouse?.leftButton.wasPressedThisFrame == true))
            CloseDiceTray();
    }

    private void LayoutDiceTray(float left)
    {
        float width = Mathf.Max(0, _nativeRoot.rect.width - left - 32);
        if (width < 240 && left > 0)
        {
            left = 0;
            width = Mathf.Max(0, _nativeRoot.rect.width - 32);
        }
        _trayRoot.anchoredPosition = new Vector2(left + 16, 16);
        bool beside = width >= 600;
        int columns = width >= 530 ? 8 : 4;
        float panelWidth = Mathf.Min(width, columns == 8 ? 530 : 298);
        float step = (panelWidth - 12) / columns;
        _trayPanel.anchoredPosition = beside ? new Vector2(68, 0) : new Vector2(0, 68);
        _trayPanel.sizeDelta = new Vector2(panelWidth, columns == 8 ? 64 : 120);
        for (int i = 0; i < _trayItems.Length; ++i)
        {
            // Restore transient references after a script reload in Play Mode.
            if (!_trayItems[i]) _trayItems[i] = _trayPanel.GetChild(i).GetComponent<Button>();
            var item = (RectTransform)_trayItems[i].transform;
            AtlasUi.Place(item, 8 + i % columns * step, 7 + i / columns * 56, step - 4, 50);
        }
    }
}
