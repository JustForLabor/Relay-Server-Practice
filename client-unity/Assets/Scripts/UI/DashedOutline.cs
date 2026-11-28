using UnityEngine;
using UnityEngine.UI;

namespace Relay.UI
{
    /// <summary>사각형 둘레를 점선으로 그린다(시안의 '아직 실제가 아닌 구간' 표시). 크기가 바뀌면 점선도 다시 놓인다.</summary>
    [RequireComponent(typeof(CanvasRenderer))]
    public sealed class DashedOutline : MaskableGraphic
    {
        public float Dash = 4f, Gap = 3f, Thickness = 1f;

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            Rect r = rectTransform.rect;
            if (r.width < Thickness * 2 || r.height < Thickness * 2) return;
            float period = Dash + Gap;
            for (float x = r.xMin; x < r.xMax; x += period)
            {
                float end = Mathf.Min(x + Dash, r.xMax);
                Quad(mesh, x, r.yMax - Thickness, end, r.yMax);
                Quad(mesh, x, r.yMin, end, r.yMin + Thickness);
            }
            for (float y = r.yMax; y > r.yMin; y -= period)
            {
                float end = Mathf.Max(y - Dash, r.yMin);
                Quad(mesh, r.xMin, end, r.xMin + Thickness, y);
                Quad(mesh, r.xMax - Thickness, end, r.xMax, y);
            }
        }

        private void Quad(VertexHelper mesh, float x0, float y0, float x1, float y1)
        {
            int start = mesh.currentVertCount;
            mesh.AddVert(new Vector3(x0, y0), color, Vector2.zero);
            mesh.AddVert(new Vector3(x0, y1), color, Vector2.zero);
            mesh.AddVert(new Vector3(x1, y1), color, Vector2.zero);
            mesh.AddVert(new Vector3(x1, y0), color, Vector2.zero);
            mesh.AddTriangle(start, start + 1, start + 2);
            mesh.AddTriangle(start, start + 2, start + 3);
        }
    }
}
