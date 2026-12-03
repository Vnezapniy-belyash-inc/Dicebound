using System;
using System.Collections.Generic;
using UnityEngine;

[Serializable]
public sealed class ScenePropImage
{
    public string id;
    public string name;
    public string png;
}

[Serializable]
public sealed class SceneProp
{
    public string imageId;
    public Vector2 position;
    public Vector2 size;
    public float angle;
}

[Serializable]
public sealed class SceneProps
{
    public const int MaxObjects = 128;
    public const int MaxImageBytes = 2 * 1024 * 1024;
    public const int MaxTotalBytes = 16 * 1024 * 1024;
    public const int MaxImageSide = 4096;
    public const int MaxPixels = 8 * 1024 * 1024;
    // Cover one cell in map-local units across the supported cell sizes, map scales and PNG aspect ratios.
    public const float MinSize = .1f / TabletopLimits.MaxMapScale;
    public const float MaxSize = MaxImageSide * 100f;

    public ScenePropImage[] images = Array.Empty<ScenePropImage>();
    // Draw order runs from back to front.
    public SceneProp[] objects = Array.Empty<SceneProp>();

    public long Validate()
    {
        if (images == null || objects == null || images.Length > MaxObjects || objects.Length > MaxObjects)
            throw new FormatException("Слишком много объектов или нет данных объектов сцены.");

        var ids = new HashSet<string>();
        long bytes = 0;
        foreach (var image in images)
        {
            if (image == null || !Guid.TryParseExact(image.id, "N", out _) || !ids.Add(image.id) ||
                string.IsNullOrWhiteSpace(image.name) || image.name.Length > 128)
                throw new FormatException("Некорректная запись картинки объекта.");
            bytes += ImageSize(image.png);
            if (bytes > MaxTotalBytes) throw new FormatException("Изображения объектов сцены превышают 16 МБ.");
        }
        foreach (var prop in objects)
        {
            if (prop == null || !ids.Contains(prop.imageId) || !SceneValidation.Finite(prop.angle) || Mathf.Abs(prop.angle) > 360 ||
                !SceneValidation.Finite(prop.position.x) || !SceneValidation.Finite(prop.position.y) ||
                Mathf.Abs(prop.position.x) > 10000 || Mathf.Abs(prop.position.y) > 10000 ||
                !ValidDimension(prop.size.x) || !ValidDimension(prop.size.y))
                throw new FormatException("Некорректное положение, размер или изображение объекта.");
        }
        return bytes;
    }

    public static bool ValidDimension(float size) => SceneValidation.Finite(size) && size >= MinSize && size <= MaxSize;

    internal static Vector2 SizeForPlacement(Vector2 imageSize, float cellSize, float mapScale)
    {
        float shortSide = Mathf.Min(imageSize.x, imageSize.y);
        float localCellSize = cellSize / mapScale;
        return imageSize / shortSide * localCellSize;
    }

    public static int ImageSize(string png)
    {
        if (string.IsNullOrEmpty(png) || png.Length > ((MaxImageBytes + 2) / 3) * 4 || png.Length % 4 != 0)
            throw new FormatException("Картинка объекта должна быть непустым PNG до 2 МБ.");
        int padding = png.EndsWith("==", StringComparison.Ordinal) ? 2 : png.EndsWith("=", StringComparison.Ordinal) ? 1 : 0;
        int length = png.Length / 4 * 3 - padding;
        if (length > MaxImageBytes) throw new FormatException("Картинка объекта превышает 2 МБ.");
        return length;
    }

    public static Texture2D LoadPng(byte[] bytes)
    {
        if (bytes == null || bytes.Length < 33 || bytes.Length > MaxImageBytes ||
            ReadInt(bytes, 0) != 0x89504e47 || ReadInt(bytes, 4) != 0x0d0a1a0a ||
            ReadInt(bytes, 8) != 13 || ReadInt(bytes, 12) != 0x49484452)
            throw new FormatException("Выберите PNG до 2 МБ.");
        uint width = ReadInt(bytes, 16), height = ReadInt(bytes, 20);
        if (width == 0 || height == 0 || width > MaxImageSide || height > MaxImageSide || width * height > MaxPixels)
            throw new FormatException("Размер PNG превышает 4096 по стороне или 8 млн пикселей.");

        var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
        try
        {
            if (texture.LoadImage(bytes, true)) return texture;
            throw new FormatException("Не удалось прочитать PNG объекта.");
        }
        catch
        {
            UnityEngine.Object.Destroy(texture);
            throw;
        }
    }

    private static uint ReadInt(byte[] bytes, int offset) =>
        ((uint)bytes[offset] << 24) | ((uint)bytes[offset + 1] << 16) | ((uint)bytes[offset + 2] << 8) | bytes[offset + 3];
}
