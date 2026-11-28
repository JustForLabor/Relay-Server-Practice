using Pong.Protocol;
using System;
using System.Globalization;
using System.IO;
using Relay.Net;
using Relay.Session;
using Relay.UI;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace Pong.Game
{
    /// <summary>
    /// Pong 게임 부분(overview 7절). 규칙 값 14개를 Inspector/로비에 노출해 방을 만들 때 보내고,
    /// 경기 중 진행 간격(1/30초)마다 GAME_IN을 보내며, 받은 STATE를 100ms 과거로 보간해 그린다.
    /// 방의 전송 방식(ROOM_JOINED)이 UDP면 GAME_IN을 묶음 형식(방금 + 직전 3개)으로 UDP에, TCP면 단일 형식으로 TCP에 보낸다(6.1절 · 7장).
    /// 접속 · 방 · 로비 화면은 세션(IRoomSession)이 맡고, 세션이 Attach로 이 게임을 붙인다.
    /// 들어간 방의 실제 규칙은 ROOM_JOINED로 받은 값이다(남이 만든 방이면 Inspector 값과 다를 수 있다).
    /// </summary>
    public sealed class GameManager : MonoBehaviour, IRoomGame
    {
        // protocol.md 6.1절 표와 같은 이름 · 기본값 · 범위. 범위가 다른 값에 달린 것(paddle_h ≤ field_h/2 등)은
        // [Range]로 나타낼 수 없어 넓게 두고 OnValidate에서 서버와 같은 순서로 좁힌다.
        [Header("Pong 규칙 값 (protocol.md 6.1절) — 방을 만들 때 서버로 보낸다")]
        [Tooltip("경기장 가로. 경기장 단위(1 = 기본 경기장의 1픽셀). 200–4000")]
        [Range(200, 4000)] public int field_w = 800;
        [Tooltip("경기장 세로. 150–4000")]
        [Range(150, 4000)] public int field_h = 600;
        [Tooltip("패들 폭. 2–100")]
        [Range(2, 100)] public int paddle_w = 10;
        [Tooltip("패들 높이. 10–field_h의 절반")]
        [Range(10, 2000)] public int paddle_h = 100;
        [Tooltip("경기장 옆 벽에서 패들 중심까지 거리. paddle_w–field_w의 1/4")]
        [Range(2, 1000)] public int paddle_inset = 20;
        [Tooltip("진행 한 번(1/30초)에 패들이 움직이는 거리. 기본 12 = 초당 360. 1–100")]
        [Range(1, 100)] public int paddle_speed = 12;
        [Tooltip("공 한 변. 2–100")]
        [Range(2, 100)] public int ball_size = 10;
        [Tooltip("서브 가로 속도(진행 한 번에). 1–max_vx")]
        [Range(1, 200)] public int serve_vx = 6;
        [Tooltip("서브 세로 속도. 0–max_vy")]
        [Range(0, 100)] public int serve_vy = 3;
        [Tooltip("가로 속도 상한. 패들을 뚫고 지나가지 않게 1–ball_size + paddle_w")]
        [Range(1, 200)] public int max_vx = 14;
        [Tooltip("세로 속도 상한. 0–100")]
        [Range(0, 100)] public int max_vy = 8;
        [Tooltip("득점 뒤 서브까지 멈추는 진행 수. 기본 30 = 1초. 0–300")]
        [Range(0, 300)] public int serve_wait_ticks = 30;
        [Tooltip("이 점수에 먼저 닿으면 승리. 1–21. 명령줄 -winScore가 있으면 그 값을 쓴다.")]
        [Range(1, 21)] public int win_score = 5;
        [Tooltip("실험 입력 정책: FIFO / CatchUp / Deadline / BudgetBurst / Adaptive")]
        [Range(0, 4)] public int input_policy;

        [Header("화면")]
        [Tooltip("경기 화면의 바탕을 지울 카메라. 경기 요소는 Canvas에서 그린다.")]
        [SerializeField] private Camera fieldCamera;
        [Tooltip("받은 상태를 이만큼(초) 과거로 보간해 그린다. 지터를 흡수하는 여유. 지표 패널의 − · + 와 명령줄 -interpMs로도 바꾼다.")]
        [Range(0f, MaxInterpolationDelay)] public float interpolationDelay = 0.1f;
        private const float MaxInterpolationDelay = 0.3f;

        private IRoomSession _session;
        private PongView _view;
        private readonly StateBuffer _buffer = new StateBuffer();
        private readonly PongInputHistory _history = new PongInputHistory();
        private PongSettings _rules = new PongSettings();
        private int _mySlot;
        private bool _inRoom;
        private bool _inMatch;
        private bool _labOpen;
        /// <summary>방 만들기 화면의 "Opponent"(또는 -vsBot). 켜면 내가 만든 방에 이 프로그램의 봇이 들어온다.</summary>
        private bool _vsBot;
        /// <summary>방금 보낸 CREATE_ROOM이 봇 상대 방인가. 다음 ROOM_JOINED에서 쓰고 지운다.</summary>
        private bool _botRoomPending;
        private PongBotPeer _botPeer;
        private uint _inputSeq;
        private double _nextInputDeadline;
        private double _tickInterval = 1.0 / PongIds.TickHz;
        private PongBot _bot;
        private int? _winScoreOverride;
        private int _states;
        private int _staleStates; // tick이 이미 받은 것 이하라 버린 STATE(UDP 순서 뒤바뀜 · 중복)
        private RoomTransport _transport; // 들어간 방의 전송 방식. 이 방의 게임 데이터는 모두 이 길로 오간다
        private int _gameInSent;
        private int _gameInSendFailed; // UDP 방에서 소켓이 보내지 못한 GAME_IN. TCP로 바꿔 보내지 않는다
        // GOAL은 신뢰 메시지라 TCP로 MATCH_END보다 먼저 온다. UDP 방의 마지막 STATE는 MATCH_END 뒤에 오거나
        // 사라질 수 있으므로 결과 화면의 최종 점수는 GOAL에서 읽는다.
        private int _goalScore0;
        private int _goalScore1;
        private double _nextStateLog;
        private readonly bool[] _votes = new bool[2];
        private readonly LabMetrics _metrics = new LabMetrics();
        private NetworkLabView _labView;
        private string _csvFlag;
        private double _csvAt = -1, _matchStartedAt;
        private bool _timedCsvExported;
        private int _matchNumber;
        private double _nextHudRefresh;

        /// <summary>
        /// 이 게임의 시각(초). 수신 스레드가 도착 시각을 찍는 시계(RelayClock)와 같아서,
        /// 입력 생성 시각과 STATE 도착 시각의 차이를 그대로 응답 시간으로 쓸 수 있다.
        /// </summary>
        private static double Now => RelayClock.NowMs / 1000.0;

        private string TransportName => _transport.DisplayName();

        public string RoomRulesDescription =>
            $"{PongPolicies.Name(_rules.input_policy)} · {_rules.win_score}점";

        public ushort GameId => PongIds.GameId;

        public string Title => "Relay Pong";

        private void OnValidate()
        {
            paddle_h = Mathf.Clamp(paddle_h, 10, field_h / 2);
            paddle_inset = Mathf.Clamp(paddle_inset, paddle_w, field_w / 4);
            max_vx = Mathf.Clamp(max_vx, 1, ball_size + paddle_w);
            serve_vx = Mathf.Clamp(serve_vx, 1, max_vx);
            serve_vy = Mathf.Clamp(serve_vy, 0, max_vy);
        }

        public void Attach(IRoomSession session, RectTransform uiRoot)
        {
            _session = session;
            // 게임 전용 명령줄 옵션은 접속 전에 읽는다: 자동 실행이 WELCOME 직후 방을 만들 때 -winScore가 이미 있어야 한다.
            RunOptions o = session.Options;
            _winScoreOverride = o.GetInt("-winScore");
            string policyError = null;
            if (o.Has("-inputPolicy"))
            {
                if (PongPolicies.TryParse(o.Get("-inputPolicy"), out int policy)) input_policy = policy;
                else policyError = "-inputPolicy: FIFO|CatchUp|Deadline|BudgetBurst|Adaptive 또는 0–4";
            }
            _csvFlag = o.Get("-csv");
            _csvAt = o.GetFloat("-csvAt") ?? -1;
            if (o.GetFloat("-interpMs") is float interpMs) interpolationDelay = Mathf.Clamp(interpMs / 1000f, 0f, MaxInterpolationDelay);
            _labOpen = o.Has("-labOpen"); // 자동 실행에서 지표 패널을 연 채로 화면을 찍을 때
            _vsBot = o.Has("-vsBot");
            if (o.Has("-bot"))
                _bot = new PongBot(System.Environment.TickCount);
            _view = new PongView(fieldCamera, uiRoot, OnRematchClicked, () => _session.LeaveRoom(), ToggleLab);
            _session.PingReceived += OnPingReceived;
            string initialPath = _csvFlag ?? Path.Combine(Application.persistentDataPath,
                "network-lab-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".csv");
            _labView = new NetworkLabView(uiRoot, _metrics, initialPath, ExportCsv, StepInterpolation);
            _labView.SetInterpolation(interpolationDelay * 1000.0);
            if (policyError != null) _session.ShowError(policyError);
        }

        /// <summary>
        /// 보간 지연을 진행 간격 한 칸씩 바꾼다(내 화면만). 줄이면 반응이 빨라 보이고, STATE가 늦거나 사라질 때 움직임이 끊긴다.
        /// 경기 중에도 바꿀 수 있다.
        /// </summary>
        private void StepInterpolation(int direction)
        {
            interpolationDelay = SteppedInterpolation(interpolationDelay, direction, _tickInterval);
            if (_metrics.Started) _metrics.InterpolationDelayMs = interpolationDelay * 1000.0;
            _labView.SetInterpolation(interpolationDelay * 1000.0);
            _session.Log.Write($"interpolation delay={interpolationDelay * 1000f:F0}ms");
        }

        /// <summary>지금 값에서 가장 가까운 진행 칸으로 맞춘 뒤 한 칸 옮긴 보간 지연(초). 0–MaxInterpolationDelay로 자른다.</summary>
        public static float SteppedInterpolation(float current, int direction, double tickInterval)
        {
            int steps = Mathf.RoundToInt((float)(current / tickInterval)) + direction;
            return Mathf.Clamp((float)(steps * tickInterval), 0f, MaxInterpolationDelay);
        }

        /// <summary>Inspector + 실제 UI/CLI의 방 생성 값. 26바이트 settings로 보낸다.</summary>
        public PongSettings InspectorSettings()
        {
            return new PongSettings
            {
                field_w = field_w, field_h = field_h, paddle_w = paddle_w, paddle_h = paddle_h,
                paddle_inset = paddle_inset, paddle_speed = paddle_speed, ball_size = ball_size,
                serve_vx = serve_vx, serve_vy = serve_vy, max_vx = max_vx, max_vy = max_vy,
                serve_wait_ticks = serve_wait_ticks, win_score = _winScoreOverride ?? win_score,
                input_policy = input_policy,
            };
        }

        public byte[] CreateSettings()
        {
            _botRoomPending = _vsBot;
            return InspectorSettings().ToBytes();
        }

        public string ValidateSettings() => InspectorSettings().Validate();

        public void BuildRoomOptions(RectTransform parent)
        {
            Text policyTitle = UiKit.Label(parent, "Input Buffer · 방 공통", 18);
            UiKit.Tooltip(policyTitle, "방을 만든 사람이 정하며 서버가 모든 플레이어에게 같은 입력 정책을 적용합니다.");
            RectTransform row = UiKit.Row(parent, 38);
            UiKit.Width(UiKit.Label(row, "Strategy", 17), 100);
            Text choice = null;
            Action refresh = () => choice.text = PongPolicies.Name(input_policy);
            UiKit.Width(UiKit.Button(row, "이전", () => { input_policy = (input_policy + 4) % 5; refresh(); }), 70);
            choice = UiKit.Label(row, "", 20, TextAnchor.MiddleCenter);
            UiKit.Tooltip(choice, "서버가 입력 큐를 처리하는 전략입니다. 방 생성 시 정하며 모든 플레이어에게 적용됩니다.");
            UiKit.Width(UiKit.Button(row, "다음", () => { input_policy = (input_policy + 1) % 5; refresh(); }), 70);
            refresh();

            Text opponentTitle = UiKit.Label(parent, "Opponent · 내 PC", 18);
            UiKit.Tooltip(opponentTitle, "봇을 고르면 이 프로그램이 서버에 한 번 더 접속해 내가 만든 방에 들어옵니다. 서버에게는 보통 플레이어와 같습니다.");
            RectTransform opponentRow = UiKit.Row(parent, 38);
            UiKit.Width(UiKit.Label(opponentRow, "Player 2", 17), 100);
            Text opponent = null;
            Action refreshOpponent = () => opponent.text = _vsBot ? "봇" : "사람";
            UiKit.Width(UiKit.Button(opponentRow, "이전", () => { _vsBot = !_vsBot; refreshOpponent(); }), 70);
            opponent = UiKit.Label(opponentRow, "", 20, TextAnchor.MiddleCenter);
            UiKit.Tooltip(opponent, "사람: 다른 플레이어가 들어올 때까지 기다립니다. 봇: 방을 만들면 바로 봇이 들어와 경기가 시작됩니다.");
            UiKit.Width(UiKit.Button(opponentRow, "다음", () => { _vsBot = !_vsBot; refreshOpponent(); }), 70);
            refreshOpponent();
        }

        // ---- 로비가 알려 주는 일 ----

        public void OnRoomJoined(RoomJoined joined)
        {
            _rules = PongSettings.Parse(joined.Settings);
            _transport = joined.Transport;
            _mySlot = joined.MySlot;
            _inRoom = true;
            _inMatch = false;
            _metrics.Clear();
            _buffer.Clear();
            _session.Log.Write($"room rules: transport={TransportName} {_rules}");
            _view.Setup(_rules, _mySlot);
            _view.SetFieldVisible(true);
            _view.HideResult();
            _view.SetBanner("");
            _view.DrawInitial();
            PushViewMetrics();
            StopBotPeer();
            // 내가 방금 만든, 나 혼자 있는 방일 때만 봇을 부른다. 남의 방에 들어간 경우에는 부르지 않는다.
            if (_botRoomPending && joined.PlayerMask == 1 << joined.MySlot)
            {
                int hz = _session.Game != null && _session.Game.TickHz > 0 ? _session.Game.TickHz : PongIds.TickHz;
                _botPeer = new PongBotPeer(_session.Host, _session.Port, joined, _rules, hz);
                _session.Log.Write($"bot opponent: connecting to {_session.Host}:{_session.Port} for room {joined.RoomId}");
            }
            _botRoomPending = false;
        }

        private void StopBotPeer()
        {
            _botPeer?.Dispose();
            _botPeer = null;
        }

        /// <summary>시안의 지표 줄을 실제 값으로 채운다. 표본이 없으면 "—"로 둔다.</summary>
        private void PushViewMetrics()
        {
            double now = Now;
            _view.SetConnectionMetrics(TransportName, PongPolicies.Name(_rules.input_policy),
                _session.Simulation.DelayMs, _session.Simulation.JitterMs, _session.Simulation.LossPercent);
            _view.RefreshMetrics(_metrics, now);
            _nextHudRefresh = now + .1;
        }

        public void OnPlayerJoined(int slot) => _view.SetBanner("");

        public void OnPlayerLeft(int slot)
        {
            // 결과 화면에서 상대가 나가면 다시 하기는 불가능하다(5.5절 3번). 로비가 대기 화면을 띄운다.
            _view.HideResult();
            _view.SetBanner("상대 퇴장");
        }

        public void OnMatchStart(uint startTick)
        {
            _inMatch = true;
            _inputSeq = 0;
            _history.Clear();
            _nextInputDeadline = Now;
            _matchStartedAt = _nextInputDeadline;
            _timedCsvExported = false;
            _matchNumber++;
            // 진행 간격은 WELCOME의 게임 정보(tick_hz)를 따른다. 없으면 명세의 30Hz.
            int hz = _session.Game != null && _session.Game.TickHz > 0 ? _session.Game.TickHz : PongIds.TickHz;
            _metrics.Reset(_nextInputDeadline, _rules.input_policy, interpolationDelay * 1000.0, hz);
            _tickInterval = 1.0 / hz;
            _states = 0;
            _staleStates = 0;
            _gameInSent = _gameInSendFailed = 0;
            _goalScore0 = _goalScore1 = 0;
            _labView.ExportStatus("", false);
            _nextStateLog = Now + 5.0;
            _votes[0] = _votes[1] = false;
            _buffer.Clear(hz);
            _view.HideResult();
            _view.SetBanner("");
            _view.DrawInitial();
            PushViewMetrics();
            _session.Log.Write($"match transport={TransportName} policy={PongPolicies.Name(_rules.input_policy)} simulation={_session.Simulation}");
        }

        public void OnMatchEnd(byte reason)
        {
            _inMatch = false;
            _session.Log.Write($"match over: reason={reason} states={_states} transport={TransportName} " +
                             $"stale_states_dropped={_staleStates} gamein_sent={_gameInSent} gamein_send_failed={_gameInSendFailed}");
            _session.Log.Write($"response samples={_metrics.CumSamples} exact_samples={_metrics.AckSamples} acknowledged_seq={_metrics.LastAcknowledged} " +
                $"skipped_seq={_metrics.SkippedSequences} unknown_ack={_metrics.UnknownAcknowledgements} interpolation_ms={interpolationDelay * 1000f:F0}");
            if (_metrics.HasFeedback)
                _session.Log.Write($"INPUT_FEEDBACK applied={_metrics.LastFeedback.AppliedTotal} repeated={_metrics.LastFeedback.RepeatedTotal} " +
                    $"extra={_metrics.LastFeedback.ExtraTotal} late_dropped={_metrics.LastFeedback.LateDroppedTotal} overflow_dropped={_metrics.LastFeedback.OverflowDroppedTotal} " +
                    $"stopped={_metrics.LastFeedback.StoppedTotal}");
            if (_csvFlag != null) ExportCsv(AutomaticCsvPath());
            if (reason != Relay.Net.Protocol.MatchEndByGame) // 그냥 Protocol은 이 이름공간에서 Pong.Protocol로 읽힌다
            {
                _view.SetBanner("상대 퇴장");
                return;
            }
            _view.ShowResult(_goalScore0, _goalScore1);
        }

        public void OnRematchVoted(int slot)
        {
            if (slot < 0 || slot > 1)
                return;
            _votes[slot] = true;
            if (_view.ResultVisible)
                _view.ShowVotes(_votes);
        }

        public void OnGameOut(byte[] payload, double arrivalMs)
        {
            if (payload.Length == 0)
                return;
            if (payload[0] == PongIds.OutState)
            {
                PongState s = PongState.Parse(payload);
                double now = Now;
                _metrics.State(s, arrivalMs / 1000.0, now, TransportName);
                if (!_buffer.Add(s, now))
                {
                    _staleStates++;
                    return;
                }
                _states++;
            }
            else if (payload[0] == PongIds.OutGoal)
            {
                PongGoal g = PongGoal.Parse(payload);
                _goalScore0 = g.Score0;
                _goalScore1 = g.Score1;
                _session.Log.Write($"GOAL scorer={g.ScorerSlot} score={g.Score0}:{g.Score1} states={_states}");
            }
            else if (payload[0] == PongIds.OutInputFeedback)
            {
                _metrics.Feedback(PongFeedback.Parse(payload), Now);
            }
            else
            {
                throw new ProtocolException($"unknown pong GAME_OUT kind 0x{payload[0]:X2}");
            }
        }

        public void OnLeftRoom()
        {
            if (_inMatch && _csvFlag != null) ExportCsv(AutomaticCsvPath());
            _inRoom = false;
            _inMatch = false;
            _metrics.Clear();
            _buffer.Clear();
            _view.HideResult();
            _view.SetFieldVisible(false);
            StopBotPeer();
        }

        private void OnRematchClicked() => _session.Rematch();

        /// <summary>시안의 Metrics 칩. 상세 지표 패널은 기본으로 닫혀 있고 이 버튼으로 연다.</summary>
        private void ToggleLab()
        {
            if (!_inRoom) return;
            _labOpen = !_labOpen;
            _labView?.SetVisible(_labOpen);
        }

        // ---- 매 프레임 ----

        private void Update()
        {
            double now = Now;
            if (_botPeer != null)
            {
                _botPeer.Tick(now);
                if (_botPeer.Failure != null)
                {
                    _session.ShowError(_botPeer.Failure);
                    StopBotPeer();
                }
            }
            bool showMetrics = _inRoom && _labOpen;
            _labView?.SetVisible(showMetrics);
            if (_inRoom)
            {
                if (showMetrics) _labView.Refresh(now, _metrics, _session, _rules);
                if (now >= _nextHudRefresh) PushViewMetrics();
            }
            if (_inMatch && !_timedCsvExported && _csvAt >= 0 && now - _matchStartedAt >= _csvAt)
            {
                _timedCsvExported = true;
                ExportCsv(_csvFlag != null ? AutomaticCsvPath() : _labView.ExportPath);
            }
            if (_inMatch)
                SendInputs();
            if (!_inRoom)
                return;
            if (_buffer.Sample(Now, interpolationDelay, out PongPose pose))
                _view.Draw(pose);
            if (_inMatch && Now >= _nextStateLog)
            {
                _nextStateLog += 5.0;
                _session.Log.Write($"STATE received={_states} stale_dropped={_staleStates} transport={TransportName}");
            }
        }

        /// <summary>
        /// Exact floating deadline accumulator. Adaptive scales only the NEXT interval; no epoch rescaling or 33ms rounding.
        /// Long frames have a bounded three-input catch-up, then reset the deadline instead of flooding the server.
        /// </summary>
        private void SendInputs()
        {
            double now = Now;
            double interval = _tickInterval * _metrics.IntervalScale(now);
            if (now - _nextInputDeadline > interval * 3)
                _nextInputDeadline = now;
            int sent = 0;
            while (now >= _nextInputDeadline && sent < 3)
            {
                byte axis = ReadAxis();
                uint seq = ++_inputSeq;
                _history.Add(seq, axis);
                // UDP 방은 데이터그램이 사라질 수 있어 직전 입력을 함께 싣는 묶음 형식, TCP 방은 단일 형식이다.
                // UDP 송신이 실패해도 TCP로 바꿔 보내지 않는다: 서버는 UDP 방의 TCP GAME_IN을 버린다(7장).
                bool udp = _transport == RoomTransport.Udp;
                if (_session.SendGameIn(udp ? _history.EncodeBundle() : PongInput.Encode(seq, axis)))
                    _gameInSent++;
                else
                    _gameInSendFailed++;
                _metrics.InputGenerated(seq, now, TransportName);
                _nextInputDeadline += interval;
                sent++;
            }
        }

        private void OnPingReceived(double milliseconds, RoomTransport path)
        {
            if (_inMatch) _metrics.Ping(milliseconds, Now, path.DisplayName());
        }

        private string AutomaticCsvPath()
        {
            if (_matchNumber <= 1) return _csvFlag;
            string directory = Path.GetDirectoryName(_csvFlag) ?? "";
            return Path.Combine(directory, Path.GetFileNameWithoutExtension(_csvFlag) + "-match" + _matchNumber + Path.GetExtension(_csvFlag));
        }

        private void ExportCsv(string path)
        {
            if (!_metrics.Started)
            {
                _labView.ExportStatus("경기 시작 후 저장 가능", true);
                return;
            }
            try
            {
                if (string.IsNullOrWhiteSpace(path)) throw new IOException("CSV 경로를 입력하세요");
                string full = Path.GetFullPath(path);
                string directory = Path.GetDirectoryName(full);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                using (var writer = new StreamWriter(full, false, new System.Text.UTF8Encoding(true)))
                    _metrics.WriteCsv(writer, _session.Simulation);
                _labView.ExportStatus("저장 완료 · " + Path.GetFileName(full), false);
                _session.Log.Write($"CSV exported path={full} rows={_metrics.RecordCount}");
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                _labView.ExportStatus("저장 실패 · 경로 확인", true);
                _session.Log.Write("CSV export failed: " + ex.Message);
            }
        }

        private void OnApplicationQuit()
        {
            if (_csvFlag != null && _metrics.Started) ExportCsv(AutomaticCsvPath());
            StopBotPeer();
        }

        private byte ReadAxis()
        {
            var selected = UnityEngine.EventSystems.EventSystem.current?.currentSelectedGameObject;
            if (selected != null && selected.TryGetComponent<InputField>(out var input) && input.isFocused)
                return PongIds.AxisNone;
            if (_bot != null)
                return _buffer.HasLatest ? _bot.Decide(_buffer.Latest, _rules, _mySlot) : PongIds.AxisNone;
            Keyboard kb = Keyboard.current;
            if (kb == null)
                return PongIds.AxisNone;
            bool up = kb.upArrowKey.isPressed || kb.wKey.isPressed;
            bool down = kb.downArrowKey.isPressed || kb.sKey.isPressed;
            if (up == down)
                return PongIds.AxisNone; // 둘 다 누르거나 둘 다 안 누르면 정지
            return up ? PongIds.AxisUp : PongIds.AxisDown;
        }
    }
}
