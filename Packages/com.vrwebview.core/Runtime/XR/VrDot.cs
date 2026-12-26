using UnityEngine;

namespace VrWebView
{
    /// <summary>Round dot sprite, one world unit wide, generated so that the rig needs no assets.</summary>
    static class VrDot
    {
        static Sprite _sprite;

        public static Sprite Sprite => _sprite != null ? _sprite : _sprite = Create();

        static Sprite Create()
        {
            const int size = 64;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
            var pixels = new Color32[size * size];
            var center = (size - 1) * 0.5f;
            for (var y = 0; y < size; y++)
                for (var x = 0; x < size; x++)
                {
                    var r = Vector2.Distance(new Vector2(x, y), new Vector2(center, center)) / center;
                    var shade = (byte)(r < 0.7f ? 255 : 30); // Dark rim keeps the dot visible on white pages.
                    var alpha = (byte)(Mathf.Clamp01((1f - r) * 12f) * 255);
                    pixels[y * size + x] = new Color32(shade, shade, shade, alpha);
                }
            texture.SetPixels32(pixels);
            texture.Apply();
            return Sprite.Create(texture, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), size);
        }
    }
}
