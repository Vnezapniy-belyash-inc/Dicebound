using System;
using NUnit.Framework;
using UnityEngine;

public class DiceboundMovementTests
{
    private static Type Runtime(string name) => Type.GetType(name + ", Assembly-CSharp", true);

    [TestCase(0, -1)]
    [TestCase(0, 1)]
    [TestCase(1, 0)]
    [TestCase(-1, 0)]
    [TestCase(1, 1)]
    public void OpenRouteKeepsDirectHeading(int dx, int dy)
    {
        var go = new GameObject("Route grid");
        go.SetActive(false);
        try
        {
            var grid = go.AddComponent(Runtime("GridManager"));
            var geometry = Activator.CreateInstance(Runtime("FogVisibility"), Activator.CreateInstance(Runtime("SceneGeometry")));
            var steps = new System.Collections.Generic.List<byte>();
            var type = Runtime("TokenCellRoute");
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
            var cell = new Vector2Int(5, 5);
            var direction = new Vector2Int(dx, dy);
            Assert.IsTrue((bool)type.GetMethod("Append", flags).Invoke(null,
                new object[] { grid, geometry, cell, cell + direction * 4, null, false, steps }));
            Assert.AreEqual(4, steps.Count);
            foreach (byte step in steps)
            {
                var next = (Vector2Int)type.GetMethod("Next", flags).Invoke(null, new object[] { cell, step });
                Assert.AreEqual(cell + direction, next);
                cell = next;
            }
        }
        finally { UnityEngine.Object.DestroyImmediate(go); }
    }

    [TestCase(0,0,0,1,0,1)]
    [TestCase(0,0,0,-1,0,-1)]
    [TestCase(0,0,1,0,1,0)]
    [TestCase(0,0,-1,0,-1,0)]
    [TestCase(180,0,0,1,0,-1)]
    [TestCase(180,0,0,-1,0,1)]
    [TestCase(180,0,1,0,-1,0)]
    [TestCase(180,0,-1,0,1,0)]
    [TestCase(90,0,0,1,1,0)]
    [TestCase(90,0,1,0,0,-1)]
    [TestCase(0,90,0,1,-1,0)]
    [TestCase(0,90,1,0,0,1)]
    [TestCase(90,90,0,1,0,1)]
    [TestCase(90,90,1,0,1,0)]
    public void ArrowDirectionsFollowScreenForRotatedCameraAndGrid(int yaw,int gridYaw,int x,int y,int expectedX,int expectedY)
    {
        var go=new GameObject("Arrow projection regression",typeof(Camera));
        try{
            var camera=go.GetComponent<Camera>();camera.pixelRect=new Rect(0,0,800,600);camera.orthographicSize=10;
            foreach(bool orthographic in new[]{false,true})foreach(float pitch in new[]{60f,90f}){
                camera.orthographic=orthographic;go.transform.rotation=Quaternion.Euler(pitch,yaw,0);
                go.transform.position=-go.transform.forward*10;
                var result=Runtime("TokenController").GetMethod("ScreenDirectionToGridStep").Invoke(null,new object[]{camera,Quaternion.Euler(0,gridYaw,0),Vector3.zero,new Vector2Int(x,y)});
                Assert.That(result,Is.EqualTo(new Vector2Int(expectedX,expectedY)),"Camera projection: "+orthographic+" pitch: "+pitch);
            }
        }finally{UnityEngine.Object.DestroyImmediate(go);}
    }

    [TestCase(100, 3, 4, 3)]
    [TestCase(-100, 3, 2, 3)]
    [TestCase(3, 100, 3, 4)]
    [TestCase(3, -100, 3, 2)]
    [TestCase(10, 10, 4, 3)]
    [TestCase(3, 3, 3, 3)]
    [TestCase(4, 30, 3, 4)]
    public void DragIsAtMostOneCardinalCell(int x, int y, int expectedX, int expectedY)
    {
        var result = Runtime("MovementRisk").GetMethod("SingleStep").Invoke(null,
            new object[] { new Vector2Int(3, 3), new Vector2Int(x, y) });
        Assert.That(result, Is.EqualTo(new Vector2Int(expectedX, expectedY)));
    }

    [TestCase(1, false, true, false)]
    [TestCase(2, false, true, false)]
    [TestCase(3, false, true, true)]
    [TestCase(30, true, true, false)]
    [TestCase(1, true, false, true)]
    [TestCase(0, false, false, false)]
    public void ReviewIsReservedForRiskyPaths(float distance, bool known, bool clear, bool expected)
    {
        var result = Runtime("MovementRisk").GetMethod("RequiresReview").Invoke(null,
            new object[] { Vector2.zero, new Vector2(distance, 0), known, clear });
        Assert.That(result, Is.EqualTo(expected));
    }

    [Test]
    public void LegacyCampaignPreferencesKeepSafeDefaultsWhenOverwritten()
    {
        var campaign = Activator.CreateInstance(Runtime("CampaignDefinition"));
        JsonUtility.FromJsonOverwrite("{\"version\":1,\"title\":\"Старая кампания\"}", campaign);
        Assert.That(campaign.GetType().GetField("movementPolicy").GetValue(campaign), Is.EqualTo(3));
        Assert.That(campaign.GetType().GetField("autosave").GetValue(campaign), Is.True);
        Assert.That(campaign.GetType().GetField("exportFogHistory").GetValue(campaign), Is.True);
        JsonUtility.FromJsonOverwrite("{\"movementPolicy\":0,\"autosave\":false,\"exportFogHistory\":false}", campaign);
        Assert.That(campaign.GetType().GetField("movementPolicy").GetValue(campaign), Is.EqualTo(0));
        Assert.That(campaign.GetType().GetField("autosave").GetValue(campaign), Is.False);
    }
}
