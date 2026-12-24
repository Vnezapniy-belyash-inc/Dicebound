using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

// One mesh for many screen-space selection edges, route segments and dots.
[RequireComponent(typeof(CanvasRenderer))]
public sealed class BoardOverlayGraphic : MaskableGraphic
{
    private readonly List<(Rect Rect, Color32 Tint, float Angle)> _quads = new();
    internal bool Full => _quads.Count >= 15000; // Stay below the uGUI vertex limit.

    internal void Begin()
    {
        gameObject.SetActive(true);
        _quads.Clear();
        SetVerticesDirty();
    }

    internal void Add(Rect rect, Color tint, float angle) => _quads.Add((rect, tint, angle));

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        foreach (var (rect, tint, angle) in _quads)
        {
            Vector2 start = new(rect.x, -rect.center.y);
            Vector2 axis = new(Mathf.Cos(angle), -Mathf.Sin(angle));
            Vector2 offset = new Vector2(-axis.y, axis.x) * (.5f * rect.height);
            Vector2 end = start + axis * rect.width;
            int i = mesh.currentVertCount;
            mesh.AddVert(start + offset, tint, Vector2.zero);
            mesh.AddVert(end + offset, tint, Vector2.zero);
            mesh.AddVert(end - offset, tint, Vector2.zero);
            mesh.AddVert(start - offset, tint, Vector2.zero);
            mesh.AddTriangle(i, i + 1, i + 2);
            mesh.AddTriangle(i, i + 2, i + 3);
        }
    }
}
