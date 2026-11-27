using Relay.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Pong.Game
{
    /// <summary>
    /// Figma '최종 화면'의 경기 HUD. 시안(1280×800) 좌표를 그대로 옮긴다.
    /// 바탕 #102B3A, 정보 패널 없음, 중앙 점수판, 좌·우 지표, 하단 지표 4개.
    /// 경기장은 시안의 중앙 사각형(320,128)–(960,608)에 맞춘다.
    /// </summary>
    public static class MatchHud
    {
        public static readonly Color Base = Hex(0x102B3A);
        public static readonly Color Panel = Hex(0x1D3D4E);
        public static readonly Color Ink = Hex(0xF0F5F7);
        public static readonly Color Muted = Hex(0xAFC4CF);
        public static readonly Color Mine = Hex(0xFFCF70);
        public static readonly Color Accent = Hex(0x72CAE4);
        public static readonly Color Line = new Color(0.686f, 0.769f, 0.812f, 0.30f);
        public static readonly Color Rule = new Color(0.686f, 0.769f, 0.812f, 0.55f);

        /// <summary>시안 기준 경기장 사각형(1280×800 좌표).</summary>
        public const float FieldX = 320f, FieldY = 128f, FieldW = 640f, FieldH = 480f;

        private static Color Hex(int v) =>
            new Color(((v >> 16) & 0xFF) / 255f, ((v >> 8) & 0xFF) / 255f, (v & 0xFF) / 255f);

        public static RectTransform Rect(Transform parent, string name, float x, float y, float w, float h)
        {
            RectTransform rt = UiKit.Child(parent, name);
            rt.anchorMin = rt.anchorMax = new Vector2(0, 1);
            rt.pivot = new Vector2(0, 1);
            rt.anchoredPosition = new Vector2(x, -y);
            rt.sizeDelta = new Vector2(w, h);
            return rt;
        }

        public static Image Box(Transform parent, string name, float x, float y, float w, float h, Color color)
        {
            Image img = Rect(parent, name, x, y, w, h).gameObject.AddComponent<Image>();
            img.color = color;
            img.raycastTarget = false;
            return img;
        }

        public static Text Text(Transform parent, string name, string value, float x, float y, int size,
                                Color color, TextAnchor align = TextAnchor.UpperLeft, Font font = null,
                                float width = 0f)
        {
            float w = width > 0f ? width : 400f;
            RectTransform rt = Rect(parent, name, x, y, w, size + 12);
            // UiKit.Label을 쓰면 크기 없는 자식이 하나 더 생겨 줄바꿈·정렬이 어긋난다. 사각형에 바로 붙인다.
            var t = rt.gameObject.AddComponent<Text>();
            t.font = font != null ? font : UiKit.Font;
            t.fontSize = size;
            t.alignment = align;
            t.color = color;
            t.text = value;
            t.raycastTarget = false;
            t.horizontalOverflow = width > 0f ? HorizontalWrapMode.Wrap : HorizontalWrapMode.Overflow;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            return t;
        }

        /// <summary>시안의 '라벨 + 값' 한 쌍. 라벨은 흐린 작은 글씨, 값은 밝은 큰 글씨.</summary>
        public static Text Meter(Transform parent, string label, string value, float x, float y,
                                 float width, Color labelColor = default, Color valueColor = default)
        {
            if (labelColor == default) labelColor = Muted;
            if (valueColor == default) valueColor = Ink;
            Text l = Text(parent, label + "Label", label, x, y, 14, labelColor, TextAnchor.UpperLeft, null, width);
            l.name = "Label_" + label;
            Text v = Text(parent, label + "Value", value, x, y + 26, 22, valueColor,
                          TextAnchor.UpperLeft, null, width);
            v.horizontalOverflow = HorizontalWrapMode.Overflow;   // 값은 한 줄로 둔다(줄바꿈이면 지표가 겹친다)
            v.name = "Value_" + label;
            return v;
        }
    }
}
