using System.Collections;
using UnityEngine;
using UnityEngine.UI;

public sealed partial class MimicChestWindow
{
    private static readonly Color WinGold = new Color32(255, 215, 113, 255);
    private static readonly Color WildViolet = new Color32(228, 171, 255, 255);
    private readonly RectTransform[,] _wildTiles = new RectTransform[Rows, Columns];
    private readonly float[,] _wildRevealed = new float[Rows, Columns];
    private readonly RawImage[,] _lockFrames = new RawImage[Rows, Columns];
    private readonly RawImage[,] _lineSegments = new RawImage[MimicChestRules.Lines.Length, Columns - 1];
    private readonly Text[] _sparks = new Text[20];
    private RawImage _shade;
    private Text _headline, _featureStat, _detail;
    private Button _continueResult;
    private bool _resultAcknowledged;
    private RectTransform _collectionPanel;
    private static readonly string[] CollectionTitles = { "Редкие", "Эпические", "Легендарные" };
    private readonly Text[] _collectionCounts = new Text[3];
    private readonly Button[] _redeemButtons = new Button[3];
    private readonly Text[] _redeemLabels = new Text[3];
    private Text _collectionShards, _collectionStatus;
    private int _seenRedemptions;

    private void BuildEffects(Transform chest)
    {
        var lines = AddRect(chest, "Paylines", 0, 0, 1340, 1174);
        for (int line = 0; line < MimicChestRules.Lines.Length; line++)
            for (int column = 0; column < Columns - 1; column++)
            {
                float x = ReelX + (column + .5f) * CellSize;
                int[] rows = MimicChestRules.Lines[line];
                float y = ReelY + (rows[column] + .5f) * CellSize;
                float rise = (rows[column] - rows[column + 1]) * CellSize;
                var segment = AddImage(lines, "Payline", x, y, new Vector2(CellSize, rise).magnitude, 9);
                segment.rectTransform.pivot = new Vector2(0, .5f);
                segment.rectTransform.localRotation = Quaternion.Euler(0, 0, Mathf.Atan2(rise, CellSize) * Mathf.Rad2Deg);
                segment.enabled = false;
                _lineSegments[line, column] = segment;
            }

        var wilds = AddRect(chest, "Wilds", 0, 0, 1340, 1174);
        for (int row = 0; row < Rows; row++)
            for (int column = 0; column < Columns; column++)
            {
                int x = ReelX + column * CellSize;
                int y = ReelY + row * CellSize;
                var tile = AddRect(wilds, "Wild", x + CellSize / 2, y + CellSize / 2, 0, 0);
                _wildTiles[row, column] = tile;
                AddImage(tile, "Plate", -71, -77, 142, 155).color = new Color32(36, 16, 44, 250);
                _wildPortraits[row, column] = AddImage(tile, "Mimic", -82, -82, 164, 164, _symbolTextures[MimicChestRules.Wild]);
                var frame = AddImage(tile, "Rim", -96, -100, 192, 200, Load("winning-cell-frame"));
                frame.color = WildViolet;
                _lockFrames[row, column] = frame;
                tile.gameObject.SetActive(false);
            }

        BuildSymbolActions(chest);

        var overlay = AddRect(chest, "WinEffects", 0, 0, 1340, 1174);
        _shade = AddImage(overlay, "PresentationShade", 182, 294, 976, 580);
        _shade.color = new Color(.12f, .04f, .16f, .8f);
        _shade.enabled = false;
        for (int i = 0; i < _sparks.Length; i++)
        {
            _sparks[i] = AddText(overlay, "Spark", 0, 0, 36, 36, i % 3 == 0 ? "✦" : "•", 29, WinGold);
            _sparks[i].enabled = false;
        }
        _featurePlate = Panel(overlay, "FeatureDisplay", 286, 367, 768, 422);
        _featurePlate.raycastTarget = true;
        _headline = DisplayText(_featurePlate.transform, "FeatureTitle", 76, 49, 616, 48, "", 38, WinGold);
        AddImage(_featurePlate.transform, "GoldDivider", 102, 109, 564, 2).color = new Color32(157, 94, 58, 255);
        _featureStat = DisplayText(_featurePlate.transform, "FeatureStat", 90, 124, 588, 31, "", 23, WinGold);
        _featureDigits = DisplayText(_featurePlate.transform, "FeatureAmount", 115, 152, 538, 85, "", 74, WinGold);
        _detail = DisplayText(_featurePlate.transform, "FeatureDetail", 91, 245, 586, 44, "", 25, WildViolet);
        _continueResult = ConsoleButton(_featurePlate.transform, "Continue", 236, 314, 296, 65,
            "ПРОДОЛЖИТЬ", 27, () => _resultAcknowledged = true, out _);
        _featurePlate.gameObject.SetActive(false);

        BuildCollection(chest);
    }

    private static void AddOutline(Text text)
    {
        text.raycastTarget = false;
        var edge = text.gameObject.AddComponent<Outline>();
        edge.effectDistance = new Vector2(3, -3);
        edge.effectColor = new Color32(21, 10, 15, 255);
    }

    private void ClearEffects()
    {
        foreach (var frame in _winFrames) { frame.enabled = false; frame.color = Color.white; }
        foreach (var line in _lineSegments) line.enabled = false;
        foreach (var spark in _sparks) spark.enabled = false;
        ClearSymbolActions();
        System.Array.Clear(_wildRevealed, 0, _wildRevealed.Length);
        _shade.enabled = false;
        _featurePlate.gameObject.SetActive(false);
    }

    private void ShowLocks(int captured, bool keepRevealed = false)
    {
        for (int column = 0; column < Columns; column++)
            for (int row = 0; row < Rows; row++)
            {
                bool locked = MimicChestRules.IsCaptured(captured, row, column);
                var tile = _wildTiles[row, column];
                bool revealed = keepRevealed && _wildRevealed[row, column] > 0;
                tile.gameObject.SetActive(locked || revealed);
                _lockFrames[row, column].color = locked ? WinGold : WildViolet;
                if (!revealed) tile.localScale = Vector3.one;
            }
    }

    private int RevealWilds(int[,] grid, int column, int prior)
    {
        int revealed = 0;
        for (int row = 0; row < Rows; row++)
        {
            if (grid[row, column] != MimicChestRules.Wild || MimicChestRules.IsCaptured(prior, row, column)) continue;
            _wildRevealed[row, column] = Time.unscaledTime;
            _wildTiles[row, column].gameObject.SetActive(true);
            _wildTiles[row, column].localScale = Vector3.one * .65f;
            revealed++;
        }
        return revealed;
    }

    private void UpdateWilds(float now)
    {
        for (int row = 0; row < Rows; row++)
            for (int column = 0; column < Columns; column++)
            {
                float started = _wildRevealed[row, column];
                if (started <= 0) continue;
                float progress = Mathf.Clamp01((now - started) / .44f);
                float scale = Mathf.Lerp(.65f, 1, progress) + Mathf.Sin(progress * Mathf.PI) * .43f;
                _wildTiles[row, column].localScale = Vector3.one * scale;
            }
    }

    private IEnumerator Present(MimicChestSession.Receipt receipt)
    {
        ShowLocks(receipt.captured, true);
        bool big = receipt.payout >= 8 * MimicChestRules.SpinCost;
        bool wildLanded = false;
        foreach (float time in _wildRevealed) wildLanded |= time > 0;
        int lines = 0;
        foreach (int length in receipt.lengths) if (length > 0) lines++;
        float duration = lines > 0 ? Mathf.Max((lines + (big ? .35f : .2f)) * PaylineBeat, 1.08f) : wildLanded ? .4f : 0;
        var profile = MimicChestSession.Instance.LocalProfile;
        DisplayBonus(profile?.remaining ?? 0, receipt.endedBonus);
        _winLabel.text = big ? "КРУПНЫЙ ВЫИГРЫШ" : "ВЫИГРЫШ";
        _winDigits.text = "0";
        if (big)
            foreach (var spark in _sparks) spark.enabled = true;

        if (receipt.payout > 0)
            _audio.Play(big ? MimicChestAudio.Cue.BigWin : MimicChestAudio.Cue.Win, .83f);
        else if (!wildLanded && !receipt.startedBonus && !receipt.endedBonus)
            _audio.Play(MimicChestAudio.Cue.NoPayout, .63f);

        int lastLine = -1;
        int previousCount = 0;
        float nextTick = 0;
        for (float t = 0; t < duration && _modal.activeInHierarchy; t += Time.unscaledDeltaTime)
        {
            UpdateWilds(Time.unscaledTime);
            if (lines > 0)
            {
                int index = Mathf.Min(lines - 1, Mathf.FloorToInt(t / PaylineBeat));
                if (index != lastLine)
                {
                    if (index > 0) _audio.Play(MimicChestAudio.Cue.WinningLine, .58f);
                    lastLine = index;
                }
                float phase = Mathf.Clamp01(t / PaylineBeat - index);
                ShowPayline(receipt.lengths, ActivePayline(receipt.lengths, index), phase);
                float progress = Mathf.Clamp01(t / (duration * .75f));
                int count = Mathf.RoundToInt(receipt.payout * (1 - Mathf.Pow(1 - progress, 2)));
                _winDigits.text = "+" + count;
                if (count != previousCount && t >= nextTick)
                {
                    _audio.Play(MimicChestAudio.Cue.PayoutTick, .43f);
                    nextTick = t + .095f;
                }
                previousCount = count;
                if (big) ScatterSparks(t / duration, true);
            }
            yield return null;
        }
        ClearEffects();
        if (!_modal.activeInHierarchy) yield break;
        if (receipt.startedBonus) _audio.Play(MimicChestAudio.Cue.FreeSpinsTrigger, .88f);
        if (!receipt.endedBonus) yield break;

        _audio.Play(MimicChestAudio.Cue.FreeSpinsResult, .88f);
        _shade.enabled = true;
        _featurePlate.gameObject.SetActive(true);
        _headline.text = "ИТОГИ ФРИСПИНОВ";
        _featureStat.text = "ВЫИГРЫШ ЗА СЕРИЮ";
        _featureDigits.text = "+" + receipt.bonusTotal;
        var skin = MimicChestSkins.Find(receipt.reward);
        _detail.text = skin != null ? $"Награда · {skin.name} · {MimicChestSkins.RarityName(receipt.rarity)}" : $"Награда · осколки +{receipt.shards}";
        _resultAcknowledged = false;
        _continueResult.Select();

        var plate = _featurePlate.rectTransform;
        plate.pivot = Vector2.one * .5f;
        plate.anchoredPosition = new Vector2(670, -578);
        foreach (var spark in _sparks) spark.enabled = true;
        bool rewardPlayed = false;
        for (float t = 0; _modal.activeInHierarchy && !_resultAcknowledged;
             t += Time.unscaledDeltaTime)
        {
            if (skin != null && !rewardPlayed && t >= 1.65f)
            {
                _audio.Play(MimicChestAudio.Cue.SkinReward, .66f);
                rewardPlayed = true;
            }
            float appear = Mathf.Clamp01(t / .35f);
            float bounce = Mathf.Sin(appear * Mathf.PI);
            plate.localScale = Vector3.one * (Mathf.Lerp(.85f, 1, appear) + .09f * bounce);
            ScatterSparks(Mathf.Clamp01(t / 1.7f), true);
            yield return null;
        }
        plate.localScale = Vector3.one;
        ClearEffects();
    }

    private static int ActivePayline(int[] lengths, int index)
    {
        for (int i = 0; i < lengths.Length; i++)
            if (lengths[i] > 0 && index-- == 0) return i;
        return 0;
    }

    private void ShowPayline(int[] lengths, int line, float progress)
    {
        foreach (var segment in _lineSegments) segment.enabled = false;
        foreach (var frame in _winFrames) frame.enabled = false;
        ClearSymbolActions();
        int[] rows = MimicChestRules.Lines[line];
        float impact = Mathf.Sin(Mathf.PI * progress);
        for (int i = 0; i < lengths[line]; i++)
        {
            int row = rows[i];
            var frame = _winFrames[row, i];
            frame.enabled = true;
            frame.color = Color.Lerp(WinGold, Color.white, impact);
            AnimateWinningSymbol(row, i, _grid[row, i], Mathf.Clamp01((progress - .022f * i) / .89f));
            if (i == lengths[line] - 1) continue;
            var segment = _lineSegments[line, i];
            segment.enabled = true;
            segment.color = new Color(1, .73f, .22f, .56f + .32f * impact);
        }
    }

    private void ScatterSparks(float progress, bool big)
    {
        float scale = big ? 1f : .62f;
        for (int i = 0; i < _sparks.Length; i++)
        {
            float angle = i * 2.39996f;
            float travel = (95 + i * 8) * (1 - Mathf.Pow(1 - progress, 2)) * scale;
            var spark = _sparks[i];
            spark.color = new Color(1, .73f + .2f * (i % 2), .30f, 1 - progress);
            Place(spark.rectTransform, 652 + Mathf.Cos(angle) * travel * 1.65f,
                565 + Mathf.Sin(angle) * travel, 36, 36);
        }
    }

    private void ToggleCollection()
    {
        if (_spinning) return;
        _helpPanel.gameObject.SetActive(false);
        _collectionPanel.gameObject.SetActive(!_collectionPanel.gameObject.activeSelf);
        _seenRedemptions = MimicChestSession.Instance.LocalProfile?.redemptionCount ?? 0;
        _collectionStatus.text = string.Empty;
        RefreshCollection();
    }

    private void BuildCollection(Transform chest)
    {
        _collectionPanel = AddRect(chest, "SkinCollection", 235, 312, 870, 540);
        Panel(_collectionPanel, "CollectionBezel", 0, 0, 870, 540).raycastTarget = true;
        DisplayText(_collectionPanel, "Title", 128, 48, 614, 43, "КОЛЛЕКЦИЯ СКИНОВ", 35, WinGold);
        _collectionShards = DisplayText(_collectionPanel, "Shards", 123, 112, 624, 36, "", 24, WildViolet);
        _collectionStatus = DisplayText(_collectionPanel, "Status", 110, 423, 650, 36, "", 23, WinGold);
        ConsoleButton(_collectionPanel, "CloseCollection", 729, 44, 62, 46, "×", 26,
            () => _collectionPanel.gameObject.SetActive(false), out _);
        for (int i = 0; i < _redeemButtons.Length; i++)
        {
            int rarity = i + 1;
            int y = 164 + i * 80;
            _collectionCounts[i] = DisplayText(_collectionPanel, "RarityCount", 98, y + 4, 325, 54, "", 27, WinGold);
            _redeemButtons[i] = ConsoleButton(_collectionPanel, "Redeem" + rarity, 440, y, 326, 62, "", 24,
                () => MimicChestSession.Instance.RedeemRandomSkin(rarity), out _redeemLabels[i]);
        }
        _collectionPanel.gameObject.SetActive(false);
    }

    private void RefreshCollection()
    {
        var profile = MimicChestSession.Instance.LocalProfile;
        if (profile != null && profile.redemptionCount != _seenRedemptions)
        {
            _seenRedemptions = profile.redemptionCount;
            var reward = MimicChestSkins.Find(profile.redeemedSkin);
            if (reward != null) _collectionStatus.text = $"Открыт скин «{reward.name}»";
        }
        _collectionShards.text = profile == null ? "Подключение…" : $"ОСКОЛКИ  ·  {profile.shards}";
        for (int i = 0; i < _redeemButtons.Length; i++)
        {
            int rarity = i + 1, total = 0, unlocked = 0;
            foreach (var skin in MimicChestSkins.All)
            {
                if (skin.rarity != rarity) continue;
                total++;
                if (profile?.unlocked.Contains(skin.id) == true) unlocked++;
            }
            int price = MimicChestSkins.Price(rarity);
            _collectionCounts[i].text = $"{CollectionTitles[i]}  ·  {unlocked}/{total}";
            _redeemLabels[i].text = unlocked < total ? $"Случайный за {price}" : "Собрано";
            _redeemButtons[i].interactable = unlocked < total && profile != null && profile.shards >= price;
        }
    }
}