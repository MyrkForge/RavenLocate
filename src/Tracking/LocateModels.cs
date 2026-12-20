using UnityEngine;

namespace RavenLocate.Tracking
{
    public enum LocateCategory
    {
        Dungeon = 0,
        Resource = 1,
        RuinOrCamp = 2,
        StoneOrAltar = 3,
        Landmark = 4
    }

    public sealed class LocateCatalogEntry
    {
        public string Key { get; }
        public string DisplayName { get; set; }
        public LocateCategory Category { get; set; }
        public Heightmap.Biome PrimaryBiome { get; set; }
        public string? IconItemPrefab { get; set; }
        public Minimap.PinType FallbackPinType { get; set; }

        public LocateCatalogEntry(
            string key,
            string displayName,
            LocateCategory category,
            Heightmap.Biome primaryBiome,
            string? iconItemPrefab = null,
            Minimap.PinType fallbackPinType = Minimap.PinType.Icon3)
        {
            Key = key;
            DisplayName = displayName;
            Category = category;
            PrimaryBiome = primaryBiome;
            IconItemPrefab = iconItemPrefab;
            FallbackPinType = fallbackPinType;
        }
    }

    public readonly struct LocateCandidate
    {
        public readonly string PinKey;
        public readonly string TypeKey;
        public readonly string DisplayName;
        public readonly LocateCategory Category;
        public readonly Vector3 Position;
        public readonly string? IconItemPrefab;
        public readonly Minimap.PinType FallbackPinType;
        public readonly Sprite? DirectSprite;
        public readonly bool IsLargeTarget;
        public readonly string? KnownMaterialSharedName;

        public LocateCandidate(
            string pinKey,
            string typeKey,
            string displayName,
            LocateCategory category,
            Vector3 position,
            string? iconItemPrefab,
            Minimap.PinType fallbackPinType,
            Sprite? directSprite,
            bool isLargeTarget,
            string? knownMaterialSharedName = null)
        {
            PinKey = pinKey;
            TypeKey = typeKey;
            DisplayName = displayName;
            Category = category;
            Position = position;
            IconItemPrefab = iconItemPrefab;
            FallbackPinType = fallbackPinType;
            DirectSprite = directSprite;
            IsLargeTarget = isLargeTarget;
            KnownMaterialSharedName = knownMaterialSharedName;
        }
    }
}
