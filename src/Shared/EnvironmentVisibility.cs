using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ValheimModShared
{
    /// <summary>
    /// Tuning parameters for visibility-based range reduction (darkness, fog, and Mistlands mist).
    /// Reusable across RavenRadar, RavenLocate, and other proximity/map-pin mods.
    /// </summary>
    public readonly struct VisibilitySettings
    {
        public readonly bool Enabled;
        public readonly bool WeatherAffectsRange;
        public readonly float BaseRangeMeters;
        public readonly float DarkRangeFactor;
        public readonly float MistRangeMeters;
        public readonly float MinRangeMeters;
        public readonly float UnlimitedFallbackBaseMeters;

        public VisibilitySettings(
            bool enabled,
            bool weatherAffectsRange,
            float baseRangeMeters,
            float darkRangeFactor,
            float mistRangeMeters,
            float minRangeMeters,
            float unlimitedFallbackBaseMeters = 65f)
        {
            Enabled = enabled;
            WeatherAffectsRange = weatherAffectsRange;
            BaseRangeMeters = baseRangeMeters;
            DarkRangeFactor = Mathf.Clamp(darkRangeFactor, 0.1f, 1.0f);
            MistRangeMeters = Mathf.Clamp(mistRangeMeters, 5f, 150f);
            MinRangeMeters = Mathf.Clamp(minRangeMeters, 0f, 60f);
            UnlimitedFallbackBaseMeters = Mathf.Clamp(unlimitedFallbackBaseMeters, 10f, 300f);
        }
    }

    /// <summary>
    /// Per-scan snapshot of current fog, daylight, Mistlands mist, and active Demister spheres.
    /// Capture once per scan tick to keep per-target checks fast and allocation-free.
    /// </summary>
    public sealed class VisibilitySnapshot
    {
        internal readonly struct DemisterSphere
        {
            public readonly Vector3 Position;
            public readonly float Radius;

            public DemisterSphere(Vector3 position, float radius)
            {
                Position = position;
                Radius = radius;
            }
        }

        internal bool FogActive;
        internal float FogOpticalRangeMeters = float.PositiveInfinity;
        internal bool OutdoorMistSystemActive;
        internal Vector3 ObserverPosition;
        internal bool ObserverInMistlands;
        internal float FallbackAmbientLight = 1f;
        internal float OutdoorDaylightFloor = 1f;
        internal readonly List<DemisterSphere> Demisters = new List<DemisterSphere>(8);

        public bool IsFogActive => FogActive;
        public float FogRangeMeters => FogOpticalRangeMeters;
        public float DaylightFloor => OutdoorDaylightFloor;
    }

    /// <summary>
    /// Evaluates effective detection range in darkness, weather fog, and Mistlands mist,
    /// using Valheim's native light, fog, and Demister systems with zero per-frame polling.
    /// </summary>
    public static class EnvironmentVisibility
    {
        private const BindingFlags AnyInstanceFlags =
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private const BindingFlags AnyStaticFlags =
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        // Valheim places dungeons/interiors above y=4000; outdoor weather/Mistlands mist stays below.
        private const float DungeonHeightThreshold = 3500f;

        // Clear daylight fog density in Valheim is typically ~0.002 - 0.008; ignore clear-sky baseline.
        private const float ClearFogDensityThreshold = 0.009f;

        // Optical constants where Unity exponential fog reaches ~95% opacity.
        private const float ExpSquaredOpticalConstant = 1.75f;
        private const float ExpOpticalConstant = 3.0f;

        // Sample slightly above ground so Pickables (flint, berries, mushrooms) don't self-shadow into terrain.
        private static readonly Vector3 LightSampleOffset = new Vector3(0f, 1.0f, 0f);

        private static bool _reflectionProbed;

        // StealthSystem reflection (native light level including sun, night, torches, fires, circlet)
        private static PropertyInfo? _stealthInstanceProp;
        private static FieldInfo? _stealthInstanceField;
        private static MethodInfo? _getLightFactorMethod;

        // EnvMan reflection (smooth dawn/day/dusk daylight floor so daytime tree/hill shadows don't mimic night)
        private static MethodInfo? _getDayFractionMethod;

        // ParticleMist reflection (checks if Mistlands mist is active)
        private static PropertyInfo? _particleMistInstanceProp;
        private static FieldInfo? _particleMistInstanceField;

        // Demister reflection (Wisplight / Wisp Torch mist-clearing spheres)
        private static MethodInfo? _getDemistersMethod;
        private static FieldInfo? _demisterForceField;
        private static PropertyInfo? _forceFieldEndRangeProp;
        private static FieldInfo? _demisterInstancesField;

        /// <summary>
        /// Captures current fog, ambient light, daylight floor, and Demister spheres into a reusable snapshot.
        /// Call once at the start of each scan tick (not per target).
        /// </summary>
        public static void CaptureSnapshot(
            Vector3 observerPos,
            VisibilitySettings settings,
            VisibilitySnapshot snapshot)
        {
            if (snapshot == null)
            {
                return;
            }

            EnsureReflectionProbed();

            snapshot.ObserverPosition = observerPos;
            snapshot.Demisters.Clear();
            snapshot.FogActive = false;
            snapshot.FogOpticalRangeMeters = float.PositiveInfinity;
            snapshot.OutdoorMistSystemActive = false;
            snapshot.ObserverInMistlands = false;
            snapshot.FallbackAmbientLight = EstimateAmbientLightFallback();
            snapshot.OutdoorDaylightFloor = ComputeOutdoorDaylightFloor();

            if (!settings.Enabled || !settings.WeatherAffectsRange)
            {
                return;
            }

            bool isIndoors = observerPos.y >= DungeonHeightThreshold;

            // 1. Atmospheric fog (storms, swamp fog, heavy mist, blizzards, modded weather)
            if (RenderSettings.fog)
            {
                float optical = ComputeFogOpticalRange();
                if (!float.IsPositiveInfinity(optical))
                {
                    snapshot.FogActive = true;
                    snapshot.FogOpticalRangeMeters = optical;
                }
            }

            // 2. Mistlands volumetric mist + active Demister spheres (outdoor only)
            if (!isIndoors)
            {
                snapshot.OutdoorMistSystemActive = IsParticleMistActive();
                if (snapshot.OutdoorMistSystemActive && WorldGenerator.instance != null)
                {
                    snapshot.ObserverInMistlands =
                        WorldGenerator.instance.GetBiome(observerPos.x, observerPos.z) == Heightmap.Biome.Mistlands;
                    CollectActiveDemisters(observerPos, snapshot.Demisters);
                }
            }
        }

        /// <summary>
        /// Returns the effective detection range (in meters) for a specific target position.
        /// Pass environmentWeight = 1.0 for normal targets, or 0.5 for bosses/large creatures/landmarks.
        /// Returns float.PositiveInfinity when range is uncapped (BaseRangeMeters &lt;= 0 and clear visibility).
        /// </summary>
        public static float ComputeEffectiveRange(
            Vector3 targetPos,
            VisibilitySettings settings,
            VisibilitySnapshot snapshot,
            float environmentWeight = 1.0f)
        {
            if (!settings.Enabled)
            {
                return settings.BaseRangeMeters > 0f
                    ? settings.BaseRangeMeters
                    : float.PositiveInfinity;
            }

            float weight = Mathf.Clamp01(environmentWeight);
            float lightFactor = SampleTargetLightFactor(targetPos, snapshot);

            // Darkness multiplier: 1.0 in full light, down to DarkRangeFactor in full darkness.
            float rawDarkMult = Mathf.Lerp(settings.DarkRangeFactor, 1f, lightFactor);
            float darkMult = Mathf.Lerp(1f, rawDarkMult, weight);

            bool hasBaseLimit = settings.BaseRangeMeters > 0f;
            float referenceRange = hasBaseLimit
                ? settings.BaseRangeMeters
                : settings.UnlimitedFallbackBaseMeters;

            // Apply darkness reduction (if BaseRangeMeters <= 0 and daylight is bright, keep uncapped).
            float effectiveRange = (!hasBaseLimit && darkMult >= 0.98f)
                ? float.PositiveInfinity
                : referenceRange * darkMult;

            // Apply weather fog optical cap.
            if (settings.WeatherAffectsRange && snapshot.FogActive)
            {
                float fogCap = snapshot.FogOpticalRangeMeters;
                if (weight < 0.999f)
                {
                    float maxFogRef = Mathf.Max(referenceRange, fogCap);
                    fogCap = Mathf.Lerp(maxFogRef, fogCap, weight);
                }

                effectiveRange = Mathf.Min(effectiveRange, fogCap);
            }

            // Apply Mistlands volumetric mist cap unless cleared by a Demister (Wisplight / Wisp Torch).
            if (settings.WeatherAffectsRange &&
                snapshot.OutdoorMistSystemActive &&
                targetPos.y < DungeonHeightThreshold &&
                IsTargetObscuredByMistlandsMist(targetPos, snapshot))
            {
                float mistCap = settings.MistRangeMeters;
                if (weight < 0.999f)
                {
                    float maxMistRef = Mathf.Max(referenceRange, mistCap);
                    mistCap = Mathf.Lerp(maxMistRef, mistCap, weight);
                }

                effectiveRange = Mathf.Min(effectiveRange, mistCap);
            }

            if (float.IsPositiveInfinity(effectiveRange))
            {
                return float.PositiveInfinity;
            }

            float minFloor = hasBaseLimit
                ? Mathf.Min(settings.MinRangeMeters, settings.BaseRangeMeters)
                : settings.MinRangeMeters;

            return Mathf.Max(minFloor, effectiveRange);
        }

        /// <summary>
        /// Convenience check: returns true if targetPos is within the visibility-adjusted horizontal range.
        /// </summary>
        public static bool IsWithinEffectiveRange(
            Vector3 targetPos,
            float horizontalDistSq,
            VisibilitySettings settings,
            VisibilitySnapshot snapshot,
            float environmentWeight = 1.0f)
        {
            float maxRange = ComputeEffectiveRange(targetPos, settings, snapshot, environmentWeight);
            if (float.IsPositiveInfinity(maxRange))
            {
                return true;
            }

            return horizontalDistSq <= maxRange * maxRange;
        }

        /// <summary>
        /// Samples Valheim's native StealthSystem light level at targetPos + 1m (0 = pitch black, 1 = full light),
        /// floored by outdoor daylight so daytime tree/hill shadows never mimic pitch-black night.
        /// </summary>
        public static float SampleTargetLightFactor(Vector3 targetPos, VisibilitySnapshot snapshot)
        {
            bool isOutdoors = targetPos.y < DungeonHeightThreshold;

            // Fast path: in full outdoor daylight, StealthSystem shadow raycasts shouldn't reduce range.
            if (isOutdoors && snapshot.OutdoorDaylightFloor >= 0.99f)
            {
                return 1f;
            }

            float sampled = snapshot.FallbackAmbientLight;
            object? stealthInst = _stealthInstanceProp?.GetValue(null) ?? _stealthInstanceField?.GetValue(null);
            if (stealthInst != null && _getLightFactorMethod != null)
            {
                try
                {
                    if (_getLightFactorMethod.Invoke(stealthInst, new object[] { targetPos + LightSampleOffset }) is float lf)
                    {
                        sampled = Mathf.Clamp01(lf);
                    }
                }
                catch
                {
                    // Fall back cleanly if Valheim's internal StealthSystem call throws during scene transitions.
                }
            }

            return isOutdoors
                ? Mathf.Max(sampled, snapshot.OutdoorDaylightFloor)
                : sampled;
        }

        private static float ComputeOutdoorDaylightFloor()
        {
            EnvMan? env = EnvMan.instance;
            if (env == null)
            {
                return 1f;
            }

            if (_getDayFractionMethod != null)
            {
                try
                {
                    if (_getDayFractionMethod.Invoke(env, null) is float dayFrac)
                    {
                        // Valheim dayFrac: 0.0 = midnight, 0.25 = dawn, 0.5 = noon, 0.75 = dusk, 1.0 = midnight.
                        if (dayFrac >= 0.26f && dayFrac <= 0.74f)
                        {
                            return 1f;
                        }
                        if (dayFrac > 0.16f && dayFrac < 0.26f)
                        {
                            return Mathf.InverseLerp(0.16f, 0.26f, dayFrac);
                        }
                        if (dayFrac > 0.74f && dayFrac < 0.84f)
                        {
                            return Mathf.InverseLerp(0.84f, 0.74f, dayFrac);
                        }
                        return 0f;
                    }
                }
                catch
                {
                    // Fall through to EnvMan.IsDay().
                }
            }

            return EnvMan.IsDay() ? 1f : 0f;
        }

        private static float ComputeFogOpticalRange()
        {
            switch (RenderSettings.fogMode)
            {
                case FogMode.Linear:
                    return RenderSettings.fogEndDistance > 1f
                        ? RenderSettings.fogEndDistance
                        : float.PositiveInfinity;

                case FogMode.Exponential:
                {
                    float d = RenderSettings.fogDensity;
                    if (d <= ClearFogDensityThreshold)
                    {
                        return float.PositiveInfinity;
                    }
                    return ExpOpticalConstant / d;
                }

                case FogMode.ExponentialSquared:
                default:
                {
                    float d = RenderSettings.fogDensity;
                    if (d <= ClearFogDensityThreshold)
                    {
                        return float.PositiveInfinity;
                    }
                    return ExpSquaredOpticalConstant / d;
                }
            }
        }

        private static bool IsTargetObscuredByMistlandsMist(Vector3 targetPos, VisibilitySnapshot snapshot)
        {
            bool targetInMistlands = WorldGenerator.instance != null &&
                WorldGenerator.instance.GetBiome(targetPos.x, targetPos.z) == Heightmap.Biome.Mistlands;

            if (!snapshot.ObserverInMistlands && !targetInMistlands)
            {
                return false;
            }

            if (snapshot.Demisters.Count > 0)
            {
                Vector3 midpoint = (snapshot.ObserverPosition + targetPos) * 0.5f;
                for (int i = 0; i < snapshot.Demisters.Count; i++)
                {
                    VisibilitySnapshot.DemisterSphere d = snapshot.Demisters[i];
                    float rSq = d.Radius * d.Radius;

                    bool coversTarget = (targetPos - d.Position).sqrMagnitude <= rSq;
                    bool coversMid = (midpoint - d.Position).sqrMagnitude <= rSq;
                    if (coversTarget && coversMid)
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private static bool IsParticleMistActive()
        {
            object? inst = _particleMistInstanceProp?.GetValue(null) ?? _particleMistInstanceField?.GetValue(null);
            if (inst is Behaviour b)
            {
                return b != null && b.isActiveAndEnabled;
            }

            return inst != null;
        }

        private static void CollectActiveDemisters(Vector3 observerPos, List<VisibilitySnapshot.DemisterSphere> output)
        {
            IEnumerable? rawList = null;
            if (_getDemistersMethod != null)
            {
                rawList = _getDemistersMethod.Invoke(null, null) as IEnumerable;
            }
            else if (_demisterInstancesField != null)
            {
                rawList = _demisterInstancesField.GetValue(null) as IEnumerable;
            }

            if (rawList == null)
            {
                return;
            }

            const float maxRelevantDistSq = 180f * 180f;

            foreach (object? item in rawList)
            {
                if (item is not Component comp || comp == null || !comp.gameObject.activeInHierarchy)
                {
                    continue;
                }

                Vector3 pos = comp.transform.position;
                if ((pos - observerPos).sqrMagnitude > maxRelevantDistSq)
                {
                    continue;
                }

                float radius = 12f;
                object? ff = _demisterForceField?.GetValue(comp);
                if (ff != null)
                {
                    _forceFieldEndRangeProp ??= ff.GetType().GetProperty("endRange", AnyInstanceFlags);
                    if (_forceFieldEndRangeProp?.GetValue(ff) is float endRange && endRange > 1f)
                    {
                        radius = endRange;
                    }
                }

                output.Add(new VisibilitySnapshot.DemisterSphere(pos, radius));
            }
        }

        private static float EstimateAmbientLightFallback()
        {
            Color amb = RenderSettings.ambientLight;
            float lum = (amb.r * 0.299f) + (amb.g * 0.587f) + (amb.b * 0.114f);
            float baseLight = Mathf.Clamp01(lum * 2.0f);

            if (EnvMan.instance != null && EnvMan.IsDay())
            {
                return Mathf.Max(baseLight, 0.85f);
            }

            return baseLight;
        }

        private static void EnsureReflectionProbed()
        {
            if (_reflectionProbed)
            {
                return;
            }

            _reflectionProbed = true;

            Type? stealthType = AccessTools.TypeByName("StealthSystem");
            if (stealthType != null)
            {
                _stealthInstanceProp = stealthType.GetProperty("instance", AnyStaticFlags);
                _stealthInstanceField = stealthType.GetField("m_instance", AnyStaticFlags);
                _getLightFactorMethod = stealthType.GetMethod("GetLightFactor", AnyInstanceFlags, null, new[] { typeof(Vector3) }, null);
            }

            _getDayFractionMethod = typeof(EnvMan).GetMethod("GetDayFraction", AnyInstanceFlags, null, Type.EmptyTypes, null);

            Type? particleMistType = AccessTools.TypeByName("ParticleMist");
            if (particleMistType != null)
            {
                _particleMistInstanceProp = particleMistType.GetProperty("instance", AnyStaticFlags);
                _particleMistInstanceField = particleMistType.GetField("m_instance", AnyStaticFlags)
                    ?? particleMistType.GetField("s_instance", AnyStaticFlags);
            }

            Type? demisterType = AccessTools.TypeByName("Demister");
            if (demisterType != null)
            {
                _getDemistersMethod = demisterType.GetMethod("GetDemisters", AnyStaticFlags, null, Type.EmptyTypes, null);
                _demisterInstancesField = demisterType.GetField("m_instances", AnyStaticFlags);
                _demisterForceField = demisterType.GetField("m_forceField", AnyInstanceFlags);
            }
        }
    }
}
