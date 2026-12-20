using System;
using System.Collections.Generic;
using UnityEngine;

namespace ValheimModShared
{
    /// <summary>
    /// Resolves existing Valheim item/resource and trophy sprites first (e.g., copper or
    /// troll trophy icons), caching resolved sprites and falling back to a custom or circle icon.
    /// </summary>
    public static class NativeIconResolver
    {
        private static readonly Dictionary<string, Sprite> Cache =
            new Dictionary<string, Sprite>(StringComparer.OrdinalIgnoreCase);

        public static Sprite? TryGetItemIcon(string? prefabName)
        {
            if (string.IsNullOrWhiteSpace(prefabName))
            {
                return null;
            }

            string key = prefabName!.Trim();
            if (Cache.TryGetValue(key, out Sprite cached) && cached != null)
            {
                return cached;
            }

            ObjectDB? db = ObjectDB.instance;
            if (db == null)
            {
                return null;
            }

            GameObject? prefab = db.GetItemPrefab(key);
            ItemDrop? itemDrop = prefab != null ? prefab.GetComponent<ItemDrop>() : null;
            Sprite[]? icons = itemDrop?.m_itemData?.m_shared?.m_icons;
            if (icons != null && icons.Length > 0 && icons[0] != null)
            {
                Cache[key] = icons[0];
                return icons[0];
            }

            return null;
        }

        public static Sprite ResolveOrFallback(
            IEnumerable<string>? candidatePrefabNames,
            Sprite? customFallback = null)
        {
            if (candidatePrefabNames != null)
            {
                foreach (string candidate in candidatePrefabNames)
                {
                    Sprite? icon = TryGetItemIcon(candidate);
                    if (icon != null)
                    {
                        return icon;
                    }
                }
            }

            return customFallback != null ? customFallback : PinIconFallback.GetOrCreateCircle();
        }

        public static void ClearCache()
        {
            Cache.Clear();
        }
    }
}
