using UnityEngine;
using UnityEngine.UI;

namespace Pong.Game
{
    /// <summary>
    /// 최근 10초 표본을 2px 선으로 그린다. 표본이 없는 구간에 0을 지어내지 않는다.
    /// 0선과 윗선 · 눈금 글자는 이 그림 밖(PongView)에 있다.
    /// </summary>
    [RequireComponent(typeof(CanvasRenderer))]
    public sealed class LabGraph : MaskableGraphic
    {
        public MetricSeries Series;
        public double Now;
        public float Maximum = 200;
        /// <summary>계단 모양(큐 길이처럼 다음 표본까지 값이 유지되는 지표).</summary>
        public bool Stepped;

        /// <summary>표본 하나가 그려질 자리(이 사각형 안 좌표). 튀는 표본 표시가 같은 계산을 쓴다.</summary>
        public Vector2 PointAt(double time, double value)
        {
            Rect rect = rectTransform.rect;
            return new Vector2(rect.xMin + (float)((time - Now + GraphScale.WindowSeconds) / GraphScale.WindowSeconds) * rect.width,
                rect.yMin + Mathf.Clamp01((float)value / Maximum) * rect.height);
        }

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            if (Series == null) return;
            bool previousValid = false;
            Vector2 previous = default;
            int drawn = 0;
            for (int i = 0; i < Series.Count; i++)
            {
                MetricSeries.Point p = Series[i];
                if (p.Time < Now - GraphScale.WindowSeconds || p.Time > Now) continue;
                Vector2 current = PointAt(p.Time, p.Value);
                if (previousValid)
                {
                    if (Stepped)
                    {
                        var corner = new Vector2(current.x, previous.y);
                        AddLine(mesh, previous, corner + Vector2.right, 2f, color);
                        AddLine(mesh, corner, current, 2f, color);
                    }
                    else AddLine(mesh, previous, current, 2f, color);
                }
                previous = current;
                previousValid = true;
                drawn++;
            }
            // 표본이 하나뿐이면 이을 선이 없다. 점으로 남긴다.
            if (drawn == 1) AddLine(mesh, previous - Vector2.right * 1.5f, previous + Vector2.right * 1.5f, 3f, color);
        }

        private static void AddLine(VertexHelper mesh, Vector2 a, Vector2 b, float width, Color tint)
        {
            Vector2 direction = b - a;
            if (direction.sqrMagnitude < .00001f) return;
            Vector2 normal = new Vector2(-direction.y, direction.x).normalized * (width * .5f);
            int start = mesh.currentVertCount;
            mesh.AddVert(a - normal, tint, Vector2.zero);
            mesh.AddVert(a + normal, tint, Vector2.zero);
            mesh.AddVert(b + normal, tint, Vector2.zero);
            mesh.AddVert(b - normal, tint, Vector2.zero);
            mesh.AddTriangle(start, start + 1, start + 2);
            mesh.AddTriangle(start, start + 2, start + 3);
        }
    }
}
