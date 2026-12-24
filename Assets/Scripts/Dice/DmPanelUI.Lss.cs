#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.UI;

public partial class DmPanelUI
{
    private LssPrototypeSession _lss;
    internal LssPrototypeSession LssSession => _lss;
    private Transform _lssStart, _lssLive, _lssList, _lssSpellControls;
    private InputField _lssNewRoomName;
    private Button _lssCreateRoom, _lssCancel;
    private Text _lssStatus, _lssRollJournal;
    private string _lssSpellSignature, _lssSignature, _expandedCharacter;
    private int _lssSection;
    private bool _lssShowCode;
    private float _lssRefresh;

    private void BuildLssPage(Transform content)
    {
        _lss = gameObject.AddComponent<LssPrototypeSession>();
        _lssStatus = AtlasUi.Paragraph(content, "");
        _lssStatus.color = AtlasUi.Muted;
        _lssStart = AtlasUi.Column(content, "Connect", 0);
        AtlasUi.Text(_lssStart, "Новая комната", 20, title: true);
        var create = AtlasUi.Row(_lssStart, "New room", 42);
        _lssNewRoomName = AtlasUi.Input(create, "", "Название комнаты", height: 42);
        _lssNewRoomName.characterLimit = 128;
        _lssCreateRoom = AtlasUi.Button(create, "Создать новую", () => _lss.CreateRoom(_lssNewRoomName.text), true);
        AtlasUi.Width(_lssCreateRoom, 180);
        AtlasUi.Paragraph(_lssStart, "Подтвердите доступ в браузере. Затем пригласите игроков по коду LSS.");
        _lssCancel = AtlasUi.Button(content, "Отменить подключение", _lss.Disconnect);
        _lssList = AtlasUi.Column(_lssStart, "Saved rooms", 0);
        _lssLive = AtlasUi.Column(content, "Connected", 0, 9);
        _lssSpellControls = AtlasUi.Column(content, "Pending LSS spells", 0, 6);
    }

    private static void ClearLssRows(Transform root)
    {
        foreach (Transform child in root) { child.gameObject.SetActive(false); Destroy(child.gameObject); }
    }

    private static string PlayerName(ulong id) => PlayerColors.GetNickname(id) ?? $"Игрок {id}";
    private void RefreshLssPage()
    {
        if (_lss == null || Time.unscaledTime < _lssRefresh) return;
        _lssRefresh = Time.unscaledTime + .25f;
        bool connected = _lss.Connected;
        if (_page != 9) return;
        bool ready = !_lss.Busy && !_lss.HasPending;
        bool canConnect = _lss.CanConnect && !_lss.Busy;
        _lssStart.gameObject.SetActive(!connected && !_lss.Busy);
        _lssCancel.gameObject.SetActive(!connected && _lss.Busy);
        _lssLive.gameObject.SetActive(connected);
        _lssCreateRoom.interactable = canConnect && !string.IsNullOrWhiteSpace(_lssNewRoomName.text);
        _lssStatus.text = !connected && !_lss.Busy && !_lss.CanConnect ? _lss.ConnectHint : _lss.Status;
        _lssStatus.gameObject.SetActive(_lssStatus.text != "Подключите LSS." && _lssStatus.text != "Снимок актуален.");
        RefreshLssSpell();
        if (!connected)
        {
            _lssShowCode = false;
            _lssSection = 0;
            _expandedCharacter = null;
            string saved = "rooms|" + canConnect + string.Join("|", _lss.SavedRooms.Select(r => r.ExternalId));
            if (saved == _lssSignature) return;
            _lssSignature = saved;
            ClearLssRows(_lssList);
            if (_lss.SavedRooms.Count > 0) AtlasUi.Text(_lssList, "Недавние комнаты", 20, title: true, height: 40);
            foreach (var room in _lss.SavedRooms)
            {
                var row = AtlasUi.Row(_lssList, "Room");
                string suffix = _lss.SavedRooms.Count(r => r.Name == room.Name) > 1
                    ? "   ·   " + room.ExternalId.Substring(0, Mathf.Min(6, room.ExternalId.Length)) : "";
                AtlasUi.Text(row, room.Name + suffix, height: 40);
                var join = AtlasUi.Button(row, "Подключиться", () => _lss.ConnectSavedRoom(room));
                AtlasUi.Width(join, 180);
                join.interactable = canConnect;
            }
            return;
        }

        var players = LssPlayerNetwork.Instance?.VerifiedPlayers.OrderBy(id => id).ToArray() ?? new ulong[0];
        var ids = _lss.Characters?.Select(c => (string)c["characterId"]).Where(id => !string.IsNullOrEmpty(id)).ToArray() ?? new string[0];
        var tokens = FindObjectsByType<TokenController>(FindObjectsInactive.Exclude)
            .Where(t => t.IsSpawned && t.IsServer).OrderBy(t => t.TokenName).ThenBy(t => t.NetworkObjectId).ToArray();
        string signature = Newtonsoft.Json.JsonConvert.SerializeObject(new {
            _lss.RoomName, _lss.RoomCode, _lssShowCode, _lssSection, _expandedCharacter, _lss.CharacterId,
            _lss.Busy, _lss.HasPending, _lss.AcceptingRolls, _lss.LastCommand, _lss.ReadAt, _lss.EventStatus,
            players = players.Select(p => new { p, name = PlayerName(p), sent = _lss.Invited(p) }),
            characters = ids.Select(id => new { id, name = _lss.CharacterName(id), token = _lss.BoundId(id) }),
            tokens = tokens.Select(t => new { t.NetworkObjectId, t.TokenName, t.ControllerClientId, t.IsHidden }),
            _lss.HasPlayerBinding, _lss.TokenBinding
        });
        if (_lssRollJournal != null) _lssRollJournal.text = _lss.RollStatus + "\n" + _lss.Journal;
        if (_lssSignature == signature) return;
        _lssSignature = signature;
        ClearLssRows(_lssLive);
        var header = AtlasUi.Row(_lssLive, "Room", 40);
        AtlasUi.Text(header, _lss.RoomName ?? "Комната", 21, AtlasUi.Forest, true, 40);
        var refresh = AtlasUi.Button(header, "Обновить список", _lss.RefreshRoster);
        AtlasUi.Width(refresh, 166);
        refresh.interactable = ready;
        AtlasUi.Width(AtlasUi.Button(header, "Отключиться", () => { _lssShowCode = false; _lss.Disconnect(); }), 146);

        var nav = AtlasUi.Row(_lssLive, "Sections", 40);
        string[] labels = { "Персонажи", "Пригласить игроков", "Броски и журнал" };
        for (int i = 0; i < labels.Length; i++)
        {
            int index = i;
            AtlasUi.Button(nav, labels[i], () => { _lssSection = index; _lssRefresh = 0; }, _lssSection == i);
        }
        if (_lss.HasPending) AtlasUi.Button(_lssLive, "Проверить отправленную команду", _lss.ReadSheet, true).interactable = !_lss.Busy;
        if (_lssSection == 2)
        {
            AtlasUi.Button(_lssLive, _lss.AcceptingRolls ? "Отключить броски листа" : "Принимать броски листа", _lss.ToggleRollExecutor, !_lss.AcceptingRolls);
            AtlasUi.Paragraph(_lssLive, "В LSS откройте Портрет → Комната → Управление бросками и выберите Dicebound.");
            _lssRollJournal = AtlasUi.Paragraph(_lssLive, _lss.RollStatus + "\n" + _lss.Journal);
            return;
        }
        if (_lssSection == 0 && ids.Length == 0)
        {
            AtlasUi.Paragraph(_lssLive, "Здесь появятся листы после входа игроков в комнату LSS.");
        }
        if (_lssSection == 1 || ids.Length == 0)
        {
            AtlasUi.Paragraph(_lssLive, "Назначьте игроку токен в разделе «Токены» кнопкой «Кому». Передайте код. Игрок откроет «Мой персонаж», войдёт в комнату LSS и выберет свой токен и свободного персонажа. Привязка сработает сразу.");
            var code = AtlasUi.Row(_lssLive, "Code");
            AtlasUi.Text(code, "Код   " + (_lssShowCode ? _lss.RoomCode : "••••••"), 18);
            AtlasUi.Button(code, _lssShowCode ? "Скрыть" : "Показать", () => _lssShowCode = !_lssShowCode);
            Button copy = null;
            copy = AtlasUi.Button(code, "Копировать код", () => {
                GUIUtility.systemCopyBuffer = _lss.RoomCode;
                copy.GetComponentInChildren<Text>().text = "Скопировано";
            });
            if (players.Length == 0) AtlasUi.Paragraph(_lssLive, "Здесь появятся подключившиеся игроки Dicebound.");
            foreach (var client in players)
            {
                var row = AtlasUi.Row(_lssLive, "Invite");
                AtlasUi.Text(row, PlayerName(client));
                if (_lss.Invited(client)) AtlasUi.Text(row, "Код передан", 16, AtlasUi.Action);
                else AtlasUi.Width(AtlasUi.Button(row, "Передать код", () => _lss.ShareRoomCode(client), true), 172);
            }
            return;
        }
        AtlasUi.Paragraph(_lssLive, "Игроки сами выбирают свободный лист в «Мой персонаж». Здесь можно назначить или отвязать лист. Имя, ХП и КД видны всем.");
        foreach (string id in ids)
            CharacterRow(id, tokens, players, ready);
        if (!string.IsNullOrEmpty(_lss.LastCommand)) AtlasUi.Paragraph(_lssLive, _lss.LastCommand);
        if (!string.IsNullOrEmpty(_lss.EventStatus)) AtlasUi.Paragraph(_lssLive, _lss.EventStatus).color = AtlasUi.Muted;
    }


    private void CharacterRow(string id, TokenController[] tokens, ulong[] players, bool ready)
    {
        string bound = _lss.BoundId(id);
        var token = tokens.FirstOrDefault(t => t.SceneId == bound);
        string label = _lss.CharacterName(id);
        if (_lss.Characters.Count(c => _lss.CharacterName((string)c["characterId"]) == label) > 1)
            label += "  ·  " + id.Substring(0, Mathf.Min(6, id.Length));
        var row = AtlasUi.Row(_lssLive, "Character", 44);
        bool expanded = _expandedCharacter == id && _lss.CharacterId == id;
        var choose = AtlasUi.Button(row, label, () =>
        {
            _expandedCharacter = expanded ? null : id;
            if (!expanded) _lss.Select(id);
        }, expanded, 44);
        choose.interactable = ready;
        AtlasUi.Text(row, bound == null ? "Без токена" : token == null ? "Токен вне карты" :
            token.TokenName + (_lss.Owns(id, token.ControllerClientId) ? "  ·  " + PlayerName(token.ControllerClientId) : ""), 16, height: 44);
        if (!expanded) return;
        var card = AtlasUi.Column(_lssLive, "Manage", 10);
        card.gameObject.AddComponent<Image>().color = AtlasUi.Raised;
        if (_lss.Sheet?["snapshot"] is JObject snapshot)
        {
            AtlasUi.Paragraph(card, $"HP {LssPrototypeSession.Hp(snapshot["hp"])}    ·    КД {LssPrototypeSession.Value(snapshot["ac"])}    ·    {LssPrototypeSession.Value(snapshot["class"])}");
        }
        var buttons = AtlasUi.Row(card, "Sheet actions");
        AtlasUi.Button(buttons, "Открыть лист", () => CharacterSheetUI.Instance?.ToggleSheet(), true).interactable = ready;
        AtlasUi.Button(buttons, "Обновить лист", _lss.ReadSheet).interactable = ready;
        if (bound != null)
            AtlasUi.Button(buttons, "Отвязать токен", () => { if (_lss.CharacterId == id) _lss.UnbindToken(); }).interactable = ready;
        if (_lss.HasPlayerBinding)
        {
            AtlasUi.Paragraph(card, token != null && _lss.Owns(id, token.ControllerClientId) && !token.IsHidden
                ? "Лист доступен игроку " + PlayerName(token.ControllerClientId)
                : "Владелец сохранён. Лист доступен только при управлении связанным видимым токеном.");
            AtlasUi.Button(card, "Снять доступ игрока", () => { if (_lss.CharacterId == id) _lss.RevokePlayer(); }).interactable = ready;
        }
        else if (token != null && !token.IsHidden && players.Contains(token.ControllerClientId))
        {
            ulong owner = token.ControllerClientId;
            AtlasUi.Button(card, "Дать доступ к листу  ·  " + PlayerName(owner), () => { if (_lss.CharacterId == id) _lss.AssignPlayer(owner); }).interactable = ready;
        }
        if (bound != null) { AtlasUi.Paragraph(card, "Отвязка токена также снимет доступ игрока."); return; }
        AtlasUi.Paragraph(card, "Выберите свободный токен. Затем при необходимости дайте его владельцу доступ к листу.");
        var free = tokens.Where(t => _lss.CharacterForToken(t.SceneId) == null).ToArray();
        if (free.Length == 0) AtlasUi.Paragraph(card, "Нет свободных токенов. Добавьте токен на карту.");
        foreach (var candidate in free)
        {
            string owner = players.Contains(candidate.ControllerClientId) ? PlayerName(candidate.ControllerClientId) : "без игрока";
            AtlasUi.Button(card, "Привязать   /   " + candidate.TokenName + "   ·   " + owner +
                (candidate.IsHidden ? "   ·   скрыт" : ""), () => { if (_lss.CharacterId == id) _lss.BindToken(candidate); }).interactable = ready;
        }
    }

    private void RefreshLssSpell()
    {
        var cast = _lss.Spell;
        string signature = cast == null ? "" : cast.Name + "|" + cast.Level + "|" + cast.Rolling + "|" + cast.Total +
            "|" + _lss.Busy + "|" + string.Join("|", cast.Targets.Select(target => target.TokenId + ":" + target.Result));
        if (_lssSpellSignature == signature) return;
        _lssSpellSignature = signature;
        foreach (Transform child in _lssSpellControls) { child.gameObject.SetActive(false); Destroy(child.gameObject); }
        if (cast == null) return;
        var title = AtlasUi.Text(_lssSpellControls,
            $"{cast.Name} · уровень {cast.Level} · {cast.Rule.Formula(cast.Level)} · спасбросок {cast.Rule.Save}" + (cast.SaveDc.HasValue ? $" КС {cast.SaveDc}" : "") + (string.IsNullOrEmpty(cast.Template) ? "" : " · ручной шаблон " + cast.Template),
            18, title: true, height: 42);
        title.supportRichText = false;
        var controls = AtlasUi.Row(_lssSpellControls, "Spell controls", 38, 6);
        if (!cast.Total.HasValue)
        {
            var roll = AtlasUi.Button(controls, cast.Rolling ? "Бросаем кубики…" : "Подтвердить и бросить", _lss.RollSpell);
            roll.interactable = !cast.Rolling;
        }
        AtlasUi.Button(controls, cast.Total.HasValue ? "Завершить" : "Отменить", _lss.CloseSpell)
            .interactable = !cast.Rolling && !cast.Targets.Any(target => target.Result == "Ожидаем квитанцию LSS");
        foreach (var target in cast.Targets)
        {
            var row = AtlasUi.Row(_lssSpellControls, "Spell target", 42, 6);
            AtlasUi.Text(row, target.Name + (target.Result == null ? "" : " · " + target.Result),
                16, height: 42).supportRichText = false;
            if (!cast.Total.HasValue || target.Result != null) continue;
            var amount = AtlasUi.Input(row, "Урон", height: 36);
            amount.text = cast.Total.ToString();
            AtlasUi.Width(AtlasUi.Button(row, "Половина", () => amount.text = (cast.Total.Value / 2).ToString()), 100);
            AtlasUi.Width(AtlasUi.Button(row, "Применить", () =>
            {
                if (int.TryParse(amount.text, out int damage)) _lss.ApplySpellDamage(target, damage);
            }), 110);
        }
    }
}
#endif
