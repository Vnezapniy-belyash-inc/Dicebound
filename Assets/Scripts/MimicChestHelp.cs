using UnityEngine;
using UnityEngine.UI;

public sealed partial class MimicChestWindow
{
    private RectTransform _helpPanel;
    private static readonly Color HelpGold = new Color32(226, 188, 116, 255);

    private void BuildHelp(Transform chest)
    {
        _helpPanel = AddRect(chest, "CasinoRules", 215, 175, 910, 760);
        Panel(_helpPanel, "RulesBezel", 0, 0, 910, 760).raycastTarget = true;
        ConsoleButton(_helpPanel, "CloseRules", 780, 42, 55, 43, "×", 27, ToggleHelp, out _);
        HelpText("СЕКРЕТЫ СУНДУКА", 100, 48, 710, 39, 31, HelpGold);
        HelpText($"СТАВКА {MimicChestRules.SpinCost} ЖЕТОНОВ  ·  {MimicChestRules.Lines.Length} ЛИНИЙ",
            80, 94, 750, 27, 22, HelpGold);
        HelpText("Три горизонтали, V и перевёрнутая V. От 3 совпадений подряд слева.",
            80, 124, 750, 26, 19, Color.white);

        HelpRule(161);
        HelpText("ВЫПЛАТЫ ЗА 3 / 4 / 5 СИМВОЛОВ", 80, 170, 750, 29, 23, HelpGold);
        string[] names = { "Факел", "Щит", "Меч", "Зелье", "Свиток", "Ключ", "Корона", "d20" };
        var pays = MimicChestRules.Pays;
        var bonus = MimicChestRules.BonusPays;
        for (int i = 0; i < names.Length; i++)
        {
            int x = 82 + i % 4 * 187;
            int y = 207 + i / 4 * 81;
            AddImage(_helpPanel, "Symbol", x + 6, y + 13, 48, 48, _symbolTextures[i]);
            HelpText(names[i], x + 56, y, 121, 24, 20, Color.white);
            HelpText($"{pays[i, 0]} / {pays[i, 1]} / {pays[i, 2]}", x + 56, y + 24, 121, 23, 18, HelpGold);
            HelpText($"{bonus[i, 0]} / {bonus[i, 1]} / {bonus[i, 2]}", x + 56, y + 47, 121, 23, 18, WildViolet);
        }
        HelpText("Обычный спин", 162, 369, 270, 25, 18, HelpGold);
        HelpText("Фриспин", 478, 369, 270, 25, 18, WildViolet);
        HelpRule(407);

        HelpText($"ЛЮБЫЕ ТРИ МИМИКА → {MimicChestRules.FreeSpins} ФРИСПИНОВ",
            80, 423, 750, 34, 24, HelpGold);
        HelpText("WILD заменяет любой обычный символ. Во фриспинах все выпавшие\nмимики закрепляются в своих клетках до конца серии.",
            83, 465, 744, 49, 19, Color.white);
        HelpText("Редкость скина зависит от выигрыша за всю серию.", 80, 530, 750, 26, 20, Color.white);
        HelpText($"0–{MimicChestRules.EpicBonusWin - 1} редкий   ·   {MimicChestRules.EpicBonusWin}–{MimicChestRules.LegendaryBonusWin - 1} эпический   ·   {MimicChestRules.LegendaryBonusWin}+ легендарный",
            80, 563, 750, 29, 21, HelpGold);
        HelpText("Когда все скины этой редкости собраны, сундук выдаёт осколки.\nОсколки можно обменять на случайный скин. Рамка выбирается в меню токена.",
            82, 620, 746, 58, 19, Color.white);
        _helpPanel.gameObject.SetActive(false);
    }

    private void HelpRule(int y) =>
        AddImage(_helpPanel, "RulesDivider", 80, y, 750, 2).color = new Color32(154, 102, 58, 190);

    private void HelpText(string value, float x, float y, float width, float height, int size, Color color)
    {
        DisplayText(_helpPanel, "HelpText", x, y, width, height, value, size, color);
    }

    private void ToggleHelp()
    {
        if (_spinning) return;
        _collectionPanel.gameObject.SetActive(false);
        _helpPanel.gameObject.SetActive(!_helpPanel.gameObject.activeSelf);
    }

    private void OnDestroy()
    {
        if (_bonusGlow != null) Destroy(_bonusGlow.texture);
        if (_bezelSprite != null) Destroy(_bezelSprite);
        if (_slashTexture != null) Destroy(_slashTexture);
        if (_burstTexture != null) Destroy(_burstTexture);
        if (_ringTexture != null) Destroy(_ringTexture);
        if (MimicChestSession.Instance != null) { MimicChestSession.Instance.Rolled -= ReceiveRoll; MimicChestSession.Instance.SpinRejected -= RejectSpin; MimicChestSession.Instance.ProfileChanged -= RefreshProfile; }
    }
}
