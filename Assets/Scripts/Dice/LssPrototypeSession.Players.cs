#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

internal sealed partial class LssPrototypeSession
{
    private readonly Dictionary<string, string> _playerBindings = new();
    private readonly HashSet<string> _sharedRoomCode = new();
    private readonly Dictionary<string, (string Key, string Request, string Message)> _playerResults = new();

    internal void ShareRoomCode(ulong client)
    {
        if (!Host || !Connected || LssPlayerNetwork.Instance?.Profile(client) is not string profile) return;
        _sharedRoomCode.Add(profile);
        Status = "Код комнаты отправлен выбранному игроку.";
    }
    private string _linkEpoch = System.Guid.NewGuid().ToString("N");
    private readonly Dictionary<string, string> _linkKeys = new();
    private readonly Dictionary<string, string> _linkFeedback = new();
    private string LinkStamp => _linkEpoch + TableStamp;
    internal bool Invited(ulong client) => LssPlayerNetwork.Instance?.Profile(client) is string p && _sharedRoomCode.Contains(p);
    internal bool Owns(string character, ulong client) => _playerBindings.TryGetValue(character, out var owner)
        && LssPlayerNetwork.Instance?.Profile(client) == owner;
    internal string BoundId(string character) => _tokenBindings.TryGetValue(character, out string token) ? token : null;
    internal string CharacterName(string id) =>
        (_sheets.TryGetValue(id, out var sheet) ? (string)sheet["snapshot"]?["name"] : null)
        ?? (string)Characters?.FirstOrDefault(c => (string)c["characterId"] == id)?["name"] ?? "Без имени";

    // Per-binding handles prevent a delayed action from targeting a different sheet.
    private readonly Dictionary<string, string> _sheetKeys = new();
    private readonly Dictionary<string, string> _selectedSheets = new();

    private void GiveAccess(string character, string profile)
    {
        _playerBindings[character] = profile;
        _sheetKeys[character] = System.Guid.NewGuid().ToString("N");
        _selectedSheets[profile] = character;
        _linkFeedback.Remove(profile);
    }

    private void RemoveAccess(string character)
    {
        if (_playerBindings.Remove(character, out var profile) &&
            _selectedSheets.TryGetValue(profile, out var selected) && selected == character)
            _selectedSheets.Remove(profile);
        _sheetKeys.Remove(character);
        _playerResults.Remove(character);
    }

    private bool Eligible(ulong sender, string profile, TokenController token) =>
        Host && Connected && PlayerRegistry.Instance?.IsRegisteredPlayer(sender) == true &&
        LssPlayerNetwork.Instance?.Profile(sender) == profile && token != null && token.IsSpawned &&
        token.IsServer && !token.IsHidden && token.ControllerClientId == sender &&
        !string.IsNullOrEmpty(token.SceneId) && TokenController.FindSceneToken(token.SceneId) == token;

    // Expose only display names and session-local choices. An unclaimed sheet
    // is available on trust within this lobby, never by matching a typed name.
    private bool Available(string id, string profile)
    {
        if (string.IsNullOrEmpty(id)) return false;
        if (_playerBindings.TryGetValue(id, out var owner))
            return owner == profile && TokenController.FindSceneToken(BoundId(id)) == null;
        return !_tokenBindings.ContainsKey(id);
    }

    private bool Ambiguous(string id, string profile)
    {
        if (_playerBindings.ContainsKey(id)) return false;
        string name = CharacterName(id).Trim();
        return Characters.Any(c => (string)c["characterId"] is string other && other != id &&
            Available(other, profile) && string.Equals(name, CharacterName(other).Trim(), System.StringComparison.OrdinalIgnoreCase));
    }

    private void LinkPlayer(ulong sender, string profile, string field)
    {
        var parts = field.Split('|');
        if (parts.Length != 3 || parts[0] != LinkStamp || !ulong.TryParse(parts[1], out var objectId)) return;
        var network = Unity.Netcode.NetworkManager.Singleton;
        if (!network.SpawnManager.SpawnedObjects.TryGetValue(objectId, out var obj) ||
            !obj.TryGetComponent<TokenController>(out var token) || !Eligible(sender, profile, token) ||
            CharacterForToken(token.SceneId) != null)
        {
            _linkFeedback[profile] = "Выберите свой свободный токен.";
            return;
        }
        string character = _linkKeys.FirstOrDefault(pair => pair.Value == parts[2]).Key;
        if (!Available(character, profile) ||
            Characters?.Any(c => (string)c["characterId"] == character) != true || Ambiguous(character, profile))
        {
            _linkFeedback[profile] = "Персонаж уже занят или вышел из комнаты.";
            return;
        }
        ClearLabel(character);
        _initializedVisibility.Remove(character);
        _tokenBindings[character] = token.SceneId;
        GiveAccess(character, profile);
        _linkKeys.Remove(character);
        SyncTokens();
    }

    private JObject SetupView(ulong sender, string profile)
    {
        var choices = new JArray();
        if (Characters != null)
            foreach (var entry in Characters)
            {
                string id = (string)entry["characterId"];
                if (!Available(id, profile)) continue;
                if (!_linkKeys.TryGetValue(id, out string key))
                    _linkKeys[id] = key = System.Guid.NewGuid().ToString("N");
                choices.Add(new JObject { ["key"] = key, ["name"] = CharacterName(id), ["duplicate"] = Ambiguous(id, profile) });
            }
        var occupied = new JArray();
        foreach (var token in UnityEngine.Object.FindObjectsByType<TokenController>(UnityEngine.FindObjectsInactive.Exclude))
            if (token.IsSpawned && !token.IsHidden && token.ControllerClientId == sender && _tokenBindings.ContainsValue(token.SceneId))
                occupied.Add(token.SceneId);
        var setup = new JObject { ["linkStamp"] = LinkStamp, ["room"] = RoomName,
            ["choices"] = choices, ["occupied"] = occupied };
        if (_linkFeedback.TryGetValue(profile, out var feedback)) setup["feedback"] = feedback;
        return setup;
    }

    internal bool AssignPlayer(ulong client)
    {
        if (!Host || !Connected || Busy || TokenBinding == null) return false;
        string profile = LssPlayerNetwork.Instance?.Profile(client);
        var token = TokenController.FindSceneToken(TokenBinding);
        if (profile == null || !Eligible(client, profile, token) || HasPlayerBinding)
        {
            Status = "Выберите подтверждённого игрока, который управляет связанной фишкой.";
            return false;
        }
        GiveAccess(CharacterId, profile);
        Status = "Владелец листа подтверждён.";
        return true;
    }

    internal void RevokePlayer()
    {
        if (!Host || !Connected || Busy || CharacterId == null) return;
        RemoveAccess(CharacterId);
        Status = "Доступ игрока к листу снят.";
    }

    internal bool HasPlayerBinding => CharacterId != null && _playerBindings.ContainsKey(CharacterId);

    private bool HasAccess(ulong client, string profile, string character)
    {
        if (!Host || !Connected || string.IsNullOrEmpty(profile) || character == null ||
            !_playerBindings.TryGetValue(character, out var owner) || owner != profile ||
            !_tokenBindings.TryGetValue(character, out var tokenId) ||
            Characters?.Any(c => (string)c["characterId"] == character) != true) return false;
        return Eligible(client, profile, TokenController.FindSceneToken(tokenId));
    }

    private string ResolveSheet(ulong client, string profile, string key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        string character = _sheetKeys.FirstOrDefault(pair => pair.Value == key).Key;
        return HasAccess(client, profile, character) ? character : null;
    }

    internal string PlayerView(ulong sender, string profile)
    {
        var setup = SetupView(sender, profile);
        if (_sharedRoomCode.Contains(profile)) setup["roomCode"] = RoomCode;
        var links = new JArray();
        _selectedSheets.TryGetValue(profile, out var selected);
        string character = null;
        foreach (var pair in _sheetKeys)
        {
            if (!HasAccess(sender, profile, pair.Key)) continue;
            if (character == null || pair.Key == selected) character = pair.Key;
            links.Add(new JObject { ["key"] = pair.Value, ["name"] = CharacterName(pair.Key),
                ["tokenId"] = _tokenBindings[pair.Key] });
        }
        JObject view = setup;
        if (character != null)
        {
            _sheets.TryGetValue(character, out var sheet);
            bool outstanding = HasPending && _pending[_room].Character == character;
            view = LssSheetView.Project(sheet, !Busy && !HasPending && HasCommandScope,
                outstanding ? "Ожидаем подтверждение LSS." : sheet == null ? "Токен привязан. Ждём данные листа LSS…" : null);
            view["tokenId"] = _tokenBindings[character];
            view["sheetKey"] = _sheetKeys[character];
            view["setup"] = setup;
            view["sceneId"] = TableStamp;
            if (_spellMessages.TryGetValue(character, out var message)) view["spellStatus"] = message;
        }
        view["links"] = links;
        if (character != null && _playerResults.TryGetValue(character, out var result) &&
            (string)view["sheetKey"] == result.Key)
            view["actionResult"] = new JObject { ["id"] = result.Request, ["message"] = result.Message };
        return view.ToString(Formatting.None);
    }

    internal JArray LinkedCharacters()
    {
        var links = new JArray();
        foreach (var pair in _tokenBindings)
            if (Characters?.Any(c => (string)c["characterId"] == pair.Key) == true)
                links.Add(new JObject { ["tokenId"] = pair.Value, ["name"] = CharacterName(pair.Key), ["key"] = pair.Key });
        return links;
    }

    internal void AcceptPlayerIntent(ulong sender, string profile, string type, string field, int value)
    {
        if (!Host || !Connected || PlayerRegistry.Instance?.IsRegisteredPlayer(sender) != true) return;
        if (type == "link.bind") { LinkPlayer(sender, profile, field); return; }
        int separator = field.IndexOf('|');
        if (separator != 32) return;
        string key = field.Substring(0, separator);
        string character = ResolveSheet(sender, profile, key);
        if (character == null) return;
        if (type == "sheet.select") { _selectedSheets[profile] = character; return; }
        field = field.Substring(separator + 1);
        int dragId = 0;
        int suffix = type.IndexOf('/');
        if (suffix > 0 && (type.StartsWith("check.", System.StringComparison.Ordinal) ||
            type.StartsWith("weapon.", System.StringComparison.Ordinal)))
        {
            if (!int.TryParse(type.Substring(suffix + 1), out dragId) || dragId <= 0) return;
            type = type.Substring(0, suffix);
        }
        if (type is "weapon.attack" or "weapon.damage")
        {
            RollWeapon(character, field, type == "weapon.damage", sender, value, dragId);
            return;
        }
        if (type is "check.ability" or "check.save" or "check.skill" or "check.initiative")
        {
            RollCheck(character, type.Substring(6), field, sender, value, dragId);
            return;
        }
        string request = null;
        if (suffix > 0)
        {
            request = type.Substring(suffix + 1);
            if (!System.Guid.TryParseExact(request, "N", out _)) return;
            type = type.Substring(0, suffix);
        }
        if (!LssSheetActions.IsSupported(type)) return;
        if (request != null && _playerResults.TryGetValue(character, out var last) && last.Key == key && last.Request == request)
            return;
        SubmitAction(character, type, field, value, () => ResolveSheet(sender, profile, key) == character,
            result =>
            {
                if (request != null && _sheetKeys.TryGetValue(character, out string current) && current == key)
                    _playerResults[character] = (key, request, result);
            });
    }
}
#endif
