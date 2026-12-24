#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

internal sealed partial class LssPrototypeSession
{
    private readonly Dictionary<string, string> _tokenBindings = new();
    private readonly Dictionary<string, (TokenController Token, JObject Sheet)> _lastAppliedTokenSheets = new();
    private readonly Dictionary<string, PortraitSync> _portraits = new();
    // A later sheet refresh must respect visibility changes made by the GM.
    private readonly Dictionary<string, (TokenController Token, bool Health, bool Armor)> _initializedVisibility = new();
    private float _nextTokenSync;
    private readonly Dictionary<string, float> _nextRead = new();

    private sealed class PortraitSync
    {
        internal TokenController Token;
        internal string Source;
        internal bool InFlight, Complete;
        internal float RetryAfter;
    }

    private void ClearLabel(string id)
    {
        if (_lastAppliedTokenSheets.Remove(id, out var previous) && previous.Token != null)
            previous.Token.ServerSetLssLabel(null);
        _nextRead.Remove(id);
    }

    private void ClearLabels()
    {
        foreach (var id in _lastAppliedTokenSheets.Keys.ToArray()) ClearLabel(id);
        _nextRead.Clear();
        _initializedVisibility.Clear();
        _portraits.Clear();
    }

    internal string TokenBinding => CharacterId != null && _tokenBindings.TryGetValue(CharacterId, out var token)
        ? token : null;

    internal string CharacterForToken(string token) => _tokenBindings.FirstOrDefault(pair => pair.Value == token).Key;

    internal JObject MasterLinkView()
    {
        var choices = new JArray();
        if (Characters != null)
            foreach (var entry in Characters)
            {
                string id = (string)entry["characterId"];
                if (!string.IsNullOrEmpty(id) && !_tokenBindings.ContainsKey(id))
                    choices.Add(new JObject { ["key"] = id, ["name"] = CharacterName(id) });
            }
        return new JObject { ["linkStamp"] = LinkStamp, ["room"] = RoomName, ["master"] = true,
            ["choices"] = choices, ["occupied"] = new JArray(_tokenBindings.Values), ["busy"] = Busy || HasPending };
    }

    internal bool BindToken(TokenController token) => BindToken(token, CharacterId, LinkStamp);

    internal bool BindToken(TokenController token, string character, string stamp)
    {
        if (!Host || !Connected || Busy || HasPending || stamp != LinkStamp || token == null ||
            !token.IsSpawned || !token.IsServer || string.IsNullOrEmpty(token.SceneId) || character == null ||
            Characters?.Any(c => (string)c["characterId"] == character) != true ||
            _tokenBindings.ContainsKey(character) || CharacterForToken(token.SceneId) != null) return false;

        _tokenBindings.Add(character, token.SceneId);
        _linkKeys.Remove(character);
        SyncTokens();
        return true;
    }

    internal void UnbindToken()
    {
        if (!Host || !Connected || Busy || TokenBinding == null) return;
        ClearLabel(CharacterId);
        _initializedVisibility.Remove(CharacterId);
        _portraits.Remove(CharacterId);
        _tokenBindings.Remove(CharacterId);
        _linkKeys.Remove(CharacterId);
        RemoveAccess(CharacterId);
    }

    private void SyncTokens()
    {
        foreach (var binding in _tokenBindings)
        {
            string id = binding.Key;
            var token = TokenController.FindSceneToken(binding.Value);
            if (token == null || !token.IsSpawned || !token.IsServer ||
                Characters?.Any(c => (string)c["characterId"] == id) != true)
            {
                ClearLabel(id);
                _portraits.Remove(id);
                continue;
            }
            if (!_sheets.TryGetValue(id, out var sheet) || (string)sheet["freshness"] != "current" ||
                !(sheet["snapshot"] is JObject snapshot))
            {
                if (_lastAppliedTokenSheets.ContainsKey(id)) ClearLabel(id);
                if (!Busy && !HasPending && (!_nextRead.TryGetValue(id, out float retry) || Time.unscaledTime >= retry))
                {
                    _nextRead[id] = Time.unscaledTime + 15;
                    Run("Загружаем связанный лист…", async cancellation =>
                    {
                        var result = await Request(Route(id), cancellation);
                        cancellation.ThrowIfCancellationRequested();
                        StoreSheet(result, updateStatus: id == CharacterId);
                    });
                }
                continue;
            }
            SyncPortrait(id, token, (string)snapshot["avatar"]);
            bool first = !_lastAppliedTokenSheets.TryGetValue(id, out var previous) || previous.Token != token;
            if (!first && ReferenceEquals(previous.Sheet, sheet)) continue;
            if (first) ClearLabel(id);

            var data = token.CaptureMasterData();
            bool changed = ApplySnapshot(snapshot, data, out bool hp, out bool armor);
            if (!_initializedVisibility.TryGetValue(id, out var seen) || seen.Token != token)
                seen = (token, false, false);
            if (!seen.Health && hp && data.hideHp) { data.hideHp = false; changed = true; }
            if (!seen.Armor && armor && data.hideArmorClass) { data.hideArmorClass = false; changed = true; }
            _initializedVisibility[id] = (token, seen.Health || hp, seen.Armor || armor);
            if (changed) token.ServerApplyMasterData(data);
            token.ServerSetLssLabel(CharacterName(id), hp, armor);
            _lastAppliedTokenSheets[binding.Key] = (token, sheet);
        }
    }

    private void SyncPortrait(string character, TokenController token, string source)
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            _portraits.Remove(character);
            return;
        }
        if (!_portraits.TryGetValue(character, out var portrait) || portrait.Token != token || portrait.Source != source)
        {
            portrait = new PortraitSync { Token = token, Source = source };
            _portraits[character] = portrait;
        }
        if (!portrait.Complete && !portrait.InFlight && Time.unscaledTime >= portrait.RetryAfter && _roomWork != null)
            ApplyPortrait(character, portrait, _roomWork.Token);
    }

    private async void ApplyPortrait(string character, PortraitSync pending, System.Threading.CancellationToken cancellation)
    {
        pending.InFlight = true;
        try
        {
            var portrait = LssNativeSheet.DecodePortrait(pending.Source) ?? await LssCharacterApi.ReadPortrait(pending.Source, cancellation);
            var token = pending.Token;
            if (cancellation.IsCancellationRequested || portrait == null || token == null || !token.IsSpawned || !token.IsServer ||
                BoundId(character) != token.SceneId || !_portraits.TryGetValue(character, out var current) || current != pending ||
                !_sheets.TryGetValue(character, out var sheet) || (string)sheet["snapshot"]?["avatar"] != pending.Source)
                return;
            if (!LssNativeSheet.IsBoundedJpeg(portrait, 4096))
            {
                pending.Complete = true;
                return;
            }
            if (!LssNativeSheet.IsBoundedJpeg(portrait, 512))
                portrait = TokenController.PreparePortraitJpg(portrait);
            pending.Complete = TokenImageSync.BroadcastImage(token.NetworkObjectId, portrait);
        }
        catch (OperationCanceledException) { }
        finally
        {
            pending.InFlight = false;
            pending.RetryAfter = Time.unscaledTime + 30;
        }
    }

    private static bool ApplySnapshot(JObject snapshot, MasterTokenData data, out bool hasHp, out bool hasArmor)
    {
        bool changed = false;
        hasHp = hasArmor = false;
        if (snapshot["hp"] is JObject hp && TryNumber(hp["current"], 999999, out int current) &&
            TryNumber(hp["max"], 999999, out int maximum) && current <= maximum)
        {
            hasHp = true;
            changed = current != data.currentHp || maximum != data.maxHp;
            data.currentHp = current;
            data.maxHp = maximum;
        }
        if (TryNumber(snapshot["ac"], 999, out int armor))
        {
            hasArmor = true;
            changed |= data.armorClass != armor;
            data.armorClass = armor;
        }

        string[] conditions = LssSheetActions.ActiveConditions(snapshot);
        if (conditions != null)
        {
            var known = new HashSet<string>(TokenConditionCatalog.Ids);
            var active = new HashSet<string>(conditions);
            if (TryNumber(snapshot["exhaustion"], 6, out int exhaustion) && exhaustion > 0) active.Add("exhaustion");
            var previous = data.conditionIds ?? Array.Empty<string>();
            var next = previous.Where(id => !known.Contains(id))
                .Concat(TokenConditionCatalog.Ids.Where(active.Contains)).ToArray();
            if (!previous.SequenceEqual(next))
            {
                data.conditionIds = next;
                changed = true;
            }
        }
        return changed;
    }

    private static bool TryNumber(JToken value, int upper, out int parsed) =>
        int.TryParse(value?.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out parsed) && parsed <= upper;

    private void TickTokenSync()
    {
        if (!Host || !Connected || _tokenBindings.Count == 0 || Time.unscaledTime < _nextTokenSync) return;
        _nextTokenSync = Time.unscaledTime + 0.25f;
        SyncTokens();
    }
}
#endif
