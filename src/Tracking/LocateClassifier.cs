using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RavenLocate.Config;
using UnityEngine;
using ValheimModShared;

namespace RavenLocate.Tracking
{
    public static class LocateClassifier
    {
        private readonly struct KnownRule
        {
            public readonly string CanonicalKey;
            public readonly string DisplayName;
            public readonly LocateCategory Category;
            public readonly string? IconItemPrefab;
            public readonly Minimap.PinType FallbackPinType;
            public readonly bool IsLargeTarget;

            public KnownRule(
                string canonicalKey,
                string displayName,
                LocateCategory category,
                string? iconItemPrefab,
                Minimap.PinType fallbackPinType,
                bool isLargeTarget)
            {
                CanonicalKey = canonicalKey;
                DisplayName = displayName;
                Category = category;
                IconItemPrefab = iconItemPrefab;
                FallbackPinType = fallbackPinType;
                IsLargeTarget = isLargeTarget;
            }
        }

        private static readonly Dictionary<string, KnownRule> ExactRules =
            new Dictionary<string, KnownRule>(StringComparer.OrdinalIgnoreCase)
            {
                // Dungeons
                ["Crypt2"] = new KnownRule("BurialChamber", "Burial Chamber", LocateCategory.Dungeon, null, Minimap.PinType.Icon4, true),
                ["Crypt3"] = new KnownRule("BurialChamber", "Burial Chamber", LocateCategory.Dungeon, null, Minimap.PinType.Icon4, true),
                ["Crypt4"] = new KnownRule("BurialChamber", "Burial Chamber", LocateCategory.Dungeon, null, Minimap.PinType.Icon4, true),
                ["TrollCave02"] = new KnownRule("TrollCave", "Troll Cave", LocateCategory.Dungeon, "TrophyFrostTroll", Minimap.PinType.Icon4, true),
                ["SunkenCrypt4"] = new KnownRule("SunkenCrypt", "Sunken Crypt", LocateCategory.Dungeon, "CryptKey", Minimap.PinType.Icon4, true),
                ["MountainCave02"] = new KnownRule("FrostCave", "Frost Cave", LocateCategory.Dungeon, "TrophyUlv", Minimap.PinType.Icon4, true),
                ["Mistlands_DvergrTownEntrance1"] = new KnownRule("InfestedMine", "Infested Mine", LocateCategory.Dungeon, "TrophySeeker", Minimap.PinType.Icon4, true),
                ["Mistlands_DvergrTownEntrance2"] = new KnownRule("InfestedMine", "Infested Mine", LocateCategory.Dungeon, "TrophySeeker", Minimap.PinType.Icon4, true),
                ["Mistlands_DvergrBossEntrance1"] = new KnownRule("InfestedCitadel", "Infested Citadel", LocateCategory.Dungeon, "DvergrKey", Minimap.PinType.Icon4, true),
                ["MorgenHole1"] = new KnownRule("PutridHole", "Putrid Hole", LocateCategory.Dungeon, "TrophyMorgen", Minimap.PinType.Icon4, true),
                ["MorgenHole2"] = new KnownRule("PutridHole", "Putrid Hole", LocateCategory.Dungeon, "TrophyMorgen", Minimap.PinType.Icon4, true),
                ["MorgenHole3"] = new KnownRule("PutridHole", "Putrid Hole", LocateCategory.Dungeon, "TrophyMorgen", Minimap.PinType.Icon4, true),
                ["Hildir_crypt"] = new KnownRule("SmoulderingTomb", "Smouldering Tomb", LocateCategory.Dungeon, null, Minimap.PinType.Icon4, true),
                ["Hildir_cave"] = new KnownRule("HowlingCavern", "Howling Cavern", LocateCategory.Dungeon, null, Minimap.PinType.Icon4, true),
                ["Hildir_plainsfortress"] = new KnownRule("SealedTower", "Sealed Tower", LocateCategory.Dungeon, null, Minimap.PinType.Icon4, true),

                // Resources & Ore Nodes
                ["rock4_copper"] = new KnownRule("CopperDeposit", "Copper Deposit", LocateCategory.Resource, "CopperOre", Minimap.PinType.Icon3, false),
                ["rock4_copper_frac"] = new KnownRule("CopperDeposit", "Copper Deposit", LocateCategory.Resource, "CopperOre", Minimap.PinType.Icon3, false),
                ["MineRock_Tin"] = new KnownRule("TinDeposit", "Tin Deposit", LocateCategory.Resource, "TinOre", Minimap.PinType.Icon3, false),
                ["silvervein"] = new KnownRule("SilverVein", "Silver Vein", LocateCategory.Resource, "SilverOre", Minimap.PinType.Icon3, false),
                ["silvervein_frac"] = new KnownRule("SilverVein", "Silver Vein", LocateCategory.Resource, "SilverOre", Minimap.PinType.Icon3, false),
                ["MineRock_Obsidian"] = new KnownRule("ObsidianDeposit", "Obsidian Deposit", LocateCategory.Resource, "Obsidian", Minimap.PinType.Icon3, false),
                ["mudpile2"] = new KnownRule("MuddyScrapPile", "Muddy Scrap Pile", LocateCategory.Resource, "IronScrap", Minimap.PinType.Icon3, false),
                ["mudpile2_frac"] = new KnownRule("MuddyScrapPile", "Muddy Scrap Pile", LocateCategory.Resource, "IronScrap", Minimap.PinType.Icon3, false),
                ["MineRock_Meteorite"] = new KnownRule("FlametalPillar", "Flametal Spire", LocateCategory.Resource, "FlametalOreNew", Minimap.PinType.Icon3, false),
                ["Leviathan"] = new KnownRule("Leviathan", "Leviathan", LocateCategory.Resource, "Chitin", Minimap.PinType.Icon3, true),
                ["Barnacle"] = new KnownRule("AbyssalBarnacle", "Abyssal Barnacle", LocateCategory.Resource, "Chitin", Minimap.PinType.Icon3, false),
                ["Beehive"] = new KnownRule("WildBeehive", "Wild Beehive", LocateCategory.Resource, "Honey", Minimap.PinType.Icon3, false),
                ["giant_brain"] = new KnownRule("SoftTissue", "Soft Tissue", LocateCategory.Resource, "Softtissue", Minimap.PinType.Icon3, false),
                ["giant_brain_frac"] = new KnownRule("SoftTissue", "Soft Tissue", LocateCategory.Resource, "Softtissue", Minimap.PinType.Icon3, false),
                ["giant_skull"] = new KnownRule("PetrifiedBone", "Petrified Skull", LocateCategory.Resource, "BlackMarble", Minimap.PinType.Icon3, true),
                ["giant_ribs"] = new KnownRule("PetrifiedBone", "Petrified Ribs", LocateCategory.Resource, "BlackMarble", Minimap.PinType.Icon3, true),
                ["YggdrasilRoot"] = new KnownRule("YggdrasilRoot", "Yggdrasil Root", LocateCategory.Resource, "Sap", Minimap.PinType.Icon3, false),

                // Boss Altars & Traders / Major Landmarks
                ["Eikthyrnir"] = new KnownRule("AltarEikthyr", "Eikthyr Altar", LocateCategory.StoneOrAltar, "TrophyEikthyr", Minimap.PinType.Boss, true),
                ["GDKing"] = new KnownRule("AltarElder", "The Elder Altar", LocateCategory.StoneOrAltar, "TrophyTheElder", Minimap.PinType.Boss, true),
                ["Bonemass"] = new KnownRule("AltarBonemass", "Bonemass Altar", LocateCategory.StoneOrAltar, "TrophyBonemass", Minimap.PinType.Boss, true),
                ["Dragonqueen"] = new KnownRule("AltarModer", "Moder Altar", LocateCategory.StoneOrAltar, "TrophyDragonQueen", Minimap.PinType.Boss, true),
                ["GoblinKing"] = new KnownRule("AltarYagluth", "Yagluth Altar", LocateCategory.StoneOrAltar, "TrophyGoblinKing", Minimap.PinType.Boss, true),
                ["FaderLocation"] = new KnownRule("AltarFader", "Fader Arena", LocateCategory.StoneOrAltar, "TrophyFader", Minimap.PinType.Boss, true),
                ["Vendor_BlackForest"] = new KnownRule("TraderHaldor", "Haldor", LocateCategory.Landmark, "Coins", Minimap.PinType.Icon1, true),
                ["Hildir_camp"] = new KnownRule("TraderHildir", "Hildir", LocateCategory.Landmark, "Coins", Minimap.PinType.Icon1, true),
                ["BogWitch_Camp"] = new KnownRule("TraderBogWitch", "The Bog Witch", LocateCategory.Landmark, "Coins", Minimap.PinType.Icon1, true),
                ["TarPit1"] = new KnownRule("TarPit", "Tar Pit", LocateCategory.Resource, "Tar", Minimap.PinType.Icon3, true),
                ["TarPit2"] = new KnownRule("TarPit", "Tar Pit", LocateCategory.Resource, "Tar", Minimap.PinType.Icon3, true),
                ["TarPit3"] = new KnownRule("TarPit", "Tar Pit", LocateCategory.Resource, "Tar", Minimap.PinType.Icon3, true),
                ["FireHole"] = new KnownRule("SurtlingGeyser", "Surtling Geyser", LocateCategory.Landmark, "SurtlingCore", Minimap.PinType.Icon0, true)
            };

        private static readonly HashSet<string> TrackedDestructiblePrefabs =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "MineRock_Tin",
                "MineRock_Obsidian",
                "MineRock_Meteorite",
                "Beehive",
                "Barnacle",
                "giant_brain",
                "giant_brain_frac"
            };

        private static bool _reflectionProbed;
        private static MethodInfo? _minimapGetSpriteMethod;
        private static FieldInfo? _pickablePickedField;
        private static FieldInfo? _locationHasInteriorField;

        private static string[] _extraLocationFilters = Array.Empty<string>();
        private static string[] _extraResourcePrefixes = Array.Empty<string>();

        public static void ConfigureExtraFilters(string? extraLocationsCsv, string? extraResourcePrefixesCsv)
        {
            _extraLocationFilters = ParseFilterList(extraLocationsCsv);
            _extraResourcePrefixes = ParseFilterList(extraResourcePrefixesCsv);
        }

        private static string[] ParseFilterList(string? csv)
        {
            if (string.IsNullOrWhiteSpace(csv))
            {
                return Array.Empty<string>();
            }

            string[] raw = csv!.Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
            var cleaned = new List<string>(raw.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                string token = LocateConfig.NormalizeKey(raw[i]);
                if (!string.IsNullOrEmpty(token))
                {
                    cleaned.Add(token);
                }
            }

            return cleaned.ToArray();
        }

        private static bool MatchesAnyPrefix(string value, string[] prefixes)
        {
            for (int i = 0; i < prefixes.Length; i++)
            {
                if (value.StartsWith(prefixes[i], StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        public static bool IsTrackedDestructiblePrefab(string rawPrefabName)
        {
            string key = LocateConfig.NormalizeKey(rawPrefabName);
            if (string.IsNullOrEmpty(key))
            {
                return false;
            }

            return TrackedDestructiblePrefabs.Contains(key) ||
                   key.StartsWith("MineRock_", StringComparison.OrdinalIgnoreCase) ||
                   MatchesAnyPrefix(key, _extraResourcePrefixes);
        }

        public static bool IsPickableAlreadyPicked(Pickable pickable)
        {
            EnsureReflectionProbed();
            if (_pickablePickedField != null && _pickablePickedField.GetValue(pickable) is bool picked)
            {
                return picked;
            }

            return false;
        }

        public static bool TryClassifyLocation(Location loc, out LocateCandidate candidate)
        {
            candidate = default;
            if (loc == null)
            {
                return false;
            }

            string rawPrefab = LocateConfig.NormalizeKey(Utils.GetPrefabName(loc.gameObject));
            if (string.IsNullOrEmpty(rawPrefab))
            {
                return false;
            }

            // Skip generic start temple / empty spawner helpers that clutter the map.
            if (rawPrefab.Equals("StartTemple", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            Vector3 pos = loc.transform.position;
            string pinKey = $"loc:{MakeCoordKey(pos)}:{rawPrefab}";

            if (ExactRules.TryGetValue(rawPrefab, out KnownRule rule))
            {
                candidate = new LocateCandidate(
                    pinKey: pinKey,
                    typeKey: rule.CanonicalKey,
                    displayName: rule.DisplayName,
                    category: rule.Category,
                    position: pos,
                    iconItemPrefab: rule.IconItemPrefab,
                    fallbackPinType: rule.FallbackPinType,
                    directSprite: null,
                    isLargeTarget: rule.IsLargeTarget);
                return true;
            }

            // Heuristic fallback for vanilla variants & modded Locations
            EnsureReflectionProbed();
            bool hasInterior = _locationHasInteriorField != null &&
                               _locationHasInteriorField.GetValue(loc) is bool hi && hi;

            if (hasInterior ||
                ContainsAny(rawPrefab, "Crypt", "Cave", "Dungeon", "Mine", "Tomb", "Cavern", "Hole"))
            {
                string key = CleanLocationKey(rawPrefab);
                candidate = new LocateCandidate(
                    pinKey, key, SplitPascalCase(key), LocateCategory.Dungeon, pos,
                    null, Minimap.PinType.Icon4, null, isLargeTarget: true);
                return true;
            }

            if (ContainsAny(rawPrefab, "GoblinCamp", "WoodVillage", "Draugr", "Ruin", "Tower", "Fort", "Keep", "Farm", "House", "Shack", "Dvergr"))
            {
                string key = CleanLocationKey(rawPrefab);
                candidate = new LocateCandidate(
                    pinKey, key, SplitPascalCase(key), LocateCategory.RuinOrCamp, pos,
                    null, Minimap.PinType.Icon1, null, isLargeTarget: true);
                return true;
            }

            if (ContainsAny(rawPrefab, "StoneCircle", "Runestone", "Dolmen", "Grave", "ShipSetting", "Altar", "Stonehenge"))
            {
                string key = CleanLocationKey(rawPrefab);
                candidate = new LocateCandidate(
                    pinKey, key, SplitPascalCase(key), LocateCategory.StoneOrAltar, pos,
                    null, Minimap.PinType.Icon3, null, isLargeTarget: true);
                return true;
            }

            if (ContainsAny(rawPrefab, "Well", "Bridge", "Dock", "Camp", "SwampHut", "ShipWreck"))
            {
                string key = CleanLocationKey(rawPrefab);
                candidate = new LocateCandidate(
                    pinKey, key, SplitPascalCase(key), LocateCategory.Landmark, pos,
                    null, Minimap.PinType.Icon1, null, isLargeTarget: true);
                return true;
            }

            if (MatchesAnyPrefix(rawPrefab, _extraLocationFilters))
            {
                string key = CleanLocationKey(rawPrefab);
                LocateCategory cat = hasInterior ? LocateCategory.Dungeon : LocateCategory.Landmark;
                Minimap.PinType pinType = hasInterior ? Minimap.PinType.Icon4 : Minimap.PinType.Icon1;
                candidate = new LocateCandidate(
                    pinKey, key, SplitPascalCase(key), cat, pos,
                    null, pinType, null, isLargeTarget: true);
                return true;
            }

            return false;
        }

        public static bool TryClassifyResourceObject(GameObject go, out LocateCandidate candidate)
        {
            candidate = default;
            if (go == null)
            {
                return false;
            }

            // Never pin player-placed structures/beehives.
            Piece? piece = go.GetComponent<Piece>();
            if (piece != null && piece.IsPlacedByPlayer())
            {
                return false;
            }

            string rawPrefab = LocateConfig.NormalizeKey(Utils.GetPrefabName(go));
            if (string.IsNullOrEmpty(rawPrefab))
            {
                return false;
            }

            Vector3 pos = go.transform.position;
            string pinKey = $"res:{go.GetInstanceID()}";

            if (ExactRules.TryGetValue(rawPrefab, out KnownRule rule))
            {
                string? sharedMatName = ResolveSharedItemName(rule.IconItemPrefab);
                candidate = new LocateCandidate(
                    pinKey: pinKey,
                    typeKey: rule.CanonicalKey,
                    displayName: rule.DisplayName,
                    category: rule.Category,
                    position: pos,
                    iconItemPrefab: rule.IconItemPrefab,
                    fallbackPinType: rule.FallbackPinType,
                    directSprite: null,
                    isLargeTarget: rule.IsLargeTarget,
                    knownMaterialSharedName: sharedMatName);
                return true;
            }

            // Pickables (berries, mushrooms, thistle, cloudberries, seeds, flint, dragon eggs, modded forage)
            Pickable? pickable = go.GetComponent<Pickable>();
            if (pickable != null)
            {
                if (IsPickableAlreadyPicked(pickable) || pickable.m_itemPrefab == null)
                {
                    return false;
                }

                ItemDrop? itemDrop = pickable.m_itemPrefab.GetComponent<ItemDrop>();
                ItemDrop.ItemData.SharedData? shared = itemDrop?.m_itemData?.m_shared;
                string itemPrefabKey = LocateConfig.NormalizeKey(Utils.GetPrefabName(pickable.m_itemPrefab));
                if (string.IsNullOrEmpty(itemPrefabKey))
                {
                    return false;
                }

                // Skip ultra-common clutter (branches/stones on the ground) unless desired later.
                if (itemPrefabKey.Equals("Wood", StringComparison.OrdinalIgnoreCase) ||
                    itemPrefabKey.Equals("Stone", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                string displayName = LocalizeText(shared?.m_name, SplitPascalCase(itemPrefabKey));
                Sprite? sprite = (shared?.m_icons != null && shared.m_icons.Length > 0) ? shared.m_icons[0] : null;

                candidate = new LocateCandidate(
                    pinKey: pinKey,
                    typeKey: "Pickable_" + itemPrefabKey,
                    displayName: displayName,
                    category: LocateCategory.Resource,
                    position: pos,
                    iconItemPrefab: itemPrefabKey,
                    fallbackPinType: Minimap.PinType.Icon3,
                    directSprite: sprite,
                    isLargeTarget: false,
                    knownMaterialSharedName: shared?.m_name);
                return true;
            }

            // Fallback for custom/modded MineRock or MineRock5 prefabs
            Hoverable? hover = go.GetComponent<Hoverable>();
            string hoverName = hover != null
                ? LocalizeText(hover.GetHoverName(), SplitPascalCase(rawPrefab))
                : SplitPascalCase(rawPrefab);

            bool explicitlyOptedIn = MatchesAnyPrefix(rawPrefab, _extraResourcePrefixes);
            if (!string.IsNullOrWhiteSpace(hoverName))
            {
                // Skip generic plain boulders ("Rock") unless explicitly opted in via ExtraResourcePrefixes.
                if (!explicitlyOptedIn &&
                    (hoverName.Equals("Rock", StringComparison.OrdinalIgnoreCase) ||
                     rawPrefab.IndexOf("Seagull", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     rawPrefab.IndexOf("Seagal", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    return false;
                }

                candidate = new LocateCandidate(
                    pinKey: pinKey,
                    typeKey: rawPrefab,
                    displayName: hoverName,
                    category: LocateCategory.Resource,
                    position: pos,
                    iconItemPrefab: null,
                    fallbackPinType: Minimap.PinType.Icon3,
                    directSprite: null,
                    isLargeTarget: false);
                return true;
            }

            return false;
        }

        public static bool TryClassifyRuneStone(RuneStone runeStone, out LocateCandidate candidate)
        {
            candidate = default;
            if (runeStone == null)
            {
                return false;
            }

            Vector3 pos = runeStone.transform.position;
            bool isVegvisir = !string.IsNullOrEmpty(runeStone.m_locationName);
            string typeKey = isVegvisir ? "Vegvisir" : "Runestone";
            string displayName = isVegvisir ? "Vegvisir" : "Runestone";

            candidate = new LocateCandidate(
                pinKey: $"stone:{runeStone.GetInstanceID()}",
                typeKey: typeKey,
                displayName: displayName,
                category: LocateCategory.StoneOrAltar,
                position: pos,
                iconItemPrefab: null,
                fallbackPinType: Minimap.PinType.Icon3,
                directSprite: null,
                isLargeTarget: false);
            return true;
        }

        public static Sprite ResolvePinSprite(
            Minimap? minimap,
            Sprite? directSprite,
            string? iconItemPrefab,
            Minimap.PinType fallbackPinType)
        {
            if (directSprite != null)
            {
                return directSprite;
            }

            if (!string.IsNullOrEmpty(iconItemPrefab))
            {
                Sprite? itemIcon = NativeIconResolver.TryGetItemIcon(iconItemPrefab);
                if (itemIcon != null)
                {
                    return itemIcon;
                }
            }

            EnsureReflectionProbed();
            if (minimap != null && _minimapGetSpriteMethod != null)
            {
                try
                {
                    if (_minimapGetSpriteMethod.Invoke(minimap, new object[] { fallbackPinType }) is Sprite nativePinSprite &&
                        nativePinSprite != null)
                    {
                        return nativePinSprite;
                    }
                }
                catch
                {
                    // Fall through to generic circle fallback.
                }
            }

            return PinIconFallback.GetOrCreateCircle();
        }

        public static string? ResolveSharedItemName(string? itemPrefabName)
        {
            if (string.IsNullOrEmpty(itemPrefabName) || ObjectDB.instance == null)
            {
                return null;
            }

            GameObject? prefab = ObjectDB.instance.GetItemPrefab(itemPrefabName);
            return prefab != null ? prefab.GetComponent<ItemDrop>()?.m_itemData?.m_shared?.m_name : null;
        }

        public static string LocalizeText(string? raw, string fallback)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return fallback;
            }

            string text = raw!.Trim();
            if (Localization.instance != null)
            {
                text = Localization.instance.Localize(text).Trim();
            }

            return string.IsNullOrWhiteSpace(text) ? fallback : text;
        }

        private static string MakeCoordKey(Vector3 pos)
        {
            int gx = Mathf.RoundToInt(pos.x / 4f);
            int gz = Mathf.RoundToInt(pos.z / 4f);
            return $"{gx}_{gz}";
        }

        private static string CleanLocationKey(string raw)
        {
            // Strip trailing variant digits (e.g., WoodFarm1 -> WoodFarm) so variants share one menu toggle.
            int end = raw.Length;
            while (end > 1 && char.IsDigit(raw[end - 1]))
            {
                end--;
            }

            return raw.Substring(0, end).TrimEnd('_');
        }

        private static string SplitPascalCase(string input)
        {
            if (string.IsNullOrWhiteSpace(input))
            {
                return input;
            }

            string clean = input.Replace('_', ' ').Trim();
            var chars = new List<char>(clean.Length + 8);
            for (int i = 0; i < clean.Length; i++)
            {
                char c = clean[i];
                if (i > 0 && char.IsUpper(c) && char.IsLower(clean[i - 1]))
                {
                    chars.Add(' ');
                }
                chars.Add(c);
            }

            return new string(chars.ToArray());
        }

        private static bool ContainsAny(string haystack, params string[] needles)
        {
            for (int i = 0; i < needles.Length; i++)
            {
                if (haystack.IndexOf(needles[i], StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        private static void EnsureReflectionProbed()
        {
            if (_reflectionProbed)
            {
                return;
            }

            _reflectionProbed = true;
            _minimapGetSpriteMethod = AccessTools.Method(typeof(Minimap), "GetSprite", new[] { typeof(Minimap.PinType) });
            _pickablePickedField = AccessTools.Field(typeof(Pickable), "m_picked");
            _locationHasInteriorField = AccessTools.Field(typeof(Location), "m_hasInterior");
        }
    }
}
