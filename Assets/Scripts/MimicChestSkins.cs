using System;
using System.Collections.Generic;
using UnityEngine;

internal static class MimicChestSkins
{
    internal const int Hands = 5;

    [Serializable]
    internal sealed class Skin
    {
        public int id;
        public string name;
        public string material, art;
        [NonSerialized] public Texture2D texture;
        public int ring;
        public int rarity;
    }

    [Serializable]
    private sealed class Catalog
    {
        public Skin[] skins;
    }

    private static Skin[] skins;
    internal static Skin[] All => skins ??= Load();
    internal static Skin Find(int id) => Array.Find(All, skin => skin.id == id);
    internal static int Shards(int rarity) => 1 << (rarity - 1);
    internal static int Price(int rarity) => 6 * Shards(rarity);
    internal static string RarityName(int rarity) => rarity switch
    {
        1 => "Редкий", 2 => "Эпический", 3 => "Легендарный", _ => "Обычный"
    };

    private static Skin[] Load()
    {
        var asset = Resources.Load<TextAsset>("TokenSkins/MimicChestCatalog");
        var entries = asset == null ? null : JsonUtility.FromJson<Catalog>(asset.text)?.skins;
        if (entries == null) return Array.Empty<Skin>();

        var valid = new List<Skin>();
        var ids = new HashSet<int>();
        foreach (var skin in entries)
        {
            if (skin == null || skin.id < 0 || skin.id == 6 || skin.rarity is < 0 or > 3 ||
                string.IsNullOrWhiteSpace(skin.name) || string.IsNullOrWhiteSpace(skin.material) ||
                Resources.Load<Material>("TokenSkins/" + skin.material) == null || !ids.Add(skin.id))
                continue;
            if (!string.IsNullOrEmpty(skin.art))
            {
                skin.texture = Resources.Load<Texture2D>("TokenSkins/" + skin.art);
                if (skin.texture == null) continue;
            }
            valid.Add(skin);
        }
        return valid.ToArray();
    }
}
