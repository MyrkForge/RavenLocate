using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace ValheimModShared
{
    /// <summary>
    /// Reusable, zero-dependency uGUI primitives for BepInEx 5 / Unity 6 Valheim mods.
    /// Avoids TextMeshPro dependencies by resolving Valheim's loaded UI font or Unity's built-in fallback.
    /// </summary>
    public static class UiComponents
    {
        private static Font? _cachedFont;

        /// <summary>
        /// Parses an HTML/CSS hex color string (#RRGGBB or #RRGGBBAA) with a safe fallback.
        /// </summary>
        public static Color ParseHexColor(string? hex, Color fallback)
        {
            if (hex == null || string.IsNullOrWhiteSpace(hex))
            {
                return fallback;
            }

            string normalized = hex.Trim();
            if (!normalized.StartsWith("#"))
            {
                normalized = "#" + normalized;
            }

            return ColorUtility.TryParseHtmlString(normalized, out Color parsed) ? parsed : fallback;
        }

        /// <summary>
        /// Resolves a readable UI Font without requiring TextMeshPro.
        /// Prefers Valheim's AveriaSansLibre if present, then Unity 6's LegacyRuntime.ttf.
        /// </summary>
        public static Font? ResolveUiFont(out string fontName)
        {
            if (_cachedFont != null)
            {
                fontName = _cachedFont.name;
                return _cachedFont;
            }

            Font[] loadedFonts = Resources.FindObjectsOfTypeAll<Font>();
            for (int i = 0; i < loadedFonts.Length; i++)
            {
                Font candidate = loadedFonts[i];
                if (candidate != null && candidate.name.IndexOf("AveriaSansLibre", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    _cachedFont = candidate;
                    fontName = candidate.name;
                    return _cachedFont;
                }
            }

            Font? builtIn = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (builtIn == null)
            {
                builtIn = Resources.GetBuiltinResource<Font>("Arial.ttf");
            }

            if (builtIn != null)
            {
                _cachedFont = builtIn;
                fontName = builtIn.name;
                return _cachedFont;
            }

            fontName = "<none>";
            return null;
        }

        /// <summary>
        /// Creates a dedicated ScreenSpaceOverlay Canvas.
        /// Set interactive=false for passive HUD overlays so they never block mouse/UI raycasts.
        /// </summary>
        public static Canvas CreateOverlayCanvas(string name, int sortingOrder, bool interactive)
        {
            var go = new GameObject(name);
            UnityEngine.Object.DontDestroyOnLoad(go);

            Canvas canvas = go.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = sortingOrder;

            CanvasScaler scaler = go.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
            scaler.scaleFactor = 1f;

            if (interactive)
            {
                go.AddComponent<GraphicRaycaster>();
            }

            return canvas;
        }

        /// <summary>
        /// Creates a uGUI Text label with a subtle dark drop shadow for legibility.
        /// </summary>
        public static Text CreateShadowedText(
            Transform parent,
            string name,
            Font? font,
            int fontSize,
            Color color,
            TextAnchor alignment = TextAnchor.MiddleCenter,
            FontStyle fontStyle = FontStyle.Normal,
            HorizontalWrapMode horizontalOverflow = HorizontalWrapMode.Overflow)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, worldPositionStays: false);

            Text text = go.AddComponent<Text>();
            text.font = font;
            text.fontSize = fontSize;
            text.color = color;
            text.alignment = alignment;
            text.fontStyle = fontStyle;
            text.horizontalOverflow = horizontalOverflow;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.raycastTarget = false;

            Shadow shadow = go.AddComponent<Shadow>();
            shadow.effectColor = new Color(0f, 0f, 0f, 0.85f);
            shadow.effectDistance = new Vector2(1.25f, -1.25f);

            return text;
        }

        /// <summary>
        /// Creates a soft rounded-rectangle Texture2D suitable for sliced translucent panels and buttons.
        /// Caller owns the returned Texture2D and should destroy it on teardown.
        /// </summary>
        public static Texture2D CreateRoundedRectTexture(int size, int cornerRadius)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, mipChain: false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };

            float half = size * 0.5f;
            float r = Mathf.Clamp(cornerRadius, 1, size / 2);
            float innerHalf = half - r;
            var pixels = new Color32[size * size];

            for (int y = 0; y < size; y++)
            {
                float dy = Mathf.Abs((y + 0.5f) - half) - innerHalf;
                for (int x = 0; x < size; x++)
                {
                    float dx = Mathf.Abs((x + 0.5f) - half) - innerHalf;
                    float outsideDist = Mathf.Sqrt(Mathf.Max(dx, 0f) * Mathf.Max(dx, 0f) + Mathf.Max(dy, 0f) * Mathf.Max(dy, 0f))
                    + Mathf.Min(Mathf.Max(dx, dy), 0f) - r;

                    float alpha = Mathf.Clamp01(0.5f - outsideDist);
                    byte a = (byte)Mathf.RoundToInt(alpha * 255f);
                    pixels[y * size + x] = new Color32(255, 255, 255, a);
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(updateMipmaps: false, makeNoLongerReadable: false);
            return tex;
        }

        /// <summary>
        /// Wraps a rounded-rectangle Texture2D into a 9-sliced Sprite.
        /// </summary>
        public static Sprite CreateSlicedSprite(Texture2D texture, float borderPixels)
        {
            return Sprite.Create(
                texture,
                new Rect(0, 0, texture.width, texture.height),
                                 new Vector2(0.5f, 0.5f),
                                 pixelsPerUnit: 100f,
                                 extrude: 0,
                                 meshType: SpriteMeshType.FullRect,
                                 border: new Vector4(borderPixels, borderPixels, borderPixels, borderPixels));
        }

        /// <summary>
        /// Creates a compact clickable uGUI Button with a rounded sliced background and shadowed label.
        /// </summary>
        public static Button CreateActionButton(
            Transform parent,
            string name,
            Font? font,
            string label,
            int fontSize,
            float width,
            float height,
            Sprite? backgroundSprite,
            Color normalColor,
            Color highlightColor,
            Color pressedColor,
            Color disabledColor,
            Color textColor,
            Action onClick)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, worldPositionStays: false);

            LayoutElement layout = go.AddComponent<LayoutElement>();
            layout.minWidth = width;
            layout.preferredWidth = width;
            layout.minHeight = height;
            layout.preferredHeight = height;

            Image bg = go.AddComponent<Image>();
            if (backgroundSprite != null)
            {
                bg.sprite = backgroundSprite;
                bg.type = Image.Type.Sliced;
            }
            bg.color = Color.white;
            bg.raycastTarget = true;

            Button button = go.AddComponent<Button>();
            button.targetGraphic = bg;
            button.transition = Selectable.Transition.ColorTint;
            button.navigation = new Navigation { mode = Navigation.Mode.None };

            ColorBlock colors = button.colors;
            colors.normalColor = normalColor;
            colors.highlightedColor = highlightColor;
            colors.pressedColor = pressedColor;
            colors.selectedColor = highlightColor;
            colors.disabledColor = disabledColor;
            colors.colorMultiplier = 1f;
            colors.fadeDuration = 0.06f;
            button.colors = colors;

            button.onClick.AddListener(() => onClick());

            Text text = CreateShadowedText(go.transform, "Label", font, fontSize, textColor, TextAnchor.MiddleCenter, FontStyle.Bold);
            RectTransform textRect = text.rectTransform;
            textRect.anchorMin = Vector2.zero;
            textRect.anchorMax = Vector2.one;
            textRect.offsetMin = Vector2.zero;
            textRect.offsetMax = Vector2.zero;
            text.text = label;

            return button;
        }
    }

    /// <summary>
    /// Represents a single [Key/Button] + Action pair shown in a bottom-of-screen guide bar.
    /// </summary>
    public readonly struct PromptGuideEntry
    {
        public string KeyHint { get; }
        public string ActionLabel { get; }

        public PromptGuideEntry(string keyHint, string actionLabel)
        {
            KeyHint = keyHint;
            ActionLabel = actionLabel;
        }
    }

    /// <summary>
    /// Reusable Valheim-styled bottom prompt strip displaying dynamic [Key/Button] Action hints.
    /// </summary>
    public sealed class PromptGuideBar
    {
        private static readonly Color BarBackdropColor = new Color(0.07f, 0.06f, 0.05f, 0.80f);
        private static readonly Color BadgeBgColor = new Color(0.20f, 0.16f, 0.11f, 0.95f);
        private static readonly Color KeyTextColor = new Color(0.92f, 0.76f, 0.34f, 1f);
        private static readonly Color ActionTextColor = new Color(0.95f, 0.95f, 0.95f, 1f);

        private readonly GameObject _root;
        private readonly RectTransform _rootRect;
        private readonly Font? _font;
        private readonly Sprite? _roundedSprite;
        private readonly List<GameObject> _itemObjects = new List<GameObject>();

        public GameObject Root => _root;
        public RectTransform RectTransform => _rootRect;

        public PromptGuideBar(Transform parent, string name, Font? font, Sprite? roundedSprite, float bottomOffsetPixels = 16f)
        {
            _font = font;
            _roundedSprite = roundedSprite;

            _root = new GameObject(name, typeof(RectTransform));
            _root.transform.SetParent(parent, worldPositionStays: false);
            _rootRect = _root.GetComponent<RectTransform>();
            _rootRect.anchorMin = new Vector2(0.5f, 0f);
            _rootRect.anchorMax = new Vector2(0.5f, 0f);
            _rootRect.pivot = new Vector2(0.5f, 0f);
            _rootRect.anchoredPosition = new Vector2(0f, bottomOffsetPixels);

            Image bg = _root.AddComponent<Image>();
            if (roundedSprite != null)
            {
                bg.sprite = roundedSprite;
                bg.type = Image.Type.Sliced;
            }
            bg.color = BarBackdropColor;
            bg.raycastTarget = false;

            HorizontalLayoutGroup layout = _root.AddComponent<HorizontalLayoutGroup>();
            layout.padding = new RectOffset(14, 14, 6, 6);
            layout.spacing = 14f;
            layout.childAlignment = TextAnchor.MiddleCenter;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = false;
            layout.childForceExpandHeight = false;

            ContentSizeFitter fitter = _root.AddComponent<ContentSizeFitter>();
            fitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        }

        public void SetVisible(bool visible)
        {
            if (_root.activeSelf != visible)
            {
                _root.SetActive(visible);
            }
        }

        public void SetScale(float scale)
        {
            float clamped = Mathf.Clamp(scale, 0.6f, 1.8f);
            _rootRect.localScale = new Vector3(clamped, clamped, 1f);
        }

        /// <summary>
        /// Rebuilds the prompt strip with the supplied list of key/action entries.
        /// Call only when device type, focus state, or key bindings actually change.
        /// </summary>
        public void SetEntries(IReadOnlyList<PromptGuideEntry> entries)
        {
            for (int i = 0; i < _itemObjects.Count; i++)
            {
                if (_itemObjects[i] != null)
                {
                    UnityEngine.Object.Destroy(_itemObjects[i]);
                }
            }
            _itemObjects.Clear();

            for (int i = 0; i < entries.Count; i++)
            {
                PromptGuideEntry entry = entries[i];
                if (entry.KeyHint == null || string.IsNullOrWhiteSpace(entry.KeyHint))
                {
                    continue;
                }

                var itemGo = new GameObject($"Prompt_{i}", typeof(RectTransform));
                itemGo.transform.SetParent(_root.transform, worldPositionStays: false);

                HorizontalLayoutGroup itemLayout = itemGo.AddComponent<HorizontalLayoutGroup>();
                itemLayout.spacing = 5f;
                itemLayout.childAlignment = TextAnchor.MiddleCenter;
                itemLayout.childControlWidth = true;
                itemLayout.childControlHeight = true;
                itemLayout.childForceExpandWidth = false;
                itemLayout.childForceExpandHeight = false;

                // Keycap / button badge
                var badgeGo = new GameObject("Badge", typeof(RectTransform));
                badgeGo.transform.SetParent(itemGo.transform, worldPositionStays: false);

                Image badgeBg = badgeGo.AddComponent<Image>();
                if (_roundedSprite != null)
                {
                    badgeBg.sprite = _roundedSprite;
                    badgeBg.type = Image.Type.Sliced;
                }
                badgeBg.color = BadgeBgColor;
                badgeBg.raycastTarget = false;

                HorizontalLayoutGroup badgeLayout = badgeGo.AddComponent<HorizontalLayoutGroup>();
                badgeLayout.padding = new RectOffset(6, 6, 2, 2);
                badgeLayout.childAlignment = TextAnchor.MiddleCenter;
                badgeLayout.childControlWidth = true;
                badgeLayout.childControlHeight = true;

                Text keyText = UiComponents.CreateShadowedText(badgeGo.transform, "Key", _font, 12, KeyTextColor, TextAnchor.MiddleCenter, FontStyle.Bold);
                keyText.text = entry.KeyHint;

                // Action label
                Text actionText = UiComponents.CreateShadowedText(itemGo.transform, "Action", _font, 12, ActionTextColor, TextAnchor.MiddleLeft, FontStyle.Normal);
                actionText.text = entry.ActionLabel;

                _itemObjects.Add(itemGo);
            }
        }
    }
}
