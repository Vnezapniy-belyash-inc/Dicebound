#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using Unity.Netcode;
using UnityEngine;

internal sealed partial class LssPrototypeSession
{
    internal sealed class SpellTarget
    {
        internal readonly string TokenId;
        internal readonly string Name;
        internal string Result;
        internal SpellTarget(TokenController token) { TokenId = token.SceneId; Name = token.TokenName; }
    }

    internal sealed class SpellDraft
    {
        internal string Scene, Character, SpellId, Template, Profile, Name, SheetKey;
        internal ulong Sender;
        internal int Level;
        internal Vector2Int Cell;
        internal LssSpellRules Rule;
        internal bool Rolling;
        internal int? Total, SaveDc;
        internal SpellTarget[] Targets;
    }

    private SpellDraft _spell;
    private readonly Dictionary<string, string> _spellMessages = new();
    internal SpellDraft Spell => _spell;

    internal JObject MasterView()
    {
        var view = LssSheetView.Project(Sheet, !Busy && !HasPending && HasCommandScope,
            Busy || HasPending ? Status : null);
        view["tokenId"] = TokenBinding;
        view["sceneId"] = TableStamp;
        if (CharacterId != null && _spellMessages.TryGetValue(CharacterId, out string message))
            view["spellStatus"] = message;
        return view;
    }

    internal void ProposeSpell(ulong sender, string profile, string spellId, string template, int level, Vector2Int cell, string sheetKey = null)
    {
        if (!Host || !Connected || string.IsNullOrEmpty(spellId) || spellId.Length > 128 ||
            (template?.Length ?? 0) > 40 || level < 0 || level > 9) return;
        string character = sender == NetworkManager.ServerClientId ? CharacterId : ResolveSheet(sender, profile, sheetKey);
        if (character == null) return;
        if (_spell != null)
        {
            _spellMessages[character] = "Мастер ещё разбирает предыдущее заклинание.";
            return;
        }

        var draft = new SpellDraft
        {
            Scene = TableStamp, Character = character, SpellId = spellId, Template = template,
            Level = level, Cell = cell, Sender = sender, Profile = profile, SheetKey = sheetKey
        };
        if (!ValidateSpell(draft, out var targets))
        {
            _spellMessages[character] = "Не удалось подтвердить область, владельца или заклинание.";
            return;
        }

        draft.Targets = targets.Select(target => new SpellTarget(target)).ToArray();
        _spell = draft;
        _spellMessages[character] = "Область передана мастеру. Ожидается подтверждение.";
    }

    private bool ValidateSpell(SpellDraft draft, out TokenController[] targets)
    {
        targets = Array.Empty<TokenController>();
        if (draft.Scene != TableStamp || !_sheets.TryGetValue(draft.Character, out var sheet) ||
            (string)sheet["freshness"] != "current" ||
            (draft.Sender != NetworkManager.ServerClientId && ResolveSheet(draft.Sender, draft.Profile, draft.SheetKey) != draft.Character) ||
            !_tokenBindings.TryGetValue(draft.Character, out string tokenId)) return false;
        var spell = LssSpellRules.Find(sheet["snapshot"] as JObject, draft.SpellId);
        var rule = LssSpellRules.Resolve(spell, draft.Template);
        var origin = TokenController.FindSceneToken(tokenId);
        var grid = FindAnyObjectByType<GridManager>();
        if (rule == null || draft.Level < rule.Level || origin == null || !origin.IsSpawned || origin.IsHidden ||
            grid == null || draft.Cell.x < 0 || draft.Cell.y < 0 || draft.Cell.x >= grid.Width || draft.Cell.y >= grid.Height)
            return false;
        var aim = grid.GetCellCenter(draft.Cell.x, draft.Cell.y);
        if (!rule.InRange(origin.CommittedPosition, aim, grid)) return false;
        draft.Rule = rule;
        draft.Name = (string)spell["name"] ?? "Заклинание";
        draft.SaveDc = (int?)spell["saveDc"] ?? (int?)sheet["snapshot"]?["spellcasting"]?["saveDC"];
        targets = FindObjectsByType<TokenController>(FindObjectsInactive.Exclude).Where(token =>
            token.IsSpawned && token.IsServer && !token.IsHidden &&
            (FogManager.Instance == null || FogManager.Instance.CanSeeToken(draft.Sender, token)) &&
            rule.Contains(origin.CommittedPosition, aim, token.CommittedPosition, grid))
            .OrderBy(token => token.TokenName).ThenBy(token => token.SceneId).ToArray();
        return true;
    }

    internal void RollSpell()
    {
        var draft = _spell;
        if (!Host || !Connected || draft == null || draft.Rolling || draft.Total.HasValue ||
            !ValidateSpell(draft, out var targets)) return;
        draft.Targets = targets.Select(target => new SpellTarget(target)).ToArray();
        draft.Rolling = true;
        RollCharacterDice(draft.Character, draft.Rule.Formula(draft.Level), draft.Name, record =>
        {
            if (_spell != draft) return;
            draft.Rolling = false;
            if (record == null) return;
            draft.Total = (int?)record["total"];
            _spellMessages[draft.Character] = "Бросок выполнен. Обычную ячейку отметьте в оригинальном листе LSS.";
        }, draft.Sender);
    }

    internal void ApplySpellDamage(SpellTarget target, int amount)
    {
        var draft = _spell;
        if (!Host || !Connected || draft?.Total == null || target == null || !draft.Targets.Contains(target) ||
            target.Result != null || amount < 0 || amount > 999999) return;
        if (amount == 0) { target.Result = "Без урона"; return; }
        if (!ValidateSpell(draft, out var currentTargets))
        {
            target.Result = "Область больше недоступна";
            return;
        }
        var token = currentTargets.FirstOrDefault(item => item.SceneId == target.TokenId);
        if (token == null) { target.Result = "Цель вышла из области"; return; }

        string character = _tokenBindings.FirstOrDefault(pair => pair.Value == target.TokenId).Key;
        if (character == null)
        {
            target.Result = token.ServerSetHealth(Mathf.Max(0, token.VisibleCurrentHp - amount), token.VisibleMaxHp)
                ? "Применено к фишке" : "ХП фишки недоступны";
            return;
        }
        if (!CanCommand(character, Damage)) return;
        target.Result = "Ожидаем квитанцию LSS";
        SubmitAction(character, Damage, null, amount,
            allowed: () => _spell == draft && ValidateSpell(draft, out var refreshed) &&
                refreshed.Any(item => item.SceneId == target.TokenId),
            onResult: result => target.Result = result);
    }

    internal void CloseSpell()
    {
        if (!Host || _spell == null || _spell.Rolling || _spell.Targets.Any(target => target.Result == "Ожидаем квитанцию LSS"))
            return;
        if (!_spell.Total.HasValue)
            _spellMessages[_spell.Character] = "Мастер отменил заклинание.";
        _spell = null;
    }
}
#endif
