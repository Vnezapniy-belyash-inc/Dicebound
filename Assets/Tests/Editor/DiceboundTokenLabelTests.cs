using System;
using NUnit.Framework;
using UnityEngine;

public class DiceboundTokenLabelTests
{
    private GameObject _cameraObject;
    private GameObject _token;
    private Camera _camera;

    [SetUp]
    public void SetUp()
    {
        _cameraObject = new GameObject("Label camera", typeof(Camera));
        _camera = _cameraObject.GetComponent<Camera>();
        _camera.pixelRect = new Rect(0, 0, 800, 600);
        _camera.orthographic = true;
        _camera.orthographicSize = 5;
        _camera.transform.position = new Vector3(0, 10, -10);
        _camera.transform.LookAt(Vector3.zero);
        _token = new GameObject("Display token");
    }

#if UNITY_EDITOR_WIN
    [Test]
    public void LssOnlyOffersUnclaimedCharactersAndReservesMasterAssignments()
    {
        var type = Type.GetType("LssPrototypeSession, Assembly-CSharp", true);
        _token.SetActive(false);
        var session = _token.AddComponent(type);
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var tokens = (System.Collections.IDictionary)type.GetField("_tokenBindings", flags).GetValue(session);
        var owners = (System.Collections.IDictionary)type.GetField("_playerBindings", flags).GetValue(session);
        bool Available(string id, string profile) =>
            (bool)type.GetMethod("Available", flags).Invoke(session, new object[] { id, profile });
        Assert.IsTrue(Available("a", "alice"));
        tokens.Add("a", "reserved");
        Assert.IsFalse(Available("a", "alice"));
        void Assign(string id) => type.GetMethod("GiveAccess", flags).Invoke(session, new object[] { id, "alice" });
        Assign("a");
        Assert.IsFalse(Available("a", "bob"));
        Assert.IsTrue(Available("b", "alice"));
        Assert.IsTrue(Available("b", "bob"));
        Assert.IsTrue(Available("a", "alice"));
        tokens.Add("b", "second");
        Assign("b");
        var keys = (System.Collections.IDictionary)type.GetField("_sheetKeys", flags).GetValue(session);
        Assert.AreEqual(2, owners.Count);
        Assert.AreNotEqual(keys["a"], keys["b"]);
        Assert.IsFalse(Available("b", "bob"));
        type.GetMethod("RemoveAccess", flags).Invoke(session, new object[] { "a" });
        Assert.IsFalse(keys.Contains("a"));
        Assert.AreEqual("alice", owners["b"]);
        type.GetMethod("Disconnect", flags).Invoke(session, null);
        Assert.AreEqual(0, tokens.Count);
        Assert.AreEqual(0, keys.Count);
        Assert.AreEqual(0, owners.Count);
        Assert.IsTrue(Available("b", "bob"));
    }

    [TestCase(0, 25, 16, true, true)]
    [TestCase(26, 25, 16, false, true)]
    [TestCase(8, 25, -1, true, false)]
    public void LssChecksHealthAndArmorIndependently(int current, int max, int armor, bool hpValid, bool armorValid)
    {
        var type = Type.GetType("LssPrototypeSession, Assembly-CSharp", true);
        var method = type.GetMethod("ApplySnapshot", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
        var snapshot = method.GetParameters()[0].ParameterType.GetMethod("Parse", new[] { typeof(string) })
            .Invoke(null, new object[] { $"{{'hp':{{'current':{current},'max':{max}}},'ac':{armor}}}" });
        var data = Activator.CreateInstance(method.GetParameters()[1].ParameterType);
        var args = new object[] { snapshot, data, null, null };
        method.Invoke(null, args);
        Assert.AreEqual(hpValid, args[2]);
        Assert.AreEqual(armorValid, args[3]);
    }
#endif

    [Test]
    public void SelectionGraphicRendersUnderMenusWithoutBlockingClicks()
    {
        var type = Type.GetType("DiceDragHandler, Assembly-CSharp", true);
        _token.SetActive(false);
        var drag = _token.AddComponent(type);
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var overlay = (Transform)type.GetProperty("BoardOverlay", flags).GetValue(drag);
        try
        {
            type.GetMethod("DrawSelectionFrame", flags).Invoke(drag, new object[] { new Rect(10, 10, 100, 100), 3f, Color.cyan });
            Assert.Less(overlay.GetComponent<Canvas>().sortingOrder, 0);
            var graphic = overlay.GetComponentInChildren<UnityEngine.UI.Graphic>();
            Assert.IsFalse(graphic.raycastTarget);
            Assert.IsNotNull(graphic.GetComponent<CanvasRenderer>());
            Canvas.ForceUpdateCanvases();
            Assert.AreEqual(16, graphic.canvasRenderer.GetMesh().vertexCount);
        }
        finally { UnityEngine.Object.DestroyImmediate(overlay.gameObject); }
    }

    [Test]
    public void RouteSkipsCoveredDotsAndSplitsLineAtTokenEdges()
    {
        var type = Type.GetType("DiceDragHandler, Assembly-CSharp", true);
        _token.SetActive(false);
        var drag = _token.AddComponent(type);
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var overlay = (Transform)type.GetProperty("BoardOverlay", flags).GetValue(drag);
        try
        {
            var masks = (System.Collections.Generic.List<Rect>)type.GetField("_routeMasks", flags).GetValue(drag);
            masks.Add(new Rect(30, 0, 40, 100));
            type.GetMethod("DrawRouteDot", flags).Invoke(drag, new object[] { new Vector3(50, 50, 1), Color.white });
            Assert.AreEqual(0, overlay.childCount);
            type.GetMethod("DrawRouteLine", flags).Invoke(drag, new object[] {
                new Vector3(0, 50, 1), new Vector3(100, 50, 1), Color.white });
            Canvas.ForceUpdateCanvases();
            var mesh = overlay.GetComponentInChildren<CanvasRenderer>().GetMesh();
            Assert.AreEqual(16, mesh.vertexCount);
            foreach (var vertex in mesh.vertices)
                Assert.IsTrue(vertex.x <= 30.001f || vertex.x >= 69.999f);
        }
        finally { UnityEngine.Object.DestroyImmediate(overlay.gameObject); }
    }

    private Rect Project()
    {
        var arguments = new object[] { _camera, _token.transform,
            new Bounds(Vector3.zero, new Vector3(1, 0.15f, 1)), 600f, null };
        Assert.That((bool)Type.GetType("TokenLabelLayout, Assembly-CSharp", true)
            .GetMethod("Project").Invoke(null, arguments), Is.True);
        return (Rect)arguments[4];
    }

    [Test]
    public void ZoomScalesWholeLabelAndOffsetTogetherWithToken()
    {
        Rect near = Project();
        float centerY = 600 - _camera.WorldToScreenPoint(Vector3.zero).y;
        _camera.orthographicSize *= 2;
        Rect far = Project();
        Assert.That(far.width, Is.EqualTo(near.width / 2).Within(0.001f));
        Assert.That(far.height, Is.EqualTo(near.height / 2).Within(0.001f));
        Assert.That(far.y - centerY, Is.EqualTo((near.y - centerY) / 2).Within(0.001f));
        Assert.That(far.center.x, Is.EqualTo(near.center.x).Within(0.001f));
    }

    [Test]
    public void LabelWidthMatchesTokenAtNearAndDistantZoom()
    {
        foreach (float zoom in new[] { 2f, 5f, 20f, 100f })
        {
            _camera.orthographicSize = zoom;
            Rect label = Project();
            float tokenWidth = _camera.WorldToScreenPoint(Vector3.right * 0.5f).x -
                _camera.WorldToScreenPoint(Vector3.left * 0.5f).x;
            Assert.That(label.width, Is.EqualTo(tokenWidth).Within(0.001f));
        }
    }

    [Test]
    public void PlateStaysInsideOwnCellAtBottomEdge()
    {
        var method = Type.GetType("TokenLabelLayout, Assembly-CSharp", true).GetMethod("PlaceInsideCell");
        foreach (float scale in new[] { 0.25f, 1f, 4f })
        {
            Rect cell = new Rect(100, 200, 100 * scale, 100 * scale);
            Rect original = new Rect(100 + 5 * scale, cell.yMax + 10 * scale, 90 * scale, 12 * scale);
            Rect placed = (Rect)method.Invoke(null, new object[] { original, cell });
            Assert.That(placed.size, Is.EqualTo(original.size));
            Assert.That(placed.yMax, Is.LessThan(cell.yMax));
            Assert.That(cell.yMax - placed.yMax, Is.EqualTo(scale).Within(0.001f));
            Assert.That(placed.yMin, Is.GreaterThanOrEqualTo(cell.yMin));
            Assert.That(placed.xMin, Is.GreaterThanOrEqualTo(cell.xMin));
            Assert.That(placed.xMax, Is.LessThanOrEqualTo(cell.xMax));
        }
    }

    [Test]
    public void FootprintFollowsFractionalMovementAcrossCellBoundary()
    {
        var gridType = Type.GetType("GridManager, Assembly-CSharp", true);
        // Keep the grid inactive so its scene-building callbacks do not run in this geometry test.
        var gridObject = new GameObject("Label grid");
        gridObject.SetActive(false);
        try
        {
            var grid = gridObject.AddComponent(gridType);
            gridType.GetField("cellSize").SetValue(grid, 1f);
            var method = gridType.GetMethod("GetTokenFootprintCorner");
            Vector3 previous = (Vector3)method.Invoke(grid, new object[] { new Vector3(0.49f, 0.25f, 0), 0 });
            foreach (float x in new[] { 0.5f, 0.51f, 0.52f })
            {
                Vector3 current = (Vector3)method.Invoke(grid, new object[] { new Vector3(x, 0.25f, 0), 0 });
                Assert.That(current.x - previous.x, Is.EqualTo(0.01f).Within(0.00001f));
                Assert.That(current.y, Is.EqualTo(0));
                previous = current;
            }
        }
        finally { UnityEngine.Object.DestroyImmediate(gridObject); }
    }

    [Test]
    public void LabelTracksDisplayTokenMovementWithoutChangingSize()
    {
        Rect first = Project();
        _token.transform.position += Vector3.right * 2;
        Rect moved = Project();
        float projectedMovement = _camera.WorldToScreenPoint(Vector3.right * 2).x -
            _camera.WorldToScreenPoint(Vector3.zero).x;
        Assert.That(moved.center.x - first.center.x, Is.EqualTo(projectedMovement).Within(0.001f));
        Assert.That(moved.y, Is.EqualTo(first.y).Within(0.001f));
        // Projected float bounds can differ by a few ULPs after translation.
        Assert.That(moved.width, Is.EqualTo(first.width).Within(0.001f));
        Assert.That(moved.height, Is.EqualTo(first.height).Within(0.001f));
    }

    [TearDown]
    public void TearDown()
    {
        UnityEngine.Object.DestroyImmediate(_token);
        UnityEngine.Object.DestroyImmediate(_cameraObject);
    }
}
