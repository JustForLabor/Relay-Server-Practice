using Relay.Net;
using Relay.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Relay.Lobby
{
    public enum LobbyScreen
    {
        /// <summary>경기 · 결과 화면(게임이 그린다). 로비는 연결 상태와 오류 한 줄만 남긴다.</summary>
        None,
        Connect,
        Env,
        List,
        Create,
        Network,
        Waiting,
        UdpFailed,
    }

    /// <summary>
    /// 로비 쪽 화면 전부(Figma 01 접속 · 내 환경 · 02 방 목록 · 방 생성 · 네트워크 설정 · 03 대기 · UDP 연결 실패).
    /// 시안 좌표(1280×800)를 그대로 쓰고 한 번에 한 화면만 보인다. 접속 상태가 보일 화면의 범위를 정하고
    /// (끊김 → 접속, 로비 → 방 목록, 방 → 대기), 그 안의 이동(목록 ↔ 생성 ↔ 네트워크 설정, 접속 ↔ 내 환경)은 버튼이 한다.
    /// 화면 하나하나는 LobbyScreens.cs에 있다.
    /// </summary>
    public sealed partial class LobbyView
    {
        private const float ErrorSeconds = 8f;
        private readonly LobbyController _lobby;
        private readonly RectTransform _wordmark, _tabsRoot;
        private readonly RectTransform[] _roots = new RectTransform[8];
        private readonly Text _status, _error;
        private readonly UiTooltip _statusTip;
        private readonly UiChoice _tabs;
        private readonly ConnectScreen _connect;
        private readonly EnvScreen _env;
        private readonly ListScreen _list;
        private readonly CreateScreen _create;
        private readonly NetworkScreen _network;
        private readonly WaitingScreen _waiting;
        private readonly UdpFailedScreen _udpFailed;
        private LobbyScreen _screen = LobbyScreen.None;
        private LobbyState _previousState = LobbyState.Offline;
        private UdpState _statusBind = (UdpState)(-1);
        private int _statusRtt = int.MinValue;
        private float _errorUntil;

        /// <summary>방 생성과 빠른 입장이 쓰는 방 전송 방식. UDP가 안 되는 동안만 TCP로 내려간다.</summary>
        public RoomTransport Transport { get; private set; } = RoomTransport.Udp;

        /// <summary>네트워크 설정의 확인으로 고른 값. 다시 접속해 UDP가 되면 Transport가 이 값으로 돌아온다.</summary>
        private RoomTransport _chosenTransport = RoomTransport.Udp;

        public void ChooseTransport(RoomTransport transport) => Transport = _chosenTransport = transport;

        /// <summary>UDP 묶기 결과에 따른 Transport. 실패면 TCP, 성공이면 고른 값, 결과 전이면 지금 값을 그대로 둔다.</summary>
        public static RoomTransport TransportAfterBind(UdpState bind, RoomTransport chosen, RoomTransport current) =>
            bind == UdpState.Failed ? RoomTransport.Tcp : bind == UdpState.Bound ? chosen : current;

        public LobbyView(LobbyController lobby, RectTransform root)
        {
            _lobby = lobby;
            RectTransform design = UiKit.Design(root, "LobbyDesign");
            _wordmark = UiKit.Wordmark(design, lobby.GameTitle);
            _status = UiKit.Text(design, "Status", "", 958, 35, 282, 24, 14, UiKit.Muted, TextAnchor.MiddleRight);
            _statusTip = UiKit.Tooltip(_status, "");
            _connect = new ConnectScreen(this, Surface(design, LobbyScreen.Connect));
            _env = new EnvScreen(this, Surface(design, LobbyScreen.Env));
            _list = new ListScreen(this, Surface(design, LobbyScreen.List));
            _create = new CreateScreen(this, Surface(design, LobbyScreen.Create));
            _network = new NetworkScreen(this, Surface(design, LobbyScreen.Network));
            _waiting = new WaitingScreen(this, Surface(design, LobbyScreen.Waiting));
            _udpFailed = new UdpFailedScreen(this, Surface(design, LobbyScreen.UdpFailed));

            // 방 목록과 방 생성이 함께 쓰는 탭 줄. 연결 해제는 시안에 없어 같은 줄 오른쪽 끝에 보조 버튼으로 둔다.
            _tabsRoot = UiKit.Rect(design, "Tabs", 0, 0, UiKit.DesignWidth, UiKit.DesignHeight);
            _tabs = UiKit.Segment(_tabsRoot, "LobbyTabs", 64, 118, 272, 44, 32, new[] { "방 목록", "방 생성" },
                ButtonKind.Text, 6f, index => Show(index == 0 ? LobbyScreen.List : LobbyScreen.Create));
            UiKit.Button(_tabsRoot, "Disconnect", "연결 해제", 1096, 118, 120, 44, ButtonKind.Secondary, lobby.Disconnect);

            // 오류는 어느 화면에서나 맨 아래 한 줄이다. 바탕이 없어 아래 그래프 · 버튼을 가리지 않는다.
            _error = UiKit.Text(design, "Error", "", 240, 772, 800, 24, 16, UiKit.Error, TextAnchor.MiddleCenter);
            _wordmark.gameObject.SetActive(false);
            _tabsRoot.gameObject.SetActive(false);
            Refresh();
        }

        private RectTransform Surface(RectTransform design, LobbyScreen screen)
        {
            RectTransform surface = UiKit.Rect(design, screen.ToString(), 0, 0, UiKit.DesignWidth, UiKit.DesignHeight);
            surface.gameObject.SetActive(false);
            _roots[(int)screen] = surface;
            return surface;
        }

        public LobbyScreen Screen => _screen;

        public void Show(LobbyScreen screen)
        {
            if (_screen == screen) return;
            // 확인을 누르지 않고 네트워크 설정을 떠나면(이전 · 연결 끊김) 고르던 값을 버린다.
            if (_screen == LobbyScreen.Network) _network.Discard();
            _screen = screen;
            for (int i = 0; i < _roots.Length; i++)
                if (_roots[i] != null) _roots[i].gameObject.SetActive(i == (int)screen);
            bool tabs = screen == LobbyScreen.List || screen == LobbyScreen.Create;
            _tabsRoot.gameObject.SetActive(tabs);
            if (tabs) _tabs.Select(screen == LobbyScreen.Create ? 1 : 0);
            _wordmark.gameObject.SetActive(screen != LobbyScreen.None);
            switch (screen)
            {
                case LobbyScreen.Connect: _connect.Open(); break;
                case LobbyScreen.Env: _env.Open(); break;
                case LobbyScreen.Create: _create.Open(); break;
                case LobbyScreen.Network: _network.Open(); break;
            }
        }

        /// <summary>
        /// 이름으로 화면을 연다(자동 실행 -screen connect|env|list|create|network). 지금 접속 상태에서 볼 수 없는 화면이면 아무것도 하지 않는다.
        /// </summary>
        public void Open(string name)
        {
            LobbyState state = _lobby.State;
            switch (name)
            {
                case "connect": if (state == LobbyState.Offline) Show(LobbyScreen.Connect); break;
                case "env": if (state == LobbyState.Offline) Show(LobbyScreen.Env); break;
                case "list": if (state == LobbyState.Lobby) Show(LobbyScreen.List); break;
                case "create": if (state == LobbyState.Lobby) Show(LobbyScreen.Create); break;
                case "network": if (state == LobbyState.Lobby) Show(LobbyScreen.Network); break;
            }
        }

        public void ShowError(string text)
        {
            _error.text = text;
            _errorUntil = Time.unscaledTime + ErrorSeconds;
        }

        public void ShowClosed(string reason)
        {
            string closure = "연결 끊김: " + reason;
            bool preserveServerError = _error.text.Length > 0 && Time.unscaledTime <= _errorUntil && !_error.text.Contains("연결 끊김: ");
            ShowError(preserveServerError ? _error.text + " · " + closure : closure);
        }

        public void ShowRooms(RoomList list) => _list.ShowRooms(list);

        /// <summary>UDP가 연결되지 않아 UDP 방 행동을 못 했다(시안 'UDP 연결 실패'). what은 하려던 일("방 #12" 등).</summary>
        public void ShowUdpFailure(string what)
        {
            if (_lobby.State != LobbyState.Lobby) return;
            _udpFailed.Set(what);
            Show(LobbyScreen.UdpFailed);
        }

        public void Refresh()
        {
            LobbyState state = _lobby.State;
            LobbyScreen screen = _screen;
            switch (state)
            {
                case LobbyState.Offline:
                    if (screen != LobbyScreen.Env) screen = LobbyScreen.Connect;
                    break;
                case LobbyState.Connecting:
                    screen = LobbyScreen.Connect;
                    break;
                case LobbyState.Lobby:
                    bool lobbyScreen = screen == LobbyScreen.List || screen == LobbyScreen.Create ||
                                       screen == LobbyScreen.Network || screen == LobbyScreen.UdpFailed;
                    if (_previousState != LobbyState.Lobby || !lobbyScreen) screen = LobbyScreen.List;
                    break;
                case LobbyState.Room:
                    screen = _lobby.ResultPhase ? LobbyScreen.None : LobbyScreen.Waiting;
                    break;
                default:
                    screen = LobbyScreen.None;
                    break;
            }
            _previousState = state;
            Show(screen);
            RefreshStatus(state);
            switch (screen)
            {
                case LobbyScreen.Connect: _connect.Refresh(); break;
                case LobbyScreen.List: _list.Refresh(); break;
                case LobbyScreen.Create: _create.Refresh(); break;
                case LobbyScreen.Network: _network.Refresh(); break;
                case LobbyScreen.Waiting: _waiting.Refresh(); break;
            }
            if (_error.text.Length > 0 && Time.unscaledTime > _errorUntil) _error.text = "";
        }

        /// <summary>
        /// 오른쪽 위 "주소:포트  연결됨". 경기 중에는 그 자리에 게임의 버튼이 있어 숨긴다.
        /// UDP 묶기 결과가 바뀌면 방 생성 · 빠른 입장의 전송 방식을 다시 정한다(TransportAfterBind).
        /// </summary>
        private void RefreshStatus(LobbyState state)
        {
            bool show = state == LobbyState.Lobby || state == LobbyState.Room;
            if (_status.gameObject.activeSelf != show) _status.gameObject.SetActive(show);
            if (!show)
            {
                _statusBind = (UdpState)(-1); // 다시 접속하면 주소가 바뀌었을 수 있다
                return;
            }
            UdpState bind = _lobby.Bind;
            if (bind != _statusBind)
            {
                _statusBind = bind;
                _status.text = $"{_lobby.Host}:{_lobby.Port}  연결됨";
                Transport = TransportAfterBind(bind, _chosenTransport, Transport);
            }
            if (_lobby.RttMs != _statusRtt)
            {
                _statusRtt = _lobby.RttMs;
                _statusTip.Description = _statusRtt >= 0 ? $"RTT {_statusRtt} ms" : "";
            }
        }
    }
}
