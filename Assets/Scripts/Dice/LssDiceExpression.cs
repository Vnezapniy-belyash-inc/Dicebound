using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

internal sealed class LssDiceExpression
{
    private static readonly Regex TermPattern = new(@"\G([+-]?)(?:(\d*)d(4|6|8|100|10|12|20)(?!\d)|(\d+))",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    internal readonly struct Term
    {
        internal readonly int Sign, Count, Sides, Number;
        internal Term(int sign, int count, int sides, int number)
        {
            Sign = sign;
            Count = count;
            Sides = sides;
            Number = number;
        }
    }

    private readonly List<Term> _terms;
    private readonly string _formula, _intent;
    private readonly int _advantageIndex;
    internal DieType[] Dice { get; }

    private LssDiceExpression(List<Term> terms, List<DieType> dice, string formula, string intent, int advantageIndex)
    {
        _terms = terms;
        Dice = dice.ToArray();
        _formula = formula;
        _intent = intent;
        _advantageIndex = advantageIndex;
    }

    internal static string WeaponFormula(JObject weapon, bool damage)
    {
        if (damage) return (string)weapon["damage"];
        return int.TryParse((string)weapon["attackBonus"], out int bonus) && bonus is >= -999 and <= 999
            ? $"1d20{bonus:+0;-0;+0}" : null;
    }

    internal static string RollIntent(int mode) =>
        mode switch { -1 => "disadvantage", 1 => "advantage", _ => "normal" };

    internal static bool TryParse(string input, string intent, out LssDiceExpression expression)
    {
        expression = null;
        if (string.IsNullOrWhiteSpace(input) || input.Length > 160) return false;
        intent = string.IsNullOrEmpty(intent) ? "normal" : intent;
        if (intent != "normal" && intent != "advantage" && intent != "disadvantage") return false;
        string formula = string.Concat(input.Where(character => !char.IsWhiteSpace(character))).Replace('−', '-');
        int cursor = 0, advantage = -1, physicalCount = 0;
        var terms = new List<Term>();
        var dice = new List<DieType>();
        while (cursor < formula.Length)
        {
            var match = TermPattern.Match(formula, cursor);
            if (!match.Success || (cursor != 0 && match.Groups[1].Length == 0)) return false;
            int sign = match.Groups[1].Value == "-" ? -1 : 1;
            if (match.Groups[4].Success)
            {
                if (!int.TryParse(match.Groups[4].Value, out int number) || number > 9999) return false;
                terms.Add(new Term(sign, 0, 0, number));
            }
            else
            {
                int count = 1;
                if (match.Groups[2].Length > 0 && !int.TryParse(match.Groups[2].Value, out count)) return false;
                if (count < 1 || count > 40) return false;
                int sides = int.Parse(match.Groups[3].Value);
                if (intent != "normal" && count == 1 && sides == 20 && sign > 0 && advantage < 0)
                    advantage = terms.Count;
                if (advantage == terms.Count) count++;
                physicalCount += count * (sides == 100 ? 2 : 1);
                if (physicalCount > 40 || !Enum.TryParse("d" + sides, out DieType die)) return false;
                for (int i = 0; i < count; i++) dice.Add(die);
                terms.Add(new Term(sign, count, sides, 0));
            }
            cursor += match.Length;
        }
        if (dice.Count == 0 || (intent != "normal" && (advantage < 0 || terms.Count(term => term.Sides > 0) != 1)))
            return false;
        expression = new LssDiceExpression(terms, dice, formula, intent, advantage);
        return true;
    }

    internal JObject Record(int[] faces)
    {
        if (faces == null || faces.Length != Dice.Length) return null;
        var parts = new JArray();
        var notation = new System.Text.StringBuilder();
        int at = 0, total = 0, natural = -1;
        for (int i = 0; i < _terms.Count; i++)
        {
            var term = _terms[i];
            if (i > 0 || term.Sign < 0)
            {
                string op = term.Sign > 0 ? "+" : "-";
                parts.Add(new JObject { ["type"] = "op", ["op"] = op });
                notation.Append(op);
            }
            if (term.Count == 0)
            {
                parts.Add(new JObject { ["type"] = "number", ["value"] = term.Number });
                notation.Append(term.Number);
                total += term.Sign * term.Number;
                continue;
            }

            var group = new JArray();
            int subtotal = 0;
            bool select = _advantageIndex == i;
            int keep = !select || (_intent == "advantage" ? faces[at] >= faces[at + 1] : faces[at] <= faces[at + 1]) ? 0 : 1;
            string termNotation = $"{term.Count}d{term.Sides}" + (select ? (_intent == "advantage" ? "kh1" : "kl1") : "");
            for (int die = 0; die < term.Count; die++)
            {
                int face = faces[at++];
                if (face < 1 || face > term.Sides) return null;
                bool kept = !select || die == keep;
                group.Add(new JObject
                {
                    ["value"] = face, ["initial"] = face, ["sides"] = term.Sides,
                    ["kept"] = kept, ["flags"] = kept ? new JArray() : new JArray("drop")
                });
                if (kept) subtotal += face;
            }
            if (term.Sides == 20 && (term.Count == 1 || select) && natural < 0) natural = subtotal;
            notation.Append(termNotation);
            parts.Add(new JObject { ["type"] = "dice", ["notation"] = termNotation, ["sides"] = term.Sides,
                ["faces"] = group, ["value"] = subtotal });
            total += term.Sign * subtotal;
        }
        var record = new JObject
        {
            ["version"] = 1, ["formula"] = _formula, ["notation"] = notation.ToString(), ["parts"] = parts,
            ["total"] = total, ["profile"] = "dnd5e", ["intent"] = _intent,
            ["timestamp"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };
        if (natural >= 0) record["outcome"] = new JObject { ["natural"] = natural };
        return record;
    }
}
