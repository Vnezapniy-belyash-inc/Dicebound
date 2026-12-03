using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

public class DiceboundStabilityTests
{
    private static Type RuntimeType(string name) => Type.GetType(name + ", Assembly-CSharp", true);
    [UnityTest]
    public IEnumerator AutomaticSyncCoversTheTableUntilEveryStageIsReady()
    {
        UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
            UnityEditor.SceneManagement.NewSceneMode.Single);
        yield return new EnterPlayMode();
        var root = new GameObject("Sync UI test");
        var manager = new GameObject("Sync UI network");
        try
        {
            manager.AddComponent<Unity.Netcode.NetworkManager>();
            var cameraObject = new GameObject("Sync UI camera", typeof(Camera));
            cameraObject.transform.SetParent(root.transform);
            var camera = cameraObject.GetComponent<Camera>();
            var type = RuntimeType("HostSceneCurtain");
            var curtain = root.AddComponent(type);
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
            type.GetField("_syncPending", flags).SetValue(curtain, true);
            type.GetMethod("ApplyCurtainState", flags).Invoke(curtain, null);
            var overlay = (GameObject)type.GetField("_overlayRoot", flags).GetValue(curtain);
            var loadingScreen = (RectTransform)type.GetField("_loadingScreen", flags).GetValue(curtain);
            Assert.That(loadingScreen.gameObject.activeSelf, Is.True);
            Assert.That(overlay.activeSelf, Is.False, "Automatic loading has its own full-screen UI.");
            Assert.That(camera.enabled, Is.False, "Unapplied fog must not expose the table.");
            Assert.That(RuntimeType("GameplayInputGate").GetProperty("AllowsWorldPointerInput").GetValue(null), Is.False);
            type.GetField("_syncStages", flags).SetValue(curtain, (byte)13);
            type.GetMethod("ApplyCurtainState", flags).Invoke(curtain, null);
            Assert.That(camera.enabled, Is.False, "The table stays hidden while portraits and other stages finish.");
            Assert.That(loadingScreen.gameObject.activeSelf, Is.True);
            type.GetField("_syncPending", flags).SetValue(curtain, false);
            type.GetMethod("ApplyCurtainState", flags).Invoke(curtain, null);
            Assert.That(camera.enabled, Is.True);
            Assert.That(loadingScreen.gameObject.activeSelf, Is.False);
            type.GetField("_curtainDown", flags).SetValue(curtain, true);
            type.GetMethod("ApplyCurtainState", flags).Invoke(curtain, null);
            Assert.That(camera.enabled, Is.False);
            Assert.That(overlay.activeSelf, Is.True, "The manual master curtain remains separate.");
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(root);
            UnityEngine.Object.DestroyImmediate(manager);
        }
    }

    [UnityTearDown]
    public IEnumerator ExitRuntimeCheck()
    {
        if (Application.isPlaying) yield return new ExitPlayMode();
    }

    [Test]
    public void GeneralConfirmationDoesNotLabelRestoreAsDeleteAndReplacesPreviousAction()
    {
        var root = new GameObject("Confirmation test");
        try
        {
            var canvas = new GameObject("Canvas", typeof(Canvas));
            canvas.transform.SetParent(root.transform);
            var type = RuntimeType("DiceUI");
            var ui = root.AddComponent(type);
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
            type.GetField("_canvas", flags).SetValue(ui, canvas.GetComponent<Canvas>());
            type.GetMethod("BuildConfirmationDialog", flags).Invoke(ui,
                new object[] { Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf") });
            int previousCalls = 0, restoreCalls = 0;
            type.GetMethod("ConfirmAction").Invoke(ui, new object[] { "Удалить запись?", "", (Action)(() => previousCalls++) });
            type.GetMethod("ConfirmAction").Invoke(ui, new object[] { "Восстановить автосохранение?", "", (Action)(() => restoreCalls++) });
            var panel = (GameObject)type.GetField("_confirmPanel", flags).GetValue(ui);
            var button = (Component)type.GetField("_confirmAccept", flags).GetValue(ui);
            string label = null;
            foreach (var component in button.GetComponentsInChildren<Component>(true))
                if (component.GetType().Name == "Text") label = (string)component.GetType().GetProperty("text").GetValue(component);
            Assert.That(label, Is.EqualTo("Подтвердить"));
            Assert.That(panel.activeSelf, Is.True);
            object click = button.GetType().GetProperty("onClick").GetValue(button);
            click.GetType().GetMethod("Invoke").Invoke(click, null);
            Assert.That(previousCalls, Is.Zero);
            Assert.That(restoreCalls, Is.EqualTo(1));
            Assert.That(panel.activeSelf, Is.False);
        }
        finally { UnityEngine.Object.DestroyImmediate(root); }
    }

    [Test]
    public void AreaAndEffectMaterialsRenderAfterMapWithFogClipping()
    {
        var type = RuntimeType("WorldOverlayMaterial");
        int last = 3010;
        foreach (var field in new[] { "EffectsQueue", "PreviewQueue", "MeasurementQueue" })
        {
            int queue = (int)type.GetField(field).GetValue(null);
            var material = (Material)type.GetMethod("Create").Invoke(null, new object[] { queue });
            try
            {
                Assert.That(queue, Is.GreaterThan(last).And.LessThan(3020));
                Assert.That(material.renderQueue, Is.EqualTo(queue));
                Assert.That(material.shader.name, Is.EqualTo("Dicebound/Markup"));
                Assert.That(material.HasProperty("_FogMask"), Is.True);
                Assert.That(material.GetFloat("_FogEnabled"), Is.EqualTo(1), "Uninitialised fog must conceal overlays.");
            }
            finally { UnityEngine.Object.DestroyImmediate(material); }
            last = queue;
        }
    }

    [Test]
    public void PreviewBlinkUsesPropertyBlockWithoutCloningMaterial()
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Quad);
        var material = new Material(Resources.Load<Shader>("DiceboundMarkup"));
        try
        {
            var renderer = go.GetComponent<MeshRenderer>(); renderer.sharedMaterial = material;
            var type = RuntimeType("PreviewBlinker"); var blink = go.AddComponent(type);
            type.GetMethod("Start", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(blink, null);
            type.GetMethod("Update", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(blink, null);
            Assert.That(renderer.sharedMaterial, Is.SameAs(material));
            var block = new MaterialPropertyBlock(); renderer.GetPropertyBlock(block);
            Assert.That(block.GetColor("_Color").a, Is.InRange(0.15f, 0.5f));
        }
        finally { UnityEngine.Object.DestroyImmediate(go); UnityEngine.Object.DestroyImmediate(material); }
    }

    [Test]
    public void CachedGuiStyleDetectsDestroyedSceneTextures()
    {
        var method = RuntimeType("VttUiSkin").GetMethod("HasGuiBackgrounds", BindingFlags.Static | BindingFlags.NonPublic);
        var style = new GUIStyle();
        var normal = new Texture2D(2, 2); var hover = new Texture2D(2, 2); var active = new Texture2D(2, 2);
        try
        {
            style.normal.background = normal; style.hover.background = hover; style.active.background = active;
            Assert.That(method.Invoke(null, new object[] { style }), Is.EqualTo(true));
            UnityEngine.Object.DestroyImmediate(hover);
            Assert.That(method.Invoke(null, new object[] { style }), Is.EqualTo(false), "Managed style must not mask a destroyed Unity resource.");
            Assert.That(method.Invoke(null, new object[] { null }), Is.EqualTo(false));
        }
        finally
        {
            if (normal != null) UnityEngine.Object.DestroyImmediate(normal);
            if (hover != null) UnityEngine.Object.DestroyImmediate(hover);
            if (active != null) UnityEngine.Object.DestroyImmediate(active);
        }
    }

    [Test]
    public void RoundedUiCacheRecreatesDestroyedResourcesAndSurvivesSceneCleanup()
    {
        var method = RuntimeType("VttUiSkin").GetMethod("Rounded", BindingFlags.Static | BindingFlags.NonPublic);
        var first = (Sprite)method.Invoke(null, new object[] { 29 });
        Sprite rebuilt = null;
        try
        {
            Assert.That((first.hideFlags & HideFlags.DontUnloadUnusedAsset) != 0, Is.True);
            Assert.That((first.texture.hideFlags & HideFlags.DontUnloadUnusedAsset) != 0, Is.True);
            UnityEngine.Object.DestroyImmediate(first.texture);
            rebuilt = (Sprite)method.Invoke(null, new object[] { 29 });
            Assert.That(rebuilt, Is.Not.SameAs(first));
            Assert.That(rebuilt.texture, Is.Not.Null);
            Assert.That(method.Invoke(null, new object[] { 29 }), Is.SameAs(rebuilt), "Valid cache must not allocate again.");
        }
        finally
        {
            if (first != null) UnityEngine.Object.DestroyImmediate(first);
            if (rebuilt != null) { if (rebuilt.texture != null) UnityEngine.Object.DestroyImmediate(rebuilt.texture); UnityEngine.Object.DestroyImmediate(rebuilt); }
        }
    }

    [TestCase(1f)]
    [TestCase(50f)]
    public void GridCoversMovedLargeMapWithThreeCellMarginAndStableDrawOrder(float boardScale)
    {
        var root = new GameObject("Grid coverage test");
        try
        {
            root.transform.localScale = new Vector3(boardScale, 1f, boardScale);
            var grid = root.AddComponent(RuntimeType("GridManager"));
            grid.GetType().GetField("createWalls").SetValue(grid, false);
            grid.GetType().GetMethod("SetBounds", new[] { typeof(Bounds), typeof(Quaternion) }).Invoke(grid,
                new object[] { new Bounds(Vector3.zero, new Vector3(100, 0.1f, 100)), Quaternion.identity });
            Assert.That(grid.GetType().GetField("visibleMarginCells").GetValue(grid), Is.EqualTo(3));
            void Check(Bounds map)
            {
                grid.GetType().GetMethod("SetVisualBounds").Invoke(grid, new object[] { map });
                float minX = Mathf.Floor(map.min.x) - 3, maxX = Mathf.Ceil(map.max.x) + 3;
                float minZ = Mathf.Floor(map.min.z) - 3, maxZ = Mathf.Ceil(map.max.z) + 3;
                var renderers = root.GetComponentsInChildren<MeshRenderer>();
                Assert.That(renderers, Has.Length.EqualTo(1));
                Assert.That(renderers[0].sharedMaterial.renderQueue, Is.EqualTo(3005));
                var mesh = renderers[0].GetComponent<MeshFilter>().sharedMesh;
                var vertices = mesh.vertices;
                int horizontal = (int)(maxZ - minZ) + 1;
                int vertical = (int)(maxX - minX) + 1;
                Assert.That(vertices, Has.Length.EqualTo((horizontal + vertical) * 4));
                Assert.That(mesh.GetIndexCount(0), Is.EqualTo((horizontal + vertical) * 6));
                for (int i = 0; i < horizontal + vertical; i++)
                {
                    var a = renderers[0].transform.TransformPoint(vertices[i * 4]);
                    var c = renderers[0].transform.TransformPoint(vertices[i * 4 + 2]);
                    if (i < horizontal)
                    {
                        Assert.That(a.x, Is.EqualTo(minX).Within(0.001f));
                        Assert.That(c.x, Is.EqualTo(maxX).Within(0.001f));
                        Assert.That((a.z + c.z) * 0.5f, Is.EqualTo(minZ + i).Within(0.001f));
                        Assert.That(c.z - a.z, Is.EqualTo(0.04f).Within(0.001f));
                    }
                    else
                    {
                        Assert.That(a.z, Is.EqualTo(minZ).Within(0.001f));
                        Assert.That(c.z, Is.EqualTo(maxZ).Within(0.001f));
                        Assert.That((a.x + c.x) * 0.5f, Is.EqualTo(minX + i - horizontal).Within(0.001f));
                        Assert.That(c.x - a.x, Is.EqualTo(0.04f).Within(0.001f));
                    }
                }
            }
            Check(new Bounds(new Vector3(80, 0, -20), new Vector3(120, 0.1f, 80)));
            Check(new Bounds(new Vector3(-42.4f, 0, 14.6f), new Vector3(13.2f, 0.1f, 9.1f)));
        }
        finally { UnityEngine.Object.DestroyImmediate(root); }
    }
    [Test]
    public void OpaqueMapCanUseJpegWhenPreparedPngExceedsTransferBudget()
    {
        var texture = new Texture2D(512, 512, TextureFormat.RGBA32, false);
        var decoded = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        try
        {
            var random = new System.Random(17); var pixels = new Color32[512 * 512];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = new Color32((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256), 255);
            texture.SetPixels32(pixels); texture.Apply();
            const int budget = 128 * 1024;
            Assert.That(texture.EncodeToPNG().Length, Is.GreaterThan(budget));
            var encoded = (byte[])RuntimeType("MapTextureUtility").GetMethod("TryJpegWithinBudget").Invoke(null, new object[] { texture, budget });
            Assert.That(encoded, Is.Not.Null); Assert.That(encoded.Length, Is.LessThanOrEqualTo(budget));
            Assert.That(decoded.LoadImage(encoded), Is.True); Assert.That(decoded.width, Is.EqualTo(texture.width));
            pixels[0].a = 0; texture.SetPixels32(pixels); texture.Apply();
            Assert.That(RuntimeType("MapTextureUtility").GetMethod("TryJpegWithinBudget").Invoke(null, new object[] { texture, budget }), Is.Null, "Transparent maps must retain PNG alpha.");
        }
        finally { UnityEngine.Object.DestroyImmediate(texture); UnityEngine.Object.DestroyImmediate(decoded); }
    }
    [Test]
    public void SparseMaximumFogGridUsesSmallPacketsAndRoundTrips()
    {
        var visible = new bool[256 * 256 * 16]; var explored = new bool[visible.Length];
        visible[42] = explored[42] = explored[explored.Length - 1] = true;
        var type = RuntimeType("FogStateCodec");
        var payload = (byte[])type.GetMethod("Encode").Invoke(null, new object[] { visible, explored });
        Assert.That(payload.Length, Is.LessThan(4096));
        var args = new object[] { payload, visible.Length, null, null };
        type.GetMethod("Decode").Invoke(null, args);
        Assert.That(((bool[])args[2]).SequenceEqual(visible), Is.True, "Every visible sample must round-trip.");
        Assert.That(((bool[])args[3]).SequenceEqual(explored), Is.True, "Every explored sample must round-trip.");
        Assert.Throws<TargetInvocationException>(() => type.GetMethod("Decode").Invoke(null, new object[] { payload, visible.Length / 2, null, null }));
    }
    [Test]
    public void FasterHostFramesCannotFloodTheTransferQueue()
    {
        int Run(int fps)
        {
            var type = RuntimeType("NetworkTransferBudget"); type.GetMethod("Reset").Invoke(null, null);
            var consume = type.GetMethod("TryConsumeAt"); int total = 0;
            for (int frame = 0; frame < fps; frame++)
                while ((bool)consume.Invoke(null, new object[] { 1UL, 1000, (double)frame / fps, frame })) total += 1000;
            return total;
        }
        int slow = Run(30), fast = Run(1000);
        Assert.That(slow, Is.InRange(170_000, 180_000), "The per-frame cap still applies at 30 FPS.");
        Assert.That(fast, Is.InRange(256 * 1024, 262 * 1024), "The per-recipient cap plus burst still applies at high FPS.");
    }
    [Test]
    public void LargeMapKeepsAspectAndPixelsWithBoundedWorkingTexture()
    {
        var source = new Texture2D(8192, 8, TextureFormat.RGB24, false);
        Texture2D resized = null;
        try
        {
            var colors = new Color32[8192 * 8];
            for (int i = 0; i < colors.Length; i++) colors[i] = new Color32(30, 80, 150, 255);
            source.SetPixels32(colors); source.Apply();
            resized = (Texture2D)RuntimeType("MapTextureUtility").GetMethod("Resize").Invoke(null, new object[] { source });
            Assert.That(resized.width, Is.EqualTo(4096)); Assert.That(resized.height, Is.EqualTo(4));
            Assert.That(resized.mipmapCount, Is.EqualTo(1)); Assert.That(source.width, Is.EqualTo(8192));
            Assert.That((Color32)resized.GetPixel(200, 2), Is.EqualTo(new Color32(30, 80, 150, 255)));
        }
        finally { UnityEngine.Object.DestroyImmediate(source); if (resized != null) UnityEngine.Object.DestroyImmediate(resized); }
    }

    [Test]
    public void ResizingArgbImagePreservesColorAndTransparency()
    {
        var source = new Texture2D(4, 2, TextureFormat.ARGB32, false);
        Texture2D resized = null;
        try
        {
            var color = new Color32(220, 120, 30, 175);
            var pixels = new Color32[8];
            System.Array.Fill(pixels, color);
            source.SetPixels32(pixels);
            source.Apply();
            resized = (Texture2D)RuntimeType("MapTextureUtility").GetMethod("ResizeTo")
                .Invoke(null, new object[] { source, 2 });
            Assert.That((Color32)resized.GetPixel(0, 0), Is.EqualTo(color));
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(source);
            if (resized != null) UnityEngine.Object.DestroyImmediate(resized);
        }
    }
}
