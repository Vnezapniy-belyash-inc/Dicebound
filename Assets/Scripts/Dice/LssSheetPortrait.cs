using System;
using UnityEngine;
using UnityEngine.UI;

internal sealed partial class LssNativeSheet
{
    private Texture2D _portrait;
    private Texture2D _tokenPortrait;
    private bool _ownsPortrait;
    private const int MaxPortraitTextLength = 18000;

    internal static bool IsInlinePortrait(string value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= MaxPortraitTextLength &&
        (value.StartsWith("/9j/", StringComparison.Ordinal) || value.StartsWith("data:image/jpeg;base64,/9j/", StringComparison.OrdinalIgnoreCase));

    private void ShowPortrait(string value, string tokenId)
    {
        _tokenPortrait = TokenPortrait(tokenId);
        byte[] image = DecodePortrait(value);
        if (image != null && IsBoundedJpeg(image, 512))
        {
            var texture = new Texture2D(2, 2);
            if (texture.LoadImage(image, markNonReadable: true))
            {
                _portrait = texture;
                _ownsPortrait = true;
            }
            else Destroy(texture);
        }
        if (_portrait == null) _portrait = _tokenPortrait;
        if (_portrait == null) return;
        var raw = AtlasUi.Node(_portraitSlot, "Avatar").gameObject.AddComponent<RawImage>();
        AtlasUi.Fill(raw.rectTransform);
        raw.texture = _portrait;
        raw.raycastTarget = false;
    }

    private void FreePortrait()
    {
        if (_portraitSlot != null) AtlasUi.Clear(_portraitSlot);
        if (_ownsPortrait && _portrait != null) Destroy(_portrait);
        _portrait = _tokenPortrait = null;
        _ownsPortrait = false;
    }

    private static Texture2D TokenPortrait(string tokenId) =>
        string.IsNullOrEmpty(tokenId) ? null : TokenController.FindSceneToken(tokenId)?.PortraitTexture;

    private bool TokenPortraitChanged(Newtonsoft.Json.Linq.JObject view) => view["snapshot"] != null &&
        !ReferenceEquals(_tokenPortrait, TokenPortrait((string)view["tokenId"]));

    internal static byte[] DecodePortrait(string value)
    {
        const string prefix = "data:image/jpeg;base64,";
        if (string.IsNullOrEmpty(value) || value.Length > 700000) return null;
        if (value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) value = value.Substring(prefix.Length);
        if (!value.StartsWith("/9j/", StringComparison.Ordinal)) return null;
        try
        {
            var data = Convert.FromBase64String(value);
            return IsBoundedJpeg(data, 4096) ? data : null;
        }
        catch (FormatException) { return null; }
    }

    internal static bool IsBoundedJpeg(byte[] data, int maxEdge)
    {
        if (data == null || data.Length < 12 || data[0] != 0xff || data[1] != 0xd8) return false;
        int offset = 2;
        while (offset + 8 < data.Length && data[offset++] == 0xff)
        {
            int marker = data[offset++];
            if (marker == 0xff) { offset--; continue; }
            if (marker == 0xda || marker == 0xd9) return false;
            int size = data[offset] * 256 + data[offset + 1];
            if (size < 2 || offset + size > data.Length) return false;
            if (marker == 0xc0 || marker == 0xc1 || marker == 0xc2)
            {
                if (size < 8) return false;
                int height = data[offset + 3] * 256 + data[offset + 4];
                int width = data[offset + 5] * 256 + data[offset + 6];
                return width > 0 && width <= maxEdge && height > 0 && height <= maxEdge;
            }
            offset += size;
        }
        return false;
    }
}
