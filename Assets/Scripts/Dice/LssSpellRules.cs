using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

internal sealed class LssSpellRules
{
    internal enum Area { Circle, Cone, Square, Line }
    internal readonly Area Shape;
    internal readonly int Level, RangeFeet, SizeFeet, WidthFeet, Dice, Sides;
    internal readonly string Save;
    private static readonly Dictionary<string, LssSpellRules> Rules = new(StringComparer.OrdinalIgnoreCase)
    {
        ["fireball"] = new(Area.Circle, 3, 150, 20, 0, 8, 6, "Ловкость"),
        ["burning-hands"] = new(Area.Cone, 1, 0, 15, 0, 3, 6, "Ловкость"),
        ["thunderwave"] = new(Area.Square, 1, 0, 15, 15, 2, 8, "Телосложение"),
        ["lightning-bolt"] = new(Area.Line, 3, 0, 100, 5, 8, 6, "Ловкость")
    };

    private LssSpellRules(Area shape, int level, int range, int size, int width, int dice, int sides, string save)
    {
        Shape = shape; Level = level; RangeFeet = range; SizeFeet = size;
        WidthFeet = width; Dice = dice; Sides = sides; Save = save;
    }

    internal static LssSpellRules Resolve(JObject spell, string chosenTemplate = null)
    {
        if (spell == null) return null;
        string slug = (string)spell["slug"] ?? (string)spell["catalogId"];
        if (!string.IsNullOrEmpty(slug) && Rules.TryGetValue(slug, out var exact)) return exact;
        // A selected template is an explicit GM proposal, never a guess based on a display name.
        return !string.IsNullOrEmpty(chosenTemplate) && Rules.TryGetValue(chosenTemplate, out var manual) ? manual : null;
    }

    internal static IEnumerable<string> TemplateIds => Rules.Keys;
    internal static JObject Find(JObject snapshot, string id) =>
        (snapshot?["catalog"]?["spells"] as JArray)?.OfType<JObject>()
            .FirstOrDefault(spell => (string)spell["id"] == id);

    internal string Formula(int level) => $"{Dice + Mathf.Max(0, level - Level)}d{Sides}";

    internal bool InRange(Vector3 origin, Vector3 aim, GridManager grid)
    {
        if (grid == null || !grid.IsPointOnMap(aim)) return false;
        origin.y = aim.y = 0;
        return Shape == Area.Circle
            ? MeasurementTool.DistanceInFeet(origin, aim, grid.CellSize) <= RangeFeet
            : (aim - origin).sqrMagnitude > .0001f;
    }

    internal bool Contains(Vector3 origin, Vector3 aim, Vector3 target, GridManager grid)
    {
        origin.y = aim.y = target.y = 0;
        if (Shape == Area.Circle)
            return MeasurementTool.DistanceInFeet(aim, target, grid.CellSize) <= SizeFeet;
        Vector3 direction = (aim - origin).normalized;
        Vector3 across = Vector3.Cross(Vector3.up, direction);
        float depth = Vector3.Dot(target - origin, direction) / grid.CellSize * 5f;
        float offset = Mathf.Abs(Vector3.Dot(target - origin, across)) / grid.CellSize * 5f;
        return depth > .01f && depth <= SizeFeet &&
            offset <= (Shape == Area.Cone ? depth : WidthFeet) / 2f;
    }

    internal Vector3[] Outline(Vector3 origin, Vector3 aim, GridManager grid)
    {
        float length = SizeFeet * grid.CellSize / 5f;
        if (Shape == Area.Circle)
            return Circle(aim, length);
        origin.y = aim.y;
        Vector3 direction = (aim - origin).normalized;
        Vector3 across = Vector3.Cross(Vector3.up, direction);
        Vector3 end = origin + direction * length;
        if (Shape == Area.Cone)
            return new[] { origin, end + across * (length / 2f), end - across * (length / 2f) };
        Vector3 side = across * (WidthFeet * grid.CellSize / 10f);
        return new[] { origin + side, end + side, end - side, origin - side };
    }

    internal static Vector3[] Circle(Vector3 center, float radius)
    {
        const int steps = 48;
        var points = new Vector3[steps];
        for (int i = 0; i < steps; i++)
        {
            float angle = 2f * Mathf.PI * i / steps;
            points[i] = center + new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle)) * radius;
        }
        return points;
    }
}
