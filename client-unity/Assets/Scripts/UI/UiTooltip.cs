using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Relay.UI
{
    /// <summary>Local, non-blocking disclosure; no persistent help text in the HUD.</summary>
    public sealed class UiTooltip : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler,
        ISelectHandler, IDeselectHandler
    {
        public string Description { get; set; }
        private bool _hovered, _focused;
        private float _showAt;
        private RectTransform _panel;
        private RectTransform _canvasRoot;
        private Text _text;

        public void OnPointerEnter(PointerEventData eventData) => Arm(true, false);
        public void OnPointerExit(PointerEventData eventData)
        {
            _hovered = _focused = false;
            Hide();
        }
        public void OnSelect(BaseEventData eventData) => Arm(false, true);
        public void OnDeselect(BaseEventData eventData)
        {
            _focused = false;
            Hide();
        }

        private void Arm(bool hover, bool focus)
        {
            _hovered |= hover;
            _focused |= focus;
            _showAt = Time.unscaledTime + .4f;
        }

        private void Update()
        {
            if ((!_hovered && !_focused) || Time.unscaledTime < _showAt || string.IsNullOrEmpty(Description))
                return;
            if (_panel == null) CreatePanel();
            if (_panel == null) return;
            if (!_panel.gameObject.activeSelf)
            {
                _text.text = Description;
                _panel.sizeDelta = new Vector2(340f, _text.preferredHeight + 24f);
                Position();
                _panel.gameObject.SetActive(true);
            }
            _panel.SetAsLastSibling();
        }

        private void CreatePanel()
        {
            Canvas canvas = GetComponentInParent<Canvas>();
            if (canvas == null) return;
            _canvasRoot = (RectTransform)canvas.rootCanvas.transform;
            _panel = UiKit.Child(_canvasRoot, "Tooltip");
            _panel.anchorMin = _panel.anchorMax = new Vector2(.5f, .5f);
            _panel.pivot = new Vector2(0, 1);
            _panel.sizeDelta = new Vector2(340, 100);
            _panel.gameObject.AddComponent<Image>().color = UiKit.PanelColor;
            var group = _panel.gameObject.AddComponent<CanvasGroup>();
            group.blocksRaycasts = false;
            group.interactable = false;
            _text = UiKit.Label(_panel, Description, 16);
            _text.supportRichText = false;
            _text.alignment = TextAnchor.UpperLeft;
            UiKit.Stretch((RectTransform)_text.transform);
            ((RectTransform)_text.transform).offsetMin = new Vector2(12, 12);
            ((RectTransform)_text.transform).offsetMax = new Vector2(-12, -12);
            _panel.gameObject.SetActive(false);
        }

        private void Position()
        {
            var source = (RectTransform)transform;
            Vector3 top = source.TransformPoint(new Vector3(source.rect.xMin, source.rect.yMax, 0));
            Vector3 local = _canvasRoot.InverseTransformPoint(top);
            Rect bounds = _canvasRoot.rect;
            float x = Mathf.Clamp(local.x, bounds.xMin + 12, bounds.xMax - _panel.rect.width - 12);
            float y = local.y + _panel.rect.height + 12;
            if (y > bounds.yMax - 12) y = local.y - source.rect.height - 12;
            y = Mathf.Clamp(y, bounds.yMin + _panel.rect.height + 12, bounds.yMax - 12);
            _panel.anchoredPosition = new Vector2(x, y);
        }

        private void Hide()
        {
            if (_panel != null) _panel.gameObject.SetActive(false);
        }
        private void OnDisable()
        {
            _hovered = _focused = false;
            Hide();
        }
        private void OnDestroy()
        {
            if (_panel != null) Destroy(_panel.gameObject);
        }
    }
}
