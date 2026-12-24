using System.Collections;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;
using Button = UnityEngine.UI.Button;
using Image = UnityEngine.UI.Image;
using RawImage = UnityEngine.UI.RawImage;
using Text = UnityEngine.UI.Text;

/// <summary>Local easter egg, opened by typing its code outside text fields.</summary>
public sealed partial class MimicChestWindow : MonoBehaviour
{
    private const string ResourcePath = "UI/MimicChest/";
    private const int ForegroundOrder = short.MaxValue;
    // Physical positions for БУРМАЛДА on a Russian keyboard.
    private static readonly Key[] OpenCode = { Key.Comma, Key.E, Key.H, Key.V, Key.F, Key.K, Key.L, Key.F };
    private static readonly Key[] MoneyCode = { Key.H, Key.E, Key.S, Key.O, Key.Y, Key.A, Key.M };
    private const int Rows = MimicChestRules.Rows;
    private const int Columns = MimicChestRules.Columns;
    private const int CellSize = 196;
    private const int SymbolSize = 164;
    private const int ReelX = 180;
    private const int ReelY = 290;
    private const int SymbolInset = (CellSize - SymbolSize) / 2;
    private const int ReelInteriorInset = 17;
    private const int ReelInteriorWidth = CellSize - 2 * ReelInteriorInset;

    private readonly System.Random _random = new();
    private readonly RectTransform[,] _beltCells = new RectTransform[Rows + 1, Columns];
    private readonly RawImage[,] _symbols = new RawImage[Rows + 1, Columns];
    private readonly RawImage[,] _winFrames = new RawImage[Rows, Columns];
    private GameObject _modal;
    private MimicChestAudio _audio;
    private RectTransform _chestRect;
    private RawImage _leverReady, _leverPulled;
    private Button _spinButton;
    private Texture2D[] _symbolTextures;
    private int[,] _grid;
    private int _balanceValue = 0;
    private int _openPosition, _moneyPosition, _queuedGrants;
    private bool _openQueued;
    private bool _spinning;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Bootstrap()
    {
        var root = new GameObject("MimicChest");
        DontDestroyOnLoad(root);
        root.AddComponent<MimicChestSession>();
        root.AddComponent<MimicChestWindow>();
    }

    private void Start()
    {
        MimicChestSession.Instance.Rolled += ReceiveRoll;
        MimicChestSession.Instance.SpinRejected += RejectSpin;
        MimicChestSession.Instance.ProfileChanged += RefreshProfile;
    }
    private void RejectSpin()
    {
        bool wasWaiting = _requestDeadline > 0;
        _requestDeadline = 0;
        _spinning = false;
        if (wasWaiting) _audio?.Play(MimicChestAudio.Cue.Denied);
        if (_spinButton != null) RefreshBalance();
    }
    private UnityEngine.UI.Outline _leverOutline;

    private float _requestDeadline;
    private void ReceiveRoll(MimicChestSession.Receipt result)
    {
        if (_modal == null) return;
        var grid = result?.Grid();
        if (grid == null || result.lengths == null || result.lengths.Length != MimicChestRules.Lines.Length ||
            System.Array.Exists(result.lengths, length => length < 0 || length > Columns))
        {
            RejectSpin();
            return;
        }
        _spinning = true;
        StartCoroutine(Spin(result, grid));
    }

    private void Update()
    {
        if (_bonusGlow != null && _bonusGlow.isActiveAndEnabled)
            _bonusGlow.color = new Color(1, 1, 1, .84f + .16f * Mathf.Sin(Time.unscaledTime * 2.6f));
        if (_leverOutline != null)
        {
            _leverOutline.enabled = _spinButton.interactable;
            _leverOutline.effectColor = new Color(1f, .78f, .04f, Mathf.Lerp(.12f, .32f, .5f + .5f * Mathf.Sin(Time.unscaledTime * 3f)));
        }
        if (_openQueued)
        {
            _openQueued = false;
            OpenChest();
        }
        if (_queuedGrants > 0)
        {
            for (int i = 0; i < _queuedGrants; i++)
                MimicChestSession.Instance.RedeemMoneyCode();
            _queuedGrants = 0;
        }
        if (_spinning && _requestDeadline > 0 && Time.unscaledTime > _requestDeadline)
            RejectSpin();

    }

    private void OnEnable() => InputSystem.onEvent += ReadKeyboardEvent;

    private void OnDisable()
    {
        InputSystem.onEvent -= ReadKeyboardEvent;
        _audio?.StopAll();
        ResetCode();
    }

    private void OnApplicationFocus(bool focused)
    {
        if (!focused) ResetCode();
    }

    private void ResetCode()
    {
        _openPosition = _moneyPosition = _queuedGrants = 0;
        _openQueued = false;
    }

    private void ReadKeyboardEvent(InputEventPtr inputEvent, InputDevice device)
    {
        if (device is not Keyboard keyboard ||
            (!inputEvent.IsA<StateEvent>() && !inputEvent.IsA<DeltaStateEvent>())) return;

        bool chestOpen = _modal != null && _modal.activeInHierarchy;
        bool allowMoney = GameplayInputGate.AllowsKeyboardHotkeys ||
            (chestOpen && !GameplayInputGate.IsTextInputFocused && !GameplayInputGate.IsHostCurtainBlocking &&
             !HostSceneCurtain.IsLoadingScreenVisible);
        if (!allowMoney || keyboard.ctrlKey.isPressed || keyboard.altKey.isPressed ||
            keyboard.leftMetaKey.isPressed || keyboard.rightMetaKey.isPressed)
        {
            ResetCode();
            return;
        }

        foreach (var control in inputEvent.EnumerateChangedControls(keyboard))
        {
            if (control is not KeyControl key || key.ReadValueFromEvent(inputEvent) < .5f ||
                key.keyCode is Key.LeftShift or Key.RightShift) continue;
            if (!chestOpen && AdvanceCode(key.keyCode, OpenCode, ref _openPosition)) _openQueued = true;
            if (AdvanceCode(key.keyCode, MoneyCode, ref _moneyPosition)) _queuedGrants++;
        }
    }

    private void OpenChest()
    {
        if (_modal == null) BuildWindow();
        if (EventSystem.current == null)
            new GameObject("EventSystem", typeof(EventSystem), typeof(InputSystemUIInputModule));
        _modal.SetActive(true);
        _audio.Play(MimicChestAudio.Cue.Open, .78f);
        RefreshProfile();
    }

    private void LateUpdate()
    {
        if (_modal == null || !_modal.activeInHierarchy) return;

        // LocalUiScale can raise the canvas scale above the size that fits this fixed artwork.
        var viewport = ((RectTransform)_modal.transform).rect.size;
        var design = _chestRect.sizeDelta;
        float scale = Mathf.Clamp01(Mathf.Min((viewport.x - 12) / design.x, (viewport.y - 12) / design.y));
        _chestRect.localScale = new Vector3(scale, scale, 1f);
    }

    private static bool AdvanceCode(Key key, Key[] code, ref int position)
    {
        position = key == code[position] ? position + 1 : key == code[0] ? 1 : 0;
        if (position < code.Length) return false;
        position = 0;
        return true;
    }

    private void BuildWindow()
    {
        var screen = new GameObject("MimicChestCanvas", typeof(Canvas), typeof(CanvasScaler));
        screen.transform.SetParent(transform, false);
        var canvas = screen.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = ForegroundOrder;
        var scaler = screen.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1460, 1280);
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;

        var chest = new GameObject("Chest", typeof(RectTransform)).GetComponent<RectTransform>();
        _chestRect = chest;
        chest.SetParent(screen.transform, false);
        chest.anchorMin = chest.anchorMax = chest.pivot = new Vector2(0.5f, 0.5f);
        chest.sizeDelta = new Vector2(1340, 1174);
        AddImage(chest, "ChestInterior", 175, 280, 990, 610).color = new Color32(24, 13, 9, 255);
        AddImage(chest, "Cabinet", 0, 0, 1340, 1174, Load("machine-background"));

        _symbolTextures = System.Array.ConvertAll(MimicChestRules.SymbolNames, name => Load("ReelSymbols/" + name));
        var reel = Load("reel-frame");
        var highlight = Load("winning-cell-frame");
        for (int column = 0; column < Columns; column++)
        {
            int x = ReelX + column * CellSize;
            AddImage(chest, "Reel", x, ReelY, CellSize, Rows * CellSize, reel);
            var clip = AddRect(chest, "ReelInterior", x + ReelInteriorInset, ReelY + ReelInteriorInset,
                ReelInteriorWidth, Rows * CellSize - 2 * ReelInteriorInset);
            clip.gameObject.AddComponent<RectMask2D>();
            for (int i = 0; i <= Rows; i++)
            {
                var cell = AddImage(clip, "BeltCell", 0, 0, ReelInteriorWidth, CellSize, reel);
                // Repeat the middle section of the reel artwork, including its top divider.
                cell.uvRect = new Rect(0.09f, 0.34f, 0.82f, 0.32f);
                _beltCells[i, column] = cell.rectTransform;
                _symbols[i, column] = AddImage(cell.transform, "Symbol", SymbolInset - ReelInteriorInset,
                    SymbolInset, SymbolSize, SymbolSize);
            }
            for (int row = 0; row < Rows; row++)
            {
                _winFrames[row, column] = AddImage(chest, "WinningCell", x - 1,
                    ReelY + row * CellSize - 4, 198, 204, highlight);
                _winFrames[row, column].enabled = false;
            }
        }

        BuildBonusGlow(chest);

        _leverReady = AddImage(chest, "LeverRaised", 1121, 404, 226, 452, Load("pull-lever-front-ready"));
        _leverPulled = AddImage(chest, "LeverPulled", 1146, 658, 176, 191, Load("pull-lever-front-pulled"));
        _leverPulled.enabled = false;
        _leverOutline = _leverReady.gameObject.AddComponent<UnityEngine.UI.Outline>();
        _leverOutline.effectDistance = new Vector2(8, -8);
        _leverOutline.useGraphicAlpha = true;
        _leverButton = AddButton(chest, "PullLever", 1121, 404, 219, 452, Color.clear);
        _leverButton.onClick.AddListener(StartSpin);

        var close = BuildConsole(chest);
        _modal = UiModalScope.Wrap(chest.gameObject, close);
        _modal.GetComponent<Canvas>().sortingOrder = ForegroundOrder;
        _modal.GetComponent<UiModalScope>().dismiss = Close;
        _audio = _modal.AddComponent<MimicChestAudio>();
        _audio.Preload();
        BuildEffects(chest);
        BuildHelp(chest);
        _grid = MimicChestSession.Instance.LocalProfile?.receipt?.Grid() ?? MimicChestRules.Roll(_random);
        ShowGrid();
        RefreshProfile();
    }

    private void Close()
    {
        if (_continueResult != null && _continueResult.gameObject.activeInHierarchy)
        {
            _resultAcknowledged = true;
            return;
        }
        _collectionPanel.gameObject.SetActive(false);
        if (_helpPanel != null) _helpPanel.gameObject.SetActive(false);
        _modal.SetActive(false);
        ResetCode();
    }

    private void StartSpin()
    {
        if (_spinning || !MimicChestSession.Instance.CanSpin) return;
        _requestDeadline = Time.unscaledTime + 8;
        _spinning = true;
        if (!MimicChestSession.Instance.Spin()) RejectSpin();
        else RefreshBalance();
    }

    private IEnumerator Spin(MimicChestSession.Receipt receipt, int[,] result)
    {
        _requestDeadline = 0;
        ClearEffects();
        ShowLocks(receipt.before);
        _collectionPanel.gameObject.SetActive(false);
        _helpPanel.gameObject.SetActive(false);
        _spinButton.interactable = _leverButton.interactable = false;
        _audio.StartReels(receipt.free);
        var belts = new int[Columns][];
        for (int column = 0; column < Columns; column++)
        {
            int steps = 7 + column * 2;
            var belt = new int[steps + Rows + 1];
            for (int i = 0; i < belt.Length; i++) belt[i] = _random.Next(MimicChestRules.Wild);
            for (int row = 0; row < Rows; row++)
            {
                belt[row + 1] = result[row, column];
                belt[steps + row + 1] = _grid[row, column];
            }
            belts[column] = belt;
        }

        float elapsed = 0;
        const float firstStop = 0.72f;
        const float stopInterval = 0.17f;
        const float leverHold = 0.23f;
        const float lastStop = firstStop + (Columns - 1) * stopInterval;
        int stopped = 0;
        while (true)
        {
            _leverReady.enabled = elapsed >= leverHold;
            _leverPulled.enabled = elapsed < leverHold;
            for (int column = 0; column < Columns; column++)
            {
                float progress = Mathf.Clamp01(elapsed / (firstStop + column * stopInterval));
                DrawBelt(column, belts[column], progress);
            }
            while (stopped < Columns && (elapsed >= lastStop || elapsed >= firstStop + stopped * stopInterval))
                RevealReel(result, stopped++, receipt);
            _audio.UpdateReelGain(Columns - stopped, lastStop - elapsed);
            UpdateWilds(Time.unscaledTime);
            if (stopped == Columns) break;
            yield return null;
            elapsed = Mathf.Min(lastStop, elapsed + Time.unscaledDeltaTime);
        }

        _grid = result;
        ShowGrid();
        _leverReady.enabled = true;
        _leverPulled.enabled = false;
        if (_modal.activeInHierarchy) yield return Present(receipt);
        else ClearEffects();

        _spinning = false;
        RefreshProfile();
        if (receipt.endedBonus && _modal.activeInHierarchy && _spinButton.interactable)
            _spinButton.Select();
    }

    private void RevealReel(int[,] result, int column, MimicChestSession.Receipt receipt)
    {
        _audio.ReelStopped(column, Columns - column - 1);
        _audio.WildsLanded(RevealWilds(result, column, receipt.before), receipt.free);
    }

    private void DrawBelt(int column, int[] belt, float progress)
    {
        int steps = belt.Length - Rows - 1;
        float remaining = 1 - progress;
        float distance = steps * (1 - remaining * remaining);
        int travelled = Mathf.FloorToInt(distance);
        float shift = (distance - travelled) * CellSize;
        float stretch = 20 * remaining;
        for (int i = 0; i <= Rows; i++)
        {
            var cell = _beltCells[i, column];
            cell.anchoredPosition = new Vector2(0, ReelInteriorInset - (i - 1) * CellSize - shift);
            var symbol = _symbols[i, column];
            symbol.texture = _symbolTextures[belt[steps - travelled + i]] ?? _symbolTextures[6];
            Place(symbol.rectTransform, SymbolInset - ReelInteriorInset, SymbolInset - stretch / 2,
                SymbolSize, SymbolSize + stretch);
            symbol.color = new Color(1, 1, 1, 1 - 0.20f * remaining);
        }
    }

    private void ShowGrid()
    {
        for (int column = 0; column < Columns; column++)
        {
            _beltCells[0, column].anchoredPosition = new Vector2(0, ReelInteriorInset + CellSize);
            for (int row = 0; row < Rows; row++)
            {
                _beltCells[row + 1, column].anchoredPosition = new Vector2(0, ReelInteriorInset - row * CellSize);
                var symbol = _symbols[row + 1, column];
                symbol.color = Color.white;
                symbol.texture = _symbolTextures[_grid[row, column]] ?? _symbolTextures[6];
                Place(symbol.rectTransform, SymbolInset - ReelInteriorInset, SymbolInset,
                    SymbolSize, SymbolSize);
            }
        }
    }

    private void RefreshBalance() => UpdateConsole();

    private void RefreshProfile()
    {
        if (_bankDigits == null || _spinning) return;
        var profile = MimicChestSession.Instance.LocalProfile;
        _balanceValue = profile?.balance ?? 0;
        RefreshBalance();
        DisplayBonus(profile?.remaining ?? 0);
        _winLabel.text = "ВЫИГРЫШ";
        int lastWin = profile?.receipt?.payout ?? 0;
        _winDigits.text = lastWin.ToString();
        if (profile != null && profile.remaining > 0 && profile.receipt?.Grid() is { } savedGrid)
        {
            _grid = savedGrid;
            ShowGrid();
        }
        ShowLocks(profile?.captured ?? 0);
        if (_collectionPanel.gameObject.activeSelf) RefreshCollection();
    }

    private static Texture2D Load(string path) => Resources.Load<Texture2D>(ResourcePath + path);

    private static RectTransform AddRect(Transform parent, string name, float x, float y, float width, float height)
    {
        var rect = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        Place(rect, x, y, width, height);
        return rect;
    }

    private static void Place(RectTransform rect, float x, float y, float width, float height)
    {
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0, 1);
        rect.anchoredPosition = new Vector2(x, -y);
        rect.sizeDelta = new Vector2(width, height);
    }

    private static RawImage AddImage(Transform parent, string name, float x, float y, float width, float height,
        Texture2D texture = null)
    {
        var image = AddRect(parent, name, x, y, width, height).gameObject.AddComponent<RawImage>();
        image.texture = texture;
        image.raycastTarget = false;
        return image;
    }

    private static Button AddButton(Transform parent, string name, float x, float y, float width, float height, Color color)
    {
        var image = AddRect(parent, name, x, y, width, height).gameObject.AddComponent<Image>();
        image.color = color;
        var button = image.gameObject.AddComponent<Button>();
        button.targetGraphic = image;
        button.transition = color.a > 0 ? Selectable.Transition.ColorTint : Selectable.Transition.None;
        return button;
    }

    private static Text AddText(Transform parent, string name, float x, float y, float width, float height,
        string value, int fontSize, Color color)
    {
        var label = AtlasUi.Text(parent, value, fontSize, color);
        label.name = name;
        label.alignment = TextAnchor.MiddleCenter;
        Place(label.rectTransform, x, y, width, height);
        return label;
    }
}
