using System;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using UnityEngine;
using ValheimModShared;

namespace RavenLocate.Tracking
{
    public sealed class DungeonVisitState
    {
        public bool Visited { get; set; }
        public float X { get; set; }
        public float Z { get; set; }
        public long FirstVisitedUtcTicks { get; set; }
        public long LastEnteredUtcTicks { get; set; }
    }

    /// <summary>
    /// Client-side per-world tracker that records which dungeon entrances the player
    /// has stepped inside using Valheim's interior height threshold (y >= 3500f).
    /// Zero door/teleport hooks and no auto-clear timer.
    /// </summary>
    public sealed class DungeonVisitTracker
    {
        private const float DungeonHeightThreshold = 3500f;
        private const float GridCellMeters = 8f;

        private readonly DiagnosticLogger _logger;
        private readonly Dictionary<string, DungeonVisitState> _visits =
            new Dictionary<string, DungeonVisitState>(StringComparer.Ordinal);

        private long _activeWorldUid;
        private bool _loaded;
        private bool _wasInsideDungeon;
        private Vector3 _lastOutdoorPos;
        private bool _hasOutdoorPos;
        private bool _dirty;
        private float _nextFlushTime;

        public event Action<Vector3>? DungeonEntered;

        public DungeonVisitTracker(DiagnosticLogger logger)
        {
            _logger = logger;
        }

        public static string MakeEntranceKey(Vector3 outdoorPos)
        {
            int gx = Mathf.RoundToInt(outdoorPos.x / GridCellMeters);
            int gz = Mathf.RoundToInt(outdoorPos.z / GridCellMeters);
            return $"{gx},{gz}";
        }

        public void Tick(Player localPlayer, long worldUid)
        {
            if (worldUid == 0)
            {
                return;
            }

            if (!_loaded || _activeWorldUid != worldUid)
            {
                LoadForWorld(worldUid);
            }

            Vector3 pos = localPlayer.transform.position;
            bool isInside = pos.y >= DungeonHeightThreshold;

            if (!isInside)
            {
                _lastOutdoorPos = pos;
                _hasOutdoorPos = true;
                _wasInsideDungeon = false;
            }
            else if (!_wasInsideDungeon && _hasOutdoorPos)
            {
                // Just transitioned from outdoors into a dungeon interior.
                _wasInsideDungeon = true;
                RecordEntrance(_lastOutdoorPos);
            }

            if (_dirty && Time.unscaledTime >= _nextFlushTime)
            {
                SaveNow();
            }
        }

        public bool HasVisited(Vector3 entrancePos)
        {
            return _visits.TryGetValue(MakeEntranceKey(entrancePos), out DungeonVisitState? state)
                && state.Visited;
        }

        public bool HasVisitedNear(Vector3 entrancePos, float matchRadiusMeters = 20f)
        {
            if (HasVisited(entrancePos))
            {
                return true;
            }

            float radiusSq = matchRadiusMeters * matchRadiusMeters;
            foreach (DungeonVisitState state in _visits.Values)
            {
                if (!state.Visited) continue;
                float dx = state.X - entrancePos.x;
                float dz = state.Z - entrancePos.z;
                if ((dx * dx) + (dz * dz) <= radiusSq)
                {
                    return true;
                }
            }

            return false;
        }

        public void RecordEntrance(Vector3 outdoorPos)
        {
            string key = MakeEntranceKey(outdoorPos);
            long nowTicks = DateTime.UtcNow.Ticks;

            if (_visits.TryGetValue(key, out DungeonVisitState? existing))
            {
                existing.Visited = true;
                existing.X = outdoorPos.x;
                existing.Z = outdoorPos.z;
                existing.LastEnteredUtcTicks = nowTicks;
            }
            else
            {
                _visits[key] = new DungeonVisitState
                {
                    Visited = true,
                    X = outdoorPos.x,
                    Z = outdoorPos.z,
                    FirstVisitedUtcTicks = nowTicks,
                    LastEnteredUtcTicks = nowTicks
                };
                _logger.Debug($"[Dungeons] Marked entrance {key} as visited.");
            }

            _dirty = true;
            _nextFlushTime = Time.unscaledTime + 3.0f;

            DungeonEntered?.Invoke(outdoorPos);
        }

        public void SaveNow()
        {
            if (!_loaded || _activeWorldUid == 0 || !_dirty)
            {
                return;
            }

            _dirty = false;
            var root = new Dictionary<string, object?>(_visits.Count, StringComparer.Ordinal);
            foreach (KeyValuePair<string, DungeonVisitState> kvp in _visits)
            {
                root[kvp.Key] = new Dictionary<string, object?>
                {
                    ["visited"] = kvp.Value.Visited,
                    ["x"] = kvp.Value.X,
                    ["z"] = kvp.Value.Z,
                    ["first"] = kvp.Value.FirstVisitedUtcTicks,
                    ["last"] = kvp.Value.LastEnteredUtcTicks
                };
            }

            string path = GetFilePath(_activeWorldUid);
            if (!FileConfigIO.TryWriteAllTextAtomic(path, FileConfigIO.ToPrettyJson(root), out string? error))
            {
                _logger.Warn($"[Dungeons] Failed writing '{path}': {error}");
            }
        }

        private void LoadForWorld(long worldUid)
        {
            _visits.Clear();
            _activeWorldUid = worldUid;
            _loaded = true;
            _wasInsideDungeon = false;
            _hasOutdoorPos = false;
            _dirty = false;

            string path = GetFilePath(worldUid);
            if (!FileConfigIO.TryReadAllText(path, out string json, out string? error))
            {
                if (!string.IsNullOrEmpty(error))
                {
                    _logger.Warn($"[Dungeons] Failed reading '{path}': {error}");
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
                bool visited = row.TryGetValue("visited", out object? vObj) && vObj is bool vb && vb;
                float x = row.TryGetValue("x", out object? xObj) && xObj is double xd ? (float)xd : 0f;
                float z = row.TryGetValue("z", out object? zObj) && zObj is double zd ? (float)zd : 0f;
                long first = row.TryGetValue("first", out object? fObj) && fObj is double fd ? (long)fd : 0L;
                long last = row.TryGetValue("last", out object? lObj) && lObj is double ld ? (long)ld : 0L;

                _visits[kvp.Key] = new DungeonVisitState
                {
                    Visited = visited,
                    X = x,
                    Z = z,
                    FirstVisitedUtcTicks = first,
                    LastEnteredUtcTicks = last
                };
            }

            _logger.Debug($"[Dungeons] Loaded {_visits.Count} visited dungeon entrance(s) for world {worldUid}.");
        }

        private static string GetFilePath(long worldUid)
        {
            return Path.Combine(Paths.ConfigPath, Plugin.PluginName, $"dungeons_{worldUid}.json");
        }
    }
}
