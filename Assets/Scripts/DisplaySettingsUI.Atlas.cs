using Unity.Netcode;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.UI;

public partial class DisplaySettingsUI
{
    private RectTransform _atlasSettingsPanel, _atlasSettingsHeader, _atlasSettingsBody;
    private Canvas _atlasSettingsCanvas;
    private string _atlasSettingsKey;
    private Text _atlasCountdown, _atlasScaleValue, _atlasCameraSpeed;
    private Button _atlasAutosave, _atlasExportHistory;

    private void UpdateAtlasSettings()
    {
        if (!IsOpen) return;
        var network = NetworkManager.Singleton;
        bool inSession = network != null && network.IsListening;
        bool host = network != null && network.IsHost;
        if (!host && _section == 2) _section = 0;
        string key = $"{_section}:{_pending}:{_resolutionIndex}:{_modeIndex}:{SceneFileStore.MovementPolicy}:{LocalControls.TokenHover}:{inSession}:{host}";
        if (_atlasSettingsBody == null || key != _atlasSettingsKey)
        {
            _atlasSettingsKey = key;
            DrawAtlasSettings(inSession, host);
            LayoutRebuilder.ForceRebuildLayoutImmediate(_atlasSettingsBody);
        }
        float scale = Mathf.Max(.01f, _atlasSettingsCanvas.scaleFactor);
        float height = Mathf.Clamp(LayoutUtility.GetPreferredHeight(_atlasSettingsBody) + 110, 250, 470);
        _atlasSettingsPanel.sizeDelta = new Vector2(Mathf.Min(600, Screen.width / scale - 24),
            Mathf.Min(height, Screen.height / scale - 24));
        if (_atlasScaleValue != null)
            _atlasScaleValue.text = $"{Mathf.RoundToInt(LocalUiScale.Value * 100)}%";
        if (_atlasCameraSpeed != null)
            _atlasCameraSpeed.text = $"{LocalControls.CameraSpeed:0.0}×";

        var fog = FogManager.Instance;
        bool canEdit = host && SceneFileStore.HasCampaign && fog != null;
        UpdateCampaignPreference(_atlasAutosave, canEdit, fog != null && fog.Autosave);
        UpdateCampaignPreference(_atlasExportHistory, canEdit, fog != null && fog.SaveWithHistory);

        if (_atlasCountdown != null && _pending)
            _atlasCountdown.text = "Подтвердите экран · " + Mathf.CeilToInt(_confirmationDeadline - Time.realtimeSinceStartup) + " с";
    }

    private void DrawAtlasSettings(bool inSession, bool host)
    {
        if (_atlasSettingsBody == null)
        {
            _atlasSettingsCanvas = _inputBlocker.GetComponent<Canvas>();
            var scaler = _inputBlocker.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1600, 900);
            scaler.matchWidthOrHeight = .5f;
            _inputBlocker.transform.GetChild(0).GetComponent<Image>().color = new Color(.03f, .10f, .07f, .82f);
            _atlasSettingsPanel = AtlasUi.Panel(_inputBlocker.transform, "AtlasSettings", AtlasUi.Paper);
            _atlasSettingsHeader = AtlasUi.Column(_atlasSettingsPanel, "SettingsHeader", 14, 4);
            _atlasSettingsHeader.anchorMin = new Vector2(0, 1);
            _atlasSettingsHeader.anchorMax = Vector2.one;
            _atlasSettingsHeader.pivot = new Vector2(.5f, 1);
            _atlasSettingsHeader.anchoredPosition = Vector2.zero;
            _atlasSettingsHeader.sizeDelta = new Vector2(0, 108);
            _atlasSettingsBody = AtlasUi.Scroll(_atlasSettingsPanel, "SettingsContent", out var scroll, 18);
            AtlasUi.Fill((RectTransform)scroll.transform, 0, 108);
            _atlasSettingsPanel.anchorMin = _atlasSettingsPanel.anchorMax = _atlasSettingsPanel.pivot = new Vector2(.5f, .5f);
        }

        AtlasUi.Clear(_atlasSettingsBody);
        AtlasUi.Clear(_atlasSettingsHeader);
        _atlasCountdown = _atlasScaleValue = _atlasCameraSpeed = null;
        _atlasAutosave = _atlasExportHistory = null;
        AtlasUi.Heading(_atlasSettingsHeader, "Настройки", () => { if (_pending) Revert(); SetOpen(false); });
        var tabs = AtlasUi.Row(_atlasSettingsHeader, "Tabs", 36);
        tabs.GetComponent<HorizontalLayoutGroup>().childForceExpandWidth = false;
        var currentTab = SettingsTab(tabs, "Экран", 0, 94);
        var controls = SettingsTab(tabs, "Управление", 1, 126);
        if (_section == 1) currentTab = controls;
        var audio = SettingsTab(tabs, "Звук", 3, 80);
        if (_section == 3) currentTab = audio;
        if (host)
        {
            var campaign = SettingsTab(tabs, "Кампания", 2, 110);
            if (_section == 2) currentTab = campaign;
        }

        if (_pending)
        {
            _atlasCountdown = AtlasUi.Text(_atlasSettingsBody, "Подтвердите экран", 23, title: true, height: 50);
            var confirmation = CompactSettingsRow("DisplayConfirmation");
            SettingsButton(confirmation, "Сохранить", Confirm, 120, true);
            SettingsButton(confirmation, "Вернуть прежние", Revert, 158);
        }
        else
        {
            if (_section == 0) DrawScreenSettings();
            else if (_section == 1) DrawControlSettings();
            else if (_section == 3) DrawAudioSettings();
            else DrawCampaignSettings();
            DrawSettingsFooter(inSession, host);
        }

        var events = EventSystem.current;
        var selected = events != null ? events.currentSelectedGameObject : null;
        if (selected == null || !selected.activeInHierarchy || !selected.transform.IsChildOf(_atlasSettingsPanel))
            currentTab.Select();
    }

    private void DrawScreenSettings()
    {
#if !UNITY_WEBGL || UNITY_EDITOR
        Vector2Int size = _resolutions[_resolutionIndex];
        SettingsStepRow("Resolution", "Разрешение", $"{size.x} × {size.y}",
            () => _resolutionIndex = (_resolutionIndex - 1 + _resolutions.Count) % _resolutions.Count,
            () => _resolutionIndex = (_resolutionIndex + 1) % _resolutions.Count);
        SettingsStepRow("Mode", "Режим окна", _modeNames[_modeIndex],
            () => _modeIndex = (_modeIndex - 1 + _modes.Length) % _modes.Length,
            () => _modeIndex = (_modeIndex + 1) % _modes.Length);
        var apply = CompactSettingsRow("ApplyDisplay");
        SettingsSpacer(apply);
        SettingsButton(apply, "Применить экран…", Apply, 176, true);

        AtlasUi.Divider(_atlasSettingsBody, "DisplayDivider");
#endif
#if UNITY_STANDALONE
        DrawFrameRateSettings();
#endif
        var scale = CompactSettingsRow("Scale");
        AtlasUi.Text(scale, "Масштаб UI", 16, height: 38);
        SettingsSpacer(scale);
        SettingsButton(scale, "−", () => _uiScale.SetScale(LocalUiScale.Value - .1f), 36);
        _atlasScaleValue = SettingsValue(scale, 56);
        SettingsButton(scale, "Сбросить", () => _uiScale.SetScale(1), 94);
        SettingsButton(scale, "+", () => _uiScale.SetScale(LocalUiScale.Value + .1f), 36);
    }

#if UNITY_STANDALONE
    private void DrawFrameRateSettings()
    {
        var toggleRow = CompactSettingsRow("FrameRateLimit", 32);
        var control = AtlasUi.Panel(toggleRow, "LimitFps", Color.clear, true);
        AtlasUi.Width(control, 210);
        var box = AtlasUi.Panel(control, "Checkbox", AtlasUi.Raised, true);
        var boxImage = box.GetComponent<Image>();
        VttUiSkin.Surface(boxImage, AtlasUi.Raised, 3);
        AtlasUi.Place(box, 1, 6, 20, 20);
        var mark = AtlasUi.Text(box, "✓", 16, AtlasUi.Ink);
        mark.alignment = TextAnchor.MiddleCenter;
        AtlasUi.Fill(mark.rectTransform);
        var caption = AtlasUi.Text(control, "Ограничивать FPS", 16);
        AtlasUi.Fill(caption.rectTransform, left: 28);
        var toggle = control.gameObject.AddComponent<Toggle>();
        toggle.targetGraphic = boxImage;
        toggle.graphic = mark;
        toggle.SetIsOnWithoutNotify(_limitFps);

        var row = CompactSettingsRow("MaxFps", 34);
        AtlasUi.Width(AtlasUi.Text(row, "Максимальный FPS", 16, height: 34), 154);
        var sliderNode = AtlasUi.Panel(row, "FpsSlider", Color.clear, true);
        sliderNode.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1;
        var track = AtlasUi.Panel(sliderNode, "Track", AtlasUi.Raised, true);
        AtlasUi.Fill(track, 9, 13, 9, 13);
        var handleArea = AtlasUi.Node(sliderNode, "HandleArea");
        AtlasUi.Fill(handleArea, 9, 0, 9, 0);
        var handle = AtlasUi.Panel(handleArea, "Handle", AtlasUi.Ink, true);
        handle.anchorMin = Vector2.zero;
        handle.anchorMax = Vector2.one;
        handle.sizeDelta = new Vector2(18, -12);
        var slider = sliderNode.gameObject.AddComponent<Slider>();
        slider.targetGraphic = handle.GetComponent<Image>();
        var colors = slider.colors;
        colors.disabledColor = new Color(1, 1, 1, .35f);
        slider.colors = colors;
        slider.handleRect = handle;
        slider.minValue = MinFps;
        slider.maxValue = MaxFps;
        slider.wholeNumbers = true;
        slider.SetValueWithoutNotify(_maxFps);
        slider.interactable = _limitFps;
        var value = AtlasUi.Text(row, _maxFps.ToString(), 16, height: 34);
        AtlasUi.Width(value, 42);
        value.alignment = TextAnchor.MiddleRight;

        toggle.onValueChanged.AddListener(limited =>
        {
            _limitFps = limited;
            slider.interactable = limited;
            PlayerPrefs.SetInt(LimitFpsKey, limited ? 1 : 0);
            ApplyFrameRate();
        });
        slider.onValueChanged.AddListener(fps =>
        {
            _maxFps = (int)fps;
            value.text = _maxFps.ToString();
            PlayerPrefs.SetInt(MaxFpsKey, _maxFps);
            ApplyFrameRate();
        });
    }
#endif

    private void DrawAudioSettings()
    {
        var row = CompactSettingsRow("BurmaldaVolume", 44);
        AtlasUi.Width(AtlasUi.Text(row, "Громкость бурмалды"), 165);
        var area = AtlasUi.Panel(row, "BurmaldaVolumeSlider", Color.clear, true);
        area.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1;
        var track = AtlasUi.Panel(area, "Track", AtlasUi.Raised, true);
        AtlasUi.Fill(track, 8, 16, 8, 16);
        track.GetComponent<Image>().raycastTarget = false;
        var handleArea = AtlasUi.Node(area, "HandleArea");
        AtlasUi.Fill(handleArea, 8, 0, 8, 0);
        var handle = AtlasUi.Panel(handleArea, "Handle", AtlasUi.Action, true);
        handle.sizeDelta = new Vector2(18, -12);
        var slider = area.gameObject.AddComponent<Slider>();
        slider.handleRect = handle;
        slider.targetGraphic = handle.GetComponent<Image>();
        slider.maxValue = 100;
        slider.wholeNumbers = true;
        slider.SetValueWithoutNotify(MimicChestAudio.Volume);

        var value = SettingsValue(row, 54);
        value.text = $"{MimicChestAudio.Volume}%";
        var actions = CompactSettingsRow("AudioActions");
        var preview = SettingsButton(actions, "Проверить звук", () =>
        {
            var playback = _inputBlocker.GetComponent<MimicChestAudio>() ??
                _inputBlocker.AddComponent<MimicChestAudio>();
            playback.StopAll();
            playback.Play(MimicChestAudio.Cue.WildThird, .86f);
        }, 155);
        preview.interactable = MimicChestAudio.Volume > 0;
        slider.onValueChanged.AddListener(level =>
        {
            MimicChestAudio.SetVolume((int)level);
            value.text = $"{MimicChestAudio.Volume}%";
            preview.interactable = level > 0;
        });
    }

    private void DrawControlSettings()
    {
        AtlasUi.Text(_atlasSettingsBody,
            "Камера • WASD — движение, F1 — вид камеры\nПоле • ЛКМ — применить активный инструмент\nТокены • ПКМ по фигуре — свойства\nВыход из инструмента • Esc или ПКМ",
            16, height: 106);
        var speed = CompactSettingsRow("CameraSpeed");
        AtlasUi.Text(speed, "Скорость камеры", 16, height: 38);
        SettingsSpacer(speed);
        SettingsButton(speed, "−", () => LocalControls.SetCameraSpeed(LocalControls.CameraSpeed - .1f), 36);
        _atlasCameraSpeed = SettingsValue(speed, 56);
        SettingsButton(speed, "+", () => LocalControls.SetCameraSpeed(LocalControls.CameraSpeed + .1f), 36);
        var actions = CompactSettingsRow("ControlActions");
        SettingsButton(actions, LocalControls.TokenHover ? "Убрать подсказки" : "Показать подсказки",
            () => LocalControls.SetTokenHover(!LocalControls.TokenHover), 172);
        SettingsButton(actions, "Сбросить управление",
            () => { LocalControls.SetCameraSpeed(1); LocalControls.SetTokenHover(true); }, 180);
    }

    private void DrawCampaignSettings()
    {
        AtlasUi.Text(_atlasSettingsBody, "Правила перемещения", 19, title: true, height: 32);
        var names = new[] { "Свободное", "Предупреждать", "Решает мастер", "По клеткам" };
        for (int i = 0; i < names.Length; i += 2)
        {
            var row = AtlasUi.Row(_atlasSettingsBody, "MovementPolicies", 36, 8);
            for (int j = i; j < i + 2; j++)
            {
                var policy = (PlayerMovementPolicy)j;
                AtlasUi.Button(row, names[j], () => SceneFileStore.SetMovementPolicy(policy),
                    SceneFileStore.MovementPolicy == policy, height: 36);
            }
        }
        _atlasAutosave = CampaignPreference("Автосохранение", () =>
        {
            var fog = FogManager.Instance;
            if (SceneFileStore.HasCampaign && fog != null)
                SceneFileStore.SetCampaignPreferences(!fog.Autosave, fog.SaveWithHistory);
        });
        _atlasExportHistory = CampaignPreference("История тумана в экспорте", () =>
        {
            var fog = FogManager.Instance;
            if (SceneFileStore.HasCampaign && fog != null)
                SceneFileStore.SetCampaignPreferences(fog.Autosave, !fog.SaveWithHistory);
        });
        var files = CompactSettingsRow("CampaignFiles");
        SettingsButton(files, "Сохранить сессию…", () => { SetOpen(false); SceneFileStore.SaveCampaignDialog(); }, 173);
        SettingsButton(files, "Загрузить сессию…", () => { SetOpen(false); SceneFileStore.LoadCampaignDialog(); }, 173);
    }

    private Button CampaignPreference(string caption, UnityAction toggle)
    {
        var row = CompactSettingsRow(caption);
        AtlasUi.Text(row, caption);
        SettingsSpacer(row);
        return SettingsButton(row, "Недоступно", toggle, 108);
    }

    private static void UpdateCampaignPreference(Button button, bool canEdit, bool value)
    {
        if (button == null) return;
        button.interactable = canEdit;
        button.GetComponentInChildren<Text>().text = canEdit ? (value ? "Включено" : "Выключено") : "Недоступно";
    }

    private static Text SettingsValue(Transform row, float width)
    {
        var text = AtlasUi.Text(row, "");
        text.alignment = TextAnchor.MiddleCenter;
        AtlasUi.Width(text, width);
        return text;
    }

    private void DrawSettingsFooter(bool inSession, bool host)
    {
        AtlasUi.Divider(_atlasSettingsBody, "FooterDivider");
        var footer = CompactSettingsRow("SettingsActions");
        if (inSession)
            SettingsButton(footer, host ? "Завершить сессию" : "Выйти из сессии",
                () => { SetOpen(false); DiceUI.Instance?.ShowLeaveConfirm(); }, 172);
        SettingsSpacer(footer);
        SettingsButton(footer, "Готово", () => SetOpen(false), 98, true);
    }

    private RectTransform CompactSettingsRow(string name, float height = 38)
    {
        var row = AtlasUi.Row(_atlasSettingsBody, name, height, 8);
        row.GetComponent<HorizontalLayoutGroup>().childForceExpandWidth = false;
        return row;
    }

    private Button SettingsTab(Transform row, string caption, int section, float width) =>
        SettingsButton(row, caption, () => _section = section, width, _section == section);

    private void SettingsStepRow(string name, string caption, string value, UnityAction previous, UnityAction next)
    {
        var row = CompactSettingsRow(name);
        AtlasUi.Width(AtlasUi.Text(row, caption, 16, height: 38), 128);
        SettingsButton(row, "‹", previous, 36);
        var valueText = AtlasUi.Text(row, value, 16, height: 38);
        valueText.alignment = TextAnchor.MiddleCenter;
        var layout = valueText.GetComponent<LayoutElement>();
        layout.minWidth = layout.preferredWidth = 0;
        layout.flexibleWidth = 1;
        SettingsButton(row, "›", next, 36);
    }

    private static Button SettingsButton(Transform parent, string caption, UnityAction action, float width, bool primary = false)
    {
        var button = AtlasUi.Button(parent, caption, action, primary, height: 36);
        AtlasUi.Width(button, width);
        button.GetComponentInChildren<Text>().alignment = TextAnchor.MiddleCenter;
        if (width == 36) AtlasUi.Fill(button.GetComponentInChildren<Text>().rectTransform, 0, 2, 0, 2);
        return button;
    }

    private static void SettingsSpacer(Transform row) =>
        AtlasUi.Node(row, "Spacer").gameObject.AddComponent<LayoutElement>().flexibleWidth = 1;
}
