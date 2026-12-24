using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.EventSystems;

internal sealed class LssSpellDrag : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler
{
    internal Action<Vector2> Begin, Move, End;
    public void OnBeginDrag(PointerEventData eventData) => Begin?.Invoke(eventData.position);
    public void OnDrag(PointerEventData eventData) => Move?.Invoke(eventData.position);
    public void OnEndDrag(PointerEventData eventData) => End?.Invoke(eventData.position);
}

internal sealed class LssCheckDrag : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler
{
    internal RectTransform Panel, Zones;
    internal bool NormalOnly;
    internal Func<int, int> Preview;
    internal Action<int, int> Roll;
    internal Action<LssCheckDrag> ActiveDragChanged;
    private bool _dragging;
    private Vector2 _previous;
    private int _mode, _request, _highlighted = -1;

    public void OnBeginDrag(PointerEventData e)
    {
        if (e.button != PointerEventData.InputButton.Left) return;
        e.eligibleForClick = false;
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(Panel, e.pressPosition, e.pressEventCamera, out _previous))
            return;
        _dragging = true;
        ActiveDragChanged?.Invoke(this);
        ShowZones(_previous.y);
    }

    public void OnDrag(PointerEventData e)
    {
        if (!_dragging || e.button != PointerEventData.InputButton.Left) return;
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(Panel, e.position, e.pressEventCamera, out var point))
            return;
        var rect = Panel.rect;
        if (rect.Contains(point))
        {
            CancelPreview();
            ShowZones(point.y);
        }
        else if (rect.Contains(_previous))
        {
            _mode = ModeAt(ExitHeight(rect, _previous, point));
            Zones.gameObject.SetActive(false);
            _request = Preview?.Invoke(_mode) ?? 0;
        }
        _previous = point;
    }

    public void OnEndDrag(PointerEventData e)
    {
        if (!_dragging || e.button != PointerEventData.InputButton.Left) return;
        if (_request != 0 && RectTransformUtility.ScreenPointToLocalPointInRectangle(Panel, e.position, e.pressEventCamera, out var point)
            && !Panel.rect.Contains(point))
        {
            int request = _request, mode = _mode;
            _request = 0;
            NetworkDiceManager.Instance?.FinishSheetDrag(request, () => Roll?.Invoke(mode, request));
        }
        EndDrag();
    }

    private void OnDisable() => EndDrag();

    private static float ExitHeight(Rect rect, Vector2 start, Vector2 end)
    {
        // A fast drag can cross a band and the sheet edge in a single pointer update.
        float x = end.x < rect.xMin ? rect.xMin : end.x >= rect.xMax ? rect.xMax : end.x;
        float y = end.y < rect.yMin ? rect.yMin : end.y >= rect.yMax ? rect.yMax : end.y;
        float horizontal = x == end.x ? 1 : (x - start.x) / (end.x - start.x);
        float vertical = y == end.y ? 1 : (y - start.y) / (end.y - start.y);
        return Mathf.Lerp(start.y, end.y, Mathf.Min(horizontal, vertical));
    }

    private int ModeAt(float y)
    {
        if (NormalOnly) return 0;
        float height = Mathf.InverseLerp(Panel.rect.yMin, Panel.rect.yMax, y);
        return height >= 2f / 3 ? 1 : height < 1f / 3 ? -1 : 0;
    }

    private void ShowZones(float y)
    {
        int selected = NormalOnly ? 3 : 1 - ModeAt(y);
        if (selected != _highlighted)
        {
            for (int i = 0; i < Zones.childCount; i++)
            {
                var zone = Zones.GetChild(i);
                zone.gameObject.SetActive(NormalOnly == (i == 3));
                zone.Find("Selection").gameObject.SetActive(i == selected);
            }
            _highlighted = selected;
        }
        Zones.gameObject.SetActive(true);
    }

    private void CancelPreview()
    {
        if (_request == 0) return;
        NetworkDiceManager.Instance?.CancelSheetDrag(_request);
        _request = 0;
    }

    private void EndDrag()
    {
        if (!_dragging) return;
        _dragging = false;
        CancelPreview();
        _highlighted = -1;
        if (Zones != null) Zones.gameObject.SetActive(false);
        ActiveDragChanged?.Invoke(null);
    }
}

internal sealed class LssSpellPreview : IDisposable
{
    private readonly LineRenderer _area, _range;
    private readonly List<LineRenderer> _targets = new();
    private readonly Material _material;
    private readonly GameObject _root;

    internal LssSpellPreview()
    {
        _root = new GameObject("LSS: область заклинания");
        var shader = Shader.Find("Sprites/Default");
        if (shader == null) shader = Shader.Find("Unlit/Color");
        if (shader != null) _material = new Material(shader);
        _area = NewLine(0.055f);
        _range = NewLine(0.022f);
    }

    internal void Update(GridManager grid, LssSpellRules rules, TokenController source, Vector2Int cell, bool valid)
    {
        Vector3 caster = source.CommittedPosition;
        caster.y = .04f;
        Vector3 aim = grid.GetCellCenter(cell.x, cell.y, .04f);
        Draw(_area, rules.Outline(caster, aim, grid), valid ? new Color(1f, 0.53f, .22f) : Color.red);
        _range.enabled = rules.RangeFeet > 0;
        if (_range.enabled)
            Draw(_range, LssSpellRules.Circle(caster, rules.RangeFeet * grid.CellSize / 5f), new Color(.57f, .8f, 1f, .7f));

        var targets = valid ? UnityEngine.Object.FindObjectsByType<TokenController>(FindObjectsInactive.Exclude)
            .Where(token => token.IsSpawned && !token.IsHidden && token.IsVisibleToLocalPlayer &&
                rules.Contains(caster, aim, token.CommittedPosition, grid)).Take(32).ToArray()
            : Array.Empty<TokenController>();
        while (_targets.Count < targets.Length) _targets.Add(NewLine(.045f));
        for (int i = 0; i < _targets.Count; i++)
        {
            _targets[i].enabled = i < targets.Length;
            if (i >= targets.Length) continue;
            Vector3 position = targets[i].CommittedPosition;
            position.y = .06f;
            Draw(_targets[i], LssSpellRules.Circle(position, grid.CellSize * .45f), new Color(1f, .65f, .25f));
        }
    }

    private LineRenderer NewLine(float width)
    {
        var child = new GameObject("Outline");
        child.transform.SetParent(_root.transform, false);
        var line = child.AddComponent<LineRenderer>();
        line.sharedMaterial = _material;
        line.loop = true;
        line.useWorldSpace = true;
        line.widthMultiplier = width;
        line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        line.receiveShadows = false;
        return line;
    }

    private static void Draw(LineRenderer line, Vector3[] points, Color tint)
    {
        line.startColor = line.endColor = tint;
        line.positionCount = points.Length;
        line.SetPositions(points);
    }

    public void Dispose()
    {
        if (_root != null) UnityEngine.Object.Destroy(_root);
        if (_material != null) UnityEngine.Object.Destroy(_material);
    }
}
