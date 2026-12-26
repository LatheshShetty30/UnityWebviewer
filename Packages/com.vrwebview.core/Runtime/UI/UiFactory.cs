using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.UI;

namespace VrWebView
{
    /// <summary>Small helpers to build uGUI from code.</summary>
    static class UiFactory
    {
        public static readonly Color Background = new Color32(24, 26, 31, 255);
        public static readonly Color KeyColor = new Color32(52, 56, 66, 255);
        public static readonly Color FieldColor = new Color32(38, 41, 49, 255);
        public static readonly Color Accent = new Color32(66, 133, 244, 255);
        public static readonly Color TextColor = new Color32(235, 237, 240, 255);

        static Font _font;
        public static Font Font => _font != null ? _font : (_font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"));

        /// <summary>A world-space canvas usable by XR ray/poke interactors and the mouse.</summary>
        public static Canvas CreateCanvas(string name, Transform parent, Vector2 size, float metresPerPixel)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var canvas = go.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.worldCamera = Camera.main;
            go.AddComponent<CanvasScaler>().dynamicPixelsPerUnit = 2f;
            go.AddComponent<GraphicRaycaster>();
            go.AddComponent<TrackedDeviceGraphicRaycaster>();
            var rect = (RectTransform)go.transform;
            rect.sizeDelta = size;
            rect.localScale = Vector3.one * metresPerPixel;
            return canvas;
        }

        /// <summary>Creates a child rect positioned from the parent's top-left corner, y pointing down.</summary>
        public static RectTransform Rect(string name, Transform parent, float x, float y, float width, float height)
        {
            var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
            rect.SetParent(parent, false);
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = new Vector2(x, -y);
            rect.sizeDelta = new Vector2(width, height);
            return rect;
        }

        public static Image Image(string name, Transform parent, float x, float y, float width, float height, Color color)
        {
            var image = Rect(name, parent, x, y, width, height).gameObject.AddComponent<Image>();
            image.color = color;
            return image;
        }

        /// <summary>A label stretched over its parent.</summary>
        public static Text Label(Transform parent, string content, int size, TextAnchor anchor = TextAnchor.MiddleCenter, float padding = 0f)
        {
            var rect = (RectTransform)new GameObject("Label", typeof(RectTransform)).transform;
            rect.SetParent(parent, false);
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = new Vector2(padding, 0f);
            rect.offsetMax = new Vector2(-padding, 0f);
            var text = rect.gameObject.AddComponent<Text>();
            text.font = Font;
            text.fontSize = size;
            text.color = TextColor;
            text.alignment = anchor;
            text.supportRichText = false;
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            text.verticalOverflow = VerticalWrapMode.Truncate;
            text.raycastTarget = false;
            text.text = content;
            return text;
        }

        public static UiButton Button(Transform parent, string label, float x, float y, float width, float height, int fontSize = 30)
        {
            var image = Image(label, parent, x, y, width, height, KeyColor);
            var button = image.gameObject.AddComponent<UiButton>();
            button.Init(image, Label(image.transform, label, fontSize));
            return button;
        }
    }
}
