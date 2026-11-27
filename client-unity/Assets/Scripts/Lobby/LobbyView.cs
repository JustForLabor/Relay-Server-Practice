using System.Collections.Generic;
using Relay.Net;
using Relay.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Relay.Lobby
{
    /// <summary>방 탐색 · 생성 · 서버 연결 · 개인 실험을 서로 다른 작업면으로 분리한다.</summary>
    public sealed class LobbyView
    {
        private const float ErrorSeconds = 8f;
        private readonly LobbyController _lobby;
        private readonly Text _status, _error, _roomListEmpty, _roomTitle, _roomCode, _roomPlayers, _roomInfo;
        private readonly Text _listNote, _createNote;
        private readonly RectTransform _errorStrip, _lobbyPanel, _roomPanel, _roomList, _disconnected;
        private readonly RectTransform[] _surfaces = new RectTransform[4];
        private readonly Button[] _tabs = new Button[4];
        private readonly ConnectionOptionsView _connectionOptions;
        private readonly NetworkSimulationView _simulationOptions;
        private readonly CanvasGroup _listActions, _creationActions;
        private readonly InputField _codeInput;
        private readonly Button _public, _private, _joinCode, _connectDirect;
        private readonly Button _quickUdp, _quickTcp, _udpRoom, _tcpRoom, _create;
        private readonly UiTooltip _quickUdpTip, _udpRoomTip;
        private readonly List<GameObject> _roomRows = new List<GameObject>();
        private readonly List<(Button Join, RoomEntry Room)> _roomJoins = new List<(Button Join, RoomEntry Room)>();
        private bool _isPrivate;
        private RoomTransport _roomTransport = RoomTransport.Udp;
        private LobbyState _previousState = LobbyState.Offline;
        private float _errorUntil;
        public bool HasVisibleError => _error.text.Length > 0 && Time.unscaledTime <= _errorUntil;

        public LobbyView(LobbyController lobby, RectTransform root)
        {
            _lobby = lobby;
            _status = UiKit.Overlay(root, "Status", 16, TextAnchor.UpperLeft, new Vector2(0, 1), new Vector2(.7f, 1));
            ((RectTransform)_status.transform).offsetMin = new Vector2(40, -44);
            _errorStrip = UiKit.Child(root, "ErrorStrip");
            _errorStrip.anchorMin = Vector2.zero;
            _errorStrip.anchorMax = new Vector2(1, 0);
            _errorStrip.pivot = new Vector2(.5f, 0);
            _errorStrip.sizeDelta = new Vector2(0, 44);
            _errorStrip.gameObject.AddComponent<Image>().color = UiKit.PanelColor;
            _error = UiKit.Overlay(_errorStrip, "Error", 18, TextAnchor.MiddleCenter, Vector2.zero, Vector2.one);
            _error.color = UiKit.ErrorColor;
            _errorStrip.gameObject.SetActive(false);

            _lobbyPanel = UiKit.Panel(root, "LobbyPanel", 1000, new Vector2(.5f, .5f));
            var layout = _lobbyPanel.GetComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(32, 32, 28, 28);
            layout.spacing = 20;
            UiKit.Label(_lobbyPanel, lobby.GameTitle, 32);
            RectTransform tabs = UiKit.Row(_lobbyPanel, 44);
            string[] names = { "방 목록", "방 만들기", "서버 연결", "Network Simulation" };
            for (int i = 0; i < _tabs.Length; i++)
            {
                int tab = i;
                _tabs[i] = UiKit.Button(tabs, names[i], () => SelectTab(tab));
                _surfaces[i] = TabBody(_lobbyPanel, names[i]);
            }

            RectTransform list = _surfaces[0];
            _disconnected = TabBody(list, "ConnectionNeeded");
            UiKit.Label(_disconnected, "서버 연결 필요", 24);
            _connectDirect = UiKit.Button(_disconnected, "접속", () => _connectionOptions.Connect());
            UiKit.Width(_connectDirect, 180);
            RectTransform listBody = TabBody(list, "Rooms");
            _listActions = listBody.gameObject.AddComponent<CanvasGroup>();
            RectTransform row = UiKit.Row(listBody, 44);
            UiKit.Label(row, "공개 방", 24);
            UiKit.Width(UiKit.Button(row, "새로고침", lobby.RequestRoomList), 132);
            _quickUdp = UiKit.Button(row, "빠른 입장 UDP", () => lobby.QuickJoin(RoomTransport.Udp));
            UiKit.Width(_quickUdp, 170);
            _quickUdpTip = UiKit.Tooltip(_quickUdp, "");
            _quickTcp = UiKit.Button(row, "빠른 입장 TCP", () => lobby.QuickJoin(RoomTransport.Tcp));
            UiKit.Width(_quickTcp, 170);
            UiKit.Tooltip(_quickTcp, "같은 Transport의 가장 오래 기다린 공개 방에 들어갑니다. 없으면 기본 규칙으로 새 방을 만듭니다.");
            _listNote = UiKit.Label(listBody, "", 15);
            _listNote.color = UiKit.MutedColor;
            _roomList = UiKit.ScrollList(listBody, 224);
            _roomListEmpty = UiKit.Label(_roomList, "공개 방 없음", 18, TextAnchor.MiddleCenter);
            row = UiKit.Row(listBody, 44);
            UiKit.Width(UiKit.Label(row, "초대 코드", 17), 96);
            _codeInput = UiKit.Input(row, "6자리 코드", Protocol.RoomCodeLength);
            _codeInput.onValidateInput = (text, index, c) => char.ToUpperInvariant(c);
            _joinCode = UiKit.Button(row, "입장", () => lobby.JoinByCode(_codeInput.text));
            UiKit.Width(_joinCode, 132);

            RectTransform creation = _surfaces[1];
            _creationActions = creation.gameObject.AddComponent<CanvasGroup>();
            UiKit.Label(creation, "방 만들기", 24);
            row = UiKit.Row(creation, 44);
            UiKit.Width(UiKit.Label(row, "공개 범위", 17), 180);
            _public = UiKit.Button(row, "공개", () => SetVisibility(false));
            _private = UiKit.Button(row, "비공개", () => SetVisibility(true));
            row = UiKit.Row(creation, 44);
            Text transportTitle = UiKit.Label(row, "Transport · 방 공통", 17);
            UiKit.Width(transportTitle, 180);
            UiKit.Tooltip(transportTitle, "방의 게임 입력·상태가 오가는 길입니다. 서버가 방의 모든 플레이어에게 같게 적용합니다. " +
                "UDP 방은 UDP가 연결된 플레이어만 들어올 수 있습니다. 방·득점 등 신뢰 메시지는 항상 TCP입니다.");
            _udpRoom = UiKit.Button(row, "UDP", () => SetRoomTransport(RoomTransport.Udp));
            _udpRoomTip = UiKit.Tooltip(_udpRoom, "");
            _tcpRoom = UiKit.Button(row, "TCP", () => SetRoomTransport(RoomTransport.Tcp));
            UiKit.Tooltip(_tcpRoom, "입력·상태를 모두 TCP로 주고받습니다. UDP 연결 여부와 상관없이 누구나 들어올 수 있습니다.");
            _createNote = UiKit.Label(creation, "", 15);
            _createNote.color = UiKit.MutedColor;
            lobby.BuildRoomOptions(creation);
            _create = UiKit.Button(creation, "만들기", () => lobby.CreateRoom(_isPrivate, _roomTransport));
            SetVisibility(false);
            SetRoomTransport(RoomTransport.Udp);

            UiKit.Label(_surfaces[2], "서버 연결", 24);
            _connectionOptions = new ConnectionOptionsView(lobby, _surfaces[2]);
            UiKit.Label(_surfaces[3], "Network Simulation", 24);
            _simulationOptions = new NetworkSimulationView(lobby, _surfaces[3]);
            SelectTab(lobby.State == LobbyState.Lobby ? 0 : 2);

            _roomPanel = UiKit.Panel(root, "RoomPanel", 560, new Vector2(.5f, .57f));
            _roomPanel.GetComponent<VerticalLayoutGroup>().spacing = 16;
            _roomTitle = UiKit.Label(_roomPanel, "", 28, TextAnchor.MiddleCenter);
            _roomPlayers = UiKit.Label(_roomPanel, "", 20, TextAnchor.MiddleCenter);
            _roomInfo = UiKit.Label(_roomPanel, "", 18, TextAnchor.MiddleCenter);
            UiKit.Height(_roomInfo, 32);
            _roomCode = UiKit.Label(_roomPanel, "", 28, TextAnchor.MiddleCenter);
            _roomCode.color = new Color(1f, .812f, .439f);
            UiKit.Button(_roomPanel, "나가기", lobby.LeaveRoom);
        }

        private static RectTransform TabBody(RectTransform parent, string name)
        {
            RectTransform body = UiKit.Child(parent, name);
            var layout = body.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;
            layout.spacing = 16;
            return body;
        }

        /// <summary>0 방 목록, 1 생성, 2 연결, 3 개인 실험.</summary>
        public void SelectTab(int tab)
        {
            for (int i = 0; i < _surfaces.Length; i++)
            {
                bool selected = i == tab;
                _surfaces[i].gameObject.SetActive(selected);
                _tabs[i].GetComponent<Image>().color = selected ? new Color(.447f, .792f, .894f) : UiKit.PanelColor;
                _tabs[i].GetComponentInChildren<Text>().color = selected ? new Color(.063f, .169f, .227f) : new Color(.686f, .769f, .812f);
            }
        }

        private void SetVisibility(bool isPrivate)
        {
            _isPrivate = isPrivate;
            _public.GetComponent<Image>().color = !isPrivate ? UiKit.ButtonColor : UiKit.PanelColor;
            _private.GetComponent<Image>().color = isPrivate ? UiKit.ButtonColor : UiKit.PanelColor;
            UiKit.SetButtonText(_public, !isPrivate ? "공개 · 선택됨" : "공개");
            UiKit.SetButtonText(_private, isPrivate ? "비공개 · 선택됨" : "비공개");
        }

        private void SetRoomTransport(RoomTransport transport)
        {
            _roomTransport = transport;
            bool udp = transport == RoomTransport.Udp;
            _udpRoom.GetComponent<Image>().color = udp ? UiKit.ButtonColor : UiKit.PanelColor;
            _tcpRoom.GetComponent<Image>().color = !udp ? UiKit.ButtonColor : UiKit.PanelColor;
            UiKit.SetButtonText(_udpRoom, udp ? "UDP · 선택됨" : "UDP");
            UiKit.SetButtonText(_tcpRoom, !udp ? "TCP · 선택됨" : "TCP");
        }

        public void ShowError(string text)
        {
            _error.text = text;
            _errorUntil = Time.unscaledTime + ErrorSeconds;
            _errorStrip.gameObject.SetActive(true);
            _errorStrip.SetAsLastSibling();
        }

        public void ShowClosed(string reason)
        {
            string closure = "연결 끊김: " + reason;
            bool preserveServerError = HasVisibleError && !_error.text.Contains("연결 끊김: ");
            ShowError(preserveServerError ? _error.text + " · " + closure : closure);
        }

        public void ShowRooms(RoomList list)
        {
            foreach (GameObject go in _roomRows) Object.Destroy(go);
            _roomRows.Clear();
            _roomJoins.Clear();
            _roomListEmpty.gameObject.SetActive(list.Rooms.Count == 0);
            foreach (RoomEntry room in list.Rooms)
            {
                uint id = room.RoomId;
                RoomTransport transport = room.Transport;
                RectTransform row = UiKit.Row(_roomList, 48);
                UiKit.Label(row, $"방 #{id}", 18);
                UiKit.Width(UiKit.Label(row, transport.DisplayName(), 18, TextAnchor.MiddleCenter), 80);
                UiKit.Width(UiKit.Label(row, $"{room.Players} / {room.MaxPlayers}", 18, TextAnchor.MiddleCenter), 120);
                Button button = UiKit.Button(row, "입장", () => _lobby.JoinRoom(id, transport));
                UiKit.Width(button, 112);
                _roomJoins.Add((button, room));
                _roomRows.Add(row.gameObject);
            }
            RefreshRoomActions();
        }

        /// <summary>
        /// 방 행동 버튼을 묶기 상태에 맞춘다(7장 묶기 1번): 결과 전에는 모두 막고, 묶이지 않았으면 UDP 방 행동만 막는다.
        /// 막힌 까닭은 안내 줄과 툴팁에 쓴다.
        /// </summary>
        private void RefreshRoomActions()
        {
            bool connected = _lobby.State == LobbyState.Lobby;
            string anyBlock = _lobby.RoomActionBlock(RoomTransport.Tcp);
            string udpBlock = _lobby.RoomActionBlock(RoomTransport.Udp);
            _quickUdp.interactable = udpBlock == null;
            _quickTcp.interactable = anyBlock == null;
            _quickUdpTip.Description = udpBlock ??
                "같은 Transport의 가장 오래 기다린 공개 방에 들어갑니다. 없으면 기본 규칙으로 새 방을 만듭니다.";
            foreach ((Button join, RoomEntry room) in _roomJoins)
                join.interactable = room.Players < room.MaxPlayers && _lobby.RoomActionBlock(room.Transport) == null;
            _joinCode.interactable = connected && anyBlock == null && _codeInput.text.Length == Protocol.RoomCodeLength;
            string note = !connected ? "" : anyBlock ?? (udpBlock != null ? "UDP 사용 불가 · TCP 방만 입장할 수 있습니다" : "");
            _listNote.text = note;
            _listNote.gameObject.SetActive(note.Length > 0);

            _udpRoom.interactable = udpBlock == null;
            _udpRoomTip.Description = udpBlock ?? "입력·상태를 UDP로 주고받습니다. UDP가 연결된 플레이어만 들어올 수 있습니다.";
            _create.interactable = _lobby.RoomActionBlock(_roomTransport) == null;
            string createNote = !connected ? "" : anyBlock ??
                (udpBlock != null ? (_roomTransport == RoomTransport.Udp ? "UDP 사용 불가 · TCP를 고르세요" : "UDP 사용 불가 · TCP 방만") : "");
            _createNote.text = createNote;
            _createNote.gameObject.SetActive(createNote.Length > 0);
        }

        public void Refresh()
        {
            LobbyState state = _lobby.State;
            string rtt = _lobby.RttMs >= 0 ? $" · RTT {_lobby.RttMs} ms" : "";
            _status.text = $"{StateText(state)}{TransportText(state)}{rtt}";
            bool inLobby = state == LobbyState.Offline || state == LobbyState.Connecting || state == LobbyState.Lobby;
            _lobbyPanel.gameObject.SetActive(inLobby);
            if (state == LobbyState.Lobby && _previousState != LobbyState.Lobby) SelectTab(0);
            _previousState = state;
            _connectionOptions.Refresh();
            _simulationOptions.Refresh();
            bool connected = state == LobbyState.Lobby;
            _disconnected.gameObject.SetActive(!connected);
            _connectDirect.interactable = state == LobbyState.Offline;
            UiKit.SetButtonText(_connectDirect, state == LobbyState.Connecting ? "접속 중" : "접속");
            _listActions.gameObject.SetActive(connected);
            _listActions.interactable = _listActions.blocksRaycasts = connected;
            _creationActions.interactable = _creationActions.blocksRaycasts = connected;
            _creationActions.alpha = connected ? 1f : .45f;
            _codeInput.interactable = connected;
            RefreshRoomActions();
            _roomPanel.gameObject.SetActive(state == LobbyState.Room && !_lobby.ResultPhase);
            if (_roomPanel.gameObject.activeSelf) FillRoom(_lobby.Room);
            if (_error.text.Length > 0 && Time.unscaledTime > _errorUntil)
            {
                _error.text = "";
                _errorStrip.gameObject.SetActive(false);
            }
            if (_errorStrip.gameObject.activeSelf) _errorStrip.SetAsLastSibling();
        }

        private void FillRoom(RoomJoined room)
        {
            if (room == null) return;
            _roomTitle.text = $"{(room.IsPrivate ? "비공개" : "공개")} 방 #{room.RoomId}";
            _roomCode.gameObject.SetActive(room.IsPrivate);
            _roomCode.text = room.IsPrivate ? $"초대 코드  {room.Code}" : "";
            int count = 0;
            for (int i = 0; i < 8; i++) if ((_lobby.PlayerMask & (1 << i)) != 0) count++;
            _roomPlayers.text = $"{count} / {room.MaxPlayers} · 상대 대기";
            RoomTransport? transport = _lobby.Transport;
            string rules = _lobby.RoomRulesDescription;
            _roomInfo.text = transport == null ? rules : $"{transport.Value.DisplayName()} · {rules}";
        }

        /// <summary>로비에서는 이 연결의 UDP 묶기 상태, 방 안에서는 그 방의 전송 방식.</summary>
        private string TransportText(LobbyState state)
        {
            if (state == LobbyState.Offline || state == LobbyState.Connecting) return "";
            RoomTransport? room = _lobby.Transport;
            if (room != null) return $" · {room.Value.DisplayName()} 방";
            return " · " + ConnectionOptionsView.BindText(_lobby.Bind);
        }

        private static string StateText(LobbyState state)
        {
            switch (state)
            {
                case LobbyState.Offline: return "미접속";
                case LobbyState.Connecting: return "접속 중";
                case LobbyState.Lobby: return "로비";
                case LobbyState.Room: return "대기";
                default: return "경기";
            }
        }
    }
}
