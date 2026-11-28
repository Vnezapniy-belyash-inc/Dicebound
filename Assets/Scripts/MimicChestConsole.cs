using UnityEngine;
using UnityEngine.UI;

public sealed partial class MimicChestWindow
{
    private Sprite _bezelSprite;
    private Button _leverButton;
    private Text _spinLabel, _bonusLabel, _winLabel;
    private Image _featurePlate;
    private Text _bankDigits, _stakeDigits, _winDigits, _freeDigits, _featureDigits;
    private RawImage _bonusGlow;

    private Button BuildConsole(Transform chest)
    {
        var texture = Load("console-bezel");
        if (texture != null)
        {
            _bezelSprite = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height),
                Vector2.one * .5f, 100, 0, SpriteMeshType.FullRect, new Vector4(79, 49, 79, 49));
        }

        const int consoleTop = 918, consoleHeight = 205, spinHeight = 94;
        Panel(chest, "ControlConsole", 147, consoleTop, 1046, consoleHeight);
        _bankDigits = Readout(chest, "Balance", 205, 177, "БАЛАНС", out _);
        _stakeDigits = Readout(chest, "Stake", 390, 138, "СТАВКА", out _);
        _winDigits = Readout(chest, "Win", 537, 222, "ВЫИГРЫШ", out _winLabel);
        _freeDigits = Readout(chest, "Remaining", 768, 170, "ФРИСПИНЫ", out _bonusLabel);

        _spinButton = ConsoleButton(chest, "Spin", 947, consoleTop + (consoleHeight - spinHeight) / 2, 199, spinHeight, "СПИН", 28, StartSpin, out _spinLabel);

        const int navLeft = 215, navTop = 1056, navWidth = 205, navHeight = 49, navGap = 48;
        ConsoleButton(chest, "Rules", navLeft, navTop, navWidth, navHeight, "ПРАВИЛА", 24, ToggleHelp, out _);
        ConsoleButton(chest, "Collection", navLeft + navWidth + navGap, navTop, navWidth, navHeight, "СКИНЫ", 24, ToggleCollection, out _);
        return ConsoleButton(chest, "Close", navLeft + 2 * (navWidth + navGap), navTop, navWidth, navHeight, "ВЫХОД", 24, Close, out _);
    }

    private Text Readout(Transform parent, string name, int x, int width, string caption, out Text label)
    {
        if (name != "Balance")
        {
            var divider = AddImage(parent, name + "Divider", x - 3, 963, 2, 72);
            divider.color = new Color32(126, 83, 54, 180);
        }
        label = DisplayText(parent, name + "Label", x, 963, width, 22, caption, 21, new Color32(238, 198, 125, 255));
        return DisplayText(parent, name + "Digits", x + 10, 990, width - 20, 46, "", 39, WinGold);
    }

    private Button ConsoleButton(Transform parent, string name, int x, int y, int width, int height,
        string label, int size, UnityEngine.Events.UnityAction click, out Text caption)
    {
        var plate = Panel(parent, name, x, y, width, height);
        plate.raycastTarget = true;
        var button = plate.gameObject.AddComponent<Button>();
        button.targetGraphic = plate;
        var colors = button.colors;
        colors.normalColor = new Color(.86f, .76f, .96f);
        colors.highlightedColor = new Color(1, .93f, .75f);
        colors.selectedColor = colors.highlightedColor;
        colors.pressedColor = new Color(.72f, .56f, .87f);
        colors.disabledColor = new Color(.54f, .48f, .62f);
        button.colors = colors;
        // Keep the label inside the enamel inset with room for the bevel and end caps.
        float inset = Mathf.Min(width * .25f, 35);
        plate.pixelsPerUnitMultiplier = Mathf.Max(2.4f, 160f / height);
        caption = DisplayText(plate.transform, name + "Caption", inset, 0, width - 2 * inset, height, label, size, WinGold);
        var textRect = caption.rectTransform;
        textRect.anchorMin = Vector2.zero;
        textRect.anchorMax = Vector2.one;
        textRect.pivot = Vector2.one * .5f;
        textRect.offsetMin = new Vector2(inset, 3);
        textRect.offsetMax = new Vector2(-inset, -3);
        button.onClick.AddListener(click);
        return button;
    }

    private Image Panel(Transform parent, string name, float x, float y, float width, float height)
    {
        var image = AddRect(parent, name, x, y, width, height).gameObject.AddComponent<Image>();
        image.sprite = _bezelSprite;
        image.type = _bezelSprite == null ? Image.Type.Simple : Image.Type.Sliced;
        image.color = _bezelSprite == null ? new Color32(45, 24, 39, 255) : Color.white;
        image.pixelsPerUnitMultiplier = Mathf.Max(1f, 140f / height);
        image.raycastTarget = false;
        return image;
    }

    private static Text DisplayText(Transform parent, string name, float x, float y, float width, float height,
        string value, int fontSize, Color color)
    {
        var label = AddText(parent, name, x, y, width, height, value, fontSize, color);
        label.fontStyle = FontStyle.Bold;
        label.alignment = TextAnchor.MiddleCenter;
        label.resizeTextForBestFit = true;
        label.resizeTextMaxSize = fontSize;
        label.resizeTextMinSize = Mathf.Max(12, fontSize / 2);
        AddOutline(label);
        return label;
    }

    private void UpdateConsole()
    {
        var session = MimicChestSession.Instance;
        var profile = session.LocalProfile;
        bool free = profile != null && profile.remaining > 0;
        bool ready = session.CanSpin && !_spinning;
        _leverButton.interactable = _spinButton.interactable = ready;
        _spinLabel.text = _spinning ? "•••" : profile == null ? "ОЖИДАНИЕ" :
            free ? "ФРИСПИН" : ready ? "СПИН" : "МАЛО ЖЕТОНОВ";
        _leverReady.color = ready || _spinning ? Color.white : new Color(.65f, .65f, .65f);
        if (_spinning) return;
        _bankDigits.text = _balanceValue.ToString();
        _stakeDigits.text = free ? "0" : MimicChestRules.SpinCost.ToString();
        _spinLabel.color = free ? WildViolet : WinGold;
    }

    private void DisplayBonus(int remaining, bool showResult = false)
    {
        bool active = remaining > 0 || showResult;
        _bonusGlow.enabled = active;
        _bonusLabel.color = _freeDigits.color = active ? WildViolet : WinGold;
        _freeDigits.text = active ? remaining.ToString() : "—";
    }

    private void BuildBonusGlow(Transform chest)
    {
        const int width = 360, height = 236;
        var texture = new Texture2D(width, height, TextureFormat.RGBA32, false)
        {
            name = "Mimic inner frame glow",
            wrapMode = TextureWrapMode.Clamp
        };
        var pixels = new Color32[width * height];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                float dx = Mathf.Abs((x + .5f) * 1068 / width - 534) - 488;
                float dy = Mathf.Abs((y + .5f) * 694 / height - 347) - 305;
                float outer = new Vector2(Mathf.Max(dx, 0), Mathf.Max(dy, 0)).magnitude;
                float distance = Mathf.Abs(outer + Mathf.Min(Mathf.Max(dx, dy), 0) - 17);
                float core = Mathf.Exp(-distance * distance / 23);
                float halo = Mathf.Exp(-distance * distance / 215);
                pixels[y * width + x] = new Color32(255, (byte)(39 + 135 * core), 255,
                    (byte)(Mathf.Clamp01(.68f * core + .42f * halo) * 255));
            }
        texture.SetPixels32(pixels);
        texture.Apply(false, true);
        _bonusGlow = AddImage(chest, "BonusInnerFrame", 136, 230, 1068, 694, texture);
        _bonusGlow.enabled = false;
    }
}
