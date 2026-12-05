using System;
using System.Collections.Generic;
using System.Globalization;
using Relay.Net;
using Relay.Session;
using Relay.UI;
using UnityEngine;

namespace Relay.Lobby
{
    public enum LobbyState
    {
        Offline,
        Connecting,
        Lobby,
        Room,
        Match,
    }

    /// <summary>
    /// 공통 로비 흐름(protocol.md 5장)이자 씬의 조립 지점. 같은 오브젝트의 IRoomGame을 찾아 Attach로 세션(IRoomSession)을 넘기고,
    /// 연결 하나(RelayLink)를 갖고 수신을 메인 스레드 Update에서 비우며 공통 메시지는 여기서 처리하고
    /// 게임 메시지(GAME_OUT)와 방 · 경기 사건은 IRoomGame에 넘긴다. 다른 게임도 이 컴포넌트를 그대로 쓴다.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class LobbyController : MonoBehaviour, IRoomSession
    {
        private const float PingInterval = 1f;
        /// <summary>배포 서버(Oracle Cloud 춘천). 처음 실행한 사람이 주소를 몰라도 바로 접속하도록 기본값으로 둔다.</summary>
        public const string DeployHost = "152.67.218.76";

        [Header("서버")]
        [Tooltip("서버 주소다. 명령줄 -relayHost가 있으면 그 값을 쓴다.")]
        public string serverHost = DeployHost;
        [Tooltip("서버 TCP 포트다. UDP도 같은 번호를 쓴다. 명령줄 -relayPort가 있으면 그 값을 쓴다.")]
        [Range(1, 65535)] public int serverPort = 7777;

        [Header("화면")]
        [Tooltip("로비와 점수판 UI를 만들 Canvas의 RectTransform이다")]
        [SerializeField] private RectTransform uiRoot;

        private IRoomGame _game;
        private RelayLink _link;
        private Action<RelayEvent> _handleLinkEvent;
        private LobbyView _view;
        private string _pendingError; // 로비 화면이 생기기 전(게임 Attach 중)에 난 오류. 화면이 생기면 띄운다
        private readonly PingTracker _pings = new PingTracker(); // PING 보낸 시각(RelayClock). RTT 끝은 PONG의 수신 스레드 도착 시각
        private float _nextPing;
        private AutoRun _auto;
        // 마지막으로 하려던 방 행동(무엇 · 다시 하는 법). UDP가 없어 막히면 'UDP 연결 실패' 화면이 이것으로 다시 시도한다.
        private string _roomActionName;
        private Action _roomAction;
        /// <summary>다시 접속한 뒤 UDP 확인 결과가 나오면 한 번 실행할 방 행동(재시도).</summary>
        private Action _retryAfterBind;
        public NetworkSimulationSettings Simulation { get; private set; }

        /// <summary>접속 전에만 실험 조건을 바꾼다. 접속 뒤에는 이 연결에 이미 고정된 값이다.</summary>
        public void SetSimulation(NetworkSimulationSettings simulation)
        {
            if (State != LobbyState.Offline)
            {
                ShowError("연결을 해제한 뒤에 네트워크 조건을 바꿀 수 있습니다");
                return;
            }
            Simulation = simulation;
        }
        public event Action<double, RoomTransport> PingReceived;
        public string GameTitle => _game.Title;
        // 방 생성 · 네트워크 설정 · 대기 화면의 게임 규칙 칸은 게임이 그리고 값도 게임이 갖는다(IRoomGame).
        public void BuildRoomBasics(RectTransform parent) => _game.BuildRoomBasics(parent);
        public void BuildRoomNetwork(RectTransform parent) => _game.BuildRoomNetwork(parent);
        public void ApplyRoomNetwork(bool confirm) => _game.ApplyRoomNetwork(confirm);
        public string RoomNetworkSummary => _game.RoomNetworkSummary;
        public System.Collections.Generic.IReadOnlyList<System.Collections.Generic.KeyValuePair<string, string>> RoomFacts => _game.RoomFacts;
        /// <summary>Start가 만든 화면. 자동 실행이 이름으로 화면을 열 때만 쓴다(-screen).</summary>
        public LobbyView View => _view;

        public string Host { get; private set; }
        public int Port { get; private set; }
        public LobbyState State { get; private set; } = LobbyState.Offline;
        public RoomJoined Room { get; private set; }
        public int PlayerMask { get; private set; }
        /// <summary>마지막 PING 왕복 시간(ms). 아직 없으면 -1.</summary>
        public int RttMs { get; private set; } = -1;
        /// <summary>"경기가 막 끝난 방"(5.5절): 결과 화면을 보고 다시 하기를 고르는 중.</summary>
        public bool ResultPhase { get; private set; }
        public RunOptions Options { get; private set; }
        public RunLog Log { get; private set; }
        /// <summary>WELCOME에서 받은 이 게임의 정보(인원 · tick_hz). WELCOME 전이거나 서버에 없으면 null.</summary>
        public GameInfo Game { get; private set; }
        private UdpState _bindResult;
        /// <summary>
        /// 이 연결의 UDP 묶기 상태(7장 묶기 1번). 접속 전 Off, WELCOME 뒤 결과가 나오기 전 Binding,
        /// 그 뒤 Bound 또는 Failed. 방의 전송 방식(Transport)과는 다른 값이다.
        /// </summary>
        public UdpState Bind => _bindResult != UdpState.Off ? _bindResult
            : State == LobbyState.Offline || State == LobbyState.Connecting ? UdpState.Off : UdpState.Binding;
        /// <summary>묶였나. UDP 방을 만들거나 들어갈 수 있는 조건이다.</summary>
        public bool UdpBound => Bind == UdpState.Bound;
        /// <summary>묶기 결과(성공 · 실패)가 나왔나. 나오기 전에는 방을 만들거나 들어가지 않는다.</summary>
        public bool BindSettled => Bind == UdpState.Bound || Bind == UdpState.Failed;
        /// <summary>들어간 방의 전송 방식(ROOM_JOINED). 방 밖이면 null. 게임 데이터의 길은 이 값이 정한다.</summary>
        public RoomTransport? Transport => Room?.Transport;

        private const string RecentServersKey = "recentServers";
        private const int RecentServersMax = 3;

        /// <summary>접속에 성공한 "주소:포트"를 최근 것부터 최대 3개. 접속 화면의 최근 접속 버튼이 쓴다.</summary>
        public static List<string> RecentServers()
        {
            string saved = PlayerPrefs.GetString(RecentServersKey, "");
            return saved.Length == 0 ? new List<string>() : new List<string>(saved.Split('\n'));
        }

        private void RememberServer()
        {
            List<string> list = RecentServers();
            string server = Host + ":" + Port.ToString(CultureInfo.InvariantCulture);
            list.Remove(server);
            list.Insert(0, server);
            if (list.Count > RecentServersMax) list.RemoveRange(RecentServersMax, list.Count - RecentServersMax);
            PlayerPrefs.SetString(RecentServersKey, string.Join("\n", list));
            PlayerPrefs.Save();
        }

        /// <summary>
        /// 같은 오브젝트의 게임을 붙이고(게임 화면이 로비 화면 아래에 놓이게 먼저) 로비 화면을 만든 뒤, 자동 실행 옵션이 있으면 접속한다.
        /// 명령줄 -relayHost · -relayPort가 있으면 Inspector 값보다 앞선다.
        /// </summary>
        private void Start()
        {
            _game = GetComponent<IRoomGame>();
            if (_game == null)
                throw new MissingComponentException("LobbyController needs an IRoomGame component on " + name);
            _handleLinkEvent = HandleLinkEvent;
            Application.runInBackground = true; // 두 창을 띄우면 한쪽은 늘 포커스가 없다
            uiRoot = UiKit.ResolutionRoot(uiRoot);
            Options = RunOptions.FromCommandLine();
            Log = new RunLog(Options.Get("-log"));
            Host = Options.Get("-relayHost") ?? serverHost;
            Port = Options.GetInt("-relayPort") ?? serverPort;
            try
            {
                Simulation = new NetworkSimulationSettings(Options.GetInt("-simDelay") ?? 0,
                    Options.GetInt("-simJitter") ?? 0, Options.GetInt("-simLoss") ?? 0, Options.GetInt("-simSeed") ?? 1);
            }
            catch (ArgumentOutOfRangeException ex)
            {
                Log.Write("invalid simulation options: " + ex.Message);
            }
            _game.Attach(this, uiRoot);
            _auto = new AutoRun(this, Options);
            _view = new LobbyView(this, uiRoot);
            if (_pendingError != null)
            {
                _view.ShowError(_pendingError);
                _pendingError = null;
            }
            // -screen connect|env는 접속 전 화면이라 자동 접속하지 않는다.
            string screen = Options.Get("-screen")?.ToLowerInvariant();
            bool offlineScreen = screen == "connect" || screen == "env";
            if (!Options.Has("-labOffline") && !offlineScreen && (Options.Has("-autoplay") || Options.Has("-autoConnect") ||
                Options.Has("-relayHost") || Options.Has("-relayPort") || Options.Has("-transport") || Options.Has("-bot") ||
                Options.Has("-shot") || Options.Has("-quitAfter") || Options.Has("-autoRematch") || Options.Has("-winScore") ||
                Options.Has("-csv") || Options.Has("-inputPolicy") || Options.Has("-simDelay") || Options.Has("-simJitter") ||
                Options.Has("-simLoss") || Options.Has("-simSeed") || screen != null))
                Connect();
        }

        public bool ConfigureConnection(string host, int port, NetworkSimulationSettings simulation)
        {
            if (State != LobbyState.Offline)
            {
                ShowError("접속 중에는 연결 설정을 바꿀 수 없습니다. 먼저 연결을 해제하세요");
                return false;
            }
            if (string.IsNullOrWhiteSpace(host) || port < 1 || port > 65535)
            {
                ShowError("서버 주소와 포트를 확인하세요. 포트는 1-65535 사이의 정수여야 합니다");
                return false;
            }
            Host = host.Trim();
            Port = port;
            Simulation = simulation;
            return true;
        }

        public void Disconnect()
        {
            _link?.Abandon();
            OnClosed("closed locally");
            _link = null;
        }

        /// <summary>
        /// 'UDP 연결 실패' 화면의 재시도. UDP 확인은 접속할 때 한 번만 하므로 다시 접속하고,
        /// 결과가 나오면 막혔던 방 행동을 한 번 더 한다(또 막히면 같은 화면이 다시 뜬다).
        /// </summary>
        public void RetryUdp()
        {
            Action retry = _roomAction;
            Log.Write("UDP retry: reconnect");
            Disconnect();
            _retryAfterBind = retry;
            Connect();
        }

        public void Connect()
        {
            _link?.Abandon(); // 이전 연결의 Closed 등이 새 연결 화면을 흔들지 않게 버린다.
            _link = new RelayLink(Simulation);
            State = LobbyState.Connecting;
            _bindResult = UdpState.Off;
            RttMs = -1;
            _pings.Clear();
            Log.Write($"connect {Host}:{Port}");
            Log.Write("simulation " + Simulation + " (complete application frames each direction; TCP FIFO, UDP-only loss/reorder; bind excluded)");
            _link.Start(Host, Port);
        }

        // ---- 보내기 (버튼 · 자동 실행 · 게임이 부른다) ----

        public void RequestRoomList() => Send(ClientMessages.ListRooms(_game.GameId));

        /// <summary>
        /// 방을 만들거나 들어갈 수 없는 까닭. 할 수 있으면 null(7장 묶기 1번 · 5.3절).
        /// 묶기 결과가 나오기 전에는 모든 방 행동을 막고, UDP 방은 묶인 연결만 허용한다.
        /// transport가 null이면(코드 입장처럼 방의 전송 방식을 미리 모를 때) 묶기 결과만 본다: 그때는 서버가 UDP_REQUIRED로 답한다.
        /// </summary>
        public string RoomActionBlock(RoomTransport? transport) => RoomActionBlock(State, Bind, transport);

        /// <summary>RoomActionBlock의 판정 규칙. 연결 상태와 묶기 상태만으로 정해진다.</summary>
        public static string RoomActionBlock(LobbyState state, UdpState bind, RoomTransport? transport)
        {
            if (state == LobbyState.Offline || state == LobbyState.Connecting)
                return "서버에 연결되어 있지 않습니다";
            if (bind != UdpState.Bound && bind != UdpState.Failed)
                return "UDP 연결을 확인하는 중입니다. 잠시 뒤 다시 시도하세요";
            if (transport == RoomTransport.Udp && bind != UdpState.Bound)
                return "UDP 연결이 없어 UDP 방을 쓸 수 없습니다";
            return null;
        }

        /// <summary>
        /// 방 행동을 해도 되나. 막히면 까닭을 띄운다: UDP 확인이 실패한 연결의 UDP 방 행동은 'UDP 연결 실패' 화면,
        /// 그 밖에는 오류 한 줄. what은 화면에 보일 행동 이름, retry는 같은 행동을 다시 하는 법이다.
        /// </summary>
        private bool CheckRoomAction(RoomTransport? transport, string action, string what, Action retry)
        {
            _roomActionName = what;
            _roomAction = retry;
            string block = RoomActionBlock(transport);
            if (block == null)
                return true;
            Log.Write($"{action} blocked: bind={Bind}");
            if (State == LobbyState.Lobby && Bind == UdpState.Failed && _view != null)
            {
                Log.Write("error: " + block);
                _view.ShowUdpFailure(what);
            }
            else
                ShowError(block);
            return false;
        }

        public void QuickJoin(RoomTransport transport)
        {
            if (!CheckRoomAction(transport, "QUICK_JOIN", "빠른 입장", () => QuickJoin(transport)))
                return;
            Log.Write($"QUICK_JOIN transport={transport.DisplayName()}");
            Send(ClientMessages.QuickJoin(_game.GameId, transport));
        }

        public void CreateRoom(bool isPrivate, RoomTransport transport)
        {
            if (!CheckRoomAction(transport, "CREATE_ROOM", "방 생성", () => CreateRoom(isPrivate, transport)))
                return;
            string bad = _game.ValidateSettings();
            if (bad != null)
            {
                ShowError("경기 규칙 값이 허용 범위를 벗어났습니다: " + bad);
                return;
            }
            byte vis = isPrivate ? Protocol.VisibilityPrivate : Protocol.VisibilityPublic;
            Log.Write($"CREATE_ROOM {(isPrivate ? "private" : "public")} transport={transport.DisplayName()}");
            Send(ClientMessages.CreateRoom(_game.GameId, vis, transport, _game.CreateSettings()));
        }

        /// <summary>목록의 방에 들어간다. transport는 ROOM_LIST에 나온 그 방의 전송 방식이다.</summary>
        public void JoinRoom(uint roomId, RoomTransport transport)
        {
            if (!CheckRoomAction(transport, "JOIN_ROOM", "방 #" + roomId, () => JoinRoom(roomId, transport)))
                return;
            Log.Write($"JOIN_ROOM {roomId} transport={transport.DisplayName()}");
            Send(ClientMessages.JoinRoom(roomId));
        }

        public void JoinByCode(string raw)
        {
            string code = (raw ?? "").Trim().ToUpperInvariant();
            // 알파벳 밖 글자도 서버는 틀린 코드로 센다(5번이면 끊김). 오타로 횟수를 쓰지 않게 여기서 거른다.
            if (!Protocol.IsValidRoomCode(code))
            {
                ShowError("입장 코드는 대문자와 숫자로 된 6글자입니다. 0, 1, O, I는 쓰지 않습니다");
                return;
            }
            if (!CheckRoomAction(null, "JOIN_BY_CODE", "비공개 코드 " + code, () => JoinByCode(code)))
                return;
            Log.Write($"JOIN_BY_CODE {code}");
            Send(ClientMessages.JoinByCode(code));
        }

        /// <summary>5.2절 7번: 서버는 답하지 않는다. 보낸 즉시 로비로 본다.</summary>
        public void LeaveRoom()
        {
            if (State != LobbyState.Room && State != LobbyState.Match)
                return;
            Log.Write("LEAVE_ROOM");
            Send(ClientMessages.LeaveRoom());
            _link?.FlushGame(preserveNewerReceived: false);
            ExitRoom();
            RequestRoomList();
        }

        public void Rematch()
        {
            Log.Write("REMATCH sent");
            Send(ClientMessages.Rematch());
        }

        /// <summary>
        /// GAME_IN을 방의 전송 방식으로 보낸다(7장 표): TCP 방은 TCP, UDP 방은 UDP. 다른 길로는 보내지 않는다
        /// (서버가 조용히 버린다). 형식은 게임이 Transport를 보고 고른다. 방 밖이거나 UDP 송신에 실패하면 false.
        /// UDP는 사라져도 되는 길이라 UDP 송신 실패를 오류로 띄우지 않는다.
        /// </summary>
        public bool SendGameIn(byte[] payload)
        {
            if (Transport == null || _link == null || !_link.IsConnected) return false;
            byte[] frame = ClientMessages.GameIn(payload);
            if (Transport == RoomTransport.Tcp)
            {
                Send(frame);
                return true;
            }
            return _link.Send(frame, true, Time.realtimeSinceStartupAsDouble);
        }

        private void Send(byte[] frame)
        {
            if (_link == null || !_link.Send(frame, false, Time.realtimeSinceStartupAsDouble))
                ShowError("서버에 연결되어 있지 않습니다");
        }

        public void ShowError(string text)
        {
            Log.Write("error: " + text);
            if (_view != null)
                _view.ShowError(text);
            else
                _pendingError = text;
        }

        // ---- 받기 ----

        private void Update()
        {
            if (_link == null)
            {
                _auto?.Tick();
                _view?.Refresh();
                return;
            }
            _link.Poll(Time.realtimeSinceStartupAsDouble, _handleLinkEvent);
            if (_retryAfterBind != null && State == LobbyState.Lobby && BindSettled)
            {
                Action retry = _retryAfterBind;
                _retryAfterBind = null;
                retry();
            }

            if (_link != null && _link.IsConnected && Time.unscaledTime >= _nextPing)
            {
                _nextPing = Time.unscaledTime + PingInterval;
                // 7장 UDP PING: UDP 방 안에서는 게임 데이터와 같은 길(UDP)로 잰다. 송신이 실패하거나 PONG이 사라지면
                // 표본이 없을 뿐이고 TCP로 바꿔 보내지 않는다. 로비 · TCP 방은 TCP.
                byte[] ping = ClientMessages.Ping(_pings.Stamp(RelayClock.NowMs));
                if (Transport == RoomTransport.Udp)
                    _link.Send(ping, true, Time.realtimeSinceStartupAsDouble);
                else
                    Send(ping);
            }
            _auto.Tick();
            _view.Refresh();
        }

        private void HandleLinkEvent(RelayEvent e)
        {
            switch (e.Kind)
            {
                case RelayEventKind.Connected:
                    Log.Write("connected");
                    break;
                case RelayEventKind.Closed:
                    OnClosed(e.Reason);
                    break;
                case RelayEventKind.UdpBound:
                    _bindResult = UdpState.Bound;
                    Log.Write("UDP bound: UDP and TCP rooms available");
                    break;
                case RelayEventKind.UdpFailed:
                    _bindResult = UdpState.Failed;
                    Log.Write("UDP bind failed, TCP rooms only: " + e.Reason);
                    break;
                case RelayEventKind.Frame:
                    Dispatch(e);
                    break;
            }
        }

        private void Dispatch(RelayEvent e)
        {
            try
            {
                Handle(e);
            }
            catch (ProtocolException ex)
            {
                // 서버 바이트가 명세와 다르면 서버처럼 연결을 닫는다(5.4절의 "바로 끊는다"와 같은 태도).
                ShowError("서버가 보낸 메시지에 오류가 있습니다: " + ex.Message);
                _link.Close();
            }
        }

        private void Handle(RelayEvent e)
        {
            Frame f = e.Frame;
            switch (f.Type)
            {
                case MsgType.Welcome:
                    var w = Welcome.Parse(f.Payload);
                    Log.Write($"WELCOME conn_id={w.ConnId} games={w.Games.Count}");
                    State = LobbyState.Lobby;
                    RememberServer();
                    Game = w.Games.Find(g => g.GameId == _game.GameId);
                    if (Game == null)
                        ShowError($"서버에 game_id가 {_game.GameId}인 게임이 없습니다");
                    else
                        Log.Write($"game {Game.Name}: {Game.MinPlayers}-{Game.MaxPlayers} players, tick_hz={Game.TickHz}");
                    RequestRoomList();
                    _auto.OnWelcome();
                    break;
                case MsgType.RoomList:
                    var list = RoomList.Parse(f.Payload);
                    if (list.GameId == _game.GameId)
                        _view.ShowRooms(list);
                    break;
                case MsgType.RoomJoined:
                    Room = RoomJoined.Parse(f.Payload);
                    PlayerMask = Room.PlayerMask;
                    State = LobbyState.Room;
                    ResultPhase = false;
                    Log.Write($"ROOM_JOINED room={Room.RoomId} slot={Room.MySlot} transport={Room.Transport.DisplayName()} " +
                              $"{(Room.IsPrivate ? "private code=" + Room.Code : "public")} mask={Room.PlayerMask}");
                    _game.OnRoomJoined(Room);
                    break;
                case MsgType.PlayerJoined:
                    int joined = SimpleMessages.ParseU8(f.Payload);
                    PlayerMask |= 1 << joined;
                    Log.Write($"PLAYER_JOINED slot={joined}");
                    _game.OnPlayerJoined(joined);
                    break;
                case MsgType.PlayerLeft:
                    int left = SimpleMessages.ParseU8(f.Payload);
                    PlayerMask &= ~(1 << left);
                    ResultPhase = false; // 5.5절 3번: 동의가 지워지고 보통 대기 방이 된다
                    Log.Write($"PLAYER_LEFT slot={left}");
                    _game.OnPlayerLeft(left);
                    break;
                case MsgType.MatchStart:
                    uint startTick = SimpleMessages.ParseU32(f.Payload);
                    State = LobbyState.Match;
                    ResultPhase = false;
                    _link.FlushGame(preserveNewerReceived: true);
                    Log.Write($"MATCH_START start_tick={startTick}");
                    _game.OnMatchStart(startTick);
                    _auto.OnMatchStart();
                    break;
                case MsgType.MatchEnd:
                    byte reason = SimpleMessages.ParseU8(f.Payload);
                    if (State == LobbyState.Match)
                        State = LobbyState.Room;
                    ResultPhase = reason == Protocol.MatchEndByGame;
                    _link.FlushGame(preserveNewerReceived: true);
                    Log.Write($"MATCH_END reason={reason}");
                    _game.OnMatchEnd(reason);
                    _auto.OnMatchEnd(reason);
                    break;
                case MsgType.Pong:
                    var pong = PongReply.Parse(f.Payload);
                    // RTT 끝은 이 처리 시각이 아니라 PONG 도착 시각(수신 스레드 · 흉내 낸 지연 포함): 화면 프레임 대기는 네트워크가 아니다.
                    if (_pings.TryRtt(pong.ClientTimeMs, e.ArrivalMs, out double rtt))
                    {
                        RttMs = (int)Math.Round(rtt);
                        PingReceived?.Invoke(rtt, e.ViaUdp ? RoomTransport.Udp : RoomTransport.Tcp);
                    }
                    break;
                case MsgType.RematchVoted:
                    int voter = SimpleMessages.ParseU8(f.Payload);
                    Log.Write($"REMATCH_VOTED slot={voter}");
                    _game.OnRematchVoted(voter);
                    break;
                case MsgType.Error:
                    var err = ErrorMessage.Parse(f.Payload);
                    // 코드로 들어가려던 방이 UDP 방이었다: 서버가 알려 준 뒤에야 알 수 있다.
                    if (err.Kind == ErrorCode.UdpRequired && State == LobbyState.Lobby)
                    {
                        Log.Write("error: " + Describe(err));
                        _view.ShowUdpFailure(_roomActionName);
                    }
                    else
                        ShowError(Describe(err));
                    break;
                case MsgType.GameOut:
                    if (State == LobbyState.Match)
                        _game.OnGameOut(f.Payload, e.ArrivalMs);
                    break;
            }
        }

        private void OnClosed(string reason)
        {
            Log.Write("disconnected: " + reason);
            _link?.ClearPending();
            _retryAfterBind = null;
            bool wasInRoom = State == LobbyState.Room || State == LobbyState.Match;
            State = LobbyState.Offline;
            _bindResult = UdpState.Off;
            RttMs = -1;
            if (wasInRoom)
                ExitRoom();
            if (reason != "closed locally")
                _view?.ShowClosed(reason); // Preserve the preceding server ERROR while still reporting the close.
        }

        private void ExitRoom()
        {
            _link?.FlushGame(preserveNewerReceived: false);
            if (State == LobbyState.Room || State == LobbyState.Match)
                State = LobbyState.Lobby;
            Room = null;
            PlayerMask = 0;
            ResultPhase = false;
            _game.OnLeftRoom();
        }

        /// <summary>서버 ERROR를 화면에 띄울 한국어 문장으로 바꾼다(5.4절).</summary>
        public static string Describe(ErrorMessage e)
        {
            string text;
            switch (e.Kind)
            {
                case ErrorCode.BadState: text = "서버가 지금 이 요청을 처리할 수 없습니다"; break;
                case ErrorCode.UnknownGame: text = "서버에 이 게임이 없습니다"; break;
                case ErrorCode.RoomNotFound: text = "서버가 방을 찾지 못했습니다. 방이 사라졌거나 비공개 방입니다"; break;
                case ErrorCode.RoomFull: text = "방이 꽉 찼습니다"; break;
                case ErrorCode.BadCode: text = "입장 코드가 틀렸습니다"; break;
                case ErrorCode.TooManyCodeTries: text = "입장 코드를 5번 틀려서 서버가 연결을 끊습니다"; break;
                case ErrorCode.BadGameInput: text = "서버가 게임 입력을 거부했습니다"; break;
                case ErrorCode.ServerFull: text = "서버 정원이 가득 찼습니다"; break;
                case ErrorCode.BadSettings: text = "서버가 경기 규칙 값을 거부했습니다"; break;
                case ErrorCode.UdpRequired: text = "UDP 연결이 없어 UDP 방에 들어갈 수 없습니다"; break;
                default: text = "오류"; break;
            }
            return string.IsNullOrEmpty(e.Reason) ? $"{text} ({e.Code})" : $"{text} ({e.Code}: {e.Reason})";
        }

        private void OnDestroy()
        {
            _link?.Close();
            Log?.Write("quit");
            Log?.Dispose();
        }
    }
}
