using UnityEngine;

namespace Relay.UI
{
    /// <summary>
    /// 시안(1280×800)을 부모 크기에 맞춰 비율 유지로 줄인다. 같은 구도가 어떤 창에서도 유지되어
    /// 중앙을 기준으로 가로·세로 중 작은 배율을 써서 잘림과 비율 왜곡을 막는다.
    /// </summary>
    [ExecuteAlways]
    public sealed class AspectFit : MonoBehaviour
    {
        public Vector2 Reference = new Vector2(UiKit.DesignWidth, UiKit.DesignHeight);

        private RectTransform _rt;
        private Vector2 _parentSize = new Vector2(-1, -1);
        private Vector2 _referenceSize;

        private void Awake() => _rt = (RectTransform)transform;

        private void OnEnable() => Apply();

        private void Update() => Apply();

        private void OnRectTransformDimensionsChange() => Apply();

        private void Apply()
        {
            if (_rt == null) _rt = (RectTransform)transform;
            RectTransform parent = _rt.parent as RectTransform;
            if (parent == null || parent.rect.width <= 0f || parent.rect.height <= 0f) return;
            Vector2 size = parent.rect.size;
            if (_parentSize == size && _referenceSize == Reference) return;
            _parentSize = size;
            _referenceSize = Reference;
            float scale = Mathf.Min(size.x / Reference.x, size.y / Reference.y);
            _rt.localScale = new Vector3(scale, scale, 1f);
        }
    }
}
