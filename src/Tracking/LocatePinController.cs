using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RavenLocate.Config;
using UnityEngine;
using ValheimModShared;

namespace RavenLocate.Tracking
{
    public sealed class LocatePinController : IDisposable
    {
        private const float DungeonTouchRadiusSq = 10f * 10f;
        private const float LocationTouchRadiusSq = 12f * 12f;
        private const float StoneTouchRadiusSq = 6f * 6f;
        private const int MissGraceScans = 2;
        private const float RangeHysteresisMeters = 4f;

        private static readonly Color VisitedDungeonTint = new Color(0.55f, 0.78f, 0.88f, 0.85f);

        private static bool _reflectionProbed;
        private static MethodInfo? _isExploredMethod;

        private readonly LocateConfig _config;
        private readonly LocateDiscoveryTracker _discovery;
        private readonly DungeonVisitTracker _dungeonVisits;
        private readonly DiagnosticLogger _logger;
        private readonly InPlacePinManager<string> _pinManager;
        private readonly VisibilitySnapshot _visibilitySnapshot = new VisibilitySnapshot();
        private int _lastLoggedPinCount = -1;

        private readonly List<LocateCandidate> _candidates = new List<LocateCandidate>(64);
        private readonly HashSet<string> _activeKeys = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _trackedMissCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly List<string> _missKeysBuffer = new List<string>(64);

        private float _nextScanTime;
        private bool _disposed;

        public LocatePinController(
            LocateConfig config,
            LocateDiscoveryTracker discovery,
            DungeonVisitTracker dungeonVisits,
            DiagnosticLogger logger)
        {
            _config = config;
            _discovery = discovery;
            _dungeonVisits = dungeonVisits;
            _logger = logger;
            _pinManager = new InPlacePinManager<string>(StringComparer.Ordinal, positionEpsilon: 0.25f);

            _dungeonVisits.DungeonEntered += OnDungeonEntered;
        }

        public void Tick()
        {
            if (_disposed)
            {
                return;
            }

            _discovery.TickFlush();

            if (!_config.Enabled.Value)
            {
                ClearAllPins();
                return;
            }

            Player? localPlayer = Player.m_localPlayer;
            Minimap? minimap = Minimap.instance;
            if (localPlayer == null || minimap == null)
            {
                return;
            }

            if (Time.unscaledTime < _nextScanTime)
            {
                return;
            }

            _nextScanTime = Time.unscaledTime + Mathf.Clamp(_config.ScanIntervalSeconds.Value, 0.5f, 30.0f);
            ScanAndSyncPins(localPlayer, minimap);
        }

        public void ClearAllPins()
        {
            _lastLoggedPinCount = -1;
            _trackedMissCounts.Clear();
            _pinManager.Clear();
        }

        private void OnDungeonEntered(Vector3 outdoorEntrancePos)
        {
            // Stepping inside any dungeon immediately unlocks that dungeon's type in the discovery tracker.
            Location[] locations = UnityEngine.Object.FindObjectsByType<Location>(FindObjectsSortMode.None);
            Location? nearest = null;
            float bestDistSq = 28f * 28f;

            for (int i = 0; i < locations.Length; i++)
            {
                Location loc = locations[i];
                if (loc == null) continue;
                Vector3 p = loc.transform.position;
                float dx = p.x - outdoorEntrancePos.x;
                float dz = p.z - outdoorEntrancePos.z;
                float dSq = dx * dx + dz * dz;
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    nearest = loc;
                }
            }

            if (nearest != null && LocateClassifier.TryClassifyLocation(nearest, out LocateCandidate cand))
            {
                _discovery.RegisterAndDiscover(cand, "EnteredDungeon");
            }
        }

        private void ScanAndSyncPins(Player localPlayer, Minimap minimap)
        {
            Vector3 playerPos = localPlayer.transform.position;

            // While inside a dungeon interior (y >= 3500), pause outdoor POI pins cleanly.
            if (playerPos.y >= 3500f)
            {
                ClearAllPins();
                return;
            }

            VisibilitySettings visSettings = _config.BuildVisibilitySettings();
            EnvironmentVisibility.CaptureSnapshot(playerPos, visSettings, _visibilitySnapshot);

            float maxRange = Mathf.Clamp(_config.ScanRangeMeters.Value, 15f, 150f);
            float prefilterRange = maxRange + RangeHysteresisMeters;
            float maxRangeSq = prefilterRange * prefilterRange;
            bool onlyExplored = _config.OnlyShowInExploredArea.Value;
            bool requireDiscovery = _config.RequirePreviousDiscovery.Value;
            bool showNames = _config.ShowPinNames.Value;
            bool showVisited = _config.ShowVisitedDungeons.Value;
            float landmarkWeight = _config.LandmarkEnvironmentWeight.Value;

            _candidates.Clear();

            // 1. Locations (Dungeons, Ruins, Camps, Altars, Landmarks)
            if (_config.ShowDungeons.Value || _config.ShowRuinsAndCamps.Value ||
                _config.ShowStonesAndAltars.Value || _config.ShowLandmarks.Value ||
                _config.ShowResources.Value)
            {
                Location[] locations = UnityEngine.Object.FindObjectsByType<Location>(FindObjectsSortMode.None);
                for (int i = 0; i < locations.Length; i++)
                {
                    Location loc = locations[i];
                    if (loc == null || !loc.gameObject.activeInHierarchy) continue;

                    Vector3 pos = loc.transform.position;
                    float distSq = HorizontalDistSq(playerPos, pos);
                    if (distSq > maxRangeSq) continue;

                    if (LocateClassifier.TryClassifyLocation(loc, out LocateCandidate cand))
                    {
                        float touchRadiusSq = cand.Category == LocateCategory.Dungeon
                            ? DungeonTouchRadiusSq
                            : LocationTouchRadiusSq;

                        if (distSq <= touchRadiusSq)
                        {
                            _discovery.RegisterAndDiscover(cand, "TouchedLocation");
                        }

                        _candidates.Add(cand);
                    }
                }
            }

            // 2. Resources & Nodes (MineRock5, MineRock, Pickable, tracked Destructibles)
            if (_config.ShowResources.Value)
            {
                MineRock5[] mineRocks5 = UnityEngine.Object.FindObjectsByType<MineRock5>(FindObjectsSortMode.None);
                for (int i = 0; i < mineRocks5.Length; i++)
                {
                    MineRock5 mr = mineRocks5[i];
                    if (mr == null || !mr.gameObject.activeInHierarchy) continue;
                    if (HorizontalDistSq(playerPos, mr.transform.position) > maxRangeSq) continue;

                    if (LocateClassifier.TryClassifyResourceObject(mr.gameObject, out LocateCandidate cand))
                    {
                        _candidates.Add(cand);
                    }
                }

                MineRock[] mineRocks = UnityEngine.Object.FindObjectsByType<MineRock>(FindObjectsSortMode.None);
                for (int i = 0; i < mineRocks.Length; i++)
                {
                    MineRock mr = mineRocks[i];
                    if (mr == null || !mr.gameObject.activeInHierarchy) continue;
                    if (HorizontalDistSq(playerPos, mr.transform.position) > maxRangeSq) continue;

                    if (LocateClassifier.TryClassifyResourceObject(mr.gameObject, out LocateCandidate cand))
                    {
                        _candidates.Add(cand);
                    }
                }

                Pickable[] pickables = UnityEngine.Object.FindObjectsByType<Pickable>(FindObjectsSortMode.None);
                for (int i = 0; i < pickables.Length; i++)
                {
                    Pickable pk = pickables[i];
                    if (pk == null || !pk.gameObject.activeInHierarchy) continue;
                    if (HorizontalDistSq(playerPos, pk.transform.position) > maxRangeSq) continue;

                    if (LocateClassifier.TryClassifyResourceObject(pk.gameObject, out LocateCandidate cand))
                    {
                        _candidates.Add(cand);
                    }
                }

                IReadOnlyList<Destructible> destructibles = _discovery.GetTrackedDestructibles();
                for (int i = 0; i < destructibles.Count; i++)
                {
                    Destructible d = destructibles[i];
                    if (d == null || !d.gameObject.activeInHierarchy) continue;
                    if (HorizontalDistSq(playerPos, d.transform.position) > maxRangeSq) continue;

                    if (LocateClassifier.TryClassifyResourceObject(d.gameObject, out LocateCandidate cand))
                    {
                        _candidates.Add(cand);
                    }
                }
            }

            // 3. Runestones & Vegvisirs
            if (_config.ShowStonesAndAltars.Value)
            {
                RuneStone[] stones = UnityEngine.Object.FindObjectsByType<RuneStone>(FindObjectsSortMode.None);
                for (int i = 0; i < stones.Length; i++)
                {
                    RuneStone rs = stones[i];
                    if (rs == null || !rs.gameObject.activeInHierarchy) continue;

                    float distSq = HorizontalDistSq(playerPos, rs.transform.position);
                    if (distSq > maxRangeSq) continue;

                    if (LocateClassifier.TryClassifyRuneStone(rs, out LocateCandidate cand))
                    {
                        if (distSq <= StoneTouchRadiusSq)
                        {
                            _discovery.RegisterAndDiscover(cand, "TouchedRunestone");
                        }

                        _candidates.Add(cand);
                    }
                }
            }

            // 4. Filter by explored fog-of-war, category, discovery, selection & visibility, then Upsert in place
            _activeKeys.Clear();
            bool anyMutated = false;

            for (int i = 0; i < _candidates.Count; i++)
            {
                LocateCandidate c = _candidates[i];
                if (!IsCategoryEnabled(c.Category))
                {
                    continue;
                }

                if (onlyExplored && !IsPositionExplored(minimap, c.Position))
                {
                    continue;
                }

                if (requireDiscovery && !_discovery.HasDiscovered(c.TypeKey, localPlayer, c.KnownMaterialSharedName))
                {
                    continue;
                }

                if (!_config.IsItemSelected(c.TypeKey))
                {
                    continue;
                }

                float distSq = HorizontalDistSq(playerPos, c.Position);
                float envWeight = c.IsLargeTarget ? landmarkWeight : 1.0f;
                float effectiveRange = EnvironmentVisibility.ComputeEffectiveRange(
                    c.Position, visSettings, _visibilitySnapshot, envWeight);

                if (!float.IsPositiveInfinity(effectiveRange))
                {
                    bool alreadyPinned = _trackedMissCounts.ContainsKey(c.PinKey);
                    float allowedRange = alreadyPinned
                        ? effectiveRange + RangeHysteresisMeters
                        : effectiveRange;

                    if (distSq > allowedRange * allowedRange)
                    {
                        continue;
                    }
                }

                bool isVisitedDungeon = showVisited &&
                                        c.Category == LocateCategory.Dungeon &&
                                        _dungeonVisits.HasVisitedNear(c.Position);

                string label = string.Empty;
                if (showNames)
                {
                    label = isVisitedDungeon ? $"{c.DisplayName} (Visited)" : c.DisplayName;
                }

                Sprite icon = LocateClassifier.ResolvePinSprite(minimap, c.DirectSprite, c.IconItemPrefab, c.FallbackPinType);

                var spec = new PinSpec
                {
                    WorldPos = c.Position,
                    Name = label,
                    PinType = c.FallbackPinType,
                    Icon = icon,
                    Color = isVisitedDungeon ? VisitedDungeonTint : (Color?)null,
                    Animate = false,
                    IsChecked = false,
                    Save = false // Temporary pins only; never saved or shared on cartography table.
                };

                _activeKeys.Add(c.PinKey);
                _trackedMissCounts[c.PinKey] = 0;

                if (_pinManager.Upsert(c.PinKey, spec, notify: false))
                {
                    anyMutated = true;
                }
            }

            // Hold pins for MissGraceScans consecutive misses before removing them to prevent edge flicker.
            if (_trackedMissCounts.Count > 0)
            {
                _missKeysBuffer.Clear();
                foreach (string key in _trackedMissCounts.Keys)
                {
                    if (!_activeKeys.Contains(key))
                    {
                        _missKeysBuffer.Add(key);
                    }
                }

                for (int i = 0; i < _missKeysBuffer.Count; i++)
                {
                    string key = _missKeysBuffer[i];
                    int misses = _trackedMissCounts[key] + 1;
                    if (misses < MissGraceScans)
                    {
                        _trackedMissCounts[key] = misses;
                        _activeKeys.Add(key);
                    }
                    else
                    {
                        _trackedMissCounts.Remove(key);
                    }
                }
            }

            if (_pinManager.RetainOnly(_activeKeys, notify: false))
            {
                anyMutated = true;
            }

            if (anyMutated)
            {
                _pinManager.NotifyMutated();
            }

            if (_pinManager.Count != _lastLoggedPinCount)
            {
                _lastLoggedPinCount = _pinManager.Count;
                string fogDesc = _visibilitySnapshot.IsFogActive
                    ? $"{_visibilitySnapshot.FogRangeMeters:F1}m"
                    : "clear";
                _logger.Debug(
                    $"[Scan] Pins={_pinManager.Count} | Daylight={_visibilitySnapshot.DaylightFloor:F2} | Fog={fogDesc} | BaseRange={maxRange:F0}m");
            }

        }

        private bool IsCategoryEnabled(LocateCategory category)
        {
            return category switch
            {
                LocateCategory.Dungeon => _config.ShowDungeons.Value,
                LocateCategory.Resource => _config.ShowResources.Value,
                LocateCategory.RuinOrCamp => _config.ShowRuinsAndCamps.Value,
                LocateCategory.StoneOrAltar => _config.ShowStonesAndAltars.Value,
                LocateCategory.Landmark => _config.ShowLandmarks.Value,
                _ => false
            };
        }

        private static float HorizontalDistSq(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x;
            float dz = a.z - b.z;
            return (dx * dx) + (dz * dz);
        }

        private static bool IsPositionExplored(Minimap minimap, Vector3 worldPos)
        {
            if (!_reflectionProbed)
            {
                _reflectionProbed = true;
                _isExploredMethod = AccessTools.Method(typeof(Minimap), "IsExplored", new[] { typeof(Vector3) });
            }

            if (_isExploredMethod == null)
            {
                return true;
            }

            try
            {
                return _isExploredMethod.Invoke(minimap, new object[] { worldPos }) is bool explored && explored;
            }
            catch
            {
                return true;
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _dungeonVisits.DungeonEntered -= OnDungeonEntered;
            _pinManager.Dispose();
            _disposed = true;
        }
    }
}
