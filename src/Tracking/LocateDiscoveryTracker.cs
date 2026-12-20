using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BepInEx;
using HarmonyLib;
using RavenLocate.Config;
using UnityEngine;
using ValheimModShared;

namespace RavenLocate.Tracking
{
    /// <summary>
    /// Tracks which resource and POI types the player has personally touched/discovered
    /// (mining, picking, interacting, entering dungeons, or walking right up to a ruin/landmark),
    /// and caches discovered catalog entries for the MyrkForge menu.
    /// </summary>
    public sealed class LocateDiscoveryTracker : IDisposable
    {
        private static LocateDiscoveryTracker? _active;

        private readonly LocateConfig _config;
        private readonly DiagnosticLogger _logger;
        private readonly HashSet<string> _discoveredKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, LocateCatalogEntry> _catalog =
            new Dictionary<string, LocateCatalogEntry>(StringComparer.OrdinalIgnoreCase);

        // Live registry of tracked resource Destructibles (Tin, Obsidian, Wild Beehives, etc.)
        // so we never call FindObjectsByType<Destructible>() across thousands of trees.
        private readonly List<Destructible> _trackedDestructibles = new List<Destructible>(32);

        private string? _loadedScopeId;
        private bool _catalogLoaded;
        private bool _discoveriesDirty;
        private bool _catalogDirty;
        private float _nextFlushTime;
        private bool _disposed;

        public event Action? DiscoveryAdded;

        public LocateDiscoveryTracker(LocateConfig config, DiagnosticLogger logger)
        {
            _config = config;
            _logger = logger;
            _active = this;

            _config.DiscoveryScope.SettingChanged += OnScopeChanged;
            GetCatalogEntries();
        }

        public IReadOnlyList<Destructible> GetTrackedDestructibles()
        {
            for (int i = _trackedDestructibles.Count - 1; i >= 0; i--)
            {
                if (_trackedDestructibles[i] == null)
                {
                    _trackedDestructibles.RemoveAt(i);
                }
            }

            return _trackedDestructibles;
        }

        public IReadOnlyCollection<string> GetDiscoveredKeys()
        {
            EnsureLoadedForCurrentPlayer();
            return _discoveredKeys;
        }

        public IReadOnlyCollection<LocateCatalogEntry> GetCatalogEntries()
        {
            EnsureCatalogLoaded();
            return _catalog.Values;
        }

        public void EnsureCatalogEntriesForDiscovered()
        {
            EnsureCatalogLoaded();
            EnsureLoadedForCurrentPlayer();

            bool added = false;
            foreach (string key in _discoveredKeys)
            {
                if (string.IsNullOrWhiteSpace(key) || _catalog.ContainsKey(key))
                {
                    continue;
                }

                string iconItem = key.StartsWith("Pickable_", StringComparison.OrdinalIgnoreCase)
                    ? key.Substring("Pickable_".Length)
                    : string.Empty;

                LocateCategory cat = key.IndexOf("Cave", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                     key.IndexOf("Crypt", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                     key.IndexOf("Chamber", StringComparison.OrdinalIgnoreCase) >= 0
                    ? LocateCategory.Dungeon
                    : (key.Equals("Dolmen", StringComparison.OrdinalIgnoreCase)
                        ? LocateCategory.StoneOrAltar
                        : LocateCategory.Resource);

                string display = key.StartsWith("Pickable_", StringComparison.OrdinalIgnoreCase)
                    ? SplitKey(iconItem)
                    : SplitKey(key);

                _catalog[key] = new LocateCatalogEntry(
                    key,
                    display,
                    cat,
                    Heightmap.Biome.None,
                    string.IsNullOrEmpty(iconItem) ? null : iconItem,
                    Minimap.PinType.Icon3);
                added = true;
            }

            if (added)
            {
                MarkCatalogDirty();
            }
        }

        private static string SplitKey(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return raw;
            var chars = new List<char>(raw.Length + 6);
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (i > 0 && char.IsUpper(c) && char.IsLower(raw[i - 1]))
                {
                    chars.Add(' ');
                }
                chars.Add(c);
            }
            return new string(chars.ToArray());
        }

        public bool HasDiscovered(string typeKey, Player? localPlayer = null, string? knownMaterialSharedName = null)
        {
            EnsureLoadedForCurrentPlayer();
            if (_discoveredKeys.Contains(typeKey))
            {
                return true;
            }

            // If the player has already picked up the item/ore before installing RavenLocate, unlock it cleanly.
            if (localPlayer != null &&
                !string.IsNullOrEmpty(knownMaterialSharedName) &&
                localPlayer.IsKnownMaterial(knownMaterialSharedName))
            {
                RecordDiscoveryKey(typeKey, "KnownMaterial");
                return true;
            }

            return false;
        }

        public void RegisterAndDiscover(LocateCandidate candidate, string reason)
        {
            EnsureCatalogLoaded();
            EnsureLoadedForCurrentPlayer();

            Heightmap.Biome biome = WorldGenerator.instance != null
                ? WorldGenerator.instance.GetBiome(candidate.Position.x, candidate.Position.z)
                : Heightmap.Biome.None;

            ObserveCatalogEntry(candidate, biome);
            RecordDiscoveryKey(candidate.TypeKey, reason);
        }

        public void ObserveCatalogEntry(LocateCandidate candidate, Heightmap.Biome biome)
        {
            EnsureCatalogLoaded();
            if (string.IsNullOrEmpty(candidate.TypeKey))
            {
                return;
            }

            if (_catalog.TryGetValue(candidate.TypeKey, out LocateCatalogEntry? existing))
            {
                bool changed = false;
                if (existing.PrimaryBiome == Heightmap.Biome.None && biome != Heightmap.Biome.None)
                {
                    existing.PrimaryBiome = biome;
                    changed = true;
                }
                if (string.IsNullOrEmpty(existing.IconItemPrefab) && !string.IsNullOrEmpty(candidate.IconItemPrefab))
                {
                    existing.IconItemPrefab = candidate.IconItemPrefab;
                    changed = true;
                }
                if (changed)
                {
                    MarkCatalogDirty();
                }
                return;
            }

            _catalog[candidate.TypeKey] = new LocateCatalogEntry(
                candidate.TypeKey,
                candidate.DisplayName,
                candidate.Category,
                biome,
                candidate.IconItemPrefab,
                candidate.FallbackPinType);

            MarkCatalogDirty();
        }

        public void RecordDiscoveryKey(string typeKey, string reason)
        {
            EnsureLoadedForCurrentPlayer();
            if (string.IsNullOrEmpty(typeKey) || !_discoveredKeys.Add(typeKey))
            {
                return;
            }

            _config.EnsureSelectionRecorded(typeKey);
            _discoveriesDirty = true;
            _nextFlushTime = Time.unscaledTime + 3.0f;

            _logger.Debug($"[Discovery] Unlocked '{typeKey}' ({reason}). Total={_discoveredKeys.Count}");
            DiscoveryAdded?.Invoke();
        }

        public void TickFlush()
        {
            if ((!_discoveriesDirty && !_catalogDirty) || Time.unscaledTime < _nextFlushTime)
            {
                return;
            }

            SaveAllNow();
        }

        public void SaveAllNow()
        {
            if (_discoveriesDirty && !string.IsNullOrEmpty(_loadedScopeId))
            {
                _discoveriesDirty = false;
                var list = new List<object?>(_discoveredKeys.Count);
                foreach (string key in _discoveredKeys)
                {
                    list.Add(key);
                }
                list.Sort((a, b) => string.CompareOrdinal(a as string, b as string));

                var root = new Dictionary<string, object?>
                {
                    ["scope"] = _loadedScopeId,
                    ["discovered"] = list
                };

                string path = GetDiscoveryFilePath(_loadedScopeId!);
                if (!FileConfigIO.TryWriteAllTextAtomic(path, FileConfigIO.ToPrettyJson(root), out string? error))
                {
                    _logger.Warn($"[Discovery] Failed writing '{path}': {error}");
                }
            }

            if (_catalogDirty)
            {
                _catalogDirty = false;
                var items = new Dictionary<string, object?>(_catalog.Count, StringComparer.OrdinalIgnoreCase);
                foreach (KeyValuePair<string, LocateCatalogEntry> kvp in _catalog)
                {
                    LocateCatalogEntry e = kvp.Value;
                    items[kvp.Key] = new Dictionary<string, object?>
                    {
                        ["name"] = e.DisplayName,
                        ["category"] = (int)e.Category,
                        ["biome"] = (int)e.PrimaryBiome,
                        ["iconItem"] = e.IconItemPrefab ?? string.Empty,
                        ["pinType"] = (int)e.FallbackPinType
                    };
                }

                string path = GetCatalogFilePath();
                if (!FileConfigIO.TryWriteAllTextAtomic(path, FileConfigIO.ToPrettyJson(items), out string? error))
                {
                    _logger.Warn($"[Catalog] Failed writing '{path}': {error}");
                }
            }
        }

        /// <summary>
        /// Safely applies touch-to-unlock and Destructible tracking patches without crashing Awake
        /// if a game update ever renames a target method.
        /// </summary>
        public static void ApplySafePatches(Harmony harmony, DiagnosticLogger logger)
        {
            TryPatch(harmony, logger, typeof(Destructible), "Awake", postfix: nameof(DestructibleAwakePostfix));
            TryPatch(harmony, logger, typeof(Destructible), "Damage", postfix: nameof(DestructibleDamagePostfix));
            TryPatch(harmony, logger, typeof(MineRock), "Damage", postfix: nameof(MineRockDamagePostfix));
            TryPatch(harmony, logger, typeof(MineRock5), "Damage", postfix: nameof(MineRock5DamagePostfix));
            TryPatch(harmony, logger, typeof(Pickable), "Interact", postfix: nameof(PickableInteractPostfix));
            TryPatch(harmony, logger, typeof(RuneStone), "Interact", postfix: nameof(RuneStoneInteractPostfix));
            TryPatch(harmony, logger, typeof(OfferingBowl), "Interact", postfix: nameof(OfferingBowlInteractPostfix));
        }

        private static void TryPatch(
            Harmony harmony,
            DiagnosticLogger logger,
            Type targetType,
            string methodName,
            string? postfix = null)
        {
            MethodInfo? original = AccessTools.Method(targetType, methodName);
            if (original == null)
            {
                logger.Warn($"[Harmony] Skipped missing target {targetType.Name}.{methodName}");
                return;
            }

            try
            {
                HarmonyMethod? post = postfix != null
                    ? new HarmonyMethod(typeof(LocateDiscoveryTracker), postfix)
                    : null;
                harmony.Patch(original, postfix: post);
            }
            catch (Exception ex)
            {
                logger.Warn($"[Harmony] Failed patching {targetType.Name}.{methodName}: {ex.Message}");
            }
        }

        private static void DestructibleAwakePostfix(Destructible __instance)
        {
            LocateDiscoveryTracker? tracker = _active;
            if (tracker == null || __instance == null)
            {
                return;
            }

            if (LocateClassifier.IsTrackedDestructiblePrefab(Utils.GetPrefabName(__instance.gameObject)))
            {
                tracker._trackedDestructibles.Add(__instance);
            }
        }

        private static void DestructibleDamagePostfix(Destructible __instance, HitData hit)
        {
            HandleResourceHit(__instance != null ? __instance.gameObject : null, hit, "DamagedResource");
        }

        private static void MineRockDamagePostfix(MineRock __instance, HitData hit)
        {
            HandleResourceHit(__instance != null ? __instance.gameObject : null, hit, "MinedMineRock");
        }

        private static void MineRock5DamagePostfix(MineRock5 __instance, HitData hit)
        {
            HandleResourceHit(__instance != null ? __instance.gameObject : null, hit, "MinedMineRock5");
        }

        private static void HandleResourceHit(GameObject? go, HitData? hit, string reason)
        {
            LocateDiscoveryTracker? tracker = _active;
            Player? localPlayer = Player.m_localPlayer;
            if (tracker == null || go == null || hit == null || localPlayer == null)
            {
                return;
            }

            Character? attacker = hit.GetAttacker();
            if (!ReferenceEquals(attacker, localPlayer))
            {
                return;
            }

            if (LocateClassifier.TryClassifyResourceObject(go, out LocateCandidate candidate))
            {
                tracker.RegisterAndDiscover(candidate, reason);
            }
        }

        private static void PickableInteractPostfix(Pickable __instance, Humanoid character)
        {
            LocateDiscoveryTracker? tracker = _active;
            Player? localPlayer = Player.m_localPlayer;
            if (tracker == null || __instance == null || !ReferenceEquals(character, localPlayer))
            {
                return;
            }

            if (LocateClassifier.TryClassifyResourceObject(__instance.gameObject, out LocateCandidate candidate))
            {
                tracker.RegisterAndDiscover(candidate, "PickedResource");
            }
        }

        private static void RuneStoneInteractPostfix(RuneStone __instance, Humanoid character)
        {
            LocateDiscoveryTracker? tracker = _active;
            Player? localPlayer = Player.m_localPlayer;
            if (tracker == null || __instance == null || !ReferenceEquals(character, localPlayer))
            {
                return;
            }

            if (LocateClassifier.TryClassifyRuneStone(__instance, out LocateCandidate candidate))
            {
                tracker.RegisterAndDiscover(candidate, "ReadRunestone");
            }
        }

        private static void OfferingBowlInteractPostfix(OfferingBowl __instance, Humanoid user)
        {
            LocateDiscoveryTracker? tracker = _active;
            Player? localPlayer = Player.m_localPlayer;
            if (tracker == null || __instance == null || !ReferenceEquals(user, localPlayer))
            {
                return;
            }

            Location? loc = __instance.GetComponentInParent<Location>();
            if (loc != null && LocateClassifier.TryClassifyLocation(loc, out LocateCandidate candidate))
            {
                tracker.RegisterAndDiscover(candidate, "TouchedAltar");
            }
        }

        private void OnScopeChanged(object? sender, EventArgs e)
        {
            SaveAllNow();
            _loadedScopeId = null;
            EnsureLoadedForCurrentPlayer();
        }

        private void EnsureLoadedForCurrentPlayer()
        {
            string scopeId = ResolveCurrentScopeId();
            if (string.Equals(_loadedScopeId, scopeId, StringComparison.Ordinal))
            {
                return;
            }

            SaveAllNow();
            _loadedScopeId = scopeId;
            _discoveredKeys.Clear();

            string path = GetDiscoveryFilePath(scopeId);
            if (!FileConfigIO.TryReadAllText(path, out string json, out string? error))
            {
                if (!string.IsNullOrEmpty(error))
                {
                    _logger.Warn($"[Discovery] Failed reading '{path}': {error}");
                }
                return;
            }

            if (FileConfigIO.ParseJson(json) is Dictionary<string, object?> root &&
                root.TryGetValue("discovered", out object? rawList) &&
                rawList is List<object?> list)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i] is string s && !string.IsNullOrWhiteSpace(s))
                    {
                        _discoveredKeys.Add(s.Trim());
                    }
                }
            }

            if (_discoveredKeys.Count > 0)
            {
                _config.EnsureSelectionsRecorded(_discoveredKeys);
            }

            _logger.Info($"[Discovery] Loaded {_discoveredKeys.Count} discovered POI/resource type(s) for '{scopeId}'.");
        }

        private void EnsureCatalogLoaded()
        {
            if (_catalogLoaded)
            {
                return;
            }

            _catalogLoaded = true;
            string path = GetCatalogFilePath();
            if (!FileConfigIO.TryReadAllText(path, out string json, out string? error))
            {
                if (!string.IsNullOrEmpty(error))
                {
                    _logger.Warn($"[Catalog] Failed reading '{path}': {error}");
                }
                return;
            }

            if (FileConfigIO.ParseJson(json) is not Dictionary<string, object?> root)
            {
                return;
            }

            foreach (KeyValuePair<string, object?> kvp in root)
            {
                if (kvp.Value is not Dictionary<string, object?> row) continue;
                string name = row.TryGetValue("name", out object? nObj) && nObj is string ns ? ns : kvp.Key;
                int catInt = row.TryGetValue("category", out object? cObj) && cObj is double cd ? (int)cd : 0;
                int biomeInt = row.TryGetValue("biome", out object? bObj) && bObj is double bd ? (int)bd : 0;
                string? iconItem = row.TryGetValue("iconItem", out object? iObj) && iObj is string isStr && !string.IsNullOrEmpty(isStr)
                    ? isStr : null;
                int pinInt = row.TryGetValue("pinType", out object? pObj) && pObj is double pd ? (int)pd : (int)Minimap.PinType.Icon3;

                _catalog[kvp.Key] = new LocateCatalogEntry(
                    kvp.Key,
                    name,
                    (LocateCategory)catInt,
                    (Heightmap.Biome)biomeInt,
                    iconItem,
                    (Minimap.PinType)pinInt);
            }
        }

        private void MarkCatalogDirty()
        {
            _catalogDirty = true;
            _nextFlushTime = Time.unscaledTime + 3.0f;
        }

        private string ResolveCurrentScopeId()
        {
            if (string.Equals(_config.DiscoveryScope.Value, "Global", StringComparison.OrdinalIgnoreCase))
            {
                return "global";
            }

            string? charName = Game.instance?.GetPlayerProfile()?.GetName();
            string safe = FileConfigIO.SanitizeFileName(charName, "default");
            return "char_" + safe;
        }

        private static string GetDiscoveryFilePath(string scopeId)
        {
            return Path.Combine(Paths.ConfigPath, Plugin.PluginName, $"discovered_{scopeId}.json");
        }

        private static string GetCatalogFilePath()
        {
            return Path.Combine(Paths.ConfigPath, Plugin.PluginName, "locate_catalog_cache.json");
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            SaveAllNow();
            _config.DiscoveryScope.SettingChanged -= OnScopeChanged;
            if (ReferenceEquals(_active, this))
            {
                _active = null;
            }

            _trackedDestructibles.Clear();
            _disposed = true;
        }
    }
}
