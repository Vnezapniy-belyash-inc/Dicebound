using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

/// <summary>
/// Перетаскивание дайсов мышкой. Работает с IDice (и локальные Dice, и сетевые NetworkDice).
///   ЛКМ по дайсу          — выбрать (сбрасывает предыдущее выделение)
///   Ctrl+ЛКМ по дайсу     — добавить/убрать из выделения
///   ЛКМ по пустоте        — снять выделение
///   Зажать ЛКМ на пустоте  — выделение прямоугольной областью
///   Ctrl + область        — добавить к выделению
///   Тащить ЛКМ             — двигать все выделенные дайсы
///   Отпустить ЛКМ          — бросить все выделенные с инерцией
/// </summary>
[DefaultExecutionOrder(-30)]
public class DiceDragHandler : MonoBehaviour
{
    private const float dragHeight = DiceMotion.Height;

    [Tooltip("Порог пикселей для начала выделения областью")]
    public float areaThreshold = 5f;

    private readonly List<IDice> _selected = new();
    private readonly Dictionary<IDice, Vector3> _dragStartPositions = new();
    private readonly Dictionary<IDice, Vector3> _dragPreviewPositions = new();
    private readonly Dictionary<NetworkDice, int> _diceDragGestures = new();
    private float _nextDiceMoveSend;
    private bool _isDragging;
    private Vector3 _dragOffset;
    private readonly DiceGesture _gesture = new();
    private Camera _cam;

    // Выделение областью
    private bool _areaSelectPending;
    private bool _isAreaSelecting;
    private bool _areaCtrl;
    private Vector2 _areaStart;
    private Vector2 _areaEnd;



    private readonly HashSet<TokenController> _formation = new();
    private TokenController[] _formationDrag;
    private Vector3[] _formationStarts;
    private Vector3 _formationDestination, _formationPointerOffset;
    private int _formationScene = int.MinValue;
    private Vector2 _formationPress;
    private bool _formationMoved;
    private List<TokenController> _mixedTokens;
    private List<IDice> _mixedDice;
    private readonly List<Vector3> _route = new();
    private GridManager _routeGrid;

    public int SelectedTokenCount => _formation.Count;

    public void ClearFormationSelection() => _formation.Clear();

    private void RefreshFormation()
    {
        int scene = TokenController.FormationSceneVersion;
        if (_formationScene != scene)
        {
            _formationScene = scene;
            ClearFormationSelection();
            CancelActiveDrag();
            ClearMixedSelection();
        }
        _formation.RemoveWhere(token => token == null || !token.CanSelectForMovement);
    }

    private void ToggleFormationMember(TokenController token)
    {
        if (!token.CanSelectForMovement) return;
        ClearSelection();
        if (!_formation.Remove(token) && _formation.Count < TokenController.MaxFormationSize)
            _formation.Add(token);
    }

    private void StartFormationDrag(TokenController leader, Ray ray)
    {
        if (_formation.Any(token => !token.CanGroupPreview)) return;
        ClearSelection();
        _formationDrag = _formation.OrderBy(token => token == leader ? 0 : 1)
            .ThenBy(token => token.NetworkObjectId).ToArray();
        _formationStarts = _formationDrag.Select(token => token.CommittedPosition).ToArray();
        _formationDestination = _formationStarts[0];
        BeginBoardRoutes(NetworkDraggable.NextGesture());
        _formationPress = Mouse.current.position.ReadValue();
        _formationMoved = false;
        var plane = new Plane(Vector3.up, _formationDestination);
        _formationPointerOffset = plane.Raycast(ray, out float distance) ? _formationDestination - ray.GetPoint(distance) : Vector3.zero;
        _routeGrid = FindAnyObjectByType<GridManager>();
        _route.Clear();
    }

    private void UpdateFormationDrag(Mouse mouse)
    {
        if (_formationDrag.Any(token => token == null || !token.CanGroupPreview) || _routeGrid == null)
        {
            EndBoardRoutes();
            _formationDrag = null;
            _route.Clear();
            return;
        }
        Vector2 pointer = mouse.position.ReadValue();
        _formationMoved |= (pointer - _formationPress).sqrMagnitude >= 25;
        var ray = _cam.ScreenPointToRay(pointer);
        var plane = new Plane(Vector3.up, _formationStarts[0]);
        if (!plane.Raycast(ray, out float distance)) return;
        _formationDestination = ray.GetPoint(distance) + _formationPointerOffset;
    }

    private void FinishFormationDrag()
    {
        if (_formationDrag == null) return;
        EndBoardRoutes();
        var leader = _formationDrag[0];
        var members = _formationDrag.Select(token => token.NetworkObjectId).ToArray();
        if (!_formationMoved)
        {
            ClearFormationSelection();
            ToggleFormationMember(leader);
        }
        else leader.RequestFormationMove(members, _formationStarts, _formationDestination, _route.ToArray(), _formationScene);
        _formationDrag = null;
        _route.Clear();
    }

    private void ApplyFormationArea(List<TokenController> tokens)
    {
        ClearSelection();
        if (!_areaCtrl) ClearFormationSelection();
        foreach (var token in tokens)
        {
            if (_formation.Count >= TokenController.MaxFormationSize) break;
            _formation.Add(token);
        }
    }

    private void ClearMixedSelection()
    {
        _mixedTokens = null;
        _mixedDice = null;
    }

    private void DrawMixedSelection()
    {
        GUILayout.BeginArea(new Rect(Screen.width / 2f - 136, Screen.height / 2f - 28, 272, 64), GUI.skin.box);
        GUILayout.Label("Что выделить в рамке?");
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Токены"))
        {
            ApplyFormationArea(_mixedTokens.Where(token => token != null && token.CanSelectForMovement).ToList());
            ClearMixedSelection();
        }
        if (GUILayout.Button("Кубики"))
        {
            ClearFormationSelection();
            if (!_areaCtrl) ClearSelection();
            foreach (var dice in _mixedDice)
                if (IsAlive(dice)) AddToSelection(dice);
            ClearMixedSelection();
        }
        GUILayout.EndHorizontal();
        GUILayout.EndArea();
    }

    private void UpdateRouteKeys(Keyboard keyboard)
    {
        var token = _formationDrag != null ? _formationDrag[0] : _draggedToken;
        if (token == null || token.UsesSingleStep || !GameplayInputGate.AllowsKeyboardHotkeys || keyboard == null) return;
        Vector3 point = _formationDrag != null ? _formationDestination : _tokenPendingPos;
        if (keyboard.spaceKey.wasPressedThisFrame && _route.Count < TokenController.MaxRouteWaypoints) _route.Add(point);
        if (keyboard.backspaceKey.wasPressedThisFrame && _route.Count > 0) _route.RemoveAt(_route.Count - 1);
    }

    private static readonly Color RouteBlue = new(.33f, .85f, 1f, 1f);
    private static readonly Color[] RouteColors =
    {
        new(.33f, .85f, 1f), new(.54f, 1f, .7f), new(.91f, .72f, 1f),
        new(1f, .64f, .67f), new(.73f, .76f, 1f)
    };
    private readonly Dictionary<TokenController, (Vector2Int Start, byte[] Steps)> _localBoardRoutes = new();
    private readonly HashSet<TokenController> _routePublished = new();
    private int _boardRouteGesture, _boardRouteSequence;
    private float _nextBoardRoute;
    private GridManager _visibleRouteGrid;
    private Canvas _boardOverlay;
    private readonly List<BoardOverlayGraphic> _batches = new();
    private readonly List<Text> _captions = new();
    private int _batchCount, _captionCount;

    private Transform BoardOverlay
    {
        get
        {
            if (_boardOverlay == null)
            {
                var root = new GameObject("Board Selection", typeof(RectTransform), typeof(Canvas));
                _boardOverlay = root.GetComponent<Canvas>();
                _boardOverlay.renderMode = RenderMode.ScreenSpaceOverlay;
                // Below board labels (-10), scene menus and all player panels.
                _boardOverlay.sortingOrder = -20;
            }
            return _boardOverlay.transform;
        }
    }

    private void Paint(Rect rect, Color tint, float angle = 0)
    {
        if (_batchCount == 0 || _batches[_batchCount - 1].Full)
        {
            if (_batchCount == _batches.Count)
            {
                var node = AtlasUi.Node(BoardOverlay, "Selection geometry");
                AtlasUi.Fill(node);
                node.pivot = new Vector2(0, 1);
                var graphic = node.gameObject.AddComponent<BoardOverlayGraphic>();
                graphic.raycastTarget = false;
                node.SetAsFirstSibling();
                _batches.Add(graphic);
            }
            _batches[_batchCount++].Begin();
        }
        _batches[_batchCount - 1].Add(rect, tint, angle);
    }

    private void LateUpdate()
    {
        _batchCount = _captionCount = 0;
        if (GameplayInputGate.AllowsImGuiOverlays)
        {
            DrawMovementRoute();
            if (_mixedTokens == null && _isAreaSelecting) DrawArea();
        }
        for (int i = _batchCount; i < _batches.Count; i++) _batches[i].gameObject.SetActive(false);
        for (int i = _captionCount; i < _captions.Count; i++) _captions[i].transform.parent.gameObject.SetActive(false);
    }

    private void BeginBoardRoutes(int gesture)
    {
        _boardRouteGesture = gesture;
        _boardRouteSequence = 0;
        _nextBoardRoute = 0;
    }

    private void EndBoardRoutes()
    {
        foreach (var token in _routePublished)
            if (token != null) token.EndBoardRoute(_boardRouteGesture);
        _routePublished.Clear();
        _localBoardRoutes.Clear();
        _boardRouteGesture = 0;
    }

    private void RefreshBoardRoutes()
    {
        var grid = _routeGrid;
        var leader = _formationDrag != null ? _formationDrag[0] : _draggedToken;
        if (_boardRouteGesture <= 0 || grid == null || leader == null || Time.unscaledTime < _nextBoardRoute) return;
        _nextBoardRoute = Time.unscaledTime + .12f;
        _localBoardRoutes.Clear();
        bool formation = _formationDrag != null;
        Vector3 leadStartWorld = formation ? _formationStarts[0] : leader.CommittedPosition;
        Vector3 leadTargetWorld = formation ? _formationDestination : leader.DisplayPosition;
        var leadStart = grid.GetGridPosition(leadStartWorld);
        var leadTarget = grid.GetGridPosition(leadTargetWorld);
        if (!TokenCellRoute.InBounds(grid, leadStart) || !TokenCellRoute.InBounds(grid, leadTarget)) return;
        bool stepOnly = leader.UsesSingleStep;
        if (stepOnly) leadTarget = MovementRisk.SingleStep(leadStart, leadTarget);

        var geometry = new FogVisibility(SceneEditor.Instance?.Model.Snapshot() ?? new SceneGeometry());
        var fog = FogManager.Instance;
        System.Predicate<Vector2Int> known = leader.IsHost || fog == null ? null :
            cell => fog.IsKnownForMovement(grid.GetCellCenter(cell.x, cell.y));
        int sequence = ++_boardRouteSequence;
        int count = formation ? _formationDrag.Length : 1;
        for (int i = 0; i < count; i++)
        {
            var token = formation ? _formationDrag[i] : leader;
            if (token == null || !token.CanSelectForMovement) continue;
            var start = grid.GetGridPosition(formation ? _formationStarts[i] : token.CommittedPosition);
            if (!TokenCellRoute.InBounds(grid, start)) continue;
            var offset = start - leadStart;
            var target = leadTarget + offset;
            var steps = new List<byte>();
            var current = start;
            bool complete = true;
            if (!stepOnly)
            {
                foreach (var point in _route)
                {
                    var anchor = grid.GetGridPosition(point);
                    if (!TokenCellRoute.InBounds(grid, anchor) ||
                        !TokenCellRoute.Append(grid, geometry, current, anchor + offset, known, false, steps))
                    {
                        complete = false;
                        break;
                    }
                    current = anchor + offset;
                }
            }

            if (complete) TokenCellRoute.Append(grid, geometry, current, target, known, stepOnly, steps);
            if (steps.Count == 0) continue;
            var encoded = steps.ToArray();
            _localBoardRoutes[token] = (start, encoded);
            token.PublishBoardRoute(_boardRouteGesture, sequence, formation, _formationScene, start, encoded);
            _routePublished.Add(token);
        }
    }

    private void DrawMovementRoute()
    {
        if (_cam == null) return;
        foreach (var token in _formation) DrawTokenSelection(token);
        if (_draggedToken != null && !_formation.Contains(_draggedToken)) DrawTokenSelection(_draggedToken);
        var hovered = TokenController.HoveredListOutline;
        var located = TokenController.LocatedOutline;
        if (hovered != null && hovered != _draggedToken && !_formation.Contains(hovered)) DrawTokenSelection(hovered);
        if (located != null && located != hovered && located != _draggedToken && !_formation.Contains(located))
            DrawTokenSelection(located);
        if (_localBoardRoutes.Count == 0 && TokenController.RemoteRouteTokens.Count == 0) return;
        if (_visibleRouteGrid == null) _visibleRouteGrid = FindAnyObjectByType<GridManager>();
        if (_visibleRouteGrid == null) return;

        _routeMasks.Clear();
        foreach (var visible in FindObjectsByType<TokenController>(FindObjectsInactive.Exclude))
        {
            if (!visible.IsSpawned || !visible.IsVisibleToLocalPlayer ||
                !visible.TryGetSelectionRect(_cam, out var bounds)) continue;
            // Include the line border and the radius of cell dots.
            _routeMasks.Add(Rect.MinMaxRect(bounds.xMin - 3, bounds.yMin - 3, bounds.xMax + 3, bounds.yMax + 3));
        }
        foreach (var pair in _localBoardRoutes)
            DrawBoardRoute(pair.Key, pair.Value.Start, pair.Value.Steps, true);
        foreach (var token in TokenController.RemoteRouteTokens)
        {
            if (token != null && token.RemoteRouteSteps != null && !_localBoardRoutes.ContainsKey(token))
                DrawBoardRoute(token, token.RemoteRouteStart, token.RemoteRouteSteps, false);
        }
    }

    private void DrawTokenSelection(TokenController token)
    {
        if (token == null || !token.IsSpawned || !token.IsVisibleToLocalPlayer ||
            !token.TryGetSelectionRect(_cam, out Rect bounds)) return;
        const float gap = 5;
        bounds = Rect.MinMaxRect(bounds.xMin - gap, bounds.yMin - gap, bounds.xMax + gap, bounds.yMax + gap);
        DrawSelectionFrame(bounds, 5, new Color(.02f, .10f, .17f, .87f));
        DrawSelectionFrame(bounds, 2.5f, RouteBlue);
    }

    private void DrawSelectionFrame(Rect rect, float thickness, Color tint)
    {
        Paint(new Rect(rect.xMin, rect.yMin, rect.width, thickness), tint);
        Paint(new Rect(rect.xMin, rect.yMax - thickness, rect.width, thickness), tint);
        Paint(new Rect(rect.xMin, rect.yMin, thickness, rect.height), tint);
        Paint(new Rect(rect.xMax - thickness, rect.yMin, thickness, rect.height), tint);
    }

    private void DrawBoardRoute(TokenController token, Vector2Int start, byte[] steps, bool local)
    {
        if (token == null || !token.IsSpawned || !token.IsVisibleToLocalPlayer) return;
        var grid = _visibleRouteGrid;
        var routeColor = RouteColors[(int)(token.NetworkObjectId % (ulong)RouteColors.Length)];
        var fog = FogManager.Instance;
        var cell = start;
        Vector3 world = grid.GetCellCenter(cell.x, cell.y);
        bool filterDiscovered = !local && fog != null && fog.ShowingPlayerView && fog.Enabled;
        if (filterDiscovered && !fog.IsVisibleInDisplayedView(world)) return;
        Vector3 screen = RouteScreenPoint(world);
        int feet = 0;
        DrawRouteDot(screen, routeColor);
        foreach (byte step in steps)
        {
            cell = TokenCellRoute.Next(cell, step);
            var position = grid.GetCellCenter(cell.x, cell.y);
            if (filterDiscovered && (!fog.IsVisibleInDisplayedView(position) ||
                !fog.IsVisibleInDisplayedView(Vector3.Lerp(world, position, .5f)))) break;
            var next = RouteScreenPoint(position);
            bool unknown = local && fog != null && fog.ShowingPlayerView && !fog.IsKnownForMovement(position);
            Color tint = unknown ? new Color(1f, .77f, .36f) : routeColor;
            DrawRouteLine(screen, next, tint);
            DrawRouteDot(next, tint);
            feet += TokenCellRoute.FeetPerStep;
            world = position;
            screen = next;
        }
        if (screen.z <= 0 || feet <= 0) return;
        if (_captionCount == _captions.Count)
        {
            var box = AtlasUi.Panel(BoardOverlay, "Route caption", new Color(.03f,.08f,.12f,.93f));
            box.GetComponent<Image>().raycastTarget = false;
            var text = AtlasUi.Text(box, "", 14);
            text.alignment = TextAnchor.MiddleCenter;
            AtlasUi.Fill(text.rectTransform, 4, 0, 4, 0);
            _captions.Add(text);
        }
        var label = _captions[_captionCount++];
        label.color = routeColor;
        label.text = $"{token.TokenName} · {feet} фт.";
        var plate = (RectTransform)label.transform.parent;
        plate.gameObject.SetActive(true);
        float width = Mathf.Min(Screen.width, Mathf.Ceil(label.preferredWidth) + 10);
        float x = Mathf.Clamp(screen.x + 7, 0, Screen.width - width);
        float y = screen.y - 27;
        foreach (var mask in _routeMasks)
            if (mask.Contains(screen)) y = mask.yMin >= 24 ? mask.yMin - 24 : mask.yMax;
        AtlasUi.Place(plate, x, Mathf.Clamp(y, 0, Mathf.Max(0, Screen.height - 25)), width, 24);
    }

    private Vector3 RouteScreenPoint(Vector3 world)
    {
        var screen = _cam.WorldToScreenPoint(world);
        screen.y = Screen.height - screen.y;
        return screen;
    }

    private readonly List<Rect> _routeMasks = new();
    private readonly List<(float Enter, float Exit)> _covered = new();

    private void DrawRouteDot(Vector3 point, Color tint)
    {
        if (point.z <= 0) return;
        foreach (var mask in _routeMasks)
            if (mask.Contains(point)) return;
        Paint(new Rect(point.x - 3, point.y - 3, 6, 6), tint);
    }

    private static bool ClipAxis(float origin, float delta, float min, float max, ref float enter, ref float exit)
    {
        if (Mathf.Abs(delta) < .0001f) return origin >= min && origin <= max;
        float a = (min - origin) / delta, b = (max - origin) / delta;
        enter = Mathf.Max(enter, Mathf.Min(a, b));
        exit = Mathf.Min(exit, Mathf.Max(a, b));
        return enter < exit;
    }

    private void DrawRouteLine(Vector3 from, Vector3 to, Color tint)
    {
        if (from.z <= 0 || to.z <= 0) return;
        Vector2 delta = to - from;
        _covered.Clear();
        foreach (var mask in _routeMasks)
        {
            float enter = 0, exit = 1;
            if (ClipAxis(from.x, delta.x, mask.xMin, mask.xMax, ref enter, ref exit) &&
                ClipAxis(from.y, delta.y, mask.yMin, mask.yMax, ref enter, ref exit))
                _covered.Add((enter, exit));
        }
        _covered.Sort();
        float angle = Mathf.Atan2(delta.y, delta.x);
        float length = delta.magnitude;
        float cursor = 0;
        foreach (var (enter, exit) in _covered)
        {
            DrawUntil(enter);
            cursor = Mathf.Max(cursor, exit);
        }
        DrawUntil(1);

        void DrawUntil(float end)
        {
            if (end <= cursor) return;
            Vector2 start = (Vector2)from + delta * cursor;
            float width = length * (end - cursor);
            Paint(new Rect(start.x, start.y - 2.5f, width, 5), new Color(.03f,.11f,.17f,.89f), angle);
            Paint(new Rect(start.x, start.y - 1.25f, width, 2.5f), tint, angle);
        }
    }

    void Start()
    {
        _cam = Camera.main;
    }

    void Update()
    {
        Mouse m = Mouse.current;
        Keyboard k = Keyboard.current;
        if (m == null || _cam == null)
        {
            CancelActiveDrag();
            return;
        }

        RefreshFormation();
        RemoveRejectedDrags();
        if (_mixedTokens != null)
        {
            if (GameplayInputGate.IsModalOpen || k?.escapeKey.wasPressedThisFrame == true)
            {
                ClearMixedSelection();
                if (k?.escapeKey.wasPressedThisFrame == true && !GameplayInputGate.IsModalOpen)
                    GameplayInputGate.MarkToolExit();
            }
            return;
        }

        // Блокируем драг только тому, кто сам использует инструмент
        if (MeasurementTool.Instance != null && MeasurementTool.Instance.IsLocalActive)
        {
            CancelActiveDrag();
            return;
        }
        if (EffectPaintTool.Instance != null && EffectPaintTool.Instance.IsActive)
        {
            CancelActiveDrag();
            _areaSelectPending = false;
            _isAreaSelecting = false;
            return;
        }

        if (!GameplayInputGate.AllowsWorldPointerInput || SceneEditor.IsEditing || FogManager.IsManualEditing || ScenePropEditor.IsEditing)
        {
            CancelActiveDrag();
            _areaSelectPending = false;
            _isAreaSelecting = false;
            return;
        }

        if (NetworkDiceManager.Instance != null && NetworkDiceManager.Instance.HandleHand(_cam, m, k))
        {
            if (_isDragging || _draggedToken != null || _formationDrag != null) CancelActiveDrag();
            _areaSelectPending = _isAreaSelecting = false;
            return;
        }
        bool ctrl = k != null && k.ctrlKey.isPressed;
        if (GameplayInputGate.AllowsKeyboardHotkeys && k?.escapeKey.wasPressedThisFrame == true)
        {
            bool gesture = _formationDrag != null || _draggedToken != null || _isDragging || _isAreaSelecting || _areaSelectPending;
            CancelActiveDrag();
            if (!gesture && _formation.Count > 0)
            {
                ClearFormationSelection();
                gesture = true;
            }
            if (gesture) GameplayInputGate.MarkToolExit();
            return;
        }

        if (m.leftButton.wasPressedThisFrame)
            HandlePress(m, ctrl);

        if (m.leftButton.isPressed)
        {
            if (_formationDrag != null)
                UpdateFormationDrag(m);
            else if (_isDragging)
                DragAll(m);
            else if (_draggedToken != null)
                DragToken(m);
            else if (_areaSelectPending)
                CheckAreaStart(m);
            else if (_isAreaSelecting)
                _areaEnd = m.position.ReadValue();
            UpdateRouteKeys(k);
            RefreshBoardRoutes();
        }

        if (m.leftButton.wasReleasedThisFrame)
        {
            if (_formationDrag != null)
            {
                UpdateFormationDrag(m);
                FinishFormationDrag();
            }
            else if (_isAreaSelecting)
            {
                _areaEnd = m.position.ReadValue();
                FinishAreaSelect();
            }
            else if (_isDragging)
            {
                // Include pointer movement delivered in the same input frame as button release.
                DragAll(m, m.delta.ReadValue().sqrMagnitude > 0f);
                ReleaseAll();
            }
            else if (_draggedToken != null)
            {
                DragToken(m);
                ReleaseToken();
            }
            else if (_areaSelectPending)
            {
                ClearSelection();
                if (!_areaCtrl) ClearFormationSelection();
                _areaSelectPending = false;
            }
        }
    }

    // ═══ Нажатие ═══

    private static readonly int InteractionRaycastMask = Physics.DefaultRaycastLayers;

    void HandlePress(Mouse m, bool ctrl)
    {
        Ray ray = _cam.ScreenPointToRay(m.position.ReadValue());

        if (TryGetPointerHit(ray, out RaycastHit hit))
        {
            // Ищем IDice — сначала Dice, потом NetworkDice
            IDice dice = hit.collider.GetComponentInParent<Dice>();
            if (dice == null)
                dice = hit.collider.GetComponentInParent<NetworkDice>();

            if (dice != null)
            {
                ClearFormationSelection();
                if (ctrl)
                    ToggleSelection(dice, ray);
                else if (_selected.Contains(dice))
                    StartDragging(ray);
                else
                    SelectSingle(dice, ray);
                return;
            }

            // Ищем TokenController
            TokenController token = hit.collider.GetComponentInParent<TokenController>();
            if (token != null && token.IsVisibleToLocalPlayer)
            {
                if (ctrl) ToggleFormationMember(token);
                else if (_formation.Count > 1 && _formation.Contains(token)) StartFormationDrag(token, ray);
                else
                {
                    ClearFormationSelection();
                    StartDraggingToken(token, ray);
                }
                return;
            }
        }

        // Нажатие на пустом месте — начинаем отслеживание области
        _areaSelectPending = true;
        _areaStart = m.position.ReadValue();
        _areaEnd = _areaStart;
        _areaCtrl = ctrl;
    }

    // ═══ Выделение областью ═══

    void CheckAreaStart(Mouse m)
    {
        Vector2 current = m.position.ReadValue();
        if (Vector2.Distance(current, _areaStart) > areaThreshold)
        {
            _areaSelectPending = false;
            _isAreaSelecting = true;
            _areaEnd = current;
        }
    }

    void FinishAreaSelect()
    {
        _isAreaSelecting = false;

        Rect screenRect = GetAreaScreenRect();
        if (screenRect.width < 2f && screenRect.height < 2f)
            return;

        var diceToSelect = new List<IDice>();

        // Локальные дайсы
        if (DiceManager.Instance != null)
        {
            foreach (var d in DiceManager.Instance.ActiveDice)
            {
                if (!IsAlive(d)) continue;
                Vector3 sp = _cam.WorldToScreenPoint(d.transform.position);
                if (sp.z > 0 && screenRect.Contains(new Vector2(sp.x, sp.y)))
                    diceToSelect.Add(d);
            }
        }

        // Сетевые дайсы
        foreach (var nd in FindObjectsByType<NetworkDice>())
        {
            Vector3 sp = _cam.WorldToScreenPoint(nd.DisplayPosition);
            if (sp.z > 0 && screenRect.Contains(new Vector2(sp.x, sp.y)))
                diceToSelect.Add(nd);
        }

        var tokens = FindObjectsByType<TokenController>(FindObjectsInactive.Exclude)
            .Where(token =>
            {
                if (!token.CanSelectForMovement) return false;
                Vector3 center = _cam.WorldToScreenPoint(token.DisplayPosition);
                return center.z > 0 && center.x >= screenRect.xMin && center.x <= screenRect.xMax &&
                    center.y >= screenRect.yMin && center.y <= screenRect.yMax;
            }).OrderBy(token => token.NetworkObjectId).ToList();
        if (tokens.Count > 0 && diceToSelect.Count > 0)
        {
            _mixedTokens = tokens;
            _mixedDice = diceToSelect;
            return;
        }
        if (tokens.Count > 0)
        {
            ApplyFormationArea(tokens);
            return;
        }
        if (!_areaCtrl || diceToSelect.Count > 0) ClearFormationSelection();
        if (!_areaCtrl) ClearSelection();
        foreach (var d in diceToSelect)
            AddToSelection(d);
    }

    Rect GetAreaScreenRect()
    {
        float xMin = Mathf.Min(_areaStart.x, _areaEnd.x);
        float xMax = Mathf.Max(_areaStart.x, _areaEnd.x);
        float yMin = Mathf.Min(_areaStart.y, _areaEnd.y);
        float yMax = Mathf.Max(_areaStart.y, _areaEnd.y);
        return new Rect(xMin, yMin, xMax - xMin, yMax - yMin);
    }

    void OnGUI()
    {
        if (GameplayInputGate.AllowsImGuiOverlays && _mixedTokens != null) DrawMixedSelection();
    }

    private void DrawArea()
    {
        Rect screenRect = GetAreaScreenRect();
        float guiY = Screen.height - screenRect.yMax;
        Rect guiRect = new Rect(screenRect.x, guiY, screenRect.width, screenRect.height);

        if (guiRect.width < 1f || guiRect.height < 1f) return;

        Paint(guiRect, new Color(.2f,.6f,1f,.15f));
        DrawSelectionFrame(guiRect, 1, new Color(.2f,.6f,1f,.7f));
    }

    // ═══ Выделение ═══

    void SelectSingle(IDice dice, Ray ray)
    {
        ClearSelection();
        AddToSelection(dice);
        StartDragging(ray);
    }

    void ToggleSelection(IDice dice, Ray ray)
    {
        if (_selected.Contains(dice))
            RemoveFromSelection(dice);
        else
            AddToSelection(dice);
    }

    void AddToSelection(IDice dice)
    {
        if (dice == null || _selected.Contains(dice)) return;

        var netDice = dice as NetworkDice;
        _selected.Add(dice);
        if (netDice == null) dice.IsRolling = false;
        if (dice.Rigidbody != null && netDice == null)
        {
            if (!dice.Rigidbody.isKinematic)
            {
                dice.Rigidbody.linearVelocity = Vector3.zero;
                dice.Rigidbody.angularVelocity = Vector3.zero;
            }
            dice.Rigidbody.isKinematic = true;
        }
        var hl = dice.gameObject.GetComponent<DiceHighlight>();
        if (hl != null) hl.SetHighlighted(true);
    }

    void RemoveFromSelection(IDice dice)
    {
        if (dice == null) return;
        _selected.Remove(dice);
        if (dice is UnityEngine.Object obj && obj == null) return;
        if (dice.Rigidbody != null && dice is not NetworkDice)
            dice.Rigidbody.isKinematic = false;
        var hl = dice.gameObject.GetComponent<DiceHighlight>();
        if (hl != null) hl.SetHighlighted(false);
    }

    void ClearSelection()
    {
        _areaSelectPending = false;
        foreach (var d in _selected)
        {
            if (IsAlive(d) && d.Rigidbody != null)
            {
                if (d is not NetworkDice) d.Rigidbody.isKinematic = false;
                var hl = d.gameObject.GetComponent<DiceHighlight>();
                if (hl != null) hl.SetHighlighted(false);
            }
        }
        _selected.Clear();
        _isDragging = false;
        _diceDragGestures.Clear();
        _dragPreviewPositions.Clear();
    }

    // ═══ Перетаскивание ═══

    void StartDragging(Ray ray)
    {
        _gesture.Reset();
        _isDragging = true;
        _dragStartPositions.Clear();
        _dragPreviewPositions.Clear();
        _diceDragGestures.Clear();
        _nextDiceMoveSend = 0f;

        foreach (var d in _selected)
        {
            if (IsAlive(d))
            {
                if (d is NetworkDice netDice)
                {
                    int gesture = NetworkDraggable.NextGesture();
                    if (!netDice.IsReady || !netDice.BeginDrag(gesture)) continue;
                    _diceDragGestures[netDice] = gesture;
                }
                _dragStartPositions[d] = GetDisplayPosition(d);
                Vector3 pos = GetDisplayPosition(d);
                pos.y = dragHeight;
                _dragPreviewPositions[d] = pos;
                SetDisplayPosition(d, pos);
            }
        }

        // Busy/denied dice are excluded; the accepted part of a group continues dragging.
        for (int i = _selected.Count - 1; i >= 0; i--)
            if (!_dragPreviewPositions.ContainsKey(_selected[i])) RemoveFromSelection(_selected[i]);
        if (_selected.Count == 0)
        {
            _isDragging = false;
            return;
        }

        Plane p = new Plane(Vector3.up, new Vector3(0, dragHeight, 0));
        if (p.Raycast(ray, out float dist))
        {
            _dragOffset = GetDragSelectionCenter() - ray.GetPoint(dist);
        }
        else
        {
            _dragOffset = Vector3.zero;
        }
    }

    void DragAll(Mouse m, bool updateVelocity = true)
    {
        if (_selected.Count == 0) return;

        Plane plane = new Plane(Vector3.up, new Vector3(0, dragHeight, 0));
        Ray ray = _cam.ScreenPointToRay(m.position.ReadValue());
        if (!plane.Raycast(ray, out float dist)) return;

        Vector3 currentMouseWorld = ray.GetPoint(dist);
        Vector3 target = currentMouseWorld + _dragOffset;
        Vector3 center = GetDragSelectionCenter();
        Vector3 delta = target - center;

        foreach (var d in _selected)
        {
            if (IsAlive(d))
            {
                if (d is not NetworkDice && d.Rigidbody != null)
                    d.Rigidbody.isKinematic = true;
                Vector3 pos = _dragPreviewPositions.TryGetValue(d, out Vector3 preview)
                    ? preview + delta : GetDisplayPosition(d) + delta;
                pos.y = dragHeight;
                _dragPreviewPositions[d] = pos;
                SetDisplayPosition(d, pos);
            }
        }

        if (updateVelocity)
            _gesture.Sample(ScreenMotion(_cam, m), Time.unscaledDeltaTime);

        float blend = 1 - Mathf.Exp(-Time.unscaledDeltaTime * (7 + _gesture.Shake * 12));
        for (int i = 0; i < _selected.Count; ++i)
        {
            var die = _selected[i];
            if (!IsAlive(die)) continue;
            var point = target + DiceMotion.Offset(i, _selected.Count, _gesture.Angle);
            SetDisplayPosition(die, Vector3.Lerp(_dragPreviewPositions[die], point, blend));
            float turn = _gesture.Shake * Time.unscaledDeltaTime * (480 + 37 * (i % 5));
            if (turn <= 0) continue;
            if (die is NetworkDice network) network.ShakePreview(turn);
            else die.transform.Rotate(.7f * turn, .3f * turn, turn, Space.World);
        }
        if (_selected.Count > 1)
            for (int pass = 0; pass < 3; pass++) SeparateDice();
        foreach (var die in _selected)
            if (IsAlive(die)) _dragPreviewPositions[die] = GetDisplayPosition(die);

        if (Time.unscaledTime >= _nextDiceMoveSend)
        {
            foreach (var pair in _diceDragGestures)
                if (pair.Key != null && _dragPreviewPositions.TryGetValue(pair.Key, out Vector3 pos))
                    pair.Key.MoveDrag(pair.Value, pos);
            _nextDiceMoveSend = Time.unscaledTime + 0.05f;
        }

    }

    internal static Vector3 ScreenMotion(Camera camera, Mouse mouse)
    {
        Vector2 delta = mouse.delta.ReadValue() * (12f / Mathf.Max(1, camera.pixelHeight));
        var right = Vector3.ProjectOnPlane(camera.transform.right, Vector3.up).normalized;
        return right * delta.x + Vector3.Cross(right, Vector3.up) * delta.y;
    }

    void ReleaseAll()
    {
        if (_selected.Count == 0) return;

        Vector3 throwVelocity = _gesture.Release(out float energy);
        int localCount = 0;

        foreach (var d in _selected)
        {
            if (!IsAlive(d)) continue;
            if (d is NetworkDice netDice)
            {
                if (_diceDragGestures.TryGetValue(netDice, out int gesture))
                    ThrowNetworkDie(netDice, gesture, _dragPreviewPositions[netDice], throwVelocity, energy);
                continue;
            }
            if (d.Rigidbody != null)
            {
                d.StartRoll();
                d.Rigidbody.isKinematic = false;
                d.Rigidbody.linearVelocity = throwVelocity;
                d.Rigidbody.angularVelocity = DiceMotion.Spin(throwVelocity, energy);
                localCount++;
            }
        }

        if (_selected.Count == 2 && _selected[0] is NetworkDice first && _selected[1] is NetworkDice second &&
            _diceDragGestures.TryGetValue(first, out int a) && _diceDragGestures.TryGetValue(second, out int b))
        {
            if (first.DieType == DieType.d100 && second.DieType == DieType.d10)
                first.PairPercentileRpc(a, second.NetworkObjectId, b);
            else if (second.DieType == DieType.d100 && first.DieType == DieType.d10)
                second.PairPercentileRpc(b, first.NetworkObjectId, a);
        }

        _isDragging = false;
        _dragStartPositions.Clear();
        _dragPreviewPositions.Clear();
        _diceDragGestures.Clear();

        var diceUI = FindAnyObjectByType<DiceUI>();
        if (diceUI != null && localCount > 0) diceUI.StartManualRoll(localCount);
    }

    internal static void ThrowNetworkDie(NetworkDice die, int gesture, Vector3 position, Vector3 velocity, float energy) =>
        die.ThrowDrag(gesture, position, velocity, DiceMotion.Spin(velocity, energy));

    Vector3 GetSelectionCenter()
    {
        if (_selected.Count == 0) return Vector3.zero;
        Vector3 sum = Vector3.zero;
        int count = 0;
        foreach (var d in _selected)
        {
            if (IsAlive(d))
            {
                sum += GetDisplayPosition(d);
                count++;
            }
        }
        return count > 0 ? sum / count : Vector3.zero;
    }

    Vector3 GetDragSelectionCenter()
    {
        if (_dragPreviewPositions.Count == 0) return GetSelectionCenter();
        Vector3 sum = Vector3.zero;
        foreach (var pos in _dragPreviewPositions.Values) sum += pos;
        return sum / _dragPreviewPositions.Count;
    }

    void SeparateDice()
    {
        const float minDist = 1.05f;
        for (int i = 0; i < _selected.Count; i++)
        {
            if (!IsAlive(_selected[i]))
                continue;
            for (int j = i + 1; j < _selected.Count; j++)
            {
                if (!IsAlive(_selected[j]))
                    continue;
                Vector3 a = GetDisplayPosition(_selected[i]);
                Vector3 b = GetDisplayPosition(_selected[j]);
                Vector3 dir = b - a;
                float dist = dir.magnitude;
                if (dist < minDist && dist > 0.001f)
                {
                    Vector3 push = dir.normalized * (minDist - dist) * 0.5f;
                    SetDisplayPosition(_selected[i], a - push);
                    SetDisplayPosition(_selected[j], b + push);
                }
            }
        }
    }

    // ═══ Перетаскивание токенов ═══

    private TokenController _draggedToken;
    private Vector3 _tokenDragOffset;
    private Vector3 _tokenStartPos;
    private Vector3 _tokenPendingPos;
    private int _tokenDragSequence;
    private float _nextTokenMoveSend;

    void StartDraggingToken(TokenController token, Ray ray)
    {
        ClearSelection();
        _tokenDragSequence = NetworkDraggable.NextGesture();
        if (!token.BeginDrag(_tokenDragSequence)) return;
        BeginBoardRoutes(_tokenDragSequence);
        _draggedToken = token;
        _tokenStartPos = token.DisplayPosition;
        _tokenPendingPos = _tokenStartPos;
        _tokenDragOffset = Vector3.zero;
        _nextTokenMoveSend = 0f;
        _routeGrid = FindAnyObjectByType<GridManager>();
        _route.Clear();

        Plane p = new Plane(Vector3.up, new Vector3(0, _tokenStartPos.y, 0));
        if (p.Raycast(ray, out float dist))
        {
            Vector3 hitPoint = ray.GetPoint(dist);
            _tokenDragOffset = _tokenStartPos - hitPoint;
        }
    }

    void DragToken(Mouse m)
    {
        if (_draggedToken == null) return;
        Plane plane = new Plane(Vector3.up, new Vector3(0, _tokenStartPos.y, 0));
        Ray ray = _cam.ScreenPointToRay(m.position.ReadValue());
        if (plane.Raycast(ray, out float dist))
        {
            Vector3 pos = ray.GetPoint(dist) + _tokenDragOffset;
            pos.y = _tokenStartPos.y;
            _tokenPendingPos = pos;
            _draggedToken.SetDragPreview(_tokenDragSequence, pos);
            if (Time.unscaledTime >= _nextTokenMoveSend)
            {
                _draggedToken.MoveDrag(_tokenDragSequence, pos);
                _nextTokenMoveSend = Time.unscaledTime + 0.05f;
            }
        }
    }

    void ReleaseToken()
    {
        if (_draggedToken != null)
        {
            EndBoardRoutes();
            if (_route.Count == 0)
                _draggedToken.EndDrag(_tokenDragSequence, _tokenPendingPos);
            else
            {
                var token = _draggedToken;
                token.CancelDrag(_tokenDragSequence, _tokenStartPos);
                token.RequestFormationMove(new[] { token.NetworkObjectId }, new[] { _tokenStartPos },
                    _tokenPendingPos, _route.ToArray(), _formationScene);
            }
            _draggedToken = null;
            _route.Clear();
        }
    }

    void CancelActiveDrag()
    {
        EndBoardRoutes();
        _formationDrag = null;
        _route.Clear();
        if (_draggedToken != null)
        {
            _draggedToken.SetDragPreview(_tokenDragSequence, _tokenStartPos);
            _draggedToken.CancelDrag(_tokenDragSequence, _tokenStartPos);
            _tokenDragSequence++;
            _draggedToken = null;
        }
        if (_isDragging)
        {
            foreach (var pair in _dragStartPositions)
            {
                if (!IsAlive(pair.Key)) continue;
                if (pair.Key is NetworkDice dice &&
                    _diceDragGestures.TryGetValue(dice, out int gesture))
                {
                    dice.SetDragPreview(gesture, pair.Value);
                    dice.CancelDrag(gesture, pair.Value);
                }
                else if (pair.Key is not NetworkDice)
                    pair.Key.transform.position = pair.Value;
            }
        }
        if (_selected.Count > 0) ClearSelection();
        _dragStartPositions.Clear();
        _areaSelectPending = false;
        _isAreaSelecting = false;
    }

    private Vector3 GetDisplayPosition(IDice dice) =>
        dice is NetworkDice networkDice ? networkDice.DisplayPosition : dice.transform.position;

    internal static bool TryGetPointerHit(Ray ray, out RaycastHit hit)
    {
        Physics.SyncTransforms();
        hit = default;
        float nearest = float.PositiveInfinity;
        bool found = false;
        foreach (var candidate in Physics.RaycastAll(ray, Mathf.Infinity, InteractionRaycastMask))
        {
            var preview = candidate.collider.GetComponentInParent<NetworkDragPreview>();
            if (preview != null && preview.IsActive) continue; // Its hidden server root is elsewhere.
            if (candidate.distance >= nearest) continue;
            hit = candidate;
            nearest = candidate.distance;
            found = true;
        }
        foreach (var preview in FindObjectsByType<NetworkDragPreview>(FindObjectsInactive.Exclude))
        {
            if (!preview.Raycast(ray, InteractionRaycastMask, out RaycastHit candidate) || candidate.distance >= nearest) continue;
            hit = candidate;
            nearest = candidate.distance;
            found = true;
        }
        return found;
    }

    private void SetDisplayPosition(IDice dice, Vector3 position)
    {
        if (dice is NetworkDice networkDice)
        {
            if (_diceDragGestures.TryGetValue(networkDice, out int gesture))
                networkDice.SetDragPreview(gesture, position);
        }
        else dice.transform.position = position;
    }

    private void RemoveRejectedDrags()
    {
        if (_draggedToken != null && !_draggedToken.IsLocalDragActive(_tokenDragSequence))
        {
            _draggedToken = null;
            DiceUI.Instance?.ShowToolNotice("Токен занят другим участником или захват завершён.", TableNoticeKind.Warning);
        }
        Vector3 previousCenter = GetDragSelectionCenter();
        bool removed = false;
        for (int i = _selected.Count - 1; i >= 0; i--)
        {
            var dice = _selected[i];
            bool destroyed = dice is UnityEngine.Object obj && obj == null;
            if (!destroyed && (!_isDragging || dice is not NetworkDice nd ||
                (_diceDragGestures.TryGetValue(nd, out int gesture) && nd.IsLocalDragActive(gesture)))) continue;
            _dragStartPositions.Remove(dice);
            _dragPreviewPositions.Remove(dice);
            if (dice is NetworkDice networkDice) _diceDragGestures.Remove(networkDice);
            if (destroyed) _selected.RemoveAt(i);
            else RemoveFromSelection(dice);
            removed = true;
        }
        if (!removed) return;
        if (_selected.Count == 0) _isDragging = false;
        else _dragOffset += GetDragSelectionCenter() - previousCenter;
        DiceUI.Instance?.ShowToolNotice("Часть кубиков занята другим участником или захват завершён.", TableNoticeKind.Warning);
    }

    private void OnDisable()
    {
        CancelActiveDrag();
        if (_boardOverlay != null) Destroy(_boardOverlay.gameObject);
        _boardOverlay = null;
        _captions.Clear();
        _batches.Clear();
    }
    private static bool IsAlive(IDice dice) => dice != null &&
        (dice is not UnityEngine.Object obj || obj != null);
    private void OnApplicationFocus(bool focused)
    {
        if (!focused)
        {
            CancelActiveDrag();
            ClearMixedSelection();
        }
    }
}
