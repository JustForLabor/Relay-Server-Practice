using UnityEngine;
using UnityEngine.UI;

namespace Pong.Game
{
    /// <summary>Four bounded, timestamped series; no synthetic zeroes when a sample is absent.</summary>
    [RequireComponent(typeof(CanvasRenderer))]
    public sealed class LabGraph : MaskableGraphic
    {
        public MetricSeries Series;
        public double Now;
        public float Maximum = 200;

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            Rect rect = rectTransform.rect;
            AddLine(mesh, new Vector2(rect.xMin, rect.yMin), new Vector2(rect.xMax, rect.yMin), 1,
                MatchHud.Line);
            AddLine(mesh, new Vector2(rect.xMin, rect.yMax), new Vector2(rect.xMax, rect.yMax), 1,
                new Color(MatchHud.Muted.r, MatchHud.Muted.g, MatchHud.Muted.b, .14f));
            if (Series == null) return;
            bool previousValid = false;
            Vector2 previous = default;
            for (int i = 0; i < Series.Count; i++)
            {
                MetricSeries.Point p = Series[i];
                if (p.Time < Now - 10 || p.Time > Now) continue;
                Vector2 current = new Vector2(rect.xMin + (float)((p.Time - Now + 10) / 10) * rect.width,
                    rect.yMin + Mathf.Clamp01((float)p.Value / Maximum) * rect.height);
                if (previousValid) AddLine(mesh, previous, current, 1.7f, color);
                AddLine(mesh, current - Vector2.right * 1.3f, current + Vector2.right * 1.3f, 2.6f, color);
                previous = current;
                previousValid = true;
            }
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
