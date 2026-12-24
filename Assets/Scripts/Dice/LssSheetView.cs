using System.Linq;
using Newtonsoft.Json.Linq;

internal static class LssSheetView
{
    private static readonly string[] Fields =
    {
        "name", "class", "race", "level", "experience", "hp", "ac", "speed", "initiative", "conditions", "statuses", "passives",
        "proficiencyBonus", "inspiration", "exhaustion", "attributes", "saves", "skills", "attacks", "spellcasting", "spellSlots", "spellPactSlots",
        "spells", "preparedSpells", "resources", "coins", "notes", "catalog"
    };

    internal static JObject Project(JObject sheet, bool allowActions, string status = null)
    {
        bool fresh = (string)sheet?["freshness"] == "current" && sheet?["snapshot"] is JObject;
        var view = new JObject
        {
            ["status"] = status ?? (fresh ? "Снимок актуален." : "Откройте редактируемый лист LSS для синхронизации."),
            ["freshness"] = sheet?["freshness"]?.DeepClone(),
            ["snapshotVersion"] = sheet?["snapshotVersion"]?.DeepClone(),
            ["actions"] = new JArray()
        };
        if (sheet?["snapshot"] is JObject source)
        {
            var snapshot = new JObject();
            foreach (string field in Fields)
                if (source.TryGetValue(field, out JToken value)) snapshot[field] = value.DeepClone();
            if (LssNativeSheet.IsInlinePortrait((string)source["avatar"])) snapshot["avatar"] = source["avatar"].DeepClone();
            view["snapshot"] = snapshot;
        }
        if (fresh && allowActions && sheet["actions"] is JArray actions)
            view["actions"] = new JArray(actions.Values<string>().Where(LssSheetActions.IsSupported));
        return view;
    }
}
