using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace Relay.UI
{
    /// <summary>버튼 모양. Primary 채움, Secondary 채움 + 1px 테두리, Plain 채움만(꺼진 세그먼트 · 고른 라디오 줄), Text 글자만.</summary>
    public enum ButtonKind
    {
        Primary,
        Secondary,
        Plain,
        Text,
    }

    /// <summary>
    /// uGUI를 코드로 만드는 도우미. 모든 화면은 Figma 시안(1280×800)의 좌표를 그대로 쓴다:
    /// x · y는 시안 왼쪽 위에서 잰 픽셀(y는 아래로), 글자 사각형은 시안의 글자 상자와 같다.
    /// 로비와 게임 화면이 색 · 글꼴 · 버튼 모양을 여기 하나에서 가져온다.
    /// </summary>
    public static class UiKit
    {
        public const float DesignWidth = 1280f, DesignHeight = 800f;

        public static readonly Color Base = Hex(0x102B3A);
        public static readonly Color Panel = Hex(0x1D3D4E);
        public static readonly Color Accent = Hex(0x72CAE4);
        public static readonly Color Ink = Hex(0xF0F5F7);
        public static readonly Color Muted = Hex(0xAFC4CF);
        public static readonly Color Mine = Hex(0xFFCF70);
        public static readonly Color Error = Hex(0xFF7366);
        // 시안의 반투명 선은 바탕과 섞인 불투명 색으로 둔다: Linear 색 공간에서는 같은 알파가 시안보다 밝게 섞인다.
        /// <summary>보조 버튼 테두리(#AFC4CF 65%, 패널 위).</summary>
        public static readonly Color Stroke = Hex(0x7C94A2);
        /// <summary>경기장 테두리 · 중앙선(#AFC4CF 55%, 패널 위).</summary>
        public static readonly Color Rule = Hex(0x6D8895);
        /// <summary>패널 안 구분선(#AFC4CF 25%).</summary>
        public static readonly Color Divider = Hex(0x345362);
        /// <summary>슬라이더 빈 구간(#AFC4CF 35%, 바탕 위).</summary>
        public static readonly Color Track = Hex(0x47616E);
        /// <summary>그래프 0선(#AFC4CF 30%)과 윗선(20%), 바탕 위.</summary>
        public static readonly Color GraphBase = Hex(0x405967);
        public static readonly Color GraphTop = Hex(0x304957);

        private static Font _font, _bold, _display;
        private static readonly Dictionary<int, Sprite> Sprites = new Dictionary<int, Sprite>();
        /// <summary>둥근 모서리 그림을 화면 픽셀의 몇 배로 그리나. 밉맵으로 줄여 1배에서도 매끈하다.</summary>
        private const int Super = 4;

        public static Color Hex(int rgb) =>
            new Color(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f);

        /// <summary>본문 글꼴 SUIT Medium. 누락은 배포 오류이므로 즉시 알린다.</summary>
        public static Font Font => Load(ref _font, "Fonts/SUIT-Medium");

        /// <summary>제목 · 버튼 · 값에 쓰는 SUIT SemiBold.</summary>
        public static Font BoldFont => Load(ref _bold, "Fonts/SUIT-SemiBold");

        /// <summary>숫자 · 워드마크에 쓰는 Barlow Condensed.</summary>
        public static Font DisplayFont => Load(ref _display, "Fonts/BarlowCondensed-SemiBold");

        private static Font Load(ref Font cache, string path)
        {
            if (cache == null) cache = Resources.Load<Font>(path);
            if (cache == null) throw new InvalidOperationException("Required font missing: " + path);
            return cache;
        }

        // ---- 배치 ----

        public static RectTransform Child(Transform parent, string name)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            return (RectTransform)go.transform;
        }

        public static void Stretch(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
        }

        /// <summary>모든 화면이 공유하는 기준 해상도. 다른 화면비는 여백으로 남긴다.</summary>
        public static RectTransform ResolutionRoot(RectTransform canvasRoot)
        {
            var scaler = canvasRoot.GetComponent<CanvasScaler>();
            if (scaler == null) throw new InvalidOperationException("UI CanvasScaler is required");
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(DesignWidth, DesignHeight);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;
            RectTransform root = Child(canvasRoot, "Resolution1280x800");
            root.anchorMin = root.anchorMax = root.pivot = new Vector2(.5f, .5f);
            root.sizeDelta = scaler.referenceResolution;
            root.anchoredPosition = Vector2.zero;
            return root;
        }

        /// <summary>시안 좌표를 그대로 쓰는 1280×800 면. 부모가 다른 크기면 비율을 지켜 줄인다.</summary>
        public static RectTransform Design(Transform parent, string name)
        {
            RectTransform design = Child(parent, name);
            design.anchorMin = design.anchorMax = design.pivot = new Vector2(.5f, .5f);
            design.sizeDelta = new Vector2(DesignWidth, DesignHeight);
            design.gameObject.AddComponent<AspectFit>();
            return design;
        }

        public static RectTransform Rect(Transform parent, string name, float x, float y, float w, float h)
        {
            RectTransform rt = Child(parent, name);
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0, 1);
            Place(rt, x, y, w, h);
            return rt;
        }

        public static void Place(RectTransform rt, float x, float y, float w, float h)
        {
            rt.anchoredPosition = new Vector2(x, -y);
            rt.sizeDelta = new Vector2(w, h);
        }

        // ---- 그림 ----

        /// <summary>
        /// 모서리 반지름 radius(시안 px)의 9-slice 그림. stroke가 0보다 크면 그 두께의 테두리만 남긴다.
        /// 같은 값은 한 번만 만든다.
        /// </summary>
        public static Sprite Rounded(float radius, float stroke = 0f)
        {
            int key = Mathf.RoundToInt(radius * 8f) * 1024 + Mathf.RoundToInt(stroke * 8f);
            if (Sprites.TryGetValue(key, out Sprite cached) && cached != null) return cached;
            int corner = Mathf.CeilToInt(Mathf.Max(radius, stroke) * Super);
            int size = corner * 2 + Super * 2;
            float half = size * .5f, r = radius * Super, s = stroke * Super;
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    // 둥근 사각형까지의 부호 거리(안쪽이 음수). 가장자리 한 칸에 걸쳐 알파를 푼다.
                    float dx = Mathf.Abs(x + .5f - half) - (half - r), dy = Mathf.Abs(y + .5f - half) - (half - r);
                    float distance = new Vector2(Mathf.Max(dx, 0f), Mathf.Max(dy, 0f)).magnitude + Mathf.Min(Mathf.Max(dx, dy), 0f) - r;
                    float alpha = Mathf.Clamp01(.5f - distance);
                    if (s > 0f) alpha *= Mathf.Clamp01(.5f + distance + s);
                    pixels[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(alpha * 255f));
                }
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, true)
            {
                name = "UiRounded", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear,
                hideFlags = HideFlags.HideAndDontSave,
            };
            texture.SetPixels32(pixels);
            texture.Apply(true, true);
            float border = corner + Super * .5f;
            Sprite sprite = Sprite.Create(texture, new UnityEngine.Rect(0, 0, size, size), new Vector2(.5f, .5f), 100f * Super, 0,
                SpriteMeshType.FullRect, new Vector4(border, border, border, border));
            sprite.hideFlags = HideFlags.HideAndDontSave;
            Sprites[key] = sprite;
            return sprite;
        }

        public static Image Box(Transform parent, string name, float x, float y, float w, float h, Color color, float radius = 0f)
        {
            Image image = Rect(parent, name, x, y, w, h).gameObject.AddComponent<Image>();
            if (radius > 0f)
            {
                image.sprite = Rounded(radius);
                image.type = Image.Type.Sliced;
            }
            image.color = color;
            image.raycastTarget = false;
            return image;
        }

        /// <summary>target 전체를 두르는 테두리(안쪽 정렬). target과 함께 움직이고 커진다.</summary>
        public static Image Border(RectTransform target, string name, Color color, float thickness, float radius = 0f)
        {
            RectTransform rt = Child(target, name);
            Stretch(rt);
            Image image = rt.gameObject.AddComponent<Image>();
            image.sprite = Rounded(radius, thickness);
            image.type = Image.Type.Sliced;
            image.fillCenter = false;
            image.color = color;
            image.raycastTarget = false;
            return image;
        }

        public static Text Text(Transform parent, string name, string value, float x, float y, float w, float h, int size,
                                Color color, TextAnchor align = TextAnchor.MiddleLeft, Font font = null)
        {
            var text = Rect(parent, name, x, y, w, h).gameObject.AddComponent<Text>();
            text.font = font != null ? font : Font;
            text.fontSize = size;
            text.alignment = align;
            text.color = color;
            text.text = value;
            text.supportRichText = false;
            text.raycastTarget = false;
            // 시안의 글자 상자는 다른 글꼴로 잰 폭이다. 넘쳐도 자르지 않는다.
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            return text;
        }

        /// <summary>시안의 '라벨 + 값' 한 쌍(작은 흐린 라벨 아래 밝은 값). 값 글자를 돌려준다.</summary>
        public static Text Meter(Transform parent, string label, string value, float x, float y, float w)
        {
            Text(parent, "Label_" + label, label, x, y, w, 20, 14, Muted);
            return Text(parent, "Value_" + label, value, x, y + 22, w, 31, 22, Ink, TextAnchor.MiddleLeft, BoldFont);
        }

        /// <summary>왼쪽 위 심벌(패들 둘과 공)과 게임 이름.</summary>
        public static RectTransform Wordmark(Transform parent, string title)
        {
            RectTransform mark = Rect(parent, "Wordmark", 40, 24, 290, 48);
            Box(mark, "Mine", 0, 14, 4, 20, Mine);
            Box(mark, "Other", 26, 14, 4, 20, Ink);
            Box(mark, "Ball", 14, 22, 4, 4, Ink);
            Text(mark, "Title", title, 42, 9, 200, 30, 30, Ink, TextAnchor.MiddleLeft, DisplayFont);
            return mark;
        }

        // ---- 누르는 것 ----

        public static Button Button(Transform parent, string name, string label, float x, float y, float w, float h,
                                    ButtonKind kind, Action onClick, float radius = 6f, int fontSize = 18)
        {
            RectTransform rt = Rect(parent, name, x, y, w, h);
            Image fill = rt.gameObject.AddComponent<Image>();
            fill.sprite = Rounded(radius);
            fill.type = Image.Type.Sliced;
            // 글자만 버튼은 채움이 투명하다. 그래도 사각형 전체가 눌려야 한다.
            fill.canvasRenderer.cullTransparentMesh = false;
            Border(rt, "Stroke", Stroke, 1f, radius);
            Text text = Text(rt, "Label", label, 0, 0, w, h, fontSize, Ink, TextAnchor.MiddleCenter, BoldFont);
            Stretch(text.rectTransform);
            rt.gameObject.AddComponent<CanvasGroup>();
            var button = rt.gameObject.AddComponent<Button>();
            button.onClick.AddListener(() => onClick());
            SetKind(button, kind);
            return button;
        }

        public static void SetKind(Button button, ButtonKind kind)
        {
            Image fill = button.GetComponent<Image>();
            Text label = Label(button);
            fill.color = kind == ButtonKind.Primary ? Accent
                : kind == ButtonKind.Text ? new Color(Panel.r, Panel.g, Panel.b, 0f) : Panel;
            button.transform.Find("Stroke").gameObject.SetActive(kind == ButtonKind.Secondary);
            label.color = kind == ButtonKind.Primary ? Base : Ink;
            // Linear 색 공간에서는 밝은 바탕 위 어두운 글자의 가장자리가 밝게 섞여 가늘어 보인다.
            // 글꼴의 가짜 굵게는 획이 뭉개져, 같은 색을 0.3px 둘러 시안 굵기에 맞춘다.
            if (!label.TryGetComponent(out UnityEngine.UI.Outline weight))
            {
                weight = label.gameObject.AddComponent<UnityEngine.UI.Outline>();
                weight.effectColor = Base;
                weight.effectDistance = new Vector2(.3f, .3f);
                weight.useGraphicAlpha = true;
            }
            weight.enabled = kind == ButtonKind.Primary;
            // 올리면 밝아지고 누르면 어두워진다. 글자만 버튼은 글자가 강조색 쪽으로 바뀐다.
            Graphic target = kind == ButtonKind.Text ? (Graphic)label : fill;
            ColorBlock colors = button.colors;
            colors.normalColor = Color.white;
            colors.highlightedColor = kind == ButtonKind.Text ? new Color(.7f, .9f, 1f)
                : kind == ButtonKind.Primary ? new Color(1.08f, 1.08f, 1.08f) : new Color(1.3f, 1.3f, 1.3f);
            colors.selectedColor = Color.white;
            colors.pressedColor = new Color(.8f, .8f, .8f);
            colors.disabledColor = Color.white; // 못 누르는 버튼은 Enable이 통째로 흐리게 한다
            colors.fadeDuration = .08f;
            button.colors = colors;
            if (button.targetGraphic != target)
            {
                if (button.targetGraphic != null) button.targetGraphic.CrossFadeColor(Color.white, 0f, true, true);
                button.targetGraphic = target;
            }
        }

        public static Text Label(Button button) => button.transform.Find("Label").GetComponent<Text>();

        /// <summary>누를 수 있나. 못 누르면 버튼 전체(채움 · 테두리 · 글자)를 흐리게 한다.</summary>
        public static void Enable(Selectable control, bool on)
        {
            if (control.interactable == on) return;
            control.interactable = on;
            if (control.TryGetComponent(out CanvasGroup group)) group.alpha = on ? 1f : .4f;
        }

        /// <summary>
        /// 가로로 나란한 선택 버튼(세그먼트 · 탭). 고른 것은 Primary, 나머지는 off 모양이다.
        /// 누르면 그 칸을 고르고 onPick을 부른다.
        /// </summary>
        public static UiChoice Segment(Transform parent, string name, float x, float y, float w, float h, float gap,
                                       string[] labels, ButtonKind off, float radius, Action<int> onPick)
        {
            RectTransform group = Rect(parent, name, x, y, w, h);
            var buttons = new Button[labels.Length];
            float each = (w - gap * (labels.Length - 1)) / labels.Length;
            UiChoice choice = null;
            for (int i = 0; i < labels.Length; i++)
            {
                int index = i;
                buttons[i] = Button(group, labels[i], labels[i], i * (each + gap), 0, each, h, off, () =>
                {
                    choice.Select(index);
                    onPick(index);
                }, radius);
            }
            choice = new UiChoice(buttons, (button, on) => SetKind(button, on ? ButtonKind.Primary : off));
            return choice;
        }

        /// <summary>세로 라디오 목록. 고른 줄은 패널 색 바탕 + 채운 동그라미다.</summary>
        public static UiChoice RadioList(Transform parent, string name, float x, float y, float w, float rowHeight,
                                         float pitch, string[] labels, Action<int> onPick)
        {
            RectTransform group = Rect(parent, name, x, y, w, pitch * (labels.Length - 1) + rowHeight);
            var buttons = new Button[labels.Length];
            UiChoice choice = null;
            for (int i = 0; i < labels.Length; i++)
            {
                int index = i;
                Button row = Button(group, labels[i], labels[i], 0, i * pitch, w, rowHeight, ButtonKind.Text, () =>
                {
                    choice.Select(index);
                    onPick(index);
                }, 4f);
                Text label = Label(row);
                label.alignment = TextAnchor.MiddleLeft;
                label.rectTransform.offsetMin = new Vector2(56, 0);
                float top = (rowHeight - 20) * .5f;
                Image ring = Box(row.transform, "Ring", 20, top, 20, 20, Muted);
                ring.sprite = Rounded(10f, 2f);
                ring.type = Image.Type.Sliced;
                ring.fillCenter = false;
                Box(row.transform, "Dot", 25, top + 5, 10, 10, Accent, 5f);
                buttons[i] = row;
            }
            choice = new UiChoice(buttons, (button, on) =>
            {
                SetKind(button, on ? ButtonKind.Plain : ButtonKind.Text);
                button.transform.Find("Ring").GetComponent<Image>().color = on ? Accent : Muted;
                button.transform.Find("Dot").gameObject.SetActive(on);
            });
            return choice;
        }

        /// <summary>글자를 넣는 값 칸(패널 색, 모서리 4).</summary>
        public static InputField Input(Transform parent, string name, float x, float y, float w, float h, int limit,
                                       string placeholder = "")
        {
            Image fill = Box(parent, name, x, y, w, h, Panel, 4f);
            fill.raycastTarget = true;
            var field = fill.gameObject.AddComponent<InputField>();
            Text hint = Inset(Text(fill.transform, "Placeholder", placeholder, 0, 0, w, h, 20, Muted));
            Text text = Inset(Text(fill.transform, "Text", "", 0, 0, w, h, 20, Ink));
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.verticalOverflow = VerticalWrapMode.Truncate;
            field.textComponent = text;
            field.placeholder = hint;
            field.characterLimit = limit;
            field.targetGraphic = fill;
            field.selectionColor = new Color(Accent.r, Accent.g, Accent.b, .35f);
            field.caretColor = Ink;
            field.customCaretColor = true;
            fill.gameObject.AddComponent<CanvasGroup>();
            return field;
        }

        private static Text Inset(Text text)
        {
            Stretch(text.rectTransform);
            text.rectTransform.offsetMin = new Vector2(14, 0);
            text.rectTransform.offsetMax = new Vector2(-14, 0);
            return text;
        }

        /// <summary>시안의 '라벨 + 값 칸' 묶음: 라벨은 y, 칸은 그 아래 30px에 높이 52로 놓는다.</summary>
        public static InputField Field(Transform parent, string label, float x, float y, float w, int limit, string placeholder = "")
        {
            Text(parent, "Label_" + label, label, x, y, w, 22, 16, Muted);
            return Input(parent, "Input_" + label, x, y + 30, w, 52, limit, placeholder);
        }

        /// <summary>값 칸 오른쪽에 − · + 를 둔 숫자 칸. 값 글자를 돌려주고, 누르면 step(-1 또는 +1)을 부른다.</summary>
        public static Text Stepper(Transform parent, string name, float x, float y, float w, float h, Action<int> step)
        {
            Image fill = Box(parent, name, x, y, w, h, Panel, 4f);
            Text value = Text(fill.transform, "Value", "", 14, 0, w - 28, h, 20, Ink);
            float size = h - 16, top = 8;
            Button(fill.transform, "Less", "−", w - 8 - size * 2 - 8, top, size, size, ButtonKind.Secondary, () => step(-1), 4f, 20);
            Button(fill.transform, "More", "+", w - 8 - size, top, size, size, ButtonKind.Secondary, () => step(1), 4f, 20);
            return value;
        }

        /// <summary>정수 슬라이더(높이 16: 4px 선과 16px 손잡이). 손잡이 중심이 값의 자리다.</summary>
        public static Slider Slider(Transform parent, string name, float x, float y, float w, int min, int max, Action<int> onChange)
        {
            RectTransform rt = Rect(parent, name, x, y, w, 16);
            Image hit = rt.gameObject.AddComponent<Image>(); // 선 밖 위아래도 잡히게 하는 투명 판
            hit.color = Color.clear;
            hit.canvasRenderer.cullTransparentMesh = false;
            Box(rt, "Track", 0, 6, w, 4, Track, 2f);
            RectTransform fillArea = Rect(rt, "FillArea", 0, 6, w, 4);
            Image fill = Box(fillArea, "Fill", 0, 0, 0, 4, Accent, 2f);
            Stretch(fill.rectTransform);
            RectTransform handleArea = Rect(rt, "HandleArea", 0, 0, w, 16);
            Image handle = Box(handleArea, "Handle", 0, 0, 16, 16, Ink, 8f);
            handle.raycastTarget = true;
            // Slider는 가로 앵커만 값에 맞춘다. 세로는 손잡이 영역 높이를 그대로 쓴다.
            RectTransform knob = handle.rectTransform;
            knob.anchorMin = new Vector2(0, 0);
            knob.anchorMax = new Vector2(0, 1);
            knob.pivot = new Vector2(.5f, .5f);
            knob.anchoredPosition = Vector2.zero;
            knob.sizeDelta = new Vector2(16, 0);
            rt.gameObject.AddComponent<CanvasGroup>();
            var slider = rt.gameObject.AddComponent<Slider>();
            slider.fillRect = fill.rectTransform;
            slider.handleRect = knob;
            slider.targetGraphic = handle;
            slider.direction = UnityEngine.UI.Slider.Direction.LeftToRight;
            slider.wholeNumbers = true;
            slider.minValue = min;
            slider.maxValue = max;
            slider.onValueChanged.AddListener(v => onChange(Mathf.RoundToInt(v)));
            return slider;
        }

        /// <summary>400ms hover 또는 키보드 포커스 동안만 상세 설명을 표시한다. 설명을 나중에 바꿀 수 있게 컴포넌트를 돌려준다.</summary>
        public static UiTooltip Tooltip(Component target, string text)
        {
            if (target is Graphic graphic) graphic.raycastTarget = true;
            var tooltip = target.gameObject.AddComponent<UiTooltip>();
            tooltip.Description = text;
            return tooltip;
        }
    }
}
