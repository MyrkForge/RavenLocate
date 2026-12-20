using System;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using ValheimModShared;

namespace RavenLocate.Config
{
    /// <summary>
    /// All BepInEx configuration entries for RavenLocate (myrkforge.ravenlocate.cfg)
    /// plus lightweight per-POI/resource selection persistence under BepInEx/config/RavenLocate/.
    /// </summary>
    public sealed class LocateConfig
    {
        // [General]
        public ConfigEntry<bool> Enabled { get; }
        public ConfigEntry<bool> DebugLogging { get; }
        public ConfigEntry<bool> WriteDebugLogFile { get; }

        // [Locate]
        public ConfigEntry<bool> OnlyShowInExploredArea { get; }
        public ConfigEntry<float> ScanRangeMeters { get; }
        public ConfigEntry<float> ScanIntervalSeconds { get; }
        public ConfigEntry<bool> RequirePreviousDiscovery { get; }
        public ConfigEntry<bool> ShowVisitedDungeons { get; }
        public ConfigEntry<bool> ShowPinNames { get; }
        public ConfigEntry<bool> DefaultTrackNewItems { get; }
        public ConfigEntry<string> DiscoveryScope { get; }
        public ConfigEntry<string> ExtraLocationPrefabs { get; }
        public ConfigEntry<string> ExtraResourcePrefixes { get; }
        public ConfigEntry<bool> TrackSeagullsByDefault { get; }

        // [Categories]
        public ConfigEntry<bool> ShowDungeons { get; }
        public ConfigEntry<bool> ShowResources { get; }
        public ConfigEntry<bool> ShowRuinsAndCamps { get; }
        public ConfigEntry<bool> ShowStonesAndAltars { get; }
        public ConfigEntry<bool> ShowLandmarks { get; }

        // [Visibility]
        public ConfigEntry<bool> VisibilityAffectsRange { get; }
        public ConfigEntry<bool> WeatherAffectsRange { get; }
        public ConfigEntry<float> DarkRangeFactor { get; }
        public ConfigEntry<float> MistRangeMeters { get; }
        public ConfigEntry<float> MinVisibilityRangeMeters { get; }
        public ConfigEntry<float> LandmarkEnvironmentWeight { get; }

        private DiagnosticLogger? _logger;
        private readonly Dictionary<string, bool> _selections =
            new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        private bool _selectionsLoaded;

        public LocateConfig(ConfigFile config)
        {
            // [General]
            Enabled = config.Bind(
                "General",
                "Enabled",
                true,
                "Master toggle for RavenLocate.");

            DebugLogging = config.Bind(
                "General",
                "DebugLogging",
                false,
                "Emit verbose diagnostic events to the BepInEx log.");

            WriteDebugLogFile = config.Bind(
                "General",
                "WriteDebugLogFile",
                false,
                "Mirror RavenLocate log lines to BepInEx/config/RavenLocate/ravenlocate-debug.log.");

            // [Locate]
            OnlyShowInExploredArea = config.Bind(
                "Locate",
                "OnlyShowInExploredArea",
                true,
                "Never show temporary pins inside unexplored fog-of-war.");

            ScanRangeMeters = config.Bind(
                "Locate",
                "ScanRangeMeters",
                50f,
                new ConfigDescription(
                    "Base horizontal walking detection range in meters before visibility/fog scaling.",
                    new AcceptableValueRange<float>(15f, 150f)));

            ScanIntervalSeconds = config.Bind(
                "Locate",
                "ScanIntervalSeconds",
                2.0f,
                new ConfigDescription(
                    "How often (in seconds) RavenLocate scans nearby POIs/resources and updates temporary pins.",
                    new AcceptableValueRange<float>(0.5f, 30.0f)));

            RequirePreviousDiscovery = config.Bind(
                "Locate",
                "RequirePreviousDiscovery",
                true,
                "When enabled, resources and POI types only show up after you have touched or discovered them at least once.");

            ShowVisitedDungeons = config.Bind(
                "Locate",
                "ShowVisitedDungeons",
                true,
                "Show a visited/entered indicator on temporary dungeon pins once you have stepped inside that dungeon (no auto-clear timer).");

            ShowPinNames = config.Bind(
                "Locate",
                "ShowPinNames",
                true,
                "Display POI/resource labels next to temporary map pins.");

            DefaultTrackNewItems = config.Bind(
                "Locate",
                "DefaultTrackNewItems",
                true,
                "Automatically enable tracking for newly discovered POI and resource types.");

            DiscoveryScope = config.Bind(
                "Locate",
                "DiscoveryScope",
                "PerCharacter",
                new ConfigDescription(
                    "Save discovered POI/resource unlocks per character ('PerCharacter') or shared across all characters ('Global').",
                    new AcceptableValueList<string>("PerCharacter", "Global")));

            ExtraLocationPrefabs = config.Bind(
                "Locate",
                "ExtraLocationPrefabs",
                string.Empty,
                "Comma-separated list of modded Location prefab names or prefixes to opt in without code edits.");

            ExtraResourcePrefixes = config.Bind(
                "Locate",
                "ExtraResourcePrefixes",
                string.Empty,
                "Comma-separated list of modded resource prefab prefixes (MineRock/MineRock5/Destructible/Pickable) to opt in.");

            ExtraLocationPrefabs.SettingChanged += (_, _) => SyncClassifierFilters();
            ExtraResourcePrefixes.SettingChanged += (_, _) => SyncClassifierFilters();
            SyncClassifierFilters();

            TrackSeagullsByDefault = config.Bind(
                "Locate",
                "TrackSeagullsByDefault",
                false,
                "Keep seagulls off by default so RavenLocate does not overlap with RavenRadar. When enabled, seagulls can still be toggled in the menu.");

            // [Categories]
            ShowDungeons = config.Bind(
                "Categories",
                "ShowDungeons",
                true,
                "Show temporary pins for nearby Dungeons (Burial Chambers, Troll Caves, Sunken Crypts, Frost Caves, Infested Mines, etc.).");

            ShowResources = config.Bind(
                "Categories",
                "ShowResources",
                true,
                "Show temporary pins for nearby discovered Resources & Nodes.");

            ShowRuinsAndCamps = config.Bind(
                "Categories",
                "ShowRuinsAndCamps",
                true,
                "Show temporary pins for nearby Ruins & Camps.");

            ShowStonesAndAltars = config.Bind(
                "Categories",
                "ShowStonesAndAltars",
                true,
                "Show temporary pins for nearby Runestones, Vegvisirs & Altars.");

            ShowLandmarks = config.Bind(
                "Categories",
                "ShowLandmarks",
                true,
                "Show temporary pins for other nearby Landmarks & POIs.");

            // [Visibility]
            VisibilityAffectsRange = config.Bind(
                "Visibility",
                "VisibilityAffectsRange",
                true,
                "Reduce effective detection range in darkness, weather fog, and Mistlands mist.");

            WeatherAffectsRange = config.Bind(
                "Visibility",
                "WeatherAffectsRange",
                true,
                "Apply atmospheric fog and Mistlands mist caps to detection range.");

            DarkRangeFactor = config.Bind(
                "Visibility",
                "DarkRangeFactor",
                0.4f,
                new ConfigDescription(
                    "Multiplier applied to base range in complete darkness (0.1 - 1.0).",
                    new AcceptableValueRange<float>(0.1f, 1.0f)));

            MistRangeMeters = config.Bind(
                "Visibility",
                "MistRangeMeters",
                30f,
                new ConfigDescription(
                    "Maximum range in meters through uncleared Mistlands mist.",
                    new AcceptableValueRange<float>(5f, 150f)));

            MinVisibilityRangeMeters = config.Bind(
                "Visibility",
                "MinVisibilityRangeMeters",
                12f,
                new ConfigDescription(
                    "Minimum detection range floor in meters even in pitch darkness or thick fog.",
                    new AcceptableValueRange<float>(0f, 60f)));

            LandmarkEnvironmentWeight = config.Bind(
                "Visibility",
                "LandmarkEnvironmentWeight",
                0.5f,
                new ConfigDescription(
                    "Environment penalty weight for large landmarks/dungeons (0.5 = half penalty, 1.0 = full penalty).",
                    new AcceptableValueRange<float>(0.0f, 1.0f)));
        }

        public void SyncClassifierFilters()
        {
            RavenLocate.Tracking.LocateClassifier.ConfigureExtraFilters(
                ExtraLocationPrefabs.Value,
                ExtraResourcePrefixes.Value);
        }

        public void AttachLogger(DiagnosticLogger logger)
        {
            _logger = logger;
        }

        public VisibilitySettings BuildVisibilitySettings()
        {
            return new VisibilitySettings(
                enabled: VisibilityAffectsRange.Value,
                weatherAffectsRange: WeatherAffectsRange.Value,
                baseRangeMeters: ScanRangeMeters.Value,
                darkRangeFactor: DarkRangeFactor.Value,
                mistRangeMeters: MistRangeMeters.Value,
                minRangeMeters: MinVisibilityRangeMeters.Value);
        }

        public bool IsItemSelected(string key)
        {
            EnsureSelectionsLoaded();
            if (_selections.TryGetValue(key, out bool enabled))
            {
                return enabled;
            }

            if (string.Equals(key, "Seagal", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(key, "Seagull", StringComparison.OrdinalIgnoreCase))
            {
                return TrackSeagullsByDefault.Value;
            }

            return DefaultTrackNewItems.Value;
        }

        public void SetItemSelected(string key, bool selected, bool saveImmediately = true)
        {
            EnsureSelectionsLoaded();
            _selections[key] = selected;
            if (saveImmediately)
            {
                SaveSelections();
            }
        }

        public void EnsureSelectionRecorded(string key)
        {
            EnsureSelectionsLoaded();
            if (string.IsNullOrEmpty(key) || _selections.ContainsKey(key))
            {
                return;
            }

            _selections[key] = DefaultTrackNewItems.Value;
            SaveSelections();
        }

        public void EnsureSelectionsRecorded(IEnumerable<string> keys)
        {
            EnsureSelectionsLoaded();
            bool added = false;
            bool def = DefaultTrackNewItems.Value;
            foreach (string key in keys)
            {
                if (string.IsNullOrEmpty(key) || _selections.ContainsKey(key))
                {
                    continue;
                }

                _selections[key] = def;
                added = true;
            }

            if (added)
            {
                SaveSelections();
            }
        }

        public void SetBatchSelections(IEnumerable<string> keys, bool selected)
        {
            EnsureSelectionsLoaded();
            foreach (string key in keys)
            {
                if (!string.IsNullOrEmpty(key))
                {
                    _selections[key] = selected;
                }
            }

            SaveSelections();
        }

        public static string NormalizeKey(string rawName)
        {
            if (string.IsNullOrWhiteSpace(rawName))
            {
                return string.Empty;
            }

            string trimmed = rawName.Trim();
            int cloneIdx = trimmed.IndexOf("(Clone)", StringComparison.OrdinalIgnoreCase);
            if (cloneIdx >= 0)
            {
                trimmed = trimmed.Substring(0, cloneIdx).Trim();
            }

            return trimmed;
        }

        private void EnsureSelectionsLoaded()
        {
            if (_selectionsLoaded)
            {
                return;
            }

            _selectionsLoaded = true;
            string path = GetSelectionsPath();
            if (!FileConfigIO.TryReadAllText(path, out string json, out string? error))
            {
                if (!string.IsNullOrEmpty(error))
                {
                    _logger?.Warn($"[Config] Failed reading selections '{path}': {error}");
                }
                return;
            }

            if (FileConfigIO.ParseJson(json) is Dictionary<string, object?> root)
            {
                foreach (KeyValuePair<string, object?> kvp in root)
                {
                    if (kvp.Value is bool b)
                    {
                        _selections[kvp.Key] = b;
                    }
                }
            }
        }

        private void SaveSelections()
        {
            var payload = new Dictionary<string, object?>(_selections.Count, StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, bool> kvp in _selections)
            {
                payload[kvp.Key] = kvp.Value;
            }

            string path = GetSelectionsPath();
            if (!FileConfigIO.TryWriteAllTextAtomic(path, FileConfigIO.ToPrettyJson(payload), out string? error))
            {
                _logger?.Warn($"[Config] Failed writing selections '{path}': {error}");
            }
        }

        private static string GetSelectionsPath()
        {
            return Path.Combine(Paths.ConfigPath, Plugin.PluginName, "tracked_items.json");
        }
    }
}
