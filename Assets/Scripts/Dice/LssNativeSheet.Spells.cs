using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;

internal sealed partial class LssNativeSheet
{
    private LssSpellPreview _spellPreview;
    private JObject _aimSpell;
    private LssSpellRules _aimRules;
    private string _template;
    private MoveAim? _aim;
    private bool _dragged;
    private int _castLevel;
    private string _expandedSpell;

    private struct MoveAim
    {
        internal Vector2Int Cell;
        internal bool Valid;
    }

    private void ShowSpellTargets(JObject snapshot)
    {
        if (_aimSpell != null)
        {
            Line($"{TextValue(_aimSpell["name"])} · уровень {_castLevel} · {_aimRules.Formula(_castLevel)}");
            var row = AtlasUi.Row(_body, "Spell target actions", 42, 6);
            Tile(row, "Отмена", () => { ClearAim(); Render(CurrentView()); });
            var confirm = Tile(row, "Подтвердить точку", SendSpell);
            confirm.interactable = _aim?.Valid == true && !_dragged;
            return;
        }
        var prepared = (snapshot["preparedSpells"] as JArray)?.OfType<JObject>().ToList() ?? new List<JObject>();
        var spells = snapshot["catalog"]?["spells"] as JArray;
        var entries = spells?.OfType<JObject>().Where(s => !string.IsNullOrEmpty((string)s["id"])).ToList()
            ?? new List<JObject>();
        var level = AtlasUi.Row(_body, "Spell level", 36);
        level.GetComponent<HorizontalLayoutGroup>().childForceExpandWidth = false;
        Line(level, "Уровень ячейки");
        level.GetChild(0).GetComponent<LayoutElement>().flexibleWidth = 1;
        var slot = Numeric(level, _castLevel > 0 ? _castLevel.ToString() : "", "Авто", 85);
        slot.characterLimit = 1;
        if (entries.Count > 0) Line("Перетащите на карту. Ячейку отметьте в LSS.", 32);
        else Line(spells == null ? "Каталог заклинаний недоступен." : "Каталог пуст.");

        int SpellLevel(JObject spell)
        {
            var match = prepared.FirstOrDefault(p => (string)p["name"] == (string)spell["name"]);
            return int.TryParse((string)(spell["level"] ?? match?["level"]), out int n)
                ? n : LssSpellRules.Resolve(spell)?.Level ?? 99;
        }
        int lastLevel = -1;
        foreach (var spell in entries.OrderBy(SpellLevel).ThenBy(s => (string)s["name"]))
        {
            int number = SpellLevel(spell);
            if (number != lastLevel)
            {
                Section(number == 99 ? "Другие заклинания" : number == 0 ? "Заговоры" : number + " уровень");
                lastLevel = number;
            }
            var exact = LssSpellRules.Resolve(spell);
            var row = AtlasUi.Row(_body, "Spell row", 42, 5);
            var known = prepared.FirstOrDefault(p => (string)p["name"] == (string)spell["name"]);
            Line(row, (known != null ? "•  " : "") + TextValue(spell["name"]));
            if (known != null) prepared.Remove(known);
            if (spell["charge"] is JObject charge)
                ActionButton(row, $"Заряд {TextValue(charge["current"])}/{TextValue(charge["max"])}",
                    _shown["actions"] as JArray, LssSheetActions.SpendCharge,
                    () => Act(LssSheetActions.SpendCharge, (string)spell["id"], 0));
            if (exact != null)
                AddSpellDrag(row, "На поле", spell, exact, null, slot);
            else
            {
                string id = (string)spell["id"];
                Tile(row, _expandedSpell == id ? "Скрыть" : "Шаблон", () =>
                {
                    _expandedSpell = _expandedSpell == id ? null : id;
                    _castLevel = int.TryParse(slot.text, out int requested) ? Mathf.Clamp(requested, 0, 9) : 0;
                    Render(CurrentView());
                });
                if (_expandedSpell != id) continue;
                int index = 0;
                foreach (string template in LssSpellRules.TemplateIds)
                {
                    if (index++ % 2 == 0) row = AtlasUi.Row(_body, "Spell templates", 36, 5);
                    var rule = LssSpellRules.Resolve(spell, template);
                    string label = template switch
                    {
                        "fireball" => "Огненный шар",
                        "burning-hands" => "Огненные ладони",
                        "thunderwave" => "Волна грома",
                        "lightning-bolt" => "Молния",
                        _ => template
                    };
                    AddSpellDrag(row, label, spell, rule, template, slot);
                }
            }
        }
        if (prepared.Count > 0)
        {
            Section("Подготовлено");
            foreach (var spell in prepared) Line($"{spell["name"]}   ·   {spell["level"]} ур.");
        }
    }

    private void AddSpellDrag(Transform parent, string title, JObject spell, LssSpellRules rule, string template, InputField slot)
    {
        var button = Tile(parent, title, () => { });
        button.interactable = (string)_shown["freshness"] == "current";
        var drag = button.gameObject.AddComponent<LssSpellDrag>();
        drag.Begin = position =>
        {
            if (!button.interactable) return;
            _aimSpell = spell;
            _aimRules = rule;
            _template = template;
            _castLevel = int.TryParse(slot.text, out int requested) ? Mathf.Clamp(requested, rule.Level, 9) : rule.Level;
            _spellPreview ??= new LssSpellPreview();
            _dragged = true;
            UpdateAim(position);
        };
        drag.Move = position => { if (_dragged) UpdateAim(position); };
        drag.End = position =>
        {
            if (!_dragged) return;
            _dragged = false;
            UpdateAim(position);
            Render(CurrentView());
            _scroll.verticalNormalizedPosition = 1;
        };
    }

    private void UpdateAim(Vector2 pointer)
    {
        _aim = null;
        if (RectTransformUtility.RectangleContainsScreenPoint((RectTransform)_panel.transform, pointer)) return;
        var grid = FindAnyObjectByType<GridManager>();
        var camera = Camera.main;
        var source = TokenController.FindSceneToken((string)_shown?["tokenId"]);
        if (grid == null || camera == null || source == null || source.IsHidden || !source.IsVisibleToLocalPlayer) return;
        var ray = camera.ScreenPointToRay(pointer);
        var plane = new Plane(Vector3.up, Vector3.zero);
        if (!plane.Raycast(ray, out float distance)) return;
        Vector3 point = ray.GetPoint(distance);
        var cell = grid.GetGridPosition(point);
        bool inMap = cell.x >= 0 && cell.y >= 0 && cell.x < grid.Width && cell.y < grid.Height;
        bool valid = inMap && _aimRules.InRange(source.CommittedPosition, grid.GetCellCenter(cell.x, cell.y), grid);
        _aim = new MoveAim { Valid = valid, Cell = cell };
        if (inMap) _spellPreview.Update(grid, _aimRules, source, cell, valid);
    }

    private void SendSpell()
    {
        if (_aim?.Valid != true) return;
        string id = (string)_aimSpell["id"];
        string template = _template;
        Vector2Int cell = _aim.Value.Cell;
        ClearAim();
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        var master = DmPanelUI.Instance?.LssSession;
        if (NetworkManager.Singleton?.IsHost == true && master != null)
            master.ProposeSpell(NetworkManager.ServerClientId, null, id, template, _castLevel, cell);
        else
#endif
            LssPlayerNetwork.Instance?.Cast(id, template, _castLevel, cell, (string)_shown?["sheetKey"]);
        Render(CurrentView());
    }

    private void ClearAim()
    {
        _spellPreview?.Dispose();
        _spellPreview = null;
        _aimSpell = null;
        _aim = null;
        _dragged = false;
    }

    private void OnDestroy() { ClearAim(); FreePortrait(); }
}
