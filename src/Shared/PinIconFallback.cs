using UnityEngine;

namespace ValheimModShared
{
    /// <summary>
    /// Lightweight generic circle sprite fallback when no native or custom icon is provided.
    /// </summary>
    public static class PinIconFallback
    {
        private static Sprite? _circleSprite;
        private static Texture2D? _circleTex;

        public static Sprite GetOrCreateCircle()
        {
            if (_circleSprite != null)
            {
                return _circleSprite;
            }

            const int size = 32;
            _circleTex = new Texture2D(size, size, TextureFormat.RGBA32, mipChain: false)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };

            var pixels = new Color32[size * size];
            float center = (size - 1) * 0.5f;
            float radius = (size - 4) * 0.5f;

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = x - center;
                    float dy = y - center;
                    float dist = Mathf.Sqrt(dx * dx + dy * dy);
                    float alpha = Mathf.Clamp01((radius + 0.75f - dist) / 1.5f);
                    byte a = (byte)Mathf.RoundToInt(alpha * 255f);
                    pixels[y * size + x] = new Color32(255, 255, 255, a);
                }
            }

            _circleTex.SetPixels32(pixels);
            _circleTex.Apply(updateMipmaps: false, makeNoLongerReadable: false);

            _circleSprite = Sprite.Create(
                _circleTex,
                new Rect(0, 0, size, size),
                new Vector2(0.5f, 0.5f),
                pixelsPerUnit: size);

            return _circleSprite;
        }

        public static void Dispose()
        {
            if (_circleSprite != null)
            {
                UnityEngine.Object.Destroy(_circleSprite);
                _circleSprite = null;
            }

            if (_circleTex != null)
            {
                UnityEngine.Object.Destroy(_circleTex);
                _circleTex = null;
            }
        }
    }
}
