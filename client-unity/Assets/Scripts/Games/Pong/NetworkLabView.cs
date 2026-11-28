using System;
using System.Globalization;
using Pong.Protocol;
using Relay.Net;
using Relay.Session;
using Relay.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Pong.Game
{
    public sealed class NetworkLabView
    {
        private sealed class Chart
        {
            public readonly Text Title, Axis;
            public readonly LabGraph Graph;
            private readonly string _unit;
            private string _name;
            private readonly float _minimum;
            public Chart(RectTransform parent, string name, string unit, MetricSeries series, Color color,
                         float minimum, string meaning)
            {
                _name = name; _unit = unit; _minimum = minimum;
                RectTransform column = UiKit.Child(parent, name);
                var width = column.gameObject.AddComponent<LayoutElement>();
                width.minWidth = width.preferredWidth = 0;
                width.flexibleWidth = 1;
                var layout = column.gameObject.AddComponent<VerticalLayoutGroup>();
                layout.childControlWidth = layout.childControlHeight = true;
                layout.childForceExpandWidth = true;
                layout.childForceExpandHeight = false;
                layout.spacing = 2;
                Title = UiKit.Label(column, name + " · —", 16);
                UiKit.Height(Title, 22);
                UiKit.Tooltip(Title, meaning);
                RectTransform graph = UiKit.Child(column, "Recent10s");
                Graph = graph.gameObject.AddComponent<LabGraph>();
                Graph.Series = series;
                Graph.color = color;
                Graph.raycastTarget = false;
                UiKit.Height(Graph, 50);
                Axis = UiKit.Label(column, "", 13);
                UiKit.Height(Axis, 20);
            }
            /// <summary>제목 앞부분(예: 길을 붙인 "RTT · UDP"). 다음 Refresh부터 쓴다.</summary>
            public void SetName(string name) => _name = name;
            public void Refresh(double now)
            {
                MetricSeries series = Graph.Series;
                float maximum = _minimum;
                for (int i = 0; i < series.Count; i++)
                    if (series[i].Time >= now - 10) maximum = Mathf.Max(maximum, Mathf.Ceil((float)series[i].Value));
                Graph.Maximum = maximum;
                Graph.Now = now;
                Graph.SetVerticesDirty();
                string value = series.Recent(now) ? series.Shown(now).ToString("F1", CultureInfo.InvariantCulture) + _unit : "—";
                Title.text = _name + " · " + value;
                Axis.text = "0–" + maximum.ToString("F0", CultureInfo.InvariantCulture) + _unit;
            }
        }
        private readonly RectTransform _panel;
        private readonly Text _summary, _breakdown, _queueWindow, _coverage, _path, _detailCounts, _interpolation;
        private readonly InputField _exportPath;
        private readonly Button _export;
        private readonly RectTransform _details;
        private readonly Button _detailToggle;
        private readonly Chart[] _charts;
        private double _refreshAt;
        public string ExportPath => _exportPath.text;

        /// <param name="stepInterpolation">보간 지연을 한 단계 줄이거나(-1) 늘린다(+1).</param>
        public NetworkLabView(RectTransform root, LabMetrics metrics, string initialPath, Action<string> export, Action<int> stepInterpolation)
        {
            _panel = UiKit.Panel(root, "NetworkLab", 0, new Vector2(.5f, 0));
            _panel.anchorMin = new Vector2(0, 0);
            _panel.anchorMax = new Vector2(1, 0);
            _panel.sizeDelta = Vector2.zero;
            var layout = _panel.GetComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(20, 20, 10, 10);
            layout.spacing = 4;
            _summary = UiKit.Label(_panel, "", 16);
            UiKit.Height(_summary, 24);
            RectTransform graphs = UiKit.Row(_panel, 96);
            _charts = new[]
            {
                new Chart(graphs, "RTT", " ms", metrics.Rtt, MatchHud.Accent, 100,
                    "Ping 왕복 시간 · 수신 스레드 도착 기준, 화면 프레임 대기 제외 · UDP 방은 UDP PING, 로비 · TCP 방은 TCP PING · 최근 10초"),
                new Chart(graphs, "Input Response Time", " ms", metrics.Response, MatchHud.Mine, 100,
                    "입력을 만든 때부터 그 입력의 결과(반영 또는 폐기)가 처음 보인 STATE가 도착할 때까지 · 건너뛴 번호도 표본 · 최근 1초 평균 · 화면 프레임 대기와 보간 지연은 들지 않습니다."),
                new Chart(graphs, "State Interarrival", " ms", metrics.Interarrival, MatchHud.Accent, 60,
                    "클라이언트가 연속 STATE를 받은 간격 · 최근 10초"),
                new Chart(graphs, "Input Queue", "", metrics.Queue, MatchHud.Accent, 4,
                    "서버 INPUT_FEEDBACK이 보고한 내 입력 큐 길이 · 최근 10초"),
            };
            _breakdown = UiKit.Label(_panel, BreakdownText(false, default, double.NaN), 15);
            UiKit.Height(_breakdown, 22);
            UiKit.Tooltip(_breakdown, "가장 최근 ack된 입력의 응답 시간 분해. 표본: 보낸 입력 중 응답 표본이 된 비율(이번 경기) · " +
                "Response: 입력 생성부터 STATE 도착까지 = Server + Network · Server: 서버 도착부터 소비까지(STATE input_wait_us) · " +
                "Align: 다음 진행 경계까지 기다린 몫(진행 맞춤 대기) · Queue: 큐에 쌓여 놓친 진행 수 × 진행 간격(큐 대기) · " +
                "Network: Response − Server. 이 입력이 서버 밖에서 보낸 시간(가는 길 + 오는 길)이며 RTT와 비슷해야 합니다 · " +
                "Client: STATE가 도착한 뒤 화면 프레임이 처리할 때까지 · Visible: Response + Client + 보간 지연.");
            _queueWindow = UiKit.Label(_panel, QueueWindowText(false, default), 15);
            UiKit.Height(_queueWindow, 22);
            UiKit.Tooltip(_queueWindow, "직전 INPUT_FEEDBACK 이후 매 tick의 소비 후 큐 길이 평균 · 최대와 그 tick 수. 서버가 집계한 값입니다.");
            _coverage = UiKit.Label(_panel, "—", 15);
            UiKit.Height(_coverage, 22);
            RectTransform actions = UiKit.Row(_panel, 30);
            actions.GetComponent<HorizontalLayoutGroup>().childForceExpandWidth = false;
            Text legend = UiKit.Label(actions, "최근 10초", 13);
            var legendWidth = legend.GetComponent<LayoutElement>();
            legendWidth.minWidth = legendWidth.preferredWidth = 0;
            legendWidth.flexibleWidth = 1;
            _interpolation = UiKit.Label(actions, "", 13, TextAnchor.MiddleRight);
            UiKit.Width(_interpolation, 130);
            UiKit.Tooltip(_interpolation, "받은 상태를 이만큼 과거로 그립니다(내 화면만). 줄이면 반응이 빨라 보이지만 STATE가 늦거나 사라질 때 움직임이 끊깁니다.");
            Button less = UiKit.Button(actions, "−", () => stepInterpolation(-1));
            UiKit.Width(less, 30);
            UiKit.Height(less, 30);
            Button more = UiKit.Button(actions, "+", () => stepInterpolation(1));
            UiKit.Width(more, 30);
            UiKit.Height(more, 30);
            _detailToggle = UiKit.Button(actions, "상세", ToggleDetails);
            UiKit.Width(_detailToggle, 64);
            UiKit.Height(_detailToggle, 30);
            _export = UiKit.Button(actions, "CSV 저장", () => export(_exportPath.text));
            UiKit.Width(_export, 104);
            UiKit.Height(_export, 30);
            _details = UiKit.Child(_panel, "Details");
            var detailsLayout = _details.gameObject.AddComponent<VerticalLayoutGroup>();
            detailsLayout.childControlWidth = detailsLayout.childControlHeight = true;
            detailsLayout.childForceExpandWidth = true;
            detailsLayout.childForceExpandHeight = false;
            detailsLayout.spacing = 4;
            _coverage.transform.SetParent(_details, false);
            _detailCounts = UiKit.Label(_details, "", 14);
            UiKit.Height(_detailCounts, 44);
            UiKit.Tooltip(_coverage, "Applied: 적용 입력 · Repeated: 이전 입력 반복 · Extra: 추가 처리 · Late dropped: 지각 폐기 · Overflow dropped: 큐 초과 폐기 · " +
                "Stopped: Budget burst에서 큐가 비어 패들을 멈춘 tick(다른 정책은 Repeated에 들어가 0)");
            UiKit.Tooltip(_detailCounts, "응답 표본: 확인 번호가 늘 때 그 사이의 모든 입력(건너뛴 번호 포함) · 분해 표본: STATE가 명시한 번호 하나 · 시각 없는 ack: 입력 생성 시각을 찾지 못한 확인.");
            RectTransform row = UiKit.Row(_details, 38);
            UiKit.Width(UiKit.Label(row, "CSV 경로", 15), 75);
            _exportPath = UiKit.Input(row, "CSV 경로", 1024);
            _exportPath.text = initialPath;
            _details.gameObject.SetActive(false);
            _path = UiKit.Label(_panel, "", 14);
            UiKit.Height(_path, 22);
            _path.gameObject.SetActive(false);
            _panel.gameObject.SetActive(false);
        }

        public void SetVisible(bool visible) => _panel.gameObject.SetActive(visible);
        private void ToggleDetails()
        {
            bool visible = !_details.gameObject.activeSelf;
            _details.gameObject.SetActive(visible);
            UiKit.SetButtonText(_detailToggle, visible ? "접기" : "상세");
        }

        public void ExportStatus(string text, bool error)
        {
            _path.text = text;
            _path.gameObject.SetActive(!string.IsNullOrEmpty(text));
            _path.color = error ? UiKit.ErrorColor : MatchHud.Ink;
        }

        public void Refresh(double now, LabMetrics metrics, IRoomSession session, PongSettings rules)
        {
            if (!_panel.gameObject.activeSelf || now < _refreshAt) return;
            _refreshAt = now + .1;
            string transport = session.Transport is RoomTransport t ? t.DisplayName() : "—";
            _summary.text = $"{transport} · {PongPolicies.Name(rules.input_policy)} · " +
                $"{session.Simulation.DelayMs} ms / ±{session.Simulation.JitterMs} ms · {session.Simulation.LossPercent}%";
            _export.interactable = metrics.Started;
            _charts[0].SetName(session.Transport is RoomTransport ? "RTT · " + transport : "RTT");
            foreach (Chart chart in _charts) chart.Refresh(now);
            _breakdown.text = BreakdownText(metrics.HasBreakdown && metrics.Response.Recent(now), metrics.LastBreakdown, metrics.ResponseCoverage);
            _queueWindow.text = QueueWindowText(metrics.HasFeedback, metrics.LastFeedback);
            string feedback = metrics.HasFeedback
                ? $"Applied {metrics.LastFeedback.AppliedTotal} · Repeated {metrics.LastFeedback.RepeatedTotal} · Extra {metrics.LastFeedback.ExtraTotal} · Late dropped {metrics.LastFeedback.LateDroppedTotal} · Overflow dropped {metrics.LastFeedback.OverflowDroppedTotal} · Stopped {metrics.LastFeedback.StoppedTotal}"
                : "—";
            _coverage.text = feedback;
            _detailCounts.text = $"seed {session.Simulation.Seed} · 응답 표본 {metrics.CumSamples} · 분해 표본 {metrics.AckSamples} · ack seq {metrics.LastAcknowledged}\n" +
                $"건너뛴 seq {metrics.SkippedSequences} · 시각 없는 ack {metrics.UnknownAcknowledgements}";
        }

        /// <summary>"Response 93 ms (표본 98%) = Server 70 (Align 4 · Queue 66) + Network 23 · Client 5 · Visible 198 ms". 모르는 몫은 —.</summary>
        public static string BreakdownText(bool has, ResponseBreakdown b, double coverage)
        {
            string sample = double.IsNaN(coverage) ? "—" : (coverage * 100).ToString("F0", CultureInfo.InvariantCulture) + "%";
            if (!has) return $"Response — (표본 {sample}) = Server — (Align — · Queue —) + Network — · Client — · Visible —";
            return $"Response {Ms(b.ResponseMs)} ms (표본 {sample}) = Server {Ms(b.ServerMs)} (Align {Ms(b.AlignMs)} · Queue {Ms(b.QueueMs)}) + " +
                $"Network {Ms(b.NetworkMs)} · Client {Ms(b.ClientMs)} · Visible {Ms(b.VisibleMs)} ms";
        }

        /// <summary>보간 지연 표시를 바꾼다.</summary>
        public void SetInterpolation(double milliseconds) =>
            _interpolation.text = "보간 " + milliseconds.ToString("F0", CultureInfo.InvariantCulture) + " ms";

        /// <summary>"Queue window 평균 1.4 · 최대 3 · 15 ticks". 피드백이 없거나 구간이 비면 —.</summary>
        public static string QueueWindowText(bool hasFeedback, PongFeedback f)
        {
            if (!hasFeedback || f.WindowTicks == 0) return "Queue window 평균 — · 최대 —";
            return "Queue window 평균 " + f.QueueWindowMean.ToString("F1", CultureInfo.InvariantCulture) +
                $" · 최대 {f.QueueDepthMax} · {f.WindowTicks} ticks";
        }

        private static string Ms(double value) =>
            double.IsNaN(value) || value < 0 ? "—" : value.ToString("F0", CultureInfo.InvariantCulture);
    }
}
