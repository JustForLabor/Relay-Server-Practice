using System;
using System.Globalization;
using Pong.Protocol;
using Relay.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Pong.Game
{
    /// <summary>
    /// Metrics를 열었을 때 경기 면 오른쪽에 뜨는 카드(Figma '측정 상세 · 응답 분해', 시안 좌표 그대로).
    /// 가장 최근 확인된 입력 하나의 응답 시간을 막대로 나눠 보인다: Server, Network 다음이 Response 표시,
    /// 그 뒤 Client(프레임 대기)와 보간(점선)이 이어져 Visible에서 끝난다. 정의는 툴팁에만 쓴다.
    /// </summary>
    public sealed class NetworkLabView
    {
        public static readonly Color ServerColor = UiKit.Hex(0xAD94C4);
        public static readonly Color NetworkColor = UiKit.Accent;
        public static readonly Color ClientColor = UiKit.Hex(0xF0957E);
        /// <summary>보간 점선(#F0F5F7 55%, 패널 위).</summary>
        private static readonly Color DashColor = UiKit.Hex(0x91A2AB);
        private const float Left = 760, Right = 1192, BarWidth = Right - Left;

        private readonly RectTransform _card, _interpolation;
        private readonly Image _server, _network, _client, _marker;
        private readonly Image[] _gaps = new Image[3];
        private readonly Text _total, _responseLabel, _visibleLabel;
        private readonly Text _serverValue, _networkValue, _clientValue, _interpolationValue;
        private readonly Text _tickLate, _queueWindow, _queueTicks, _counts, _drops, _samples, _status;
        private readonly UiTooltip _serverTip, _countsTip, _samplesTip;
        private readonly Button _export;
        private double _refreshAt;

        /// <param name="parent">경기 면(PongView.MatchSurface).</param>
        /// <param name="csvPath">CSV 저장 버튼 툴팁에 보일 저장 경로.</param>
        /// <param name="stepInterpolation">보간 지연을 한 단계 줄이거나(-1) 늘린다(+1).</param>
        public NetworkLabView(RectTransform parent, string csvPath, Action export, Action<int> stepInterpolation)
        {
            _card = UiKit.Rect(parent, "MetricsCard", 0, 0, UiKit.DesignWidth, UiKit.DesignHeight);
            UiKit.Box(_card, "Panel", 736, 152, 480, 432, UiKit.Panel);

            Text title = UiKit.Text(_card, "Title", "Response Time", Left, 176, 156, 31, 22, UiKit.Ink, TextAnchor.MiddleLeft, UiKit.BoldFont);
            UiKit.Tooltip(title, "가장 최근 확인된 입력 하나의 응답 시간 분해. Response: 입력 생성부터 그 입력을 확인한 STATE 도착까지 = Server + Network. " +
                "Visible: Response + Client + 보간. 그 입력이 화면에 그려지기 시작하는 대략의 시각입니다.");
            _total = UiKit.Text(_card, "Total", "—", Right - 150, 176, 150, 31, 22, UiKit.Ink, TextAnchor.MiddleRight, UiKit.BoldFont);
            _responseLabel = UiKit.Text(_card, "ResponseLabel", "", Left, 213, 105, 22, 16, UiKit.Mine);
            _visibleLabel = UiKit.Text(_card, "VisibleLabel", "", Right - 200, 213, 200, 22, 16, UiKit.Muted, TextAnchor.MiddleRight);

            // 막대 양 끝은 시안처럼 살짝 둥글다. 칸들은 사각형이라 막대 전체를 둥근 틀로 잘라 낸다.
            Image barShape = UiKit.Box(_card, "Bar", Left, 243, BarWidth, 16, Color.white, 3f);
            barShape.gameObject.AddComponent<Mask>().showMaskGraphic = false;
            RectTransform bar = barShape.rectTransform;
            _interpolation = UiKit.Rect(bar, "Interpolation", 0, 0, BarWidth, 16);
            var dashes = _interpolation.gameObject.AddComponent<DashedOutline>();
            dashes.color = DashColor;
            dashes.raycastTarget = false;
            _server = UiKit.Box(bar, "Server", 0, 0, 0, 16, ServerColor);
            _network = UiKit.Box(bar, "Network", 0, 0, 0, 16, NetworkColor);
            _client = UiKit.Box(bar, "Client", 0, 0, 0, 16, ClientColor);
            for (int i = 0; i < _gaps.Length; i++) _gaps[i] = UiKit.Box(bar, "Gap", 0, 0, 2, 16, UiKit.Panel);
            _marker = UiKit.Box(_card, "ResponseMarker", Left, 239, 1, 24, UiKit.Mine);

            _serverValue = Legend(0, "Server", ServerColor, out Text serverLabel);
            _serverTip = UiKit.Tooltip(serverLabel, "");
            _networkValue = Legend(1, "Network", NetworkColor, out Text networkLabel);
            UiKit.Tooltip(networkLabel, "Response − Server. 이 입력이 서버 밖에서 보낸 시간(가는 길 + 오는 길)이며 RTT와 비슷해야 합니다.");
            _clientValue = Legend(2, "Client", ClientColor, out Text clientLabel);
            UiKit.Tooltip(clientLabel, "STATE가 도착한 뒤 화면 프레임이 처리할 때까지 기다린 시간. Response에 들지 않습니다.");
            _interpolationValue = Legend(3, "보간", Color.clear, out Text interpolationLabel);
            UiKit.Tooltip(interpolationLabel, "받은 상태를 이만큼 과거로 그립니다(내 화면만). 줄이면 반응이 빨라 보이지만 STATE가 늦거나 사라질 때 움직임이 끊깁니다.");
            Button less = UiKit.Button(_card, "InterpolationLess", "−", 1140, 267, 24, 24, ButtonKind.Secondary, () => stepInterpolation(-1), 4f, 16);
            Button more = UiKit.Button(_card, "InterpolationMore", "+", 1168, 267, 24, 24, ButtonKind.Secondary, () => stepInterpolation(1), 4f, 16);
            UiKit.Tooltip(less, "보간 지연을 진행 한 칸(1/30초) 줄입니다");
            UiKit.Tooltip(more, "보간 지연을 진행 한 칸(1/30초) 늘립니다 · 최대 300 ms");

            UiKit.Box(_card, "Divider1", Left, 322, BarWidth, 1, UiKit.Divider);
            UiKit.Text(_card, "TickTitle", "서버 tick", Left, 328, 100, 20, 14, UiKit.Muted);
            _tickLate = UiKit.Meter(_card, "Tick 지연", "—", Left, 354, 190);
            UiKit.Tooltip(_tickLate, "가장 최근 STATE를 만든 서버 진행이 예정 시각보다 늦게 시작한 시간");
            _queueWindow = UiKit.Meter(_card, "Queue window", "—", 982, 354, 210);
            UiKit.Tooltip(_queueWindow, "직전 INPUT_FEEDBACK 이후 매 tick의 소비 후 큐 길이 평균 · 최대와 그 tick 수. 서버가 집계한 값입니다.");
            _queueTicks = UiKit.Text(_card, "QueueTicks", "", 982, 409, 190, 22, 16, UiKit.Muted);

            UiKit.Box(_card, "Divider2", Left, 437, BarWidth, 1, UiKit.Divider);
            _counts = UiKit.Text(_card, "Counts", "", Left, 444, BarWidth, 22, 16, UiKit.Muted);
            _drops = UiKit.Text(_card, "Drops", "", Left, 466, BarWidth, 22, 16, UiKit.Muted);
            _samples = UiKit.Text(_card, "Samples", "", Left, 488, BarWidth, 22, 16, UiKit.Muted);
            _countsTip = UiKit.Tooltip(_counts, "");
            UiKit.Tooltip(_drops, "Late: 지각해서 버린 입력 · Overflow: 큐가 가득 차 버린 입력. 경기 시작부터의 서버 누계입니다.");
            _samplesTip = UiKit.Tooltip(_samples, "");

            _export = UiKit.Button(_card, "CsvButton", "CSV 저장", Left, 516, 160, 44, ButtonKind.Primary, export);
            UiKit.Tooltip(_export, "이번 경기의 측정 기록을 저장합니다 · " + csvPath);
            _status = UiKit.Text(_card, "CsvStatus", "", 936, 516, 256, 44, 16, UiKit.Accent);
            ShowBreakdown(false, default);
            _card.gameObject.SetActive(false);
        }

        /// <summary>범례 한 칸: 색 견본 + 이름, 그 아래 값. 색이 투명이면 견본을 점선 네모로 그린다(보간).</summary>
        private Text Legend(int column, string name, Color swatch, out Text label)
        {
            float x = Left + column * 111;
            if (swatch.a > 0f) UiKit.Box(_card, name + "Swatch", x, 274, 10, 10, swatch);
            else
            {
                var dashes = UiKit.Rect(_card, name + "Swatch", x, 274, 10, 10).gameObject.AddComponent<DashedOutline>();
                dashes.Dash = dashes.Gap = 2f;
                dashes.color = DashColor;
                dashes.raycastTarget = false;
            }
            label = UiKit.Text(_card, name + "Label", name, x + 16, 269, 60, 20, 14, UiKit.Muted);
            label.rectTransform.sizeDelta = new Vector2(label.preferredWidth, 20);
            return UiKit.Text(_card, name + "Value", "—", x, 291, 99, 25, 18, UiKit.Ink, TextAnchor.MiddleLeft, UiKit.BoldFont);
        }

        public bool Visible => _card.gameObject.activeSelf;

        public void SetVisible(bool visible)
        {
            if (Visible == visible) return;
            _card.gameObject.SetActive(visible);
            _refreshAt = 0;
        }

        public void ExportStatus(string text, bool error)
        {
            _status.text = text;
            _status.color = error ? UiKit.Error : UiKit.Accent;
        }

        /// <summary>보간 지연 표시를 바꾼다.</summary>
        public void SetInterpolation(double milliseconds) => _interpolationValue.text = Ms(milliseconds) + " ms";

        /// <param name="tickLateMs">가장 최근 STATE의 tick 지연(ms). 아직 없으면 NaN.</param>
        public void Refresh(double now, LabMetrics metrics, int seed, double tickLateMs)
        {
            if (!Visible || now < _refreshAt) return;
            _refreshAt = now + .1;
            UiKit.Enable(_export, metrics.Started);
            ShowBreakdown(metrics.HasBreakdown && metrics.Response.Recent(now), metrics.LastBreakdown);
            _tickLate.text = double.IsNaN(tickLateMs) ? "—" : tickLateMs.ToString("F1", CultureInfo.InvariantCulture) + " ms";

            PongFeedback f = metrics.LastFeedback;
            bool window = metrics.HasFeedback && f.WindowTicks > 0;
            _queueWindow.text = window
                ? "평균 " + f.QueueWindowMean.ToString("F1", CultureInfo.InvariantCulture) + " · 최대 " + f.QueueDepthMax
                : "—";
            _queueTicks.text = window ? f.WindowTicks + " ticks" : "";
            bool fed = metrics.HasFeedback;
            _counts.text = $"Applied {Count(fed, f.AppliedTotal)} · Repeated {Count(fed, f.RepeatedTotal)} · Extra {Count(fed, f.ExtraTotal)} ·";
            _drops.text = $"Late / Overflow {Count(fed, f.LateDroppedTotal)} / {Count(fed, f.OverflowDroppedTotal)}";
            _samples.text = $"Samples {Count(true, (uint)metrics.CumSamples)} · Skipped {Count(true, metrics.SkippedSequences)} · Seed {seed}";
            _countsTip.Description = "Applied: 적용한 입력 · Repeated: 큐가 비어 이전 입력을 반복한 tick · Extra: 한 tick에 더 처리한 입력. 경기 시작부터의 서버 누계입니다. " +
                $"Stopped {Count(fed, f.StoppedTotal)}: Burst Budget에서 큐가 비어 패들을 멈춘 tick.";
            double coverage = metrics.ResponseCoverage;
            _samplesTip.Description = "Samples: 응답 시간 표본 수. 확인 번호가 늘 때 그 사이의 모든 입력(건너뛴 번호 포함) · Skipped: STATE가 직접 확인하지 않고 건너뛴 번호 · Seed: 내 환경 난수 시드. " +
                $"분해 표본 {metrics.AckSamples} · 표본 비율 {(double.IsNaN(coverage) ? "—" : (coverage * 100).ToString("F0", CultureInfo.InvariantCulture) + "%")} · " +
                $"ack seq {metrics.LastAcknowledged} · 시각 없는 ack {metrics.UnknownAcknowledgements}";
        }

        /// <summary>막대 · 범례 · 위 글자를 분해 하나로 채운다. 없으면 빈 점선 막대와 "—".</summary>
        private void ShowBreakdown(bool has, ResponseBreakdown b)
        {
            ResponseBar bar = has ? ResponseBar.Layout(b, BarWidth) : default;
            bool drawn = has && bar.Total > 0;
            _server.gameObject.SetActive(drawn);
            _network.gameObject.SetActive(drawn);
            _client.gameObject.SetActive(drawn);
            _marker.gameObject.SetActive(drawn);
            foreach (Image gap in _gaps) gap.gameObject.SetActive(drawn);
            _total.text = has ? Ms(b.ResponseMs) + " ms" : "—";
            _serverValue.text = has ? Ms(b.ServerMs) + " ms" : "—";
            _networkValue.text = has ? Ms(b.NetworkMs) + " ms" : "—";
            _clientValue.text = has ? Ms(b.ClientMs) + " ms" : "—";
            _serverTip.Description = "입력이 서버에 도착한 뒤 소비될 때까지(STATE input_wait_us). " +
                (has ? $"Align {Ms(b.AlignMs)} ms + Queue {Ms(b.QueueMs)} ms. " : "") +
                "Align: 다음 진행 경계까지 기다린 몫 · Queue: 큐에 쌓여 놓친 진행 수 × 진행 간격.";
            if (!drawn)
            {
                UiKit.Place(_interpolation, 0, 0, BarWidth, 16);
                _responseLabel.text = _visibleLabel.text = "";
                return;
            }
            // 칸 경계는 화면 픽셀에 맞춘다: 어긋나면 2px 틈과 글자가 흐려진다.
            float serverEnd = Mathf.Round(bar.Server), responseX = Mathf.Round(bar.ResponseX);
            float clientEnd = Mathf.Round(bar.ResponseX + bar.Client);
            UiKit.Place(_server.rectTransform, 0, 0, serverEnd, 16);
            UiKit.Place(_network.rectTransform, serverEnd, 0, responseX - serverEnd, 16);
            UiKit.Place(_client.rectTransform, responseX, 0, clientEnd - responseX, 16);
            UiKit.Place(_interpolation, clientEnd, 0, BarWidth - clientEnd, 16);
            UiKit.Place(_gaps[0].rectTransform, serverEnd - 1, 0, 2, 16);
            UiKit.Place(_gaps[1].rectTransform, responseX - 1, 0, 2, 16);
            UiKit.Place(_gaps[2].rectTransform, clientEnd - 1, 0, 2, 16);
            UiKit.Place(_marker.rectTransform, Left + responseX - 1, 239, 1, 24);
            _visibleLabel.text = "Visible " + Ms(b.VisibleMs);
            _responseLabel.text = "Response " + Ms(b.ResponseMs);
            // Response 글자는 표시선에서 시작한다. Visible 글자와 겹칠 만큼 오른쪽이면 그 앞에서 끝나게 당긴다.
            float limit = Right - _visibleLabel.preferredWidth - 12 - _responseLabel.preferredWidth;
            _responseLabel.rectTransform.anchoredPosition =
                new Vector2(Mathf.Round(Mathf.Max(Left, Mathf.Min(Left + responseX, limit))), -213);
        }

        private static string Count(bool known, uint value) => known ? value.ToString("N0", CultureInfo.InvariantCulture) : "—";

        private static string Ms(double value) =>
            double.IsNaN(value) || value < 0 ? "—" : value.ToString("F0", CultureInfo.InvariantCulture);
    }
}
