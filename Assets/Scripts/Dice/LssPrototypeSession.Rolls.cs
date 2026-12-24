#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEngine;

internal sealed partial class LssPrototypeSession
{
    private static readonly Regex RollRequestId = new(@"\A[A-Za-z0-9_-]{1,128}\z", RegexOptions.CultureInvariant);
    private readonly string _rollExecutor = Guid.NewGuid().ToString("N");
    private readonly Queue<string> _journal = new();
    private readonly HashSet<string> _seenJournalIds = new();
    private readonly Queue<string> _journalIds = new();
    private readonly HashSet<string> _postingRolls = new();
    private JObject _externalRolls = new();
    private CancellationTokenSource _roomWork;
    private string _lastEventId;
    private bool _acceptRolls;
    private bool _executorReady;

    internal string RollStatus { get; private set; }
    internal string Journal => string.Join("\n", _journal.Reverse());
    internal bool AcceptingRolls => _acceptRolls;

    internal void ToggleRollExecutor()
    {
        if (!Host || !Connected || !HasCommandScope) return;
        _acceptRolls = !_acceptRolls;
        _executorReady = false;
        RollStatus = _acceptRolls ? "Подключаем исполнение бросков…" : "Исполнение бросков листа выключено.";
        StopEvents();
        StartEvents();
    }

    private void StartRoomWork()
    {
        _externalRolls = _credentials.LoadRolls() ?? new JObject();
        var expired = _externalRolls.Properties()
            .Where(item => !DateTimeOffset.TryParse((string)item.Value["expiresAt"], out var until) || until < DateTimeOffset.UtcNow)
            .ToArray();
        foreach (var item in expired) item.Remove();
        _roomWork = new CancellationTokenSource();
    }

    private void StopRoomWork()
    {
        _roomWork?.Cancel();
        _roomWork?.Dispose();
        _roomWork = null;
        _acceptRolls = _executorReady = false;
        _lastEventId = RollStatus = null;
        _externalRolls = new JObject();
        _postingRolls.Clear();
        _journal.Clear();
        _journalIds.Clear();
        _seenJournalIds.Clear();
    }

    private void HandleRollEvent(string type, JObject payload, string eventId)
    {
        if (!string.IsNullOrEmpty(eventId)) _lastEventId = eventId;
        switch (type)
        {
            case "roll.executor":
                _executorReady = _acceptRolls && (bool?)payload["enabled"] == true;
                RollStatus = _executorReady ? "Dicebound готов выполнять броски листа."
                    : "В комнате уже выбран другой исполнитель бросков.";
                break;
            case "roll.request":
                if (_executorReady) HandleExternalRoll(payload);
                break;
            case "roll":
                var roll = payload["roll"];
                AddJournal((string)payload["id"] ?? eventId, (string)payload["originRequestId"],
                    $"{NameFor((string)payload["characterId"])} · {RollSummary(roll)}");
                break;
            case "spell.cast":
                var spell = payload["spell"];
                var rolls = payload["rolls"] as JArray;
                string result = rolls?.Count > 0 ? " · " + string.Join(" / ", rolls.Select(RollSummary)) : "";
                AddJournal((string)payload["id"] ?? eventId, null,
                    $"{NameFor((string)payload["characterId"])} · {Value(spell?["name"])}{result}");
                break;
        }
    }

    private string NameFor(string character) => (string)Characters?.FirstOrDefault(entry =>
        (string)entry["characterId"] == character)?["name"] ?? "Персонаж";

    private static string RollSummary(JToken roll) =>
        $"{Value(roll?["record"]?["notation"])} = {Value(roll?["record"]?["total"])}";

    private void AddJournal(string eventId, string requestId, string line)
    {
        if ((eventId != null && _seenJournalIds.Contains(eventId)) ||
            (requestId != null && _seenJournalIds.Contains(requestId))) return;
        foreach (string id in new[] { eventId, requestId })
        {
            if (string.IsNullOrEmpty(id) || !_seenJournalIds.Add(id)) continue;
            _journalIds.Enqueue(id);
        }
        while (_journalIds.Count > 128) _seenJournalIds.Remove(_journalIds.Dequeue());
        _journal.Enqueue(line);
        while (_journal.Count > 12) _journal.Dequeue();
    }

    private void HandleExternalRoll(JObject request)
    {
        string id = (string)request["requestId"];
        string character = (string)request["characterId"];
        if (id == null || !RollRequestId.IsMatch(id) || character == null ||
            Characters?.Any(entry => (string)entry["characterId"] == character) != true ||
            !DateTimeOffset.TryParse((string)request["expiresAt"], out var until) || until <= DateTimeOffset.UtcNow)
            return;
        if (_externalRolls[id] is JObject remembered)
        {
            if ((string)remembered["character"] == character && remembered["faces"] is JArray)
                _ = PostExternalRoll(id, remembered, until);
            return;
        }

        string formula = (string)request["formula"];
        if (!LssDiceExpression.TryParse(formula, (string)request["intent"], out var expression))
        {
            RollStatus = "Формула листа не поддерживается физическими кубиками.";
            return;
        }

        var cached = new JObject { ["character"] = character, ["expiresAt"] = until.ToString("O") };
        foreach (var old in _externalRolls.Properties().Where(item =>
            DateTimeOffset.TryParse((string)item.Value["expiresAt"], out var expiry) && expiry <= DateTimeOffset.UtcNow).ToArray())
            old.Remove();
        if (_externalRolls.Count >= 128)
        {
            RollStatus = "Слишком много незавершённых запросов на бросок.";
            return;
        }
        _externalRolls[id] = cached;
        if (!SaveRolls()) { _externalRolls.Remove(id); return; }

        var lifetime = _roomWork.Token;
        ulong player = ExternalThrower(character);
        if (NetworkDiceManager.Instance?.RollLssDice(expression.Dice, player, until,
            () => !lifetime.IsCancellationRequested && _acceptRolls && ExternalThrower(character) == player, faces =>
            {
                if (lifetime.IsCancellationRequested) return;
                if (faces == null)
                {
                    RollStatus = "Бросок отменён или время истекло.";
                    return;
                }
                cached["faces"] = new JArray(faces);
                if (SaveRolls()) _ = PostExternalRoll(id, cached, until);
            }) != true)
        {
            _externalRolls.Remove(id);
            SaveRolls();
            RollStatus = "Стол занят. Повторите бросок из листа.";
        }
    }

    private bool SaveRolls()
    {
        try { _credentials.SaveRolls(_externalRolls); return true; }
        catch (Exception error) when (error is System.IO.IOException || error is UnauthorizedAccessException || error is LssException)
        {
            RollStatus = "Не удалось сохранить результат броска LSS.";
            return false;
        }
    }

    private async Task PostExternalRoll(string id, JObject remembered, DateTimeOffset until)
    {
        if (_roomWork == null || !_postingRolls.Add(id)) return;
        var lifetime = _roomWork.Token;
        string character = (string)remembered["character"];
        string route = Route(character) + "/commands";
        var body = new JObject { ["requestId"] = id, ["action"] = new JObject
        {
            ["type"] = "dice.result.record", ["rollRequestId"] = id, ["faces"] = remembered["faces"].DeepClone()
        }};
        try
        {
            var wait = until - DateTimeOffset.UtcNow;
            if (wait <= TimeSpan.Zero) return;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            timeout.CancelAfter(wait);
            var receipt = await LssCharacterApi.RoomRequest(_room, _access, route, body, timeout.Token);
            if (!lifetime.IsCancellationRequested)
                RollStatus = (string)receipt["phase"] == "rejected" ? "LSS отклонил грани броска." : "Грани отправлены в LSS.";
        }
        catch (Exception)
        {
            if (!lifetime.IsCancellationRequested)
                RollStatus = "LSS не подтвердил бросок. Грани сохранены для повторного запроса.";
        }
        finally { if (!lifetime.IsCancellationRequested) _postingRolls.Remove(id); }
    }

    private ulong ExternalThrower(string character)
    {
        if (_tokenBindings.TryGetValue(character, out string tokenId) &&
            TokenController.FindSceneToken(tokenId) is TokenController token &&
            Owns(character, token.ControllerClientId)) return token.ControllerClientId;
        return Unity.Netcode.NetworkManager.ServerClientId;
    }

    internal void RollCheck(string character, string type, string id, ulong player = 0, int mode = 0, int dragId = 0)
    {
        if (character == null || string.IsNullOrEmpty(id) || id.Length > 128 ||
            !_sheets.TryGetValue(character, out var sheet) || (string)sheet["freshness"] != "current") return;
        var snapshot = sheet["snapshot"] as JObject;
        if (type == "initiative" && int.TryParse((string)snapshot?["initiative"], out int initiative) && initiative is >= -999 and <= 999)
        {
            RollCharacterDice(character, $"1d20{initiative:+0;-0;+0}", "Инициатива", player: player, mode: mode);
            return;
        }
        JObject entry = type switch
        {
            "ability" => (snapshot?["attributes"] as JObject)?[id] as JObject,
            "save" => (snapshot?["saves"] as JObject)?[id] as JObject,
            "skill" => (snapshot?["skills"] as JArray)?.OfType<JObject>().FirstOrDefault(item => (string)item["id"] == id),
            _ => null
        };
        if (entry == null || !int.TryParse((string)entry["modifier"], out int modifier) ||
            modifier < -999 || modifier > 999) return;
        RollCharacterDice(character, "1d20" + (modifier >= 0 ? "+" : "") + modifier, (type == "save" ? "Спасбросок · " : "Проверка · ") +
            ((string)entry["label"] ?? id), player: player, mode: mode, dragId: dragId);
    }

    internal void RollWeapon(string character, string id, bool damage, ulong player = 0, int mode = 0, int dragId = 0)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 128 || character == null ||
            !_sheets.TryGetValue(character, out var sheet) || (string)sheet["freshness"] != "current" ||
            !(sheet["snapshot"]?["catalog"]?["attacks"] is JArray catalog)) return;
        var weapon = catalog.OfType<JObject>().FirstOrDefault(item => (string)item["id"] == id);
        if (weapon == null) return;
        string formula = LssDiceExpression.WeaponFormula(weapon, damage);
        if (!LssDiceExpression.TryParse(formula, "normal", out _))
        {
            RollStatus = "У оружия нет поддерживаемой формулы броска.";
            return;
        }
        RollCharacterDice(character, formula, (damage ? "Урон · " : "Атака · ") + Value(weapon["name"]),
            player: player, mode: damage ? 0 : mode, dragId: dragId);
    }

    internal void RollCharacterDice(string character, string formula, string title, Action<JObject> finished = null, ulong player = 0, int mode = 0, int dragId = 0)
    {
        if (!Host || !Connected || _roomWork == null ||
            Characters?.Any(entry => (string)entry["characterId"] == character) != true ||
            !LssDiceExpression.TryParse(formula, LssDiceExpression.RollIntent(mode), out var expression)) { finished?.Invoke(null); return; }
        var lifetime = _roomWork.Token;
        if (NetworkDiceManager.Instance?.RollLssDice(expression.Dice, player,
            DateTimeOffset.UtcNow.AddSeconds(25), () => !lifetime.IsCancellationRequested && (player == 0 ||
                (LssPlayerNetwork.Instance?.Profile(player) is string profile && HasAccess(player, profile, character))), faces =>
            {
                if (lifetime.IsCancellationRequested) return;
                var record = expression.Record(faces);
                if (record == null) { RollStatus = "Бросок не завершён."; finished?.Invoke(null); return; }
                var roll = new JObject { ["record"] = record, ["display"] = new JObject { ["title"] = title } };
                string id = Guid.NewGuid().ToString();
                AddJournal(null, id, $"{NameFor(character)} · {title} · {RollSummary(roll)}");
                string intent = mode == 1 ? " · преимущество" : mode == -1 ? " · помеха" : "";
                GameNetworkManager.Instance?.Chat?.PublishRoll(player,
                    $"{NameFor(character)} · {title}{intent}\n{RollSummary(roll)}   [{string.Join(", ", faces)}]");
                if (HasCommandScope) _ = RecordLocalRoll(character, id, roll, lifetime);
                finished?.Invoke(record);
            }, dragId: dragId) != true)
        {
            RollStatus = "Физические кубики заняты.";
            finished?.Invoke(null);
        }
    }

    private async Task RecordLocalRoll(string character, string id, JObject roll, CancellationToken token)
    {
        var body = new JObject
        {
            ["requestId"] = id,
            ["action"] = new JObject { ["type"] = "dice.result.record", ["result"] = roll }
        };
        try
        {
            var receipt = await LssCharacterApi.RoomRequest(_room, _access, Route(character) + "/commands", body, token);
            token.ThrowIfCancellationRequested();
            RollStatus = (string)receipt["phase"] == "rejected" ? "LSS отклонил запись броска." : "Бросок отправлен в Хронику.";
        }
        catch (Exception) { if (!token.IsCancellationRequested) RollStatus = "Бросок сохранён на столе. LSS запись не подтвердил."; }
    }
}
#endif
