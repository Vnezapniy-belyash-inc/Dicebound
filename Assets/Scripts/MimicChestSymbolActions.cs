using UnityEngine;
using UnityEngine.UI;

public sealed partial class MimicChestWindow
{
    private const float PaylineBeat = .72f;
    private readonly RawImage[,] _actionSprites = new RawImage[Rows, Columns];
    private readonly RawImage[,] _actionTraces = new RawImage[Rows, Columns];
    private readonly RawImage[,] _actionBursts = new RawImage[Rows, Columns];
    private readonly RawImage[,] _wildPortraits = new RawImage[Rows, Columns];
    private Texture2D _slashTexture, _burstTexture, _ringTexture;

    private void BuildSymbolActions(Transform chest)
    {
        _slashTexture = MakeActionTexture(0);
        _burstTexture = MakeActionTexture(1);
        _ringTexture = MakeActionTexture(2);
        var layer = AddRect(chest, "WinningSymbols", 0, 0, 1340, 1174);
        for (int row = 0; row < Rows; row++)
            for (int column = 0; column < Columns; column++)
            {
                _actionTraces[row, column] = AddImage(layer, "SymbolTrail", 0, 0, 0, 0);
                _actionSprites[row, column] = AddImage(layer, "AnimatedSymbol", 0, 0, 0, 0);
                _actionBursts[row, column] = AddImage(layer, "SymbolImpact", 0, 0, 0, 0);
            }
        ClearSymbolActions();
    }

    private static Texture2D MakeActionTexture(int shape)
    {
        const int size = 96;
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
        var pixels = new Color32[size * size];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                var point = new Vector2((x + .5f) * 2 / size - 1, (y + .5f) * 2 / size - 1);
                float radius = point.magnitude;
                float angle = Mathf.Atan2(point.y, point.x);
                float taper = Mathf.Clamp01((angle + 1.35f) / 2.8f) * Mathf.Clamp01((2.5f - angle) * 2);
                float sweep = taper * Mathf.Clamp01(1 - Mathf.Abs(radius - .69f) / (.04f + .2f * taper));
                float star = Mathf.Clamp01(1 - radius) * (.1f + .9f * Mathf.Pow(Mathf.Abs(Mathf.Cos(3 * angle)), 12));
                float ring = Mathf.Clamp01(1 - Mathf.Abs(radius - .71f) / .12f);
                float alpha = shape == 0 ? sweep : shape == 1 ? star : ring;
                pixels[y * size + x] = new Color32(255, 255, 255, (byte)(alpha * 255));
            }
        texture.SetPixels32(pixels);
        texture.Apply(false, true);
        return texture;
    }

    private void ClearSymbolActions()
    {
        for (int row = 0; row < Rows; row++)
            for (int column = 0; column < Columns; column++)
            {
                _actionSprites[row, column].enabled = false;
                _actionTraces[row, column].enabled = false;
                _actionBursts[row, column].enabled = false;
                _symbols[row + 1, column].enabled = true;
                _wildPortraits[row, column].enabled = true;
            }
    }

    private void AnimateWinningSymbol(int row, int column, int symbol, float progress)
    {
        var sprite = _actionSprites[row, column];
        var trail = _actionTraces[row, column];
        var impact = _actionBursts[row, column];
        _symbols[row + 1, column].enabled = false;
        _wildPortraits[row, column].enabled = false;
        sprite.enabled = true;
        sprite.texture = _symbolTextures[symbol];
        var center = new Vector2(ReelX + (column + .5f) * CellSize, ReelY + (row + .5f) * CellSize);
        Vector2 shift = Vector2.zero;
        Vector2 scale = Vector2.one;
        float t = Mathf.Clamp01(progress);
        float strength = Mathf.Sin(t * Mathf.PI);
        float snap = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.12f, .56f, t));
        float angle = 0, traceAngle = 0, traceAlpha = 0, traceSize = 180;
        var traceColor = WinGold;
        var traceTexture = _burstTexture;
        switch (symbol)
        {
            case 0: // The torch cuts upward as the flame flares from its tip.
                angle = -12 * strength;
                shift.y = -18 * strength;
                scale.y += .19f * strength;
                traceAlpha = strength * .92f;
                break;
            case 1: // The shield turns into a guard and throws off an impact ring.
                angle = -28 * strength;
                shift.x = -20 * strength;
                scale = new Vector2(1 + .17f * strength, 1 + .17f * strength);
                traceTexture = _ringTexture;
                traceAlpha = Mathf.Sin(snap * Mathf.PI);
                traceSize = 125 + 122 * snap;
                traceColor = new Color(.60f, .89f, 1);
                break;
            case 2: // Wind-up, a fast cut, then recovery. The curved trail follows the blade.
                float windUp = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(0, .25f, t));
                float slash = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.25f, .58f, t));
                float recover = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.61f, 1, t));
                angle = (72 * windUp - 172 * slash) * (1 - recover);
                shift = new Vector2(27 * Mathf.Sin(slash * Mathf.PI), -12 * strength);
                traceTexture = _slashTexture;
                traceAngle = angle + 35;
                traceAlpha = Mathf.Sin(Mathf.InverseLerp(.23f, .80f, t) * Mathf.PI);
                traceSize = 246;
                break;
            case 3: // The potion tips and a pink burst escapes the bottle.
                angle = 31 * strength;
                scale.y -= .16f * strength;
                shift.y = 18 * strength;
                traceAlpha = strength * snap;
                traceColor = new Color(1, .42f, .60f);
                break;
            case 4: // The scroll opens outward and shows a band of light.
                scale = new Vector2(1 + .27f * strength, 1 - .13f * strength);
                angle = -25 * strength;
                traceSize = 196;
                traceAlpha = strength * .6f;
                break;
            case 5: // The key turns through its edge and catches the light.
                angle = -60 * strength;
                scale.x = 1 - .73f * strength;
                traceAlpha = strength;
                traceSize = 150;
                break;
            case 6: // The crown lifts, catches a flare, then drops back onto the reel.
                shift.y = -38 * strength;
                angle = 9 * Mathf.Sin(t * 2 * Mathf.PI);
                traceAlpha = strength;
                traceSize = 210;
                break;
            case 7: // The die drops into the cell, tumbles, bounces and presents its face.
                float fall = Mathf.InverseLerp(0, .47f, t);
                float bounce = Mathf.Sin(Mathf.InverseLerp(.47f, .79f, t) * Mathf.PI);
                shift = new Vector2((1 - fall) * -27, -78 * (1 - fall * fall) - 31 * bounce);
                angle = (fall - 1) * 340 + 22 * bounce;
                scale.x = 1 - .35f * Mathf.Abs(Mathf.Sin(fall * 3 * Mathf.PI)) * (1 - fall);
                scale.y = 1 - .23f * Mathf.Sin(Mathf.InverseLerp(.37f, .58f, t) * Mathf.PI);
                traceAlpha = bounce;
                traceSize = 138 + 77 * bounce;
                traceColor = new Color(.82f, .64f, 1);
                traceTexture = _ringTexture;
                break;
            default: // The mimic lunges, then snaps down on the winning line.
                shift.y = -29 * strength;
                scale = new Vector2(1 + .18f * strength, 1 + .19f * strength);
                angle = -10 * strength;
                traceAlpha = strength * .76f;
                traceColor = WildViolet;
                traceTexture = _ringTexture;
                traceSize = 160 + 55 * snap;
                break;
        }

        Pose(sprite, center + shift, new Vector2(SymbolSize, SymbolSize) * scale, angle);
        sprite.color = Color.white;
        trail.enabled = traceAlpha > .01f;
        trail.texture = traceTexture;
        trail.color = new Color(traceColor.r, traceColor.g, traceColor.b, traceAlpha);
        Pose(trail, center + new Vector2(0, symbol == 7 ? 53 : -15), Vector2.one * traceSize, traceAngle);

        float hit = Mathf.Sin(Mathf.InverseLerp(.36f, .84f, t) * Mathf.PI);
        impact.enabled = hit > .02f;
        impact.texture = _burstTexture;
        impact.color = new Color(traceColor.r, traceColor.g, traceColor.b, hit * .8f);
        Pose(impact, center + new Vector2(symbol == 2 ? 55 : 0, symbol == 7 ? 64 : -37),
            Vector2.one * (82 + 40 * hit), angle * .3f);
    }

    private static void Pose(RawImage image, Vector2 center, Vector2 size, float rotation)
    {
        var rect = image.rectTransform;
        rect.pivot = Vector2.one * .5f;
        rect.anchoredPosition = new Vector2(center.x, -center.y);
        rect.sizeDelta = size;
        rect.localRotation = Quaternion.Euler(0, 0, rotation);
    }
}
