using System;
using System.Globalization;
using Pong.Protocol;
using Relay.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Pong.Game
{
    /// <summary>Approved 1280×800 match surface. Field, moving pieces and HUD share one canvas transform.</summary>
    public sealed class PongView
    {
        private sealed class MiniMetric
        {
            public readonly LabGraph Graph;
            public readonly Text Value;
            private readonly string _unit;
            private readonly float _minimum;
            private double _shown = double.NaN;

            public MiniMetric(RectTransform hud, string label, string unit, float x, Color color,
                              float minimum, string meaning)
            {
                _unit = unit;
                _minimum = minimum;
                Text title = MatchHud.Text(hud, label + "Label", label, x, 652, 16, MatchHud.Muted);
                UiKit.Tooltip(title, meaning);
                Value = MatchHud.Text(hud, label + "Value", "—", x + title.preferredWidth + 12, 649,
                    22, MatchHud.Ink);
                RectTransform graph = MatchHud.Rect(hud, label + "Graph", x, 693, 276, 44);
                Graph = graph.gameObject.AddComponent<LabGraph>();
                Graph.color = color;
                Graph.raycastTarget = false;
            }

            public void Refresh(MetricSeries series, double now)
            {
                Graph.Series = series;
                Graph.Now = now;
                float maximum = _minimum;
                for (int i = 0; i < series.Count; i++)
                    if (series[i].Time >= now - 10 && series[i].Time <= now)
                        maximum = Mathf.Max(maximum, Mathf.Ceil((float)series[i].Value));
                Graph.Maximum = maximum;
                Graph.SetVerticesDirty();
                double shown = series.Recent(now) ? Math.Round(series.Shown(now)) : double.NaN;
                if (_shown.Equals(shown)) return;
                _shown = shown;
                Value.text = double.IsNaN(shown) ? "—" : shown.ToString("F0", CultureInfo.InvariantCulture) + _unit;
            }
        }

        private readonly RectTransform _hud, _design, _field;
        private readonly Image _ball, _paddle0, _paddle1;
        private readonly Text _scoreLeft, _scoreRight, _role, _banner;
        private readonly Text _transportValue, _policyValue, _winValue, _simValue, _lossValue;
        private readonly MiniMetric _rtt, _response, _interarrival, _queue;
        private readonly RectTransform _result;
        private readonly Text _resultTitle, _resultLeft, _resultRight, _resultVotes;
        private readonly Button _rematch;
        private PongSettings _rules = new PongSettings();
        private int _mySlot;
        private bool _resultHudScore;
        private int _shownScore0 = -1, _shownScore1 = -1;
        private int _delayMs = -1, _jitterMs = -1, _lossPercent = -1;
        private float _fieldScale = .8f;

        public PongView(Camera cam, RectTransform uiRoot, Action onRematch, Action onLeave, Action onMetrics = null)
        {
            // The camera only clears the window. Overlay UI owns every visible game element.
            cam.rect = new UnityEngine.Rect(0, 0, 1, 1);
            cam.backgroundColor = MatchHud.Base;
            cam.clearFlags = CameraClearFlags.SolidColor;
            _hud = UiKit.Child(uiRoot, "PongHud");
            UiKit.Stretch(_hud);
            _hud.SetAsFirstSibling();
            _design = UiKit.Child(_hud, "Design1280");
            _design.anchorMin = _design.anchorMax = _design.pivot = new Vector2(.5f, .5f);
            _design.sizeDelta = new Vector2(1280, 800);
            _design.gameObject.AddComponent<AspectFit>();

            MatchHud.Box(_design, "MarkMine", 40, 38, 4, 20, MatchHud.Mine);
            MatchHud.Box(_design, "MarkOther", 66, 38, 4, 20, MatchHud.Ink);
            MatchHud.Box(_design, "MarkDivider", 54, 46, 4, 4, MatchHud.Ink);
            MatchHud.Text(_design, "Wordmark", "Relay Pong", 82, 30, 30, MatchHud.Ink);
            _scoreLeft = MatchHud.Text(_design, "ScoreLeft", "0", 540, 26, 76, MatchHud.Ink,
                TextAnchor.UpperRight, UiKit.DisplayFont, 74);
            MatchHud.Text(_design, "ScoreColon", ":", 620, 42, 46, MatchHud.Muted,
                TextAnchor.UpperCenter, UiKit.DisplayFont, 40);
            _scoreRight = MatchHud.Text(_design, "ScoreRight", "0", 666, 26, 76, MatchHud.Ink,
                TextAnchor.UpperLeft, UiKit.DisplayFont, 74);

            Image chip = MatchHud.Box(_design, "MetricsChip", 1092, 28, 148, 44, MatchHud.Panel);
            chip.raycastTarget = true;
            Button metricsButton = chip.gameObject.AddComponent<Button>();
            metricsButton.targetGraphic = chip;
            metricsButton.onClick.AddListener(() => onMetrics?.Invoke());
            MatchHud.Text(_design, "MetricsLabel", "Metrics", 1110, 38, 18, MatchHud.Ink);
            UiKit.Tooltip(metricsButton, "상세 지표 · CSV 저장");
            // 경기 중에도 방에서 나갈 수 있어야 한다: 결과 화면의 나가기는 경기가 끝나야 보인다.
            Image leaveChip = MatchHud.Box(_design, "LeaveChip", 972, 28, 108, 44, MatchHud.Panel);
            leaveChip.raycastTarget = true;
            Button leaveButton = leaveChip.gameObject.AddComponent<Button>();
            leaveButton.targetGraphic = leaveChip;
            leaveButton.onClick.AddListener(() => onLeave());
            MatchHud.Text(_design, "LeaveLabel", "나가기", 990, 38, 18, MatchHud.Ink);
            UiKit.Tooltip(leaveButton, "방에서 나가 로비로 돌아갑니다. 경기 중이면 경기가 끝납니다.");

            _field = MatchHud.Rect(_design, "PongField", MatchHud.FieldX, MatchHud.FieldY,
                MatchHud.FieldW, MatchHud.FieldH);
            Image fill = _field.gameObject.AddComponent<Image>();
            fill.color = Color.black;
            fill.raycastTarget = false;
            for (float y = 6; y + 13 <= MatchHud.FieldH; y += 23)
                MatchHud.Box(_field, "CenterDash", MatchHud.FieldW / 2 - 1, y, 2, 13, MatchHud.Rule);
            _paddle0 = Piece("Paddle0");
            _paddle1 = Piece("Paddle1");
            _ball = Piece("Ball");
            Outline(_design, "FieldBorder", MatchHud.FieldX, MatchHud.FieldY, MatchHud.FieldW,
                MatchHud.FieldH, MatchHud.Rule, 2);

            _transportValue = MatchHud.Meter(_design, "Transport", "—", 64, 170, 232);
            _policyValue = MatchHud.Meter(_design, "Input Buffer", "—", 64, 254, 232);
            _role = MatchHud.Meter(_design, "나", "—", 64, 338, 232);
            _winValue = MatchHud.Meter(_design, "승리 점수", "—", 1000, 170, 240);
            _simValue = MatchHud.Meter(_design, "Simulation", "—", 1000, 254, 240);
            _lossValue = MatchHud.Meter(_design, "Packet Loss", "—", 1000, 338, 240);
            UiKit.Tooltip(_policyValue, "서버가 이 방의 입력 큐를 처리하는 공통 정책");
            UiKit.Tooltip(_simValue, "이 클라이언트에 적용한 지연 / 지터. 실제 측정 지연과는 다릅니다.");
            UiKit.Tooltip(_lossValue, "이 클라이언트의 UDP 게임 프레임에 적용한 손실률. TCP에는 적용하지 않습니다.");
            MatchHud.Text(_design, "Hint", "방향키 이동", 64, 578, 14, MatchHud.Muted);
            _banner = MatchHud.Text(_design, "Banner", "", 64, 610, 18, MatchHud.Ink,
                TextAnchor.UpperLeft, null, 232);
            _rtt = new MiniMetric(_design, "RTT", " ms", 64, MatchHud.Accent, 100,
                "Ping 왕복 시간 · 수신 스레드 도착 기준, 화면 프레임 대기 제외 · UDP 방은 UDP PING, 로비 · TCP 방은 TCP PING · 최근 10초");
            _response = new MiniMetric(_design, "Input Response Time", " ms", 356, MatchHud.Mine, 100,
                "입력을 만든 때부터 그 입력의 결과가 처음 보인 STATE가 도착할 때까지 · 최근 1초 평균. 단방향 지연이나 렌더 지연이 아닙니다.");
            _interarrival = new MiniMetric(_design, "State Interarrival", " ms", 648, MatchHud.Accent, 60,
                "클라이언트가 연속 STATE를 받은 간격 · 최근 10초");
            _queue = new MiniMetric(_design, "Input Queue", "", 940, MatchHud.Accent, 4,
                "서버 INPUT_FEEDBACK이 보고한 내 입력 큐 길이 · 최근 10초");

            // Result shares the design transform too, so it stays centered over the field at every size.
            _result = MatchHud.Rect(_design, "ResultPanel", 424, 228, 432, 280);
            Image resultFill = _result.gameObject.AddComponent<Image>();
            resultFill.color = MatchHud.Base;
            _resultTitle = MatchHud.Text(_result, "ResultTitle", "", 24, 22, 30, MatchHud.Ink,
                TextAnchor.UpperCenter, null, 384);
            _resultLeft = MatchHud.Text(_result, "ResultScoreLeft", "0", 104, 68, 76, MatchHud.Ink,
                TextAnchor.UpperRight, UiKit.DisplayFont, 88);
            MatchHud.Text(_result, "ResultColon", ":", 196, 84, 46, MatchHud.Muted,
                TextAnchor.UpperCenter, UiKit.DisplayFont, 40);
            _resultRight = MatchHud.Text(_result, "ResultScoreRight", "0", 240, 68, 76, MatchHud.Ink,
                TextAnchor.UpperLeft, UiKit.DisplayFont, 88);
            _resultVotes = MatchHud.Text(_result, "ResultVotes", "", 24, 166, 16, MatchHud.Muted,
                TextAnchor.UpperCenter, null, 384);
            RectTransform actions = UiKit.Row(_result, 44);
            actions.anchorMin = actions.anchorMax = actions.pivot = new Vector2(0, 1);
            actions.anchoredPosition = new Vector2(24, -212);
            actions.sizeDelta = new Vector2(384, 44);
            _rematch = UiKit.Button(actions, "재경기", onRematch);
            UiKit.Button(actions, "나가기", onLeave);
            SetFieldVisible(false);
            HideResult();
        }

        private Image Piece(string name)
        {
            Image piece = MatchHud.Box(_field, name, 0, 0, 1, 1, MatchHud.Ink);
            piece.rectTransform.pivot = new Vector2(.5f, .5f);
            return piece;
        }

        private static void Outline(RectTransform parent, string name, float x, float y, float w, float h,
                                    Color color, float px)
        {
            MatchHud.Box(parent, name + "Top", x, y, w, px, color);
            MatchHud.Box(parent, name + "Bottom", x, y + h - px, w, px, color);
            MatchHud.Box(parent, name + "Left", x, y, px, h, color);
            MatchHud.Box(parent, name + "Right", x + w - px, y, px, h, color);
        }

        public void Setup(PongSettings rules, int mySlot)
        {
            _rules = rules;
            _mySlot = mySlot;
            // Uniform mapping preserves square balls even for custom non-4:3 server rules.
            _fieldScale = Mathf.Min(MatchHud.FieldW / rules.field_w, MatchHud.FieldH / rules.field_h);
            float width = rules.field_w * _fieldScale, height = rules.field_h * _fieldScale;
            float x = MatchHud.FieldX + (MatchHud.FieldW - width) * .5f;
            float y = MatchHud.FieldY + (MatchHud.FieldH - height) * .5f;
            PlaceRect(_field, x, y, width, height);
            PlaceRect((RectTransform)_design.Find("FieldBorderTop"), x, y, width, 2);
            PlaceRect((RectTransform)_design.Find("FieldBorderBottom"), x, y + height - 2, width, 2);
            PlaceRect((RectTransform)_design.Find("FieldBorderLeft"), x, y, 2, height);
            PlaceRect((RectTransform)_design.Find("FieldBorderRight"), x + width - 2, y, 2, height);
            foreach (RectTransform child in _field)
            {
                if (child.name != "CenterDash") continue;
                Vector2 position = child.anchoredPosition;
                child.anchoredPosition = new Vector2(width / 2 - 1, position.y);
                child.gameObject.SetActive(-position.y + child.rect.height <= height);
            }
            _paddle0.rectTransform.sizeDelta = _paddle1.rectTransform.sizeDelta =
                new Vector2(rules.paddle_w, rules.paddle_h) * _fieldScale;
            _ball.rectTransform.sizeDelta = Vector2.one * (rules.ball_size * _fieldScale);
            Color left = mySlot == 0 ? MatchHud.Mine : MatchHud.Ink;
            Color right = mySlot == 1 ? MatchHud.Mine : MatchHud.Ink;
            _paddle0.color = _scoreLeft.color = _resultLeft.color = left;
            _paddle1.color = _scoreRight.color = _resultRight.color = right;
            _role.text = mySlot == 0 ? "왼쪽" : "오른쪽";
            _role.color = MatchHud.Mine;
            _winValue.text = rules.win_score + "점";
        }

        private static void PlaceRect(RectTransform rect, float x, float y, float width, float height)
        {
            rect.anchoredPosition = new Vector2(x, -y);
            rect.sizeDelta = new Vector2(width, height);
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

        /// <summary>Explicit values for preview consumers. Live play uses the actual series below.</summary>
        public void SetMetrics(string transport, string policy, int delayMs, int jitterMs, int lossPercent,
                               string rtt, string response, string interarrival, string queue)
        {
            SetConnectionMetrics(transport, policy, delayMs, jitterMs, lossPercent);
            _rtt.Value.text = string.IsNullOrEmpty(rtt) ? "—" : rtt;
            _response.Value.text = string.IsNullOrEmpty(response) ? "—" : response;
            _interarrival.Value.text = string.IsNullOrEmpty(interarrival) ? "—" : interarrival;
            _queue.Value.text = string.IsNullOrEmpty(queue) ? "—" : queue;
        }

        public void RefreshMetrics(LabMetrics metrics, double now)
        {
            _rtt.Refresh(metrics.Rtt, now);
            _response.Refresh(metrics.Response, now);
            _interarrival.Refresh(metrics.Interarrival, now);
            _queue.Refresh(metrics.Queue, now);
        }

        public void SetFieldVisible(bool on) => _hud.gameObject.SetActive(on);
        public void SetBanner(string text) => _banner.text = text;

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

        public void ShowResult(int score0, int score1)
        {
            ApplyScore(score0, score1);
            _resultHudScore = true;
            int mine = _mySlot == 0 ? score0 : score1;
            int other = _mySlot == 0 ? score1 : score0;
            _resultTitle.text = mine > other ? "승리" : "패배";
            _resultLeft.text = score0.ToString(CultureInfo.InvariantCulture);
            _resultRight.text = score1.ToString(CultureInfo.InvariantCulture);
            _rematch.interactable = true;
            UiKit.SetButtonText(_rematch, "재경기");
            _resultVotes.text = "재경기 0 / 2";
            _result.gameObject.SetActive(true);
        }

        public void ShowVotes(bool[] votes)
        {
            bool me = votes[_mySlot], other = votes[1 - _mySlot];
            _resultVotes.text = $"재경기 {(me ? 1 : 0) + (other ? 1 : 0)} / 2";
            if (me)
            {
                _rematch.interactable = false;
                UiKit.SetButtonText(_rematch, "대기");
            }
        }

        public void HideResult()
        {
            _result.gameObject.SetActive(false);
            _resultHudScore = false;
        }

        public bool ResultVisible => _result.gameObject.activeSelf;
    }
}
