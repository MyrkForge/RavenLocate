using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ValheimModShared
{
    /// <summary>
    /// Maintains persistent Minimap.PinData instances keyed by TKey and updates changed
    /// fields in place. Never wipes or recreates pins on Large Map open/close.
    /// </summary>
    public sealed class InPlacePinManager<TKey> : IDisposable where TKey : notnull
    {
        private static bool _reflectionProbed;
        private static FieldInfo? _minimapPinsField;
        private static FieldInfo? _namePinDataField;
        private static MemberInfo? _pinNameTextMember;
        private static PropertyInfo? _textComponentTextProp;

        private sealed class Entry
        {
            public Minimap.PinData Pin = null!;
            public Vector3 Pos;
            public string Name = string.Empty;
            public Minimap.PinType PinType;
            public Sprite? Icon;
            public Color? Color;
            public bool Animate;
            public bool Checked;
            public bool Save;
        }

        private readonly Dictionary<TKey, Entry> _entries;
        private readonly HashSet<Minimap.PinData> _ownedPins = new HashSet<Minimap.PinData>();
        private readonly Action<Minimap?>? _onPinsMutated;
        private readonly float _positionEpsilonSq;
        private bool _disposed;

        public InPlacePinManager(
            IEqualityComparer<TKey>? comparer = null,
            float positionEpsilon = 0.05f,
            Action<Minimap?>? onPinsMutated = null)
        {
            _entries = new Dictionary<TKey, Entry>(comparer ?? EqualityComparer<TKey>.Default);
            _positionEpsilonSq = positionEpsilon * positionEpsilon;
            _onPinsMutated = onPinsMutated;
        }

        public int Count => _entries.Count;

        public bool OwnsPin(Minimap.PinData? pin)
        {
            return pin != null && _ownedPins.Contains(pin);
        }

        public bool TryGetPin(TKey key, out Minimap.PinData? pin)
        {
            if (_entries.TryGetValue(key, out Entry? entry) && entry.Pin != null)
            {
                pin = entry.Pin;
                return true;
            }

            pin = null;
            return false;
        }

        /// <summary>
        /// Creates a new pin for key if missing (or externally wiped from Minimap), or updates
        /// only changed fields in place. Returns true if the pin was created or mutated.
        /// Pass notify: false during multi-pin syncs and call NotifyMutated() once at the end.
        /// </summary>
        public bool Upsert(TKey key, PinSpec spec, bool notify = true)
        {
            if (_disposed || spec == null)
            {
                return false;
            }

            Minimap? minimap = Minimap.instance;
            if (minimap == null)
            {
                return false;
            }

            EnsureReflectionProbed();

            Sprite icon = spec.Icon ?? PinIconFallback.GetOrCreateCircle();
            bool mutated = false;

            if (!_entries.TryGetValue(key, out Entry? entry) ||
                entry == null ||
                entry.Pin == null ||
                IsMissingFromMinimap(minimap, entry.Pin))
            {
                if (entry?.Pin != null)
                {
                    _ownedPins.Remove(entry.Pin);
                }

                Minimap.PinData pin = minimap.AddPin(
                    spec.WorldPos,
                    spec.PinType,
                    spec.Name,
                    save: spec.Save,
                    isChecked: spec.IsChecked);

                pin.m_icon = icon;
                pin.m_animate = spec.Animate;
                pin.m_save = spec.Save;
                ApplyIconAndColorToUi(pin, icon, spec.Color);

                _entries[key] = new Entry
                {
                    Pin = pin,
                    Pos = spec.WorldPos,
                    Name = spec.Name,
                    PinType = spec.PinType,
                    Icon = icon,
                    Color = spec.Color,
                    Animate = spec.Animate,
                    Checked = spec.IsChecked,
                    Save = spec.Save
                };

                _ownedPins.Add(pin);
                mutated = true;
            }
            else
            {
                Minimap.PinData pin = entry.Pin;

                if ((spec.WorldPos - entry.Pos).sqrMagnitude > _positionEpsilonSq)
                {
                    pin.m_pos = spec.WorldPos;
                    entry.Pos = spec.WorldPos;
                    mutated = true;
                }

                if (!string.Equals(entry.Name, spec.Name, StringComparison.Ordinal))
                {
                    pin.m_name = spec.Name;
                    entry.Name = spec.Name;
                    TryUpdatePinNameUi(pin, spec.Name);
                    mutated = true;
                }

                if (entry.PinType != spec.PinType)
                {
                    pin.m_type = spec.PinType;
                    entry.PinType = spec.PinType;
                    mutated = true;
                }

                if (entry.Icon != icon)
                {
                    pin.m_icon = icon;
                    entry.Icon = icon;
                    if (pin.m_iconElement != null)
                    {
                        pin.m_iconElement.sprite = icon;
                    }
                    mutated = true;
                }

                if (entry.Animate != spec.Animate)
                {
                    pin.m_animate = spec.Animate;
                    entry.Animate = spec.Animate;
                    mutated = true;
                }

                if (entry.Checked != spec.IsChecked)
                {
                    pin.m_checked = spec.IsChecked;
                    entry.Checked = spec.IsChecked;
                    mutated = true;
                }

                if (spec.Color.HasValue && (!entry.Color.HasValue || entry.Color.Value != spec.Color.Value))
                {
                    entry.Color = spec.Color;
                    if (pin.m_iconElement != null)
                    {
                        pin.m_iconElement.color = spec.Color.Value;
                    }
                    mutated = true;
                }
                else if (!spec.Color.HasValue && entry.Color.HasValue)
                {
                    entry.Color = null;
                    if (pin.m_iconElement != null)
                    {
                        pin.m_iconElement.color = Color.white;
                    }
                    mutated = true;
                }

                if (entry.Save != spec.Save)
                {
                    pin.m_save = spec.Save;
                    entry.Save = spec.Save;
                    mutated = true;
                }
            }

            if (mutated && notify)
            {
                _onPinsMutated?.Invoke(minimap);
            }

            return mutated;
        }

        public bool Remove(TKey key, bool notify = true)
        {
            if (!_entries.TryGetValue(key, out Entry? entry))
            {
                return false;
            }

            _entries.Remove(key);
            _ownedPins.Remove(entry.Pin);
            RemovePin(entry.Pin);

            if (notify)
            {
                _onPinsMutated?.Invoke(Minimap.instance);
            }

            return true;
        }

        public bool RetainOnly(ICollection<TKey> activeKeys, bool notify = true)
        {
            if (_entries.Count == 0)
            {
                return false;
            }

            List<TKey>? toRemove = null;
            foreach (KeyValuePair<TKey, Entry> pair in _entries)
            {
                if (!activeKeys.Contains(pair.Key))
                {
                    toRemove ??= new List<TKey>();
                    toRemove.Add(pair.Key);
                }
            }

            if (toRemove == null || toRemove.Count == 0)
            {
                return false;
            }

            for (int i = 0; i < toRemove.Count; i++)
            {
                TKey key = toRemove[i];
                if (_entries.TryGetValue(key, out Entry? entry))
                {
                    _entries.Remove(key);
                    _ownedPins.Remove(entry.Pin);
                    RemovePin(entry.Pin);
                }
            }

            if (notify)
            {
                _onPinsMutated?.Invoke(Minimap.instance);
            }

            return true;
        }

        public void NotifyMutated()
        {
            _onPinsMutated?.Invoke(Minimap.instance);
        }

        public bool Clear(bool notify = true)
        {
            if (_entries.Count == 0)
            {
                return false;
            }

            foreach (KeyValuePair<TKey, Entry> pair in _entries)
            {
                _ownedPins.Remove(pair.Value.Pin);
                RemovePin(pair.Value.Pin);
            }

            _entries.Clear();

            if (notify)
            {
                _onPinsMutated?.Invoke(Minimap.instance);
            }

            return true;
        }

        private static void ApplyIconAndColorToUi(Minimap.PinData pin, Sprite icon, Color? color)
        {
            if (pin.m_iconElement == null)
            {
                return;
            }

            pin.m_iconElement.sprite = icon;
            if (color.HasValue)
            {
                pin.m_iconElement.color = color.Value;
            }
        }

        private static bool IsMissingFromMinimap(Minimap minimap, Minimap.PinData pin)
        {
            if (_minimapPinsField == null)
            {
                return false;
            }

            if (_minimapPinsField.GetValue(minimap) is List<Minimap.PinData> pins)
            {
                return !pins.Contains(pin);
            }

            return false;
        }

        private static void TryUpdatePinNameUi(Minimap.PinData pin, string name)
        {
            if (_namePinDataField == null)
            {
                return;
            }

            try
            {
                object? namePinData = _namePinDataField.GetValue(pin);
                if (namePinData == null)
                {
                    return;
                }

                if (_pinNameTextMember == null)
                {
                    Type nameDataType = namePinData.GetType();
                    _pinNameTextMember =
                        (MemberInfo?)AccessTools.Property(nameDataType, "PinNameText") ??
                        AccessTools.Field(nameDataType, "PinNameText");
                }

                object? textComponent = _pinNameTextMember switch
                {
                    PropertyInfo prop => prop.GetValue(namePinData),
                    FieldInfo field => field.GetValue(namePinData),
                    _ => null
                };

                if (textComponent == null)
                {
                    return;
                }

                _textComponentTextProp ??= AccessTools.Property(textComponent.GetType(), "text");
                _textComponentTextProp?.SetValue(textComponent, name);
            }
            catch
            {
                // Ignore safely if UI label has not been instantiated yet.
            }
        }

        private static void EnsureReflectionProbed()
        {
            if (_reflectionProbed)
            {
                return;
            }

            _reflectionProbed = true;
            _minimapPinsField = AccessTools.Field(typeof(Minimap), "m_pins");
            _namePinDataField = AccessTools.Field(typeof(Minimap.PinData), "m_NamePinData");
        }

        private static void RemovePin(Minimap.PinData? pin)
        {
            if (pin == null)
            {
                return;
            }

            Minimap? minimap = Minimap.instance;
            if (minimap != null)
            {
                try
                {
                    minimap.RemovePin(pin);
                }
                catch
                {
                    // Safe during scene or Minimap teardown.
                }
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            Clear();
            _disposed = true;
        }
    }
}
