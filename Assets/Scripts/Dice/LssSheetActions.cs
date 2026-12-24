using System;
using System.Linq;
using Newtonsoft.Json.Linq;

internal static class LssSheetActions
{
    internal const string Damage = "health.damage";
    internal const string Heal = "health.heal";
    internal const string SpendCharge = "spell.charge.spend";
    internal const string Temporary = "hp.temp.set";
    internal const string AddCondition = "condition.add";
    internal const string RemoveCondition = "condition.remove";
    internal const string Exhaustion = "exhaustion.set";
    internal const string AdjustResource = "resource.current.adjust";
    internal const string ResetResource = "resource.current.reset";

    internal static string Label(string type) => type switch
    {
        Damage => "Урон",
        Heal => "Лечение",
        Temporary => "Временные HP",
        SpendCharge => "Потратить заряд заклинания",
        AddCondition => "Наложить состояние",
        RemoveCondition => "Снять состояние",
        Exhaustion => "Истощение",
        AdjustResource => "Изменить остаток",
        ResetResource => "Восстановить ресурс",
        _ => "Команда LSS"
    };

    internal static bool IsSupported(string type) => type is Damage or Heal or Temporary or SpendCharge or
        AddCondition or RemoveCondition or Exhaustion or AdjustResource or ResetResource;

    internal static string[] ActiveConditions(JObject snapshot)
    {
        if (snapshot?["statuses"] is JArray statuses)
            return statuses.OfType<JObject>().Where(item => (string)item["kind"] == "condition")
                .Select(item => (string)item["id"]).Where(id => TokenConditionCatalog.Ids.Contains(id)).Distinct().ToArray();
        if (!(snapshot?["conditions"] is JArray names) || names.Any(item => item.Type != JTokenType.String))
            return null;

        var known = names.Values<string>().Select(name => TokenConditionCatalog.Ids.FirstOrDefault(id =>
            string.Equals(id, name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(TokenConditionCatalog.DisplayName(id), name, StringComparison.OrdinalIgnoreCase))).ToArray();
        return known.Any(id => id == null) ? null : known.Distinct().ToArray();
    }

    internal static JObject Create(string type, string id, int value, JObject snapshot)
    {
        if (snapshot == null || !IsSupported(type)) return null;
        if (id?.Length > 128) return null;
        var action = new JObject { ["type"] = type };
        switch (type)
        {
            case Damage:
            case Heal:
                if (value < 1 || value > 999999) return null;
                action["amount"] = value;
                break;
            case Temporary:
                if (value < 0 || value > 999999) return null;
                action["amount"] = value;
                break;
            case AddCondition:
            case RemoveCondition:
                if (id == "exhaustion" || !TokenConditionCatalog.Ids.Contains(id)) return null;
                if (type == RemoveCondition && snapshot["statuses"] is JArray statuses &&
                    statuses.OfType<JObject>().Any(status => (string)status["id"] == id && (bool?)status["locked"] == true))
                    return null;
                action["condition"] = id;
                break;
            case Exhaustion:
                if (value < 0 || value > 6) return null;
                action["value"] = value;
                break;
            case SpendCharge:
                var spell = LssSpellRules.Find(snapshot, id);
                if (!(spell?["charge"] is JObject charge) || (int?)charge["current"] <= 0 ||
                    charge["current"]?.Type != JTokenType.Integer) return null;
                action["spellId"] = id;
                break;
            case AdjustResource:
            case ResetResource:
                if (string.IsNullOrEmpty(id) || !(snapshot["resources"] is JArray resources)) return null;
                var resource = resources.OfType<JObject>().FirstOrDefault(item => (string)item["id"] == id);
                if (resource == null) return null;
                action["resourceId"] = id;
                if (type == AdjustResource)
                {
                    if (value == 0 || value < -999999 || value > 999999) return null;
                    action["delta"] = value;
                }
                else if (resource["max"]?.Type != JTokenType.Integer) return null;
                break;
        }
        return action;
    }

    internal static void Preview(JObject snapshot, string type, string id, int value)
    {
        switch (type)
        {
            case Damage:
            case Heal:
            case Temporary:
                if (snapshot["hp"] is not JObject hp) return;
                if (type == Temporary) { hp["temp"] = value; return; }
                if (!int.TryParse((string)hp["current"], out int current) ||
                    !int.TryParse((string)hp["max"], out int maximum)) return;
                if (type == Heal)
                    hp["current"] = Math.Min((long)maximum, (long)current + value);
                else
                {
                    int temporary = Math.Max(0, (int?)hp["temp"] ?? 0);
                    hp["temp"] = Math.Max(0, temporary - value);
                    hp["current"] = Math.Max(0, current - Math.Max(0, value - temporary));
                }
                return;
            case AddCondition:
            case RemoveCondition:
                if (snapshot["statuses"] is JArray statuses)
                {
                    var status = statuses.OfType<JObject>().FirstOrDefault(item =>
                        (string)item["kind"] == "condition" && (string)item["id"] == id);
                    if (type == AddCondition && status == null)
                        statuses.Add(new JObject { ["kind"] = "condition", ["id"] = id });
                    else if (type == RemoveCondition) status?.Remove();
                }
                else
                {
                    var active = ActiveConditions(snapshot) ?? Array.Empty<string>();
                    snapshot["conditions"] = new JArray(type == AddCondition ? active.Append(id).Distinct() : active.Where(item => item != id));
                }
                return;
            case Exhaustion:
                snapshot["exhaustion"] = value;
                return;
            case AdjustResource:
            case ResetResource:
                var resource = (snapshot["resources"] as JArray)?.OfType<JObject>().FirstOrDefault(item => (string)item["id"] == id);
                if (resource?["current"]?.Type != JTokenType.Integer) return;
                long max = (long?)resource["max"] ?? long.MaxValue;
                resource["current"] = type == ResetResource ? max : Math.Max(0, Math.Min((long)resource["current"] + value, max));
                return;
            case SpendCharge:
                if (LssSpellRules.Find(snapshot, id)?["charge"] is JObject charge)
                    charge["current"] = Math.Max(0, (int?)charge["current"] - 1 ?? 0);
                return;
        }
    }
}
