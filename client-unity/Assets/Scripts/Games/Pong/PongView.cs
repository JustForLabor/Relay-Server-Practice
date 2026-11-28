using System;
using System.Globalization;
using Pong.Protocol;
using Relay.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Pong.Game
{
    /// <summary>
    /// Figma '04 경기' · '측정 상세' · '05 결과'를 시안 좌표(1280×800) 그대로 옮긴 화면.
    /// 경기 면(점수 · 경기장 · 좌우 지표 · 아래 그래프)과 결과 면이 한 Design1280 아래에 있고 둘 중 하나만 보인다.
    /// Metrics를 열면 경기장이 왼쪽으로 줄고 좌우 지표가 숨는다. 오른쪽 카드는 NetworkLabView가 경기 면에 그린다.
    /// </summary>
    public sealed class PongView
    {
        /// <summary>시안의 경기장 사각형: Metrics를 닫았을 때와 열었을 때.</summary>
        public static readonly Rect FieldClosed = new Rect(320, 128, 640, 480);
        public static readonly Rect FieldOpen = new Rect(64, 152, 576, 432);

        /// <summary>아래 그래프 한 칸: 라벨 · 지금 값 · 눈금(0과 윗값) · 최근 10초 선 · 튀는 표본 표시.</summary>
        private sealed class MiniMetric
        {
            private readonly LabGraph _graph;
            private readonly Text _value, _top, _spikeValue;
            private readonly RectTransform _spikeDot;
            private readonly string _unit;
            private readonly float[] _steps;
            private readonly bool _markSpike;
            private double _shown = double.NaN, _spikeShown = double.NaN;
            private float _topShown = -1;

            public MiniMetric(RectTransform parent, string label, string unit, float x, Color color, float[] steps,
                              bool stepped, string meaning)
            {
                _unit = unit;
                _steps = steps;
                _markSpike = !stepped;
                Text title = UiKit.Text(parent, label + "Label", label, x, 654, 160, 22, 16, UiKit.Muted);
                title.rectTransform.sizeDelta = new Vector2(title.preferredWidth, 22);
                UiKit.Tooltip(title, meaning);
                _value = UiKit.Text(parent, label + "Value", "—", x + title.preferredWidth + 12, 654, 80, 22, 22,
                    UiKit.Ink, TextAnchor.MiddleLeft, UiKit.DisplayFont);
                _top = UiKit.Text(parent, label + "Top", "", x, 679, 38, 15, 11, UiKit.Muted, TextAnchor.MiddleRight);
                UiKit.Text(parent, label + "Zero", "0", x, 735, 38, 15, 11, UiKit.Muted, TextAnchor.MiddleRight);
                UiKit.Box(parent, label + "TopLine", x + 44, 686, 232, 1, UiKit.GraphTop);
                UiKit.Box(parent, label + "BaseLine", x + 44, 742, 232, 1, UiKit.GraphBase);
                RectTransform plot = UiKit.Rect(parent, label + "Graph", x + 44, 686, 232, 56);
                _graph = plot.gameObject.AddComponent<LabGraph>();
                _graph.color = color;
                _graph.raycastTarget = false;
                _graph.Stepped = stepped;
                _spikeDot = UiKit.Box(plot, "SpikeDot", 0, 0, 4, 4, color, 2f).rectTransform;
                _spikeDot.pivot = new Vector2(.5f, .5f);
                _spikeValue = UiKit.Text(plot, "SpikeValue", "", 0, 0, 40, 15, 11, color);
                _spikeDot.gameObject.SetActive(false);
                _spikeValue.gameObject.SetActive(false);
            }

            public void Refresh(MetricSeries series, double now)
            {
                _graph.Series = series;
                _graph.Now = now;
                bool any = GraphScale.Peak(series, now, out MetricSeries.Point peak, out double mean, out int count);
                float top = GraphScale.Top(any ? peak.Value : 0, _steps);
                _graph.Maximum = top;
                _graph.SetVerticesDirty();
                if (top != _topShown)
                {
                    _topShown = top;
                    _top.text = top.ToString("F0", CultureInfo.InvariantCulture) + _unit;
                }
                MarkSpike(_markSpike && any && GraphScale.IsSpike(peak.Value, mean, count), peak);
                double shown = series.Recent(now) ? Math.Round(series.Shown(now)) : double.NaN;
                if (_shown.Equals(shown)) return;
                _shown = shown;
                _value.text = Format(shown, _unit);
            }

            /// <summary>튀는 표본 자리에 점을 찍고 옆에 값을 쓴다. 오른쪽 끝에서는 글자를 점 왼쪽에 둔다.</summary>
            private void MarkSpike(bool on, MetricSeries.Point peak)
            {
                if (_spikeDot.gameObject.activeSelf != on)
                {
                    _spikeDot.gameObject.SetActive(on);
                    _spikeValue.gameObject.SetActive(on);
                }
                if (!on) return;
                Vector2 at = _graph.PointAt(peak.Time, peak.Value);
                _spikeDot.anchoredPosition = at;
                bool flip = at.x > _graph.rectTransform.rect.width - 36;
                RectTransform label = _spikeValue.rectTransform;
                label.pivot = new Vector2(flip ? 1 : 0, .5f);
                label.anchoredPosition = at + new Vector2(flip ? -4 : 4, 1.5f);
                _spikeValue.alignment = flip ? TextAnchor.MiddleRight : TextAnchor.MiddleLeft;
                double value = Math.Round(peak.Value);
                if (_spikeShown.Equals(value)) return;
                _spikeShown = value;
                _spikeValue.text = value.ToString("F0", CultureInfo.InvariantCulture);
            }
        }

        private readonly RectTransform _hud, _design, _match, _side, _field, _result;
        private readonly Image _ball, _paddle0, _paddle1;
        private readonly Text _scoreLeft, _scoreRight, _role;
        private readonly Text _transportValue, _policyValue, _winValue, _simValue, _lossValue;
        private readonly Button _metricsButton, _rematch;
        private readonly MiniMetric _rtt, _response, _interarrival, _queue;
        private readonly Text _resultTitle, _resultLeft, _resultRight, _resultLeftLabel, _resultRightLabel;
        private readonly Text _resultLeftVote, _resultRightVote, _resultRtt, _resultResponse, _resultQueue, _csvStatus;
        private PongSettings _rules = new PongSettings();
        private int _mySlot;
        private bool _resultHudScore, _metricsOpen;
        private int _shownScore0 = -1, _shownScore1 = -1;
        private int _delayMs = -1, _jitterMs = -1, _lossPercent = -1;
        private float _fieldScale = .8f;

        /// <summary>경기 면. Metrics 카드가 여기에 그려진다.</summary>
        public RectTransform MatchSurface => _match;

        public PongView(Camera cam, RectTransform uiRoot, string title, Action onRematch, Action onLeave,
                        Action onMetrics = null, Action onSaveCsv = null)
        {
            // The camera only clears the window. Overlay UI owns every visible game element.
            cam.rect = new Rect(0, 0, 1, 1);
            cam.backgroundColor = UiKit.Base;
            cam.clearFlags = CameraClearFlags.SolidColor;
            _hud = UiKit.Child(uiRoot, "PongHud");
            UiKit.Stretch(_hud);
            _hud.SetAsFirstSibling();
            _design = UiKit.Design(_hud, "Design1280");
            UiKit.Wordmark(_design, title);

            _match = UiKit.Rect(_design, "Match", 0, 0, UiKit.DesignWidth, UiKit.DesignHeight);
            // 점수는 가운데 쌍점에서 바깥으로 자란다: 두 자리 점수도 쌍점을 밀지 않는다.
            _scoreLeft = UiKit.Text(_match, "ScoreLeft", "0", 510, 16, 100, 76, 76, UiKit.Ink,
                TextAnchor.MiddleRight, UiKit.DisplayFont);
            UiKit.Text(_match, "ScoreColon", ":", 620, 31, 40, 46, 46, UiKit.Muted, TextAnchor.MiddleCenter, UiKit.DisplayFont);
            _scoreRight = UiKit.Text(_match, "ScoreRight", "0", 670, 16, 100, 76, 76, UiKit.Ink,
                TextAnchor.MiddleLeft, UiKit.DisplayFont);
            // 경기 중에도 방에서 나갈 수 있어야 한다: 결과 화면의 방 나가기는 경기가 끝나야 보인다.
            Button leave = UiKit.Button(_match, "LeaveButton", "나가기", 972, 28, 108, 44, ButtonKind.Secondary, onLeave);
            UiKit.Tooltip(leave, "방에서 나가 방 목록으로 돌아갑니다. 경기 중이면 경기가 끝납니다.");
            _metricsButton = UiKit.Button(_match, "MetricsButton", "Metrics", 1092, 28, 148, 44, ButtonKind.Secondary,
                () => onMetrics?.Invoke());
            UiKit.Tooltip(_metricsButton, "응답 시간 분해 · 서버 처리 계수 · CSV 저장");

            _field = UiKit.Rect(_match, "PongField", FieldClosed.x, FieldClosed.y, FieldClosed.width, FieldClosed.height);
            Image fill = _field.gameObject.AddComponent<Image>();
            fill.color = UiKit.Panel;
            fill.raycastTarget = false;
            for (float y = 12; y + 14 <= FieldClosed.height; y += 30)
                UiKit.Box(_field, "CenterDash", FieldClosed.width / 2 - 1, y, 2, 14, UiKit.Rule);
            _paddle0 = Piece("Paddle0");
            _paddle1 = Piece("Paddle1");
            _ball = Piece("Ball");
            UiKit.Border(_field, "Border", UiKit.Rule, 2f);

            _side = UiKit.Rect(_match, "Side", 0, 0, UiKit.DesignWidth, UiKit.DesignHeight);
            _transportValue = UiKit.Meter(_side, "Transport", "—", 64, 168, 232);
            _policyValue = UiKit.Meter(_side, "Input Buffer", "—", 64, 252, 232);
            _role = UiKit.Meter(_side, "나", "—", 64, 336, 232);
            _winValue = UiKit.Meter(_side, "승리 점수", "—", 1000, 168, 240);
            _simValue = UiKit.Meter(_side, "Simulation", "—", 1000, 252, 240);
            _lossValue = UiKit.Meter(_side, "Packet Loss", "—", 1000, 336, 240);
            UiKit.Tooltip(_transportValue, "이 방의 게임 입력 · 상태가 오가는 길. 방 · 득점 등 신뢰 메시지는 항상 TCP입니다.");
            UiKit.Tooltip(_policyValue, "서버가 이 방의 입력 큐를 처리하는 공통 정책");
            UiKit.Tooltip(_simValue, "이 클라이언트에 적용한 지연 / 지터. 실제 측정 지연과는 다릅니다.");
            UiKit.Tooltip(_lossValue, "이 클라이언트의 UDP 게임 프레임에 적용한 손실률. TCP에는 적용하지 않습니다.");
            UiKit.Text(_side, "Hint", "방향키 이동", 64, 576, 200, 20, 14, UiKit.Muted);

            _rtt = new MiniMetric(_match, "RTT", " ms", 64, UiKit.Accent, GraphScale.Milliseconds, false,
                "Ping 왕복 시간 · 수신 스레드 도착 기준, 화면 프레임 대기 제외 · UDP 방은 UDP PING, 로비 · TCP 방은 TCP PING · 최근 10초");
            _response = new MiniMetric(_match, "Input Response Time", " ms", 356, UiKit.Mine, GraphScale.Response, false,
                "입력을 만든 때부터 그 입력의 결과(반영 또는 폐기)가 처음 보인 STATE가 도착할 때까지 · 건너뛴 번호도 표본 · 최근 1초 평균 · 화면 프레임 대기와 보간 지연은 들지 않습니다.");
            _interarrival = new MiniMetric(_match, "State Interarrival", " ms", 648, UiKit.Ink, GraphScale.Milliseconds, false,
                "클라이언트가 연속 STATE를 받은 간격 · 최근 10초");
            _queue = new MiniMetric(_match, "Input Queue", "", 940, UiKit.Muted, GraphScale.Queue, true,
                "서버 INPUT_FEEDBACK이 보고한 내 입력 큐 길이 · 최근 10초");
            UiKit.Text(_match, "Window", "최근 10초", 64, 770, 100, 17, 12, UiKit.Muted);

            // 결과는 경기 면을 대신하는 전체 화면이다(시안 05). 연결 상태 글자는 로비가 같은 자리에 그린다.
            _result = UiKit.Rect(_design, "Result", 0, 0, UiKit.DesignWidth, UiKit.DesignHeight);
            _resultTitle = UiKit.Text(_result, "ResultTitle", "", 574, 160, 200, 50, 36, UiKit.Ink,
                TextAnchor.MiddleLeft, UiKit.BoldFont);
            _resultLeft = UiKit.Text(_result, "ResultScoreLeft", "0", 383, 248, 200, 128, 128, UiKit.Ink,
                TextAnchor.MiddleRight, UiKit.DisplayFont);
            UiKit.Text(_result, "ResultColon", ":", 620, 280, 41, 64, 64, UiKit.Muted, TextAnchor.MiddleCenter, UiKit.DisplayFont);
            _resultRight = UiKit.Text(_result, "ResultScoreRight", "0", 696, 248, 200, 128, 128, UiKit.Ink,
                TextAnchor.MiddleLeft, UiKit.DisplayFont);
            _resultLeftLabel = UiKit.Text(_result, "ResultLeftLabel", "", 422, 408, 120, 28, 20, UiKit.Muted);
            _resultRightLabel = UiKit.Text(_result, "ResultRightLabel", "", 824, 408, 120, 28, 20, UiKit.Muted);
            _resultLeftVote = UiKit.Text(_result, "ResultLeftVote", "", 422, 438, 160, 22, 16, UiKit.Accent);
            _resultRightVote = UiKit.Text(_result, "ResultRightVote", "", 824, 438, 160, 22, 16, UiKit.Accent);
            _resultRtt = UiKit.Meter(_result, "RTT", "—", 280, 495, 208);
            _resultResponse = UiKit.Meter(_result, "Input Response Time", "—", 536, 495, 208);
            _resultQueue = UiKit.Meter(_result, "Input Queue", "—", 792, 495, 208);
            UiKit.Button(_result, "LeaveButton", "방 나가기", 376, 628, 240, 48, ButtonKind.Secondary, onLeave);
            _rematch = UiKit.Button(_result, "RematchButton", "재경기", 664, 628, 240, 48, ButtonKind.Primary, onRematch);
            UiKit.Button(_result, "CsvButton", "CSV 저장", 664, 700, 240, 48, ButtonKind.Text, () => onSaveCsv?.Invoke());
            _csvStatus = UiKit.Text(_result, "CsvStatus", "", 480, 744, 400, 28, 20, UiKit.Accent);
            SetVisible(false);
            HideResult();
        }

        private Image Piece(string name)
        {
            Image piece = UiKit.Box(_field, name, 0, 0, 1, 1, UiKit.Ink);
            piece.rectTransform.pivot = new Vector2(.5f, .5f);
            return piece;
        }

        private static string Format(double value, string unit) =>
            double.IsNaN(value) ? "—" : value.ToString("F0", CultureInfo.InvariantCulture) + unit;

        public void Setup(PongSettings rules, int mySlot)
        {
            _rules = rules;
            _mySlot = mySlot;
            LayoutField();
            Color left = mySlot == 0 ? UiKit.Mine : UiKit.Ink;
            Color right = mySlot == 1 ? UiKit.Mine : UiKit.Ink;
            _paddle0.color = _scoreLeft.color = _resultLeft.color = left;
            _paddle1.color = _scoreRight.color = _resultRight.color = right;
            // 점수 아래 이름표도 물리적 자리(왼쪽 플레이어 / 오른쪽 플레이어)를 따른다.
            _resultLeftLabel.text = mySlot == 0 ? "나" : "상대";
            _resultRightLabel.text = mySlot == 1 ? "나" : "상대";
            _resultLeftLabel.color = mySlot == 0 ? UiKit.Mine : UiKit.Muted;
            _resultRightLabel.color = mySlot == 1 ? UiKit.Mine : UiKit.Muted;
            _role.text = mySlot == 0 ? "왼쪽" : "오른쪽";
            _winValue.text = rules.win_score + "점";
        }

        /// <summary>
        /// 경기장을 시안 사각형 안에 놓는다. 같은 배율로 줄여 4:3이 아닌 규칙에서도 공이 정사각형이다.
        /// 경기장 안 조각(중앙선 · 패들 · 공)은 경기장 좌표를 쓰므로 함께 따라온다.
        /// </summary>
        private void LayoutField()
        {
            Rect frame = _metricsOpen ? FieldOpen : FieldClosed;
            _fieldScale = Mathf.Min(frame.width / _rules.field_w, frame.height / _rules.field_h);
            float width = _rules.field_w * _fieldScale, height = _rules.field_h * _fieldScale;
            UiKit.Place(_field, frame.x + (frame.width - width) * .5f, frame.y + (frame.height - height) * .5f, width, height);
            foreach (RectTransform child in _field)
            {
                if (child.name != "CenterDash") continue;
                Vector2 position = child.anchoredPosition;
                child.anchoredPosition = new Vector2(width / 2 - 1, position.y);
                child.gameObject.SetActive(-position.y + child.rect.height <= height);
            }
            _paddle0.rectTransform.sizeDelta = _paddle1.rectTransform.sizeDelta =
                new Vector2(_rules.paddle_w, _rules.paddle_h) * _fieldScale;
            _ball.rectTransform.sizeDelta = Vector2.one * (_rules.ball_size * _fieldScale);
        }

        /// <summary>Metrics를 열면 경기장이 왼쪽으로 줄고 좌우 지표가 숨는다. 오른쪽 위 버튼 글자가 닫기로 바뀐다.</summary>
        public void SetMetricsOpen(bool open)
        {
            if (_metricsOpen == open) return;
            _metricsOpen = open;
            _side.gameObject.SetActive(!open);
            UiKit.Label(_metricsButton).text = open ? "닫기" : "Metrics";
            LayoutField();
        }

        public void SetConnectionMetrics(string transport, string policy, int delayMs, int jitterMs, int lossPercent)
        {
            _transportValue.text = string.IsNullOrEmpty(transport) ? "—" : transport;
            _policyValue.text = string.IsNullOrEmpty(policy) ? "—" : policy;
            if (_delayMs != delayMs || _jitterMs != jitterMs)
            {
                _delayMs = delayMs;
                _jitterMs = jitterMs;
                _simValue.text = $"{delayMs} ms  /  ±{jitterMs} ms";
            }
            if (_lossPercent != lossPercent)
            {
                _lossPercent = lossPercent;
                _lossValue.text = lossPercent + "%";
            }
        }

        public void RefreshMetrics(LabMetrics metrics, double now)
        {
            _rtt.Refresh(metrics.Rtt, now);
            _response.Refresh(metrics.Response, now);
            _interarrival.Refresh(metrics.Interarrival, now);
            _queue.Refresh(metrics.Queue, now);
        }

        /// <summary>경기 · 결과 화면 전체. 대기 화면은 로비가 그리므로 그동안은 끈다.</summary>
        public void SetVisible(bool on) => _hud.gameObject.SetActive(on);

        public void Draw(PongPose pose)
        {
            Move(_paddle0, _rules.paddle_inset, pose.Paddle0Y);
            Move(_paddle1, _rules.field_w - _rules.paddle_inset, pose.Paddle1Y);
            Move(_ball, pose.BallX, pose.BallY);
            if (!_resultHudScore) ApplyScore(pose.Score0, pose.Score1);
        }

        private void Move(Image piece, float x, float y) =>
            piece.rectTransform.anchoredPosition = new Vector2(x * _fieldScale, -y * _fieldScale);

        private void ApplyScore(int score0, int score1)
        {
            // Both observers see the same physical order; ownership changes color, never the axes.
            if (_shownScore0 != score0)
            {
                _shownScore0 = score0;
                _scoreLeft.text = score0.ToString(CultureInfo.InvariantCulture);
            }
            if (_shownScore1 != score1)
            {
                _shownScore1 = score1;
                _scoreRight.text = score1.ToString(CultureInfo.InvariantCulture);
            }
        }

        public void DrawInitial() => Draw(new PongPose
        {
            BallX = _rules.field_w / 2, BallY = _rules.field_h / 2,
            Paddle0Y = _rules.field_h / 2, Paddle1Y = _rules.field_h / 2,
        });

        /// <summary>
        /// 결과 화면을 띄운다. 최종 점수는 신뢰 GOAL 합계이고, 지표 세 개는 경기가 끝난 순간의 값으로 굳힌다
        /// (결과 화면에 머무는 동안 "—"로 바뀌지 않게). metrics가 없으면 지표는 "—"로 둔다.
        /// </summary>
        public void ShowResult(int score0, int score1, LabMetrics metrics = null, double now = 0)
        {
            ApplyScore(score0, score1);
            _resultHudScore = true;
            int mine = _mySlot == 0 ? score0 : score1;
            int other = _mySlot == 0 ? score1 : score0;
            _resultTitle.text = mine > other ? "승리" : "패배";
            _resultLeft.text = score0.ToString(CultureInfo.InvariantCulture);
            _resultRight.text = score1.ToString(CultureInfo.InvariantCulture);
            _resultRtt.text = Final(metrics?.Rtt, now, " ms");
            _resultResponse.text = Final(metrics?.Response, now, " ms");
            _resultQueue.text = Final(metrics?.Queue, now, "");
            _resultLeftVote.text = _resultRightVote.text = "";
            UiKit.Enable(_rematch, true);
            _match.gameObject.SetActive(false);
            _result.gameObject.SetActive(true);
        }

        private static string Final(MetricSeries series, double now, string unit) =>
            series == null || series.Count == 0 ? "—" : Format(Math.Round(series.Shown(now)), unit);

        /// <summary>누가 재경기에 동의했는지 그 사람 이름표 아래에 적는다. 내가 동의했으면 재경기 버튼을 잠근다.</summary>
        public void ShowVotes(bool[] votes)
        {
            _resultLeftVote.text = votes[0] ? "재경기 동의" : "";
            _resultRightVote.text = votes[1] ? "재경기 동의" : "";
            if (votes[_mySlot]) UiKit.Enable(_rematch, false);
        }

        /// <summary>결과 화면의 CSV 저장 상태 한 줄(시안 'CSV 저장 완료').</summary>
        public void SetCsvStatus(string text, bool error)
        {
            _csvStatus.text = text;
            _csvStatus.color = error ? UiKit.Error : UiKit.Accent;
        }

        public void HideResult()
        {
            _result.gameObject.SetActive(false);
            _match.gameObject.SetActive(true);
            _resultHudScore = false;
        }

        public bool ResultVisible => _result.gameObject.activeSelf;
    }
}
