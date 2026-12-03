using System;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

public sealed class DiceboundMapObjectTests
{
    private const string ImageId = "00000000000000000000000000000001";
    private static Type RuntimeType(string name) => Type.GetType(name + ", Assembly-CSharp", true);
    private static object Field(object item, string name) => item.GetType().GetField(name).GetValue(item);

    [TestCase(256, 128, 1f, 1f, 2f, 1f)]
    [TestCase(100, 200, 2f, 4f, .5f, 1f)]
    [TestCase(80, 80, .5f, 2f, .25f, .25f)]
    [TestCase(4096, 1, 10f, .1f, 409600f, 100f)]
    [TestCase(1, 1, .1f, 50f, .002f, .002f)]
    public void PlacementFitsTheShortSideToOneWorldCell(int width, int height, float cell, float scale,
        float expectedWidth, float expectedHeight)
    {
        var type = RuntimeType("SceneProps");
        var size = (Vector2)type.GetMethod("SizeForPlacement", BindingFlags.Static | BindingFlags.NonPublic)
            .Invoke(null, new object[] { new Vector2(width, height), cell, scale });
        Assert.That(size.x, Is.EqualTo(expectedWidth).Within(.00001f));
        Assert.That(size.y, Is.EqualTo(expectedHeight).Within(.00001f));
        Assert.That(Mathf.Min(size.x, size.y) * scale, Is.EqualTo(cell).Within(.00001f));
        var validate = type.GetMethod("ValidDimension");
        Assert.That(validate.Invoke(null, new object[] { size.x }), Is.True);
        Assert.That(validate.Invoke(null, new object[] { size.y }), Is.True);
    }

    [Test]
    public void SceneRoundTripKeepsPngAndOrderedTransforms()
    {
        var image = Resources.Load<Texture2D>("MapObjects/Barrel");
        Assert.That(image, Is.Not.Null);
        Assert.That(image.isReadable, Is.True);
        Assert.That(image.GetPixel(0, 0).a, Is.EqualTo(0f));
        var wood = image.GetPixel(36, 37);
        Assert.That(wood.r, Is.GreaterThan(wood.b));
        byte[] bytes = image.EncodeToPNG();
        string embedded = Convert.ToBase64String(bytes);
        string json = "{\"props\":{\"images\":[{\"id\":\"" + ImageId + "\",\"name\":\"Бочка\",\"png\":\"" + embedded
            + "\"}],\"objects\":[{\"imageId\":\"" + ImageId + "\",\"position\":{\"x\":1.25,\"y\":-2.5},"
            + "\"size\":{\"x\":0.8,\"y\":1.5},\"angle\":33.25},{\"imageId\":\"" + ImageId
            + "\",\"size\":{\"x\":2,\"y\":1},\"angle\":97}]}}";
        var type = RuntimeType("SceneDefinition");
        var roundTrip = JsonUtility.FromJson(JsonUtility.ToJson(JsonUtility.FromJson(json, type)), type);
        var props = Field(roundTrip, "props");
        Assert.That(props.GetType().GetMethod("Validate").Invoke(props, null), Is.EqualTo(bytes.Length));
        var images = (Array)Field(props, "images");
        Assert.That(images.Length, Is.EqualTo(1));
        Assert.That(Field(images.GetValue(0), "png"), Is.EqualTo(embedded));
        var objects = (Array)Field(props, "objects");
        Assert.That(objects.Length, Is.EqualTo(2));
        Assert.That(Field(objects.GetValue(0), "position"), Is.EqualTo(new Vector2(1.25f, -2.5f)));
        Assert.That(Field(objects.GetValue(0), "size"), Is.EqualTo(new Vector2(.8f, 1.5f)));
        Assert.That(Field(objects.GetValue(0), "angle"), Is.EqualTo(33.25f));
        Assert.That(Field(objects.GetValue(1), "angle"), Is.EqualTo(97f));
    }

    [Test]
    public void OlderSceneWithMissingPropsReceivesAnEmptyLayer()
    {
        var scene = JsonUtility.FromJson("{\"version\":3,\"sceneId\":\"legacy\",\"gridWidth\":4,\"gridHeight\":4,\"cellSize\":1}",
            RuntimeType("SceneDefinition"));
        RuntimeType("SceneValidation").GetMethod("Validate", new[] { scene.GetType() }).Invoke(null, new[] { scene });
        Assert.That(((Array)Field(Field(scene, "props"), "objects")).Length, Is.Zero);
    }

    [Test]
    public void UnknownImageReferencesAreRejected()
    {
        var props = JsonUtility.FromJson("{\"images\":[],\"objects\":[{\"imageId\":\"missing\",\"size\":{\"x\":1,\"y\":1}}]}",
            RuntimeType("SceneProps"));
        var error = Assert.Throws<TargetInvocationException>(() => props.GetType().GetMethod("Validate").Invoke(props, null));
        Assert.That(error.InnerException, Is.TypeOf<FormatException>());
    }
}
