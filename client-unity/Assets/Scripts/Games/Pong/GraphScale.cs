namespace Pong.Game
{
    /// <summary>
    /// 최근 10초 그래프의 세로 눈금. 그래프마다 보통 범위에 맞는 단계 목록을 따로 두어,
    /// 평소 값이 바닥에 눌리지 않게 한다(RTT 20ms를 500ms 눈금에 그리지 않는다).
    /// </summary>
    public static class GraphScale
    {
        public const double WindowSeconds = 10;
        public static readonly float[] Milliseconds = { 25, 50, 100, 200, 500 };
        public static readonly float[] Response = { 50, 100, 200, 500, 1000 };
        public static readonly float[] Queue = { 4, 8 };

        /// <summary>최댓값의 1.1배 이상인 가장 작은 단계. 목록을 넘는 값이면 마지막 단계를 두 배씩 늘린다.</summary>
        public static float Top(double max, float[] steps)
        {
            double need = max * 1.1;
            foreach (float step in steps)
                if (step >= need) return step;
            float top = steps[steps.Length - 1];
            while (top < need) top *= 2;
            return top;
        }

        /// <summary>최근 10초 표본의 최댓값과 그 시각. 표본이 없으면 false.</summary>
        public static bool Peak(MetricSeries series, double now, out MetricSeries.Point peak, out double mean, out int count)
        {
            peak = default;
            double sum = 0;
            count = 0;
            for (int i = 0; i < series.Count; i++)
            {
                MetricSeries.Point p = series[i];
                if (p.Time < now - WindowSeconds || p.Time > now) continue;
                if (count == 0 || p.Value > peak.Value) peak = p;
                sum += p.Value;
                count++;
            }
            mean = count == 0 ? 0 : sum / count;
            return count > 0;
        }

        /// <summary>
        /// 튀는 표본인가: 표본이 5개 이상이고 최댓값이 창 평균의 2배 이상일 때만 그래프에 점과 값을 붙인다.
        /// 평소 흔들림에는 붙이지 않는다.
        /// </summary>
        public static bool IsSpike(double peak, double mean, int count) => count >= 5 && mean > 0 && peak >= mean * 2;
    }
}
