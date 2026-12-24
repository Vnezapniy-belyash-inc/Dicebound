using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;

internal sealed partial class LssNativeSheet : MonoBehaviour
{
    private static readonly string[] Tabs = { "Обзор", "Атаки", "Магия", "Ещё" };
    private GameObject _panel;
    private Transform _body, _tabs;
    private ScrollRect _scroll;
    private string _characterChoice, _choice, _tokenList, _setupStamp;
    private string _preferredToken;
    private bool _binding;
    private string _requestedSheet, _pendingToken;
    private float _selectionDeadline;
    private readonly List<Button> _tabButtons = new();
    private Text _status;
    private JObject _shown, _sourceView;
    private PendingEdit _pendingEdit;
    private sealed class PendingEdit
    {
        internal string Request, Sheet, Token, Result;
        internal JObject Changes;
        internal float Deadline;

        internal bool Matches(JObject view) => view?["snapshot"] is JObject &&
            (string)view["sheetKey"] == Sheet && (string)view["tokenId"] == Token;
    }
    private int _tab;
    private const int HealthPage = 4, ConditionsPage = 5;
    private string _healthAmount = "1";
    private Action _original;
    private float _nextRefresh;

    internal bool IsOpen => _panel != null && _panel.activeSelf;

    internal static LssNativeSheet Create(Transform parent, Action original)
    {
        var root = new GameObject("LSS sheet", typeof(RectTransform), typeof(Canvas),
            typeof(CanvasScaler), typeof(GraphicRaycaster), typeof(LssNativeSheet));
        root.transform.SetParent(parent, false);
        var canvas = root.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 32;
        var scaler = root.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.matchWidthOrHeight = .5f;
        scaler.referenceResolution = new Vector2(1600, 900);

        var sheet = root.GetComponent<LssNativeSheet>();
        sheet._original = original;
        sheet.Build(root.transform);
        return sheet;
    }

    private static readonly Color Deep = new Color32(17, 43, 37, 255);
    private static readonly Color Gold = new Color32(249, 212, 145, 255);
    private RectTransform _portraitSlot, _summary, _rollZones;
    private LssCheckDrag _activeRollDrag;
    private Text _subtitle;
    private bool _linkedOnly;

    private static Button Tile(Transform parent, string label, Action click, int size = 15, int height = 36)
    {
        var node = AtlasUi.Panel(parent, label, AtlasUi.Action);
        AtlasUi.Height(node, height);
        var button = node.gameObject.AddComponent<Button>();
        button.targetGraphic = node.GetComponent<Image>();
        button.onClick.AddListener(() => click());
        var text = AtlasUi.Text(node, label, size, AtlasUi.Paper);
        AtlasUi.Fill(text.rectTransform, 3, 0, 3, 0);
        text.alignment = TextAnchor.MiddleCenter;
        text.resizeTextForBestFit = true;
        text.resizeTextMinSize = 11;
        text.resizeTextMaxSize = size;
        return button;
    }

    private static void Highlight(Button button, bool selected)
    {
        button.targetGraphic.color = selected ? Gold : AtlasUi.Forest;
        button.GetComponentInChildren<Text>().color = selected ? Deep : AtlasUi.Paper;
    }

    private void Build(Transform parent)
    {
        var panel = AtlasUi.Panel(parent, "Character", AtlasUi.Forest);
        panel.anchorMin = new Vector2(1, 0);
        panel.anchorMax = Vector2.one;
        panel.offsetMin = new Vector2(-442, 16);
        panel.offsetMax = new Vector2(-12, -130);
        _panel = panel.gameObject;

        _portraitSlot = AtlasUi.Node(panel, "Portrait");
        AtlasUi.Place(_portraitSlot, 12, 10, 48, 48);
        _status = AtlasUi.Text(panel, "Лист LSS", 19, AtlasUi.Paper);
        _status.fontStyle = FontStyle.Bold;
        AtlasUi.Place(_status.rectTransform, 70, 8, 241, 26);
        _subtitle = AtlasUi.Text(panel, "", 14, Gold);
        AtlasUi.Place(_subtitle.rectTransform, 70, 34, 241, 22);
        var original = Tile(panel, "LSS", () => { Close(); _original(); });
        AtlasUi.Place((RectTransform)original.transform, 317, 15, 54, 36);
        AtlasUi.Place((RectTransform)AtlasUi.CloseButton(panel, Close, true).transform, 380, 15, 36, 36);

        _summary = AtlasUi.Node(panel, "Vitals");
        AtlasUi.Place(_summary, 10, 66, 410, 88);
        var tabs = AtlasUi.Row(panel, "Sections", 36, 3);
        _tabs = tabs;
        AtlasUi.Place(tabs, 10, 158, 410, 36);
        for (int i = 0; i < Tabs.Length; i++)
        {
            int tab = i;
            _tabButtons.Add(Tile(tabs, Tabs[i], () => SwitchTab(tab), 14));
        }

        _body = AtlasUi.Scroll(panel, "Sheet body", out _scroll, 10);
        _rollZones = AtlasUi.Node(panel, "Roll zones");
        AtlasUi.Fill(_rollZones);
        _rollZones.gameObject.AddComponent<CanvasGroup>().blocksRaycasts = false;
        BuildRollZone("Преимущество", 2f / 3, 1, new Color32(33, 155, 91, 255), new Color32(122, 240, 161, 255));
        BuildRollZone("Обычный бросок", 1f / 3, 2f / 3, new Color32(122, 131, 135, 255), new Color32(224, 232, 232, 255));
        BuildRollZone("Помеха", 0, 1f / 3, new Color32(185, 55, 59, 255), new Color32(255, 151, 145, 255));
        BuildRollZone("Урон", 0, 1, new Color32(122, 131, 135, 255), new Color32(224, 232, 232, 255));
        _rollZones.gameObject.SetActive(false);
        _panel.SetActive(false);
    }

    private void BuildRollZone(string label, float bottom, float top, Color fill, Color accent)
    {
        var zone = AtlasUi.Panel(_rollZones, label, fill, square: true);
        zone.anchorMin = new Vector2(0, bottom);
        zone.anchorMax = new Vector2(1, top);
        zone.offsetMin = zone.offsetMax = Vector2.zero;

        var badge = AtlasUi.Panel(zone, "Zone label", Deep);
        badge.anchorMin = badge.anchorMax = new Vector2(.5f, .5f);
        badge.sizeDelta = new Vector2(188, 30);
        var caption = AtlasUi.Text(badge, label, 15, accent, title: true);
        AtlasUi.Fill(caption.rectTransform);
        caption.alignment = TextAnchor.MiddleCenter;

        var selection = AtlasUi.Node(zone, "Selection");
        AtlasUi.Fill(selection, 3, 3, 3, 3);
        var border = selection.gameObject.AddComponent<AtlasBorder>();
        border.radius = 6;
        border.color = accent;
        border.raycastTarget = false;
        selection.gameObject.SetActive(false);
    }

    private void SwitchTab(int tab)
    {
        ClearAim();
        _tab = tab;
        Render(CurrentView());
        _scroll.verticalNormalizedPosition = 1;
    }

    private void LateUpdate()
    {
        if (!IsOpen) return;
        var panel = (RectTransform)_panel.transform;
        float top = DiceUI.Instance != null ? DiceUI.Instance.SheetPanelTop * ((RectTransform)transform).rect.height : 130;
        float y = -Mathf.Clamp(top, 0, Mathf.Max(0, ((RectTransform)transform).rect.height - 425));
        if (!Mathf.Approximately(panel.offsetMax.y, y)) panel.offsetMax = new Vector2(-12, y);
    }

    internal bool Open(string preferredToken = null, bool binding = false, bool linkedOnly = false)
    {
        _binding = binding;
        _linkedOnly = linkedOnly;
        _expandedSpell = null;
        _castLevel = 0;
        ClearAim();
        _requestedSheet = _pendingToken = null;
        if (!binding && preferredToken != null && LssPlayerNetwork.Instance?.PlayerSheet?["links"] is JArray links)
            SelectSheet((string)links.FirstOrDefault(l => (string)l["tokenId"] == preferredToken)?["key"]);
        _choice = _characterChoice = null;
        _tab = 0;
        var view = CurrentView();
        if (view == null) return false;
        DiceUI.Instance?.AtlasCloseContext();
        DmPanelUI.Instance?.Hide();
        _preferredToken = preferredToken;
        _panel.SetActive(true);
        _scroll.verticalNormalizedPosition = 1;
        Render(view);
        return true;
    }

    internal void Close() { ClearAim(); FreePortrait(); _panel.SetActive(false); }

    private void Update()
    {
        if (!IsOpen || Time.unscaledTime < _nextRefresh) return;
        _nextRefresh = Time.unscaledTime + .2f;
        var view = CurrentView();
        if (view == null) { Close(); return; }
        bool editFinished = _pendingEdit != null && (_pendingEdit.Result != null ||
            Time.unscaledTime >= _pendingEdit.Deadline ||
            (string)view["actionResult"]?["id"] == _pendingEdit.Request);
        if (!_dragged && _activeRollDrag == null && (editFinished || TokenPortraitChanged(view) || !JToken.DeepEquals(view, _sourceView) ||
            (view["linkStamp"] != null && _tokenList != TokenList(MyTokens())))) RefreshSheet(view);
    }

    private void SelectSheet(string key)
    {
        ClearAim();
        _requestedSheet = key;
        _selectionDeadline = Time.unscaledTime + 5;
        _tab = 0;
        _scroll.verticalNormalizedPosition = 1;
        var net = LssPlayerNetwork.Instance;
        if (key != null && key != (string)net?.PlayerSheet?["sheetKey"])
            net?.Act("sheet.select", "", 0, key);
    }

    private JObject CurrentView()
    {
        var network = NetworkManager.Singleton;
        if (network == null || !network.IsConnectedClient) return null;
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        var session = DmPanelUI.Instance?.LssSession;
        if (network.IsHost && session?.Connected == true)
        {
            if (_binding) return session.MasterLinkView();
            if (_linkedOnly)
            {
                var characters = session.LinkedCharacters();
                if (characters.Count == 0) return new JObject { ["unlinked"] = true,
                    ["status"] = "Привяжите персонажа LSS к токену." };
                if (characters.Count > 1) return new JObject { ["picker"] = characters };
                string key = (string)characters[0]["key"];
                if (key != session.CharacterId)
                {
                    if (session.HasPending) return new JObject { ["status"] = "Ожидаем подтверждение LSS." };
                    session.Select(key);
                }
            }
            return session.MasterView();
        }
#endif
        var net = LssPlayerNetwork.Instance;
        var view = net?.PlayerSheet;
        var links = view?["links"] as JArray;
        if (_binding && _pendingToken != null && links?.FirstOrDefault(l => (string)l["tokenId"] == _pendingToken) is JToken added)
        {
            _binding = false;
            _pendingToken = null;
            SelectSheet((string)added["key"]);
        }
        if (_binding)
        {
            if (view?["setup"] is JObject setup) return setup;
            if (view?["linkStamp"] != null) return view;
            return new JObject { ["linkStamp"] = "", ["waiting"] = net?.PlayerStatus ??
                (network.IsHost ? "Подключите комнату LSS в панели мастера." :
                "Ждём данные комнаты LSS. Проверьте с мастером, подключена ли комната.") };
        }
        if (links != null && links.Count > 0)
        {
            if (_requestedSheet != null && !links.Any(l => (string)l["key"] == _requestedSheet))
                _requestedSheet = null;
            if (_requestedSheet != null && (string)view["sheetKey"] != _requestedSheet)
            {
                if (Time.unscaledTime < _selectionDeadline)
                    return new JObject { ["status"] = "Открываем выбранный лист…" };
                _requestedSheet = null;
            }
            if (links.Count > 1 && _requestedSheet == null)
                return new JObject { ["picker"] = links.DeepClone() };
        }
        if (view == null || view["linkStamp"] != null)
            return new JObject { ["unlinked"] = true, ["status"] = net?.PlayerStatus ??
                "Чтобы открыть лист Dicebound, привяжите персонажа LSS к своему токену." };
        return view;
    }

    private static TokenController[] MyTokens() =>
        FindObjectsByType<TokenController>(FindObjectsInactive.Exclude)
            .Where(t => t.IsSpawned && !t.IsHidden && (NetworkManager.Singleton.IsHost || t.ControllerClientId == NetworkManager.Singleton.LocalClientId))
            .OrderBy(t => t.NetworkObjectId).ToArray();

    private static string TokenList(TokenController[] tokens) =>
        string.Join("|", tokens.Select(t => t.NetworkObjectId + ":" + t.SceneId + ":" + t.HasLssCharacter + ":" + t.TokenName));

    private void Setup(JObject view)
    {
        string stamp = (string)view["linkStamp"];
        if (_setupStamp != stamp) { _characterChoice = null; _setupStamp = stamp; }
        ShowLinkChoices(view, stamp, MyTokens());
    }

    private void ShowLinkChoices(JObject view, string stamp, TokenController[] all)
    {
        _tokenList = TokenList(all);
        var occupied = view["occupied"]?.Values<string>().ToHashSet() ?? new HashSet<string>();
        var tokens = all.Where(t => !t.HasLssCharacter && !occupied.Contains(t.SceneId)).ToArray();
        bool master = NetworkManager.Singleton?.IsHost == true;
        _status.text = view["room"] == null ? "Привязка персонажа" : "Привязка листа  /  " + (string)view["room"];
        if (_preferredToken != null) { _choice = _preferredToken; _preferredToken = null; }
        if (!tokens.Any(t => t.SceneId == _choice)) _choice = tokens.Length == 1 ? tokens[0].SceneId : null;
        var selected = tokens.FirstOrDefault(t => t.SceneId == _choice);
        AtlasUi.Text(_body, master ? "Токены на карте" : "Ваши токены", 19, title: true);
        foreach (var token in all)
        {
            bool available = tokens.Contains(token);
            string suffix = all.Count(t => t.TokenName == token.TokenName) > 1 ? "  #" + token.NetworkObjectId : "";
            var option = AtlasUi.Button(_body, token.TokenName + suffix + (tokens.Contains(token) ? "" : "   ·   Уже привязан"),
                () => { if (token != null) { _choice = token.SceneId; Render(CurrentView()); } }, token == selected && available, 40);
            option.interactable = available;
        }
        if (all.Length == 0)
            Line(master ? "Добавьте видимый токен на карту." : "Попросите мастера передать вам управление видимым токеном на карте.", 46);
        if ((string)view["waiting"] is string waiting)
        {
            Line(waiting, 52);
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
            if (master) AtlasUi.Button(_body, "Подключить комнату LSS", () => { Close(); DmPanelUI.Instance?.OpenAtlasPage(9); });
#endif
            return;
        }
        var net = LssPlayerNetwork.Instance;
        var choices = view["choices"] as JArray ?? new JArray();
        if (choices.Count == 0)
        {
            AtlasUi.Text(_body, "В комнате нет свободных персонажей", 21, title: true, height: 34);
            if ((string)view["roomCode"] is string code)
            {
                var invite = AtlasUi.Row(_body, "Invitation");
                AtlasUi.Text(invite, "Код комнаты   " + code, 19);
                Button copy = null;
                copy = AtlasUi.Button(invite, "Копировать код", () =>
                {
                    GUIUtility.systemCopyBuffer = code;
                    copy.GetComponentInChildren<Text>().text = "Скопировано";
                });
                AtlasUi.Width(copy, 180);
            }
            else Line("Попросите мастера передать код комнаты. Если уже вошли, проверьте привязку у мастера.");
            Line("В «Оригинальном листе» нажмите на портрет → Комната. Введите код и вернитесь сюда.", 44);
        }
        if ((string)view["feedback"] is string feedback)
            AtlasUi.Text(_body, feedback, 16, AtlasUi.Danger, height: 36);
        if (choices.Count == 0) return;
        if (tokens.Length == 0)
        {
            if (all.Length > 0) Line("Нет свободных токенов. Снять привязку можно в панели мастера.", 44);
            return;
        }
        if (!choices.Any(c => (string)c["key"] == _characterChoice)) _characterChoice = null;
        var character = choices.FirstOrDefault(c => (string)c["key"] == _characterChoice && (bool?)c["duplicate"] != true);
        var summary = AtlasUi.Column(_body, "Binding", 14, 6);
        summary.gameObject.AddComponent<Image>().color = AtlasUi.Raised;
        AtlasUi.Text(summary, "Привязать персонажа", 22, title: true, height: 34);
        AtlasUi.Paragraph(summary, "Токен   ·   " + (selected?.TokenName ?? "Выберите токен ниже"), 17);
        AtlasUi.Paragraph(summary, "Персонаж   ·   " + ((string)character?["name"] ?? "Выберите лист ниже"), 17);
        AtlasUi.Paragraph(summary, "Все за столом увидят имя, ХП и КД. Снять привязку сможет мастер.");
        AtlasUi.Text(_body, "Свободные персонажи LSS", 19, title: true);
        foreach (var entry in choices)
        {
            string key = (string)entry["key"], title = (string)entry["name"];
            bool duplicate = (bool?)entry["duplicate"] == true;
            var button = AtlasUi.Button(_body, duplicate ? title + "   ·   Тёзки, назначает мастер" : title, () =>
            {
                _characterChoice = key;
                Render(CurrentView());
                _scroll.verticalNormalizedPosition = 1;
            }, entry == character, 40);
            button.interactable = !duplicate;
        }
        var bind = AtlasUi.Button(summary, "Привязать к токену", () =>
        {
            if (selected == null || !selected.IsSpawned || character == null) return;
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
            if (master)
            {
                var session = DmPanelUI.Instance?.LssSession;
                string id = (string)character["key"];
                if (session?.BindToken(selected, id, stamp) == true)
                {
                    _binding = false;
                    Close();
                    CharacterSheetUI.Instance?.OpenLinkedSheet(selected.SceneId);
                }
                else Line("Не удалось привязать персонажа. Проверьте соединение и доступность токена.", 48);
                return;
            }
#endif
            _pendingToken = selected.SceneId;
            net?.Act("link.bind", stamp + "|" + selected.NetworkObjectId + "|" + (string)character["key"], 0);
        }, true, 44);
        bind.interactable = selected != null && character != null && (bool?)view["busy"] != true;
    }

    private void Render(JObject view)
    {
        if (view == null) { Close(); return; }
        _sourceView = view;
        view = ApplyPendingEdit(view);
        bool setup = view["linkStamp"] != null;
        if (setup != (_shown?["linkStamp"] != null)) { _tab = 0; _scroll.verticalNormalizedPosition = 1; }
        _shown = view;
        FreePortrait();
        AtlasUi.Clear(_body);
        var snapshot = view?["snapshot"] as JObject;
        _tabs.gameObject.SetActive(snapshot != null);
        AtlasUi.Clear(_summary);
        _subtitle.text = "Dicebound";
        _summary.gameObject.SetActive(snapshot != null);
        AtlasUi.Fill((RectTransform)_scroll.transform, 3, snapshot == null ? 66 : 201, 3, 4);
        _scroll.GetComponent<Image>().color = snapshot == null ? AtlasUi.Paper : Deep;
        if (setup) { Setup(view); return; }
        if (view["picker"] is JArray sheets)
        {
            _status.text = "Листы персонажей Dicebound";
            AtlasUi.Text(_body, "Выберите персонажа", 22, title: true, height: 40);
            foreach (var entry in sheets)
            {
                string key = (string)entry["key"];
                var token = TokenController.FindSceneToken((string)entry["tokenId"]);
                AtlasUi.Button(_body, (string)entry["name"] + "   ·   " + (token?.TokenName ?? "Токен"),
                    () =>
                    {
                        if (NetworkManager.Singleton?.IsHost == true)
                            CharacterSheetUI.Instance?.OpenLinkedSheet((string)entry["tokenId"]);
                        else { SelectSheet(key); Render(CurrentView()); }
                    }, height: 44);
            }
            return;
        }
        if (view["links"] is JArray active && active.Count > 1 && (_tab == 3 || snapshot == null))
            Tile(_body, "Выбрать другого персонажа", () => { SelectSheet(null); Render(CurrentView()); });
        if ((bool?)view["unlinked"] == true)
        {
            _status.text = "Лист персонажа Dicebound";
            Line((string)view["status"], 48);
            AtlasUi.Button(_body, "Привязать персонажа к токену", () => Open(binding: true), true, 44);
            return;
        }
        if (snapshot == null)
        {
            _status.text = "Лист персонажа";
            Line((string)view["status"] ?? "Подключите персонажа к комнате LSS.", 54);
            return;
        }
        for (int i = 0; i < _tabButtons.Count; i++)
            Highlight(_tabButtons[i], i == _tab);
        _status.text = (string)snapshot["name"] ?? "Лист LSS";
        ShowSummary(snapshot, view);
        if ((string)view["freshness"] != "current")
            Line("Откройте редактируемый лист LSS, чтобы обновить данные.", 44);
        if ((string)view["spellStatus"] is string spellStatus && _tab == 2) Line(spellStatus, 44);
        var actions = view["actions"] as JArray;
        switch (_tab)
        {
            case 0: ShowOverview(snapshot); break;
            case 1: ShowWeapons(snapshot); break;
            case 2: ShowMagic(snapshot); break;
            case 3: ShowInventory(snapshot, actions); break;
            case HealthPage: ShowHealth(snapshot, actions); break;
            case ConditionsPage: ShowConditions(snapshot, actions); break;
        }
    }

    private void Section(string title, string detail = null)
    {
        var row = AtlasUi.Row(_body, title, 30, 8);
        var heading = AtlasUi.Text(row, title.ToUpperInvariant(), 16, Gold);
        heading.fontStyle = FontStyle.Bold;
        if (detail != null)
            AtlasUi.Text(row, detail, 14, AtlasUi.Paper).alignment = TextAnchor.MiddleRight;
    }

    private static InputField Numeric(Transform parent, string value, string placeholder, int width)
    {
        var input = AtlasUi.Input(parent, value, placeholder);
        input.contentType = InputField.ContentType.IntegerNumber;
        input.characterLimit = 6;
        input.GetComponent<Image>().color = Deep;
        input.textComponent.color = AtlasUi.Paper;
        input.textComponent.alignment = TextAnchor.MiddleCenter;
        ((Text)input.placeholder).color = Gold;
        AtlasUi.Width(input, width);
        return input;
    }

    private void ShowHealth(JObject snapshot, JArray actions)
    {
        var hp = snapshot["hp"] as JObject;
        Section("Хиты", "Временные  " + (hp?["temp"]?.ToString() ?? "—"));
        var bar = AtlasUi.Panel(_body, "Health", AtlasUi.Forest);
        AtlasUi.Height(bar, 38);
        if (int.TryParse((string)hp?["max"], out int max) && max > 0 &&
            int.TryParse((string)hp?["current"], out int current))
        {
            var fill = AtlasUi.Panel(bar, "Current", new Color32(137, 64, 51, 255));
            AtlasUi.Fill(fill);
            fill.anchorMax = new Vector2(Mathf.Clamp01((float)current / max), 1);
        }
        var values = AtlasUi.Text(bar, $"{hp?["current"] ?? "—"} / {hp?["max"] ?? "—"}", 18, AtlasUi.Paper);
        AtlasUi.Fill(values.rectTransform);
        values.alignment = TextAnchor.MiddleCenter;
        values.fontStyle = FontStyle.Bold;
        var health = AtlasUi.Row(_body, "Health controls", 38, 5);
        var amount = Numeric(health, _healthAmount, "Хиты", 68);
        amount.onValueChanged.AddListener(value => _healthAmount = value);
        foreach (string type in new[] { LssSheetActions.Damage, LssSheetActions.Heal, LssSheetActions.Temporary })
        {
            var action = ActionButton(health, type == LssSheetActions.Temporary ? "Временные" : LssSheetActions.Label(type), actions, type, () =>
            {
                if (int.TryParse(amount.text, out int value) && value <= 999999 &&
                    value >= (type == LssSheetActions.Temporary ? 0 : 1)) Act(type, null, value);
            });
            if (type == LssSheetActions.Damage) action.targetGraphic.color = AtlasUi.Danger;
        }

    }

    private void ShowConditions(JObject snapshot, JArray actions)
    {
        int exhaustion = (int?)snapshot["exhaustion"] ?? 0;
        var levels = AtlasUi.Row(_body, "Exhaustion", 35, 4);
        AtlasUi.Text(levels, "Истощение", 15, AtlasUi.Paper);
        for (int i = 0; i <= 6; i++)
        {
            int value = i;
            var step = ActionButton(levels, i.ToString(), actions, LssSheetActions.Exhaustion,
                () => Act(LssSheetActions.Exhaustion, null, value));
            Highlight(step, value == exhaustion);
        }

        var active = new HashSet<string>(LssSheetActions.ActiveConditions(snapshot) ?? Array.Empty<string>());
        Section("Состояния", "Активно  " + active.Count);
        var statuses = (snapshot["statuses"] as JArray)?.OfType<JObject>().ToArray() ?? Array.Empty<JObject>();
        RectTransform row = null;
        int index = 0;
        foreach (string condition in TokenConditionCatalog.Ids.Where(id => id != "exhaustion"))
        {
            if (index++ % 2 == 0) row = AtlasUi.Row(_body, "Conditions", 35, 6);
            bool set = active.Contains(condition);
            string type = set ? LssSheetActions.RemoveCondition : LssSheetActions.AddCondition;
            bool locked = statuses.Any(item => (string)item["id"] == condition && (bool?)item["locked"] == true);
            var button = ActionButton(row, TokenConditionCatalog.DisplayName(condition), actions,
                type, () => Act(type, condition, 0));
            Highlight(button, set);
            if (locked && set) button.interactable = false;
            var caption = button.GetComponentInChildren<Text>();
            AtlasUi.Fill(caption.rectTransform, 35, 0, 4, 0);
            caption.alignment = TextAnchor.MiddleLeft;
            var icon = AtlasUi.Node(button.transform, "Condition").gameObject.AddComponent<RawImage>();
            AtlasUi.Place(icon.rectTransform, 6, 6, 23, 23);
            icon.raycastTarget = false;
            icon.texture = TokenConditionIcons.GetTexture(condition);
        }
        var effects = statuses.Where(s => (string)s["kind"] == "effect").ToArray();
        if (effects.Length > 0) Section("Эффекты");
        foreach (var effect in effects) Line(TextValue(effect["name"] ?? effect["label"] ?? effect["id"]));
    }

    private static string Signed(JToken number) =>
        int.TryParse((string)number, out var n) ? n.ToString("+0;-0;+0") : "—";

    private void ShowSummary(JObject data, JObject view)
    {
        ShowPortrait((string)data["avatar"], (string)view["tokenId"]);
        if (_portrait == null)
        {
            var fallback = AtlasUi.Panel(_portraitSlot, "Initial", AtlasUi.Action);
            AtlasUi.Fill(fallback);
            string name = _status.text.Trim();
            var initial = AtlasUi.Text(fallback, name.Length == 0 ? "?" : System.Globalization.StringInfo.GetNextTextElement(name), 25, Gold);
            initial.alignment = TextAnchor.MiddleCenter;
            AtlasUi.Fill(initial.rectTransform);
        }
        _subtitle.text = string.Join(" · ", new[] { data["race"], data["class"], data["level"] }
            .Where(x => x is JValue && x.Type != JTokenType.Null));
        var row = AtlasUi.Row(_summary, "Stats", 48, 4);
        AtlasUi.Fill(row, 0, 0, 0, 40);
        var hp = data["hp"] as JObject;
        var bonus = data["proficiencyBonus"];
        if (bonus == null && int.TryParse((string)data["level"], out int level) && level is >= 1 and <= 20)
            bonus = 2 + (level - 1) / 4;
        foreach (var pair in new[] { ("КД", data["ac"]?.ToString()), ("Скорость", data["speed"]?.ToString()) })
            AtlasUi.Text(row, (pair.Item2 ?? "—") + "\n" + pair.Item1, 14, AtlasUi.Paper).alignment = TextAnchor.MiddleCenter;
        var init = Tile(row, Signed(data["initiative"]) + "\nИнициатива", () => RollCheck("initiative", "initiative"), 14);
        init.GetComponentInChildren<Text>().horizontalOverflow = HorizontalWrapMode.Overflow;
        init.interactable = (string)view["freshness"] == "current" && int.TryParse((string)data["initiative"], out _);
        AtlasUi.Text(row, Signed(bonus) + "\nМастерство", 14, AtlasUi.Paper).alignment = TextAnchor.MiddleCenter;
        var life = Tile(row, $"{hp?["current"] ?? "—"} / {hp?["max"] ?? "—"}\nХиты", () => SwitchTab(HealthPage), 15);
        life.targetGraphic.color = new Color32(121, 61, 49, 255);
        row.GetComponent<HorizontalLayoutGroup>().childForceExpandWidth = false;
        AtlasUi.Width(row.GetChild(0), 45);
        AtlasUi.Width(row.GetChild(1), 83);
        AtlasUi.Width(init, 90);
        AtlasUi.Width(row.GetChild(3), 90);
        AtlasUi.Width(life, 86);
        var conditions = AtlasUi.Row(_summary, "Conditions", 34, 3);
        AtlasUi.Fill(conditions, 0, 54, 0, 0);
        string inspiration = data["inspiration"]?.Type == JTokenType.Boolean
            ? ((bool)data["inspiration"] ? "Есть вдохновение" : "Нет вдохновения")
            : "Вдохновение —";
        AtlasUi.Text(conditions, inspiration, 14, Gold).alignment = TextAnchor.MiddleCenter;
        Tile(conditions, "Истощение " + (data["exhaustion"]?.ToString() ?? "—"), () => SwitchTab(ConditionsPage), 14, 34);
        var active = LssSheetActions.ActiveConditions(data);
        Tile(conditions, "Состояния " + (active?.Length.ToString() ?? "—"), () => SwitchTab(ConditionsPage), 14, 34);
    }

    private static string SkillGroup(JObject skill)
    {
        string key = (string)skill["ability"] ?? (string)skill["attribute"];
        if (!string.IsNullOrEmpty(key)) return key.ToLowerInvariant();
        return ResolveSkillGroup((string)skill["id"], (string)skill["label"]);
    }

    internal static string ResolveSkillGroup(string id, string label)
    {
        string name = label?.Trim().ToLowerInvariant();
        if (name is "ловкость рук" or "sleight of hand") return "dex";
        if (name is "уход за животными" or "обращение с животными" or "animal handling") return "wis";
        return (id ?? "").Replace("-", "").Replace("_", "").Replace(" ", "").ToLowerInvariant() switch
        {
            "athletics" => "str",
            "acrobatics" or "sleightofhand" or "sleight" or "sleightofhands" or "stealth" => "dex",
            "arcana" or "history" or "investigation" or "nature" or "religion" => "int",
            "animalhandling" or "animal" or "handling" or "animals" or "insight" or "medicine" or "perception" or "survival" => "wis",
            "deception" or "intimidation" or "performance" or "persuasion" => "cha",
            _ => ""
        };
    }

    private void ShowOverview(JObject data)
    {
        var skills = (data["skills"] as JArray)?.OfType<JObject>().ToList() ?? new List<JObject>();
        var saves = data["saves"] as JObject;
        var attributes = data["attributes"] as JObject;
        if (attributes != null)
        foreach (var property in attributes.Properties())
        {
            if (!(property.Value is JObject entry)) continue;
            string id = property.Name;
            var heading = AtlasUi.Row(_body, "Attribute", 33);
            var title = AtlasUi.Text(heading, ((string)entry["label"] ?? id).ToUpperInvariant(), 20, AtlasUi.Paper);
            title.fontStyle = FontStyle.Bold;
            var score = AtlasUi.Text(heading, entry["score"]?.ToString() ?? "—", 20, AtlasUi.Paper);
            score.alignment = TextAnchor.MiddleCenter;
            AtlasUi.Width(score, 46);
            heading.GetComponent<HorizontalLayoutGroup>().childForceExpandWidth = false;
            title.GetComponent<LayoutElement>().flexibleWidth = 1;
            var pair = AtlasUi.Row(_body, "Checks", 36, 8);
            CheckButton(pair, "Проверка", id, entry, "ability");
            CheckButton(pair, "Спасбросок", id, saves?[id] as JObject, "save");
            foreach (var skill in skills.Where(x => SkillGroup(x).Length >= 3 &&
                string.Equals(SkillGroup(x).Substring(0, 3), id.Substring(0, Math.Min(3, id.Length)), StringComparison.OrdinalIgnoreCase)).ToArray())
            {
                SkillButton(skill);
                skills.Remove(skill);
            }
        }
        if (saves != null)
            foreach (var save in saves.Properties().Where(p => attributes?[p.Name] == null))
                CheckButton(_body, "Спасбросок " + save.Name, save.Name, save.Value as JObject, "save");
        if (skills.Count > 0) Line("Другие навыки");
        foreach (var skill in skills) SkillButton(skill);
        if (attributes == null && saves == null && skills.Count == 0) Line("LSS ещё не передал характеристики.");
        ShowPassive(data["passives"] as JObject, data["skills"] as JArray);
    }

    private void ShowPassive(JObject passives, JArray skills)
    {
        var values = new List<string>();
        foreach (var (id, label) in new[] { ("investigation", "Анализ"), ("perception", "Восприятие"), ("insight", "Проницательность") })
        {
            if (int.TryParse((string)(passives?[id] as JObject)?["value"], out int value))
                values.Add($"{label} {value}");
            else if (int.TryParse((string)skills?.OfType<JObject>().FirstOrDefault(skill => (string)skill["id"] == id)?["modifier"], out int bonus))
                values.Add($"{label} {10 + bonus}");
        }
        if (values.Count == 0) return;
        Section("Пассивные чувства");
        var strip = AtlasUi.Panel(_body, "Passive senses", AtlasUi.Forest);
        AtlasUi.Height(strip, 32);
        var text = AtlasUi.Text(strip, string.Join("  |  ", values), 14, Gold);
        AtlasUi.Fill(text.rectTransform, 8, 0, 8, 0);
        text.alignment = TextAnchor.MiddleCenter;
        text.resizeTextForBestFit = true;
        text.resizeTextMinSize = 10;
        text.resizeTextMaxSize = 14;
    }

    private void SkillButton(JObject skill) =>
        CheckButton(_body, (string)skill["label"] ?? (string)skill["id"] ?? "Навык", (string)skill["id"], skill, "skill");

    private void CheckButton(Transform parent, string label, string id, JObject entry, string type)
    {
        var button = Tile(parent, label.ToUpperInvariant(), () => RollCheck(type, id), 14);
        var caption = button.GetComponentInChildren<Text>();
        caption.alignment = TextAnchor.MiddleLeft;
        AtlasUi.Fill(caption.rectTransform, 12, 0, 48, 0);
        if (type != "skill") button.targetGraphic.color = AtlasUi.Forest;
        var badge = AtlasUi.Panel(button.transform, "Modifier", new Color32(33, 69, 58, 255));
        badge.anchorMin = new Vector2(1, 0);
        badge.anchorMax = Vector2.one;
        badge.offsetMin = new Vector2(-46, 0);
        badge.offsetMax = Vector2.zero;
        var value = AtlasUi.Text(badge, Signed(entry?["modifier"]), 17,
            (entry?["isProf"] ?? entry?["proficient"])?.ToString() == "True" ? Gold : AtlasUi.Paper);
        value.alignment = TextAnchor.MiddleCenter;
        value.fontStyle = FontStyle.Bold;
        AtlasUi.Fill(value.rectTransform);
        button.interactable = !string.IsNullOrEmpty(id) && (string)_shown["freshness"] == "current" &&
            int.TryParse((string)entry?["modifier"], out _);
        if (!button.interactable) return;
        AttachRollDrag(button, mode => NetworkDiceManager.Instance?.BeginSheetDrag(mode) ?? 0,
            (mode, request) => RollCheck(type, id, mode, request));
    }

    private void AttachRollDrag(Button button, Func<int, int> preview, Action<int, int> roll, bool normalOnly = false)
    {
        var drag = button.gameObject.AddComponent<LssCheckDrag>();
        drag.Panel = (RectTransform)_panel.transform;
        drag.Zones = _rollZones;
        drag.NormalOnly = normalOnly;
        drag.Preview = preview;
        drag.Roll = roll;
        drag.ActiveDragChanged = active => _activeRollDrag = active;
    }

    private void RollCheck(string type, string id, int mode = 0, int dragId = 0)
    {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        if (NetworkManager.Singleton?.IsHost == true)
        {
            var session = DmPanelUI.Instance?.LssSession;
            if (session != null) session.RollCheck(session.CharacterId, type, id, mode: mode, dragId: dragId);
            return;
        }
#endif
        LssPlayerNetwork.Instance?.Act("check." + type + (dragId == 0 ? "" : "/" + dragId), id, mode, (string)_shown?["sheetKey"]);
    }

    private void ShowWeapons(JObject snapshot)
    {
        if (!(snapshot["catalog"]?["attacks"] is JArray weapons)) { Line("Каталог оружия недоступен."); return; }
        if (weapons.Count == 0) { Line("Нет атак."); return; }
        foreach (var weapon in weapons.OfType<JObject>())
        {
            string id = (string)weapon["id"];
            Line($"{TextValue(weapon["name"])} · {TextValue(weapon["attackBonus"])} · {TextValue(weapon["damage"])}");
            if (string.IsNullOrEmpty(id) || (string)_shown["freshness"] != "current") continue;
            var row = AtlasUi.Row(_body, "Weapon", 38, 6);
            WeaponButton(row, weapon, id, false);
            WeaponButton(row, weapon, id, true);
        }
    }

    private void WeaponButton(Transform parent, JObject weapon, string id, bool damage)
    {
        string formula = LssDiceExpression.WeaponFormula(weapon, damage);
        var button = Tile(parent, damage ? "Урон" : "Атака", () => RollWeapon(id, damage));
        button.interactable = LssDiceExpression.TryParse(formula, "normal", out _);
        if (!button.interactable) return;
        AttachRollDrag(button, mode =>
        {
            if (!LssDiceExpression.TryParse(formula, LssDiceExpression.RollIntent(mode), out var expression))
                return 0;
            return NetworkDiceManager.Instance?.BeginSheetDrag(expression.Dice) ?? 0;
        }, (mode, request) => RollWeapon(id, damage, mode, request), normalOnly: damage);
    }

    private void RollWeapon(string id, bool damage, int mode = 0, int dragId = 0)
    {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        if (NetworkManager.Singleton?.IsHost == true)
        {
            var session = DmPanelUI.Instance?.LssSession;
            if (session != null) session.RollWeapon(session.CharacterId, id, damage, mode: mode, dragId: dragId);
            return;
        }
#endif
        string action = damage ? "weapon.damage" : "weapon.attack";
        LssPlayerNetwork.Instance?.Act(dragId == 0 ? action : $"{action}/{dragId}", id, mode, (string)_shown?["sheetKey"]);
    }

    private void ShowMagic(JObject snapshot)
    {
        if (_aimSpell != null) { ShowSpellTargets(snapshot); return; }
        var magic = snapshot["spellcasting"] as JObject;
        if (magic?.HasValues == true)
        {
            var stats = AtlasUi.Row(_body, "Spellcasting", 42, 6);
            AtlasUi.Text(stats, "Атака  " + Signed(magic["attackBonus"]), 17, Gold).alignment = TextAnchor.MiddleCenter;
            AtlasUi.Text(stats, "Сл спасброска  " + (magic["saveDC"] ?? "—"), 17, Gold).alignment = TextAnchor.MiddleCenter;
        }
        ShowSlots("Ячейки", snapshot["spellSlots"]);
        ShowSlots("Ячейки договора", snapshot["spellPactSlots"]);
        ShowSpellTargets(snapshot);
    }

    private void ShowSlots(string title, JToken slots)
    {
        if (!(slots is JArray data)) return;
        int count = 0;
        RectTransform row = null;
        for (int i = 0; i < data.Count; i++)
        {
            if (!(data[i] is JObject slot) || !int.TryParse((string)slot["amount"], out int max) || max <= 0) continue;
            if (count == 0) Section(title, "Отмечено / всего");
            if (count++ % 3 == 0) row = AtlasUi.Row(_body, title, 46, 5);
            var cell = AtlasUi.Panel(row, "Slot", AtlasUi.Forest);
            var value = AtlasUi.Text(cell, $"{i + 1} ур.    {slot["filled"] ?? "—"}/{max}", 14, AtlasUi.Paper);
            AtlasUi.Fill(value.rectTransform, 0, 0, 0, 14);
            value.alignment = TextAnchor.MiddleCenter;
            if (max > 10 || !int.TryParse((string)slot["filled"], out int used)) continue;
            var markers = AtlasUi.Row(cell, "Marks", 7, 4);
            AtlasUi.Fill(markers, 12, 30, 12, 9);
            for (int n = 0; n < max; n++)
                AtlasUi.Panel(markers, "Slot mark", n < used ? Gold : new Color32(86, 122, 108, 255));
        }
    }

    private void ShowInventory(JObject snapshot, JArray actions)
    {
        if (snapshot["experience"]?.Type == JTokenType.Integer)
            Section("Опыт", snapshot["experience"].ToString());
        var coins = (snapshot["coins"] as JObject)?.Properties()
            .Where(coin => coin.Name is "gp" or "sp" or "cp" or "ep" or "pp").ToArray();
        if (coins?.Length > 0)
        {
            Section("Монеты");
            var money = AtlasUi.Row(_body, "Currency", 42, 4);
            foreach (var coin in coins)
            {
                string unit = coin.Name.ToLowerInvariant() switch
                {
                    "gp" => "ЗМ", "sp" => "СМ", "cp" => "ММ", "ep" => "ЭМ", "pp" => "ПМ", _ => coin.Name
                };
                AtlasUi.Text(money, TextValue(coin.Value) + "\n" + unit, 14, Gold).alignment = TextAnchor.MiddleCenter;
            }
        }
        if (snapshot["notes"]?.Type == JTokenType.String && !string.IsNullOrWhiteSpace((string)snapshot["notes"]))
        {
            Section("Заметки");
            Line((string)snapshot["notes"]);
        }
        if (!(snapshot["resources"] is JArray resources) || resources.Count == 0) return;
        Section("Ресурсы");
        foreach (var resource in resources.OfType<JObject>())
        {
            string id = (string)resource["id"];
            Line(TextValue(resource["name"]));
            var row = AtlasUi.Row(_body, "Resource", 35, 6);
            Line(row, $"{resource["current"]} / {resource["max"] ?? "—"}");
            ActionButton(row, "−1", actions, LssSheetActions.AdjustResource, () => Act(LssSheetActions.AdjustResource, id, -1));
            ActionButton(row, "+1", actions, LssSheetActions.AdjustResource, () => Act(LssSheetActions.AdjustResource, id, 1));
            if (resource["max"]?.Type == JTokenType.Integer)
                ActionButton(row, "Максимум", actions, LssSheetActions.ResetResource, () => Act(LssSheetActions.ResetResource, id, 0));
        }
    }

    private static string TextValue(JToken value) => value == null || value.Type == JTokenType.Null
        ? "нет данных" : value.ToString();
    private void Line(string text, int height = 32) => Line(_body, text, height);
    private void Line(Transform parent, string text, int height = 32)
    {
        var label = AtlasUi.Text(parent, text, 16, _shown?["snapshot"] == null ? AtlasUi.Ink : AtlasUi.Paper, height: height);
        if (parent == _body) label.GetComponent<LayoutElement>().preferredHeight = -1;
    }

    private static Button ActionButton(Transform parent, string title, JArray actions, string type, Action callback)
    {
        var button = Tile(parent, title, callback, 14, 34);
        button.interactable = actions?.Values<string>().Contains(type) == true;
        return button;
    }

    private void Act(string type, string id, int value)
    {
        if (_pendingEdit != null || _sourceView?["snapshot"] is not JObject snapshot ||
            (_sourceView["actions"] as JArray)?.Values<string>().Contains(type) != true ||
            LssSheetActions.Create(type, id, value, snapshot) == null) return;
        var predicted = (JObject)snapshot.DeepClone();
        LssSheetActions.Preview(predicted, type, id, value);
        var changes = new JObject();
        foreach (var field in predicted.Properties())
            if (!JToken.DeepEquals(snapshot[field.Name], field.Value))
                changes[field.Name] = field.Value.DeepClone();
        var edit = new PendingEdit
        {
            Request = Guid.NewGuid().ToString("N"), Sheet = (string)_sourceView["sheetKey"],
            Token = (string)_sourceView["tokenId"], Changes = changes,
            Deadline = Time.unscaledTime + 20
        };
        _pendingEdit = edit;
        RefreshSheet(_sourceView);
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        if (NetworkManager.Singleton?.IsHost == true)
        {
            var session = DmPanelUI.Instance?.LssSession;
            if (session == null) edit.Result = "Команда LSS недоступна.";
            else session.SubmitAction(session.CharacterId, type, id, value, onResult: result => edit.Result = result);
            return;
        }
#endif
        LssPlayerNetwork.Instance?.Act($"{type}/{edit.Request}", id, value, edit.Sheet);
    }

    private void RefreshSheet(JObject view)
    {
        float position = _scroll.verticalNormalizedPosition;
        Render(view);
        LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)_body);
        _scroll.verticalNormalizedPosition = position;
    }

    private JObject ApplyPendingEdit(JObject view)
    {
        var edit = _pendingEdit;
        if (edit == null) return view;
        string result = edit.Result;
        if ((string)view["actionResult"]?["id"] == edit.Request)
            result = (string)view["actionResult"]["message"];
        if (result != null || Time.unscaledTime >= edit.Deadline)
        {
            _pendingEdit = null;
            if (result != "Сохранено в LSS" && result != "Без изменения")
                DiceUI.Instance?.ShowToolNotice(result ?? "LSS ещё не подтвердил изменение.", TableNoticeKind.Warning);
            return view;
        }
        var preview = (JObject)view.DeepClone();
        preview["actions"] = new JArray();
        if (edit.Matches(view))
            foreach (var field in edit.Changes.Properties())
                preview["snapshot"][field.Name] = field.Value.DeepClone();
        return preview;
    }
}
