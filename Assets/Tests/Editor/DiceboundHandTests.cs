using System;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

public class DiceboundHandTests
{
    private static Type Runtime(string name) => Type.GetType(name + ", Assembly-CSharp", true);
    private const BindingFlags Internal = BindingFlags.Instance | BindingFlags.NonPublic;

    [TestCase("sleight", "Ловкость рук", "dex")]
    [TestCase("animal", "Уход за животными", "wis")]
    [TestCase("unmapped", "Уход за животными", "wis")]
    [TestCase("sleight_of_hand", "", "dex")]
    [TestCase("animal-handling", "", "wis")]
    [TestCase("athletics", "Атлетика", "str")]
    public void SheetSkillsStayUnderTheirAbilities(string id, string label, string expected)
    {
        var resolve = Runtime("LssNativeSheet").GetMethod("ResolveSkillGroup", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.AreEqual(expected, resolve.Invoke(null, new object[] { id, label }));
    }

    [Test]
    public void DropIsVerticalAndFlickSurvivesBriefPause()
    {
        var type = Runtime("DiceGesture");
        var gesture = Activator.CreateInstance(type, true);
        var sample = type.GetMethod("Sample", Internal);
        var release = type.GetMethod("Release", Internal);
        object[] args = { 0f };
        Assert.AreEqual(Vector3.zero, release.Invoke(gesture, args));
        sample.Invoke(gesture, new object[] { Vector3.right, .02f });
        sample.Invoke(gesture, new object[] { Vector3.zero, .02f });
        var v = (Vector3)release.Invoke(gesture, args);
        Assert.That(v.x, Is.InRange(2f, 10f));
        Assert.That(v.y, Is.InRange(0f, 2.5f));
        sample.Invoke(gesture, new object[] { Vector3.left, .02f });
        Assert.That((float)type.GetProperty("Shake", Internal).GetValue(gesture), Is.GreaterThan(0));
    }

    [Test]
    public void FastFlickUsesExtraSpeedWithoutIncreasingLift()
    {
        var type = Runtime("DiceGesture");
        var gesture = Activator.CreateInstance(type, true);
        for (int i = 0; i < 10; i++)
            type.GetMethod("Sample", Internal).Invoke(gesture, new object[] { Vector3.right, .02f });
        var v = (Vector3)type.GetMethod("Release", Internal).Invoke(gesture, new object[] { 0f });
        Assert.That(v.x, Is.InRange(12f, 12.5f));
        Assert.That(v.y, Is.InRange(0f, 2.5f));
    }

    [Test]
    public void HandLayoutDoesNotOverlap()
    {
        var method = Runtime("DiceMotion").GetMethod("Offset", BindingFlags.Static | BindingFlags.NonPublic);
        for (int count = 1; count <= 40; count++)
        {
            var points = new Vector3[count];
            for (int i = 0; i < count; i++)
            {
                points[i] = (Vector3)method.Invoke(null, new object[] { i, count, 84f });
                for (int j = 0; j < i; j++)
                    Assert.Greater((points[i] - points[j]).magnitude, 1f);
            }
        }
    }

    [Test]
    public void WrongSenderInvalidVelocityAndReplayCannotLaunch()
    {
        var type = Runtime("NetworkDiceManager");
        var go = new GameObject();
        go.SetActive(false);
        try
        {
            var manager = go.AddComponent(type);
            var pending = type.GetField("_pendingHand", Internal);
            pending.SetValue(manager, 7);
            type.GetField("_thrower", Internal).SetValue(manager, 8UL);
            void Send(ulong sender, float speed) => type.GetMethod("AcceptRelease", Internal).Invoke(manager,
                new object[] { sender, 7, Vector3.zero, Vector3.right * speed, .5f, 0f });
            Send(9, 3);
            Send(8, float.NaN);
            Send(8, 100);
            Send(8, 12.6f);
            Assert.AreEqual(7, pending.GetValue(manager));
            Send(8, 12.5f);
            Assert.AreEqual(0, pending.GetValue(manager));
            Send(8, 7);
            Assert.AreEqual(Vector3.right * 12.5f, type.GetField("_launch", Internal).GetValue(manager));
        }
        finally { UnityEngine.Object.DestroyImmediate(go); }
    }

    [Test]
    public void PercentilePairsGiveEachResultExactlyOnce()
    {
        var combine = Runtime("DiceLabelSetup").GetMethod("Percentile", BindingFlags.Static | BindingFlags.NonPublic);
        var seen = new bool[101];
        for (int tens = 0; tens < 100; tens += 10)
        for (int units = 1; units <= 10; units++)
        {
            int value = (int)combine.Invoke(null, new object[] { tens, units });
            Assert.AreEqual(tens == 0 && units == 10 ? 100 : tens + units % 10, value);
            Assert.IsFalse(seen[value]);
            seen[value] = true;
        }
    }

    [Test]
    public void PercentileFormulaCountsPairsAgainstHandLimit()
    {
        var parse = Runtime("LssDiceExpression").GetMethod("TryParse", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.IsTrue((bool)parse.Invoke(null, new object[] { "1d100+1d10-2", "normal", null }));
        Assert.IsTrue((bool)parse.Invoke(null, new object[] { "20d100", "normal", null }));
        Assert.IsFalse((bool)parse.Invoke(null, new object[] { "20d100+1d4", "normal", null }));
    }

    [TestCase("d4")]
    [TestCase("d10")]
    [TestCase("d100")]
    public void EachRestingOrientationMatchesPrintedDigits(string name)
    {
        object type = Enum.Parse(Runtime("DieType"), name);
        var generated = Runtime("DieMeshGenerator").GetMethod("Generate").Invoke(null, new[] { type });
        var mesh = (Mesh)generated.GetType().GetField("Item1").GetValue(generated);
        var faces = (Array)generated.GetType().GetField("Item2").GetValue(generated);
        var flags = BindingFlags.Static | BindingFlags.NonPublic;
        var setup = Runtime("DiceLabelSetup");
        var root = new GameObject();
        try
        {
            var labels = (MeshRenderer[])setup.GetMethod("Create", flags).Invoke(null,
                new object[] { root.transform, type, faces, .004f, 48, Color.black });
            Assert.AreEqual(name == "d4" ? 12 : 10, labels.Length);
            foreach (var face in faces)
            {
                var normal = (Vector3)face.GetType().GetField("normal").GetValue(face);
                var rotation = Quaternion.FromToRotation(name == "d4" ? -normal : normal, Vector3.up);
                int result = (int)setup.GetMethod("ReadResult", flags).Invoke(null, new object[] { type, faces, rotation });
                int visible = 0;
                foreach (var label in labels)
                {
                    bool top = name == "d4" ? (rotation * label.transform.localPosition).y > .22f
                        : (rotation * label.transform.forward).y < -.99f;
                    if (!top) continue;
                    visible++;
                    string printed = label.GetComponent<TextMesh>().text.TrimEnd('.');
                    Assert.AreEqual(name == "d100" ? result.ToString("D2") :
                        name == "d10" && result == 10 ? "0" : result.ToString(), printed);
                }
                Assert.AreEqual(name == "d4" ? 3 : 1, visible);
            }
        }
        finally
        {
            foreach (var renderer in root.GetComponentsInChildren<MeshRenderer>())
                UnityEngine.Object.DestroyImmediate(renderer.sharedMaterial);
            UnityEngine.Object.DestroyImmediate(root);
            UnityEngine.Object.DestroyImmediate(mesh);
        }
    }
}
