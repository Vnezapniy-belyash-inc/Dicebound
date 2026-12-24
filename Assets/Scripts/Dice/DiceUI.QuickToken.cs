using System.Collections.Generic;
using System.Linq;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;

public partial class DiceUI
{
    private const string QuickTokenPinPreference = "Dicebound.QuickTokenPinned";
    private readonly Dictionary<ulong, QuickTokenDraft> _quickTokenDrafts = new();
    private int _quickDraftScene = int.MinValue;
    private NetworkManager _quickDraftSession;
    private bool QuickTokenPinned => PlayerPrefs.GetInt(QuickTokenPinPreference, 0) != 0;
    private Vector2 _quickTokenPointer;
    private Text _quickTokenError;

    private sealed class QuickTokenDraft
    {
        public TokenController Token;
        public bool Master, CanRename;
        public string[] Baseline, Values;
        public readonly Dictionary<string, float> Scroll = new();
    }

    private static bool CanRenameQuickToken(TokenController token) =>
        token.CanEditMasterStats || (!token.IsHost && token.IsSpawner);

    private static string[] ReadQuickTokenValues(TokenController token)
    {
        if (!token.CanEditMasterStats) return new[] { token.TokenName };
        var data = token.CaptureMasterData();
        return new[] { token.TokenName, data.currentHp.ToString(), data.maxHp.ToString(),
            data.armorClass.ToString(), token.VisionFeet.ToString() };
    }

    private void RefreshQuickTokenDrafts()
    {
        int scene = TokenController.FormationSceneVersion;
        var network = NetworkManager.Singleton;
        if (_quickDraftScene != scene || _quickDraftSession != network || network?.IsConnectedClient != true)
        {
            _quickTokenDrafts.Clear();
            _quickDraftScene = scene;
            _quickDraftSession = network;
            if (_nativeDrawerKind == "token-quick") NativeCloseDrawer();
        }

        foreach (var pair in _quickTokenDrafts.ToArray())
        {
            var draft = pair.Value;
            var token = draft.Token;
            if (token != null && token.IsSpawned && token.IsVisibleToLocalPlayer &&
                draft.Master == token.CanEditMasterStats && draft.CanRename == CanRenameQuickToken(token)) continue;
            _quickTokenDrafts.Remove(pair.Key);
            if (_nativeDrawerKind == "token-quick" && _nativeToken == token) NativeCloseDrawer();
        }
    }

    private QuickTokenDraft GetTokenDraft(TokenController token)
    {
        RefreshQuickTokenDrafts();
        ulong id = token.NetworkObjectId;
        if (!_quickTokenDrafts.TryGetValue(id, out var draft))
        {
            string[] snapshot = ReadQuickTokenValues(token);
            draft = new QuickTokenDraft
            {
                Token = token,
                Master = token.CanEditMasterStats,
                CanRename = CanRenameQuickToken(token),
                Baseline = snapshot,
                Values = (string[])snapshot.Clone()
            };
            _quickTokenDrafts[id] = draft;
        }
        else if (draft.Baseline.SequenceEqual(draft.Values))
        {
            draft.Baseline = ReadQuickTokenValues(token);
            draft.Values = (string[])draft.Baseline.Clone();
        }

        return draft;
    }

    public void OpenQuickToken(TokenController token, Vector2 pointer)
    {
        if (token == null || !token.IsSpawned || !token.IsVisibleToLocalPlayer || !AtlasInterfaceActive) return;
        ulong id = token.NetworkObjectId;
        var draft = GetTokenDraft(token);
        NativeDrawer("Быстрые свойства", "token-quick");
        _nativeToken = token;
        if (_nativeDrawer.parent is RectTransform parent)
            RectTransformUtility.ScreenPointToLocalPointInRectangle(parent, pointer, null, out _quickTokenPointer);

        if (CharacterSheetUI.Instance?.CanOpenLinkedSheet(token.SceneId) == true)
            AtlasUi.Button(_nativeDrawerContent, "Открыть лист персонажа Dicebound",
                () => { if (token != null) CharacterSheetUI.Instance?.OpenLinkedSheet(token.SceneId); });
        else if (!token.IsHidden && (draft.Master || token.ControllerClientId == Unity.Netcode.NetworkManager.Singleton.LocalClientId))
            AtlasUi.Button(_nativeDrawerContent, "Привязать персонажа к токену",
                () => { if (token != null) CharacterSheetUI.Instance?.LinkToken(token.SceneId); }, primary: true);

        Field("Имя", 0, draft.CanRename);
        if (draft.Master)
        {
            Field("ХП", 1, true);
            Field("Максимум ХП", 2, true);
            Field("КД", 3, true);
            Field("Обзор, фт.", 4, true);
        }
        else
        {
            if (token.DisplayedCurrentHp >= 0 && token.DisplayedMaxHp > 0)
                AtlasUi.Text(_nativeDrawerContent, $"ХП  {token.DisplayedCurrentHp} / {token.DisplayedMaxHp}");
            if (token.DisplayedArmorClass >= 0)
                AtlasUi.Text(_nativeDrawerContent, $"КД  {token.DisplayedArmorClass}");
        }
        if (draft.CanRename)
        {
            AtlasUi.Button(_nativeDrawerContent, "Изображение…", token.AtlasLoadPortrait);
            AtlasUi.Paragraph(_nativeDrawerContent, "Портрет сохраняется отдельно сразу после загрузки.", 13);
        }
        _quickTokenError = AtlasUi.Paragraph(_nativeDrawerContent, "", 14);
        _quickTokenError.color = AtlasUi.Danger;
        _quickTokenError.gameObject.SetActive(false);

        var actions = AtlasUi.Row(_nativeDrawerContent, "QuickTokenActions", 36, 5);
        if (draft.CanRename || draft.Master)
            AtlasUi.Button(actions, "Применить", () => ApplyQuickToken(draft), primary: true);
        AtlasUi.Button(actions, "Отмена", () =>
        {
            NativeCloseDrawer();
            _quickTokenDrafts.Remove(id);
        });
        AtlasUi.Button(_nativeDrawerContent, "Все свойства", () => AtlasTokenDetails(token));
        AtlasUi.Button(_nativeDrawerContent, QuickTokenPinned ? "Открепить" : "Закрепить справа", () =>
        {
            PlayerPrefs.SetInt(QuickTokenPinPreference, QuickTokenPinned ? 0 : 1);
            PlayerPrefs.Save();
            OpenQuickToken(token, pointer);
        });

        RestoreTokenDraftScroll(draft);
        NativeLayout();

        void Field(string label, int index, bool editable)
        {
            var row = AtlasUi.Row(_nativeDrawerContent, label, 36, 6);
            var caption = AtlasUi.Text(row, label);
            AtlasUi.Width(caption, 106);
            if (!editable)
            {
                AtlasUi.Text(row, draft.Values[index]);
                return;
            }
            TokenDraftInput(row, draft, index, label);
        }
    }

    private void ApplyQuickToken(QuickTokenDraft draft)
    {
        var token = draft.Token;
        if (token == null || !token.IsSpawned || !token.IsVisibleToLocalPlayer ||
            token.CanEditMasterStats != draft.Master || CanRenameQuickToken(token) != draft.CanRename)
        {
            NativeCloseDrawer();
            return;
        }

        var current = ReadQuickTokenValues(token);
        if (!current.SequenceEqual(draft.Baseline))
        {
            Error("Параметры изменились. Нажмите «Отмена» и откройте свойства снова.");
            return;
        }

        string name = draft.Values[0].Trim();
        if (draft.CanRename && name.Length == 0)
        {
            Error("Укажите имя токена.");
            return;
        }

        if (draft.Master)
        {
            if (!int.TryParse(draft.Values[1], out int hp) || !int.TryParse(draft.Values[2], out int max) ||
                hp < 0 || hp > max || max > 999999) { Error("ХП должны быть от 0 до максимума. Предел максимума — 999999."); return; }
            if (!int.TryParse(draft.Values[3], out int ac) || ac < 0 || ac > 999)
            { Error("КД должен быть от 0 до 999."); return; }
            if (!int.TryParse(draft.Values[4], out int vision) || vision < 0 || vision > TokenController.MaxVisionFeet)
            { Error($"Обзор должен быть от 0 до {TokenController.MaxVisionFeet} футов."); return; }

            if (name != current[0] && !token.ServerRename(NetworkManager.ServerClientId, name))
            { Error("Имя не сохранено. Проверьте права на токен."); return; }
            if (draft.Values[1] != current[1] || draft.Values[2] != current[2]) token.ServerSetHealth(hp, max);
            if (draft.Values[3] != current[3]) token.ServerSetArmorClass(ac);
            if (draft.Values[4] != current[4]) token.RequestSetVision(vision);
            NativeCloseDrawer();
            _quickTokenDrafts.Remove(token.NetworkObjectId);
        }
        else if (draft.CanRename && name != current[0])
        {
            token.RequestRename(name);
            NativeCloseDrawer();
            _quickTokenDrafts.Remove(token.NetworkObjectId);
        }

        void Error(string text)
        {
            _quickTokenError.text = text;
            _quickTokenError.gameObject.SetActive(true);
        }
    }

    private void StoreQuickTokenScroll()
    {
        if (_nativeDrawerKind == null || _nativeToken == null ||
            !_quickTokenDrafts.TryGetValue(_nativeToken.NetworkObjectId, out var draft)) return;
        draft.Scroll[_nativeDrawerKind] = _nativeDrawer.GetComponent<ScrollRect>().verticalNormalizedPosition;
    }

    private static InputField TokenDraftInput(Transform parent, QuickTokenDraft draft, int index, string caption)
    {
        var input = AtlasUi.Input(parent, draft.Values[index], caption);
        input.characterLimit = index == 0 ? 64 : 7;
        if (index != 0) input.contentType = InputField.ContentType.IntegerNumber;
        input.onValueChanged.AddListener(value => draft.Values[index] = value);
        return input;
    }

    private void RestoreTokenDraftScroll(QuickTokenDraft draft)
    {
        if (_nativeDrawerKind == null || !draft.Scroll.TryGetValue(_nativeDrawerKind, out float scroll)) scroll = 1;
        LayoutRebuilder.ForceRebuildLayoutImmediate(_nativeDrawerContent);
        _nativeDrawer.GetComponent<ScrollRect>().verticalNormalizedPosition = scroll;
    }

    private void UpdateDraftFields(QuickTokenDraft draft, int first, int last)
    {
        var current = ReadQuickTokenValues(draft.Token);
        for (int i = first; i <= last; i++)
            draft.Baseline[i] = draft.Values[i] = current[i];
    }

    private void LayoutQuickToken(float top)
    {
        if (_nativeDrawerKind != "token-quick" || QuickTokenPinned) return;
        var bounds = _nativeRoot.rect;
        float width = Mathf.Min(324, Mathf.Max(0, bounds.width - AtlasLeft - 24));
        float height = Mathf.Min(LayoutUtility.GetPreferredHeight(_nativeDrawerContent) + 10,
            Mathf.Max(0, bounds.height - top - 26));
        float x = _quickTokenPointer.x - bounds.xMin;
        float y = bounds.yMax - _quickTokenPointer.y;
        float left = x + 20 + width <= bounds.width - 12 ? x + 20 : x - width - 20;
        left = Mathf.Clamp(left, AtlasLeft + 12, Mathf.Max(AtlasLeft + 12, bounds.width - width - 12));
        float offset = Mathf.Clamp(y, top, Mathf.Max(top, bounds.height - height - 12));
        _nativeDrawer.sizeDelta = new Vector2(width, height);
        _nativeDrawer.anchoredPosition = new Vector2(left + width - bounds.width, -offset);
    }
}

