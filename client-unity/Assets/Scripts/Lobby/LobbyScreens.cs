using System;
using System.Collections.Generic;
using System.Globalization;
using Relay.Net;
using Relay.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Relay.Lobby
{
    // 로비 화면 하나하나. 좌표는 Figma 노드 값이고(주석의 번호가 프레임 id), 긴 설명은 화면에 쓰지 않고 툴팁에 둔다.
    public sealed partial class LobbyView
    {
        private static Text Title(RectTransform root, string text, float x, float y) =>
            UiKit.Text(root, "Title", text, x, y, 400, 45, 32, UiKit.Ink, TextAnchor.MiddleLeft, UiKit.BoldFont);

        /// <summary>16px 흐린 라벨. 폭을 글자에 맞춰 툴팁이 글자 위에서만 뜬다.</summary>
        private static Text Caption(RectTransform root, string text, float x, float y, string tooltip = null)
        {
            Text label = UiKit.Text(root, "Label_" + text, text, x, y, 300, 22, 16, UiKit.Muted);
            label.rectTransform.sizeDelta = new Vector2(label.preferredWidth, 22);
            if (tooltip != null) UiKit.Tooltip(label, tooltip);
            return label;
        }

        /// <summary>01 접속 (6:2): 서버 주소 · 포트, 내 환경, 접속. 접속 중에는 같은 버튼이 취소다.</summary>
        private sealed class ConnectScreen
        {
            private readonly LobbyView _view;
            private readonly InputField _host, _port;
            private readonly Button _env, _connect;
            private readonly Text _progress;
            private readonly UiTooltip _envTip;
            private bool _dirty = true;
            private LobbyState _shown;

            public ConnectScreen(LobbyView view, RectTransform root)
            {
                _view = view;
                LobbyController lobby = view._lobby;
                Title(root, "서버 접속", 280, 208);
                _progress = UiKit.Text(root, "Progress", "", 280, 256, 300, 22, 16, UiKit.Muted);
                _host = UiKit.Field(root, "Server", 280, 300, 480, 253);
                _host.text = lobby.Host;
                UiKit.Tooltip(_host, "기본값은 배포 서버(Oracle Cloud)입니다. 내 PC에서 서버를 띄웠다면 127.0.0.1을 넣으세요.");
                _port = UiKit.Field(root, "Port", 784, 300, 216, 5);
                _port.contentType = InputField.ContentType.IntegerNumber;
                _port.text = lobby.Port.ToString(CultureInfo.InvariantCulture);
                _env = UiKit.Button(root, "EnvButton", "내 환경", 280, 440, 180, 48, ButtonKind.Secondary,
                    () => view.Show(LobbyScreen.Env));
                _envTip = UiKit.Tooltip(_env, "");
                _connect = UiKit.Button(root, "ConnectButton", "접속", 784, 440, 216, 48, ButtonKind.Primary, Connect);
            }

            public void Open() => _dirty = true;

            private void Connect()
            {
                LobbyController lobby = _view._lobby;
                if (lobby.State != LobbyState.Offline)
                {
                    lobby.Disconnect();
                    return;
                }
                if (!int.TryParse(_port.text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int port))
                {
                    lobby.ShowError("포트는 1–65535 정수로 입력하세요");
                    return;
                }
                if (lobby.ConfigureConnection(_host.text, port, lobby.Simulation)) lobby.Connect();
            }

            public void Refresh()
            {
                LobbyController lobby = _view._lobby;
                if (!_dirty && lobby.State == _shown) return;
                _dirty = false;
                _shown = lobby.State;
                bool offline = _shown == LobbyState.Offline;
                UiKit.Enable(_host, offline);
                UiKit.Enable(_port, offline);
                UiKit.Enable(_env, offline);
                UiKit.Label(_connect).text = offline ? "접속" : "취소";
                UiKit.SetKind(_connect, offline ? ButtonKind.Primary : ButtonKind.Secondary);
                _progress.text = offline ? "" : "접속 중";
                NetworkSimulationSettings s = lobby.Simulation;
                _envTip.Description = "접속 전에 내 연결에만 거는 Delay · Jitter · UDP Packet Loss. " +
                    $"지금 {s.DelayMs} ms / ±{s.JitterMs} ms / {s.LossPercent}% · Seed {s.Seed}";
            }
        }

        /// <summary>내 환경 (6:23): 접속 전에만 바꾸는 개인 네트워크 조건. 적용을 눌러야 쓰이고 접속 화면으로 돌아간다.</summary>
        private sealed class EnvScreen
        {
            private readonly LobbyView _view;
            private readonly Slider _delay, _jitter, _loss;
            private readonly InputField _seed;

            public EnvScreen(LobbyView view, RectTransform root)
            {
                _view = view;
                Title(root, "내 환경", 240, 168);
                UiKit.Text(root, "Subtitle", "접속 전 설정", 240, 222, 300, 22, 16, UiKit.Muted);
                _delay = Row(root, "Delay", 285, 500, v => v + " ms",
                    "내 연결의 송신 · 수신 애플리케이션 프레임 각각에 적용하는 지연입니다. UDP 연결 확인은 제외합니다. 0–500 ms");
                _jitter = Row(root, "Jitter", 383, 200, v => "±" + v + " ms",
                    "기본 지연 주변의 무작위 편차입니다. TCP는 순서를 보존하며 UDP는 순서가 바뀔 수 있습니다. 0–200 ms");
                _loss = Row(root, "UDP Packet Loss", 481, 30, v => v + "%",
                    "UDP 게임 프레임에만 적용합니다. TCP와 UDP 연결 확인은 손실 대상이 아닙니다. 0–30%");
                Caption(root, "Seed", 240, 584, "지연 · 지터 · 손실 난수 시드입니다. 같은 조건의 실험을 반복할 때 같은 값을 씁니다.");
                _seed = UiKit.Input(root, "Input_Seed", 240, 614, 180, 52, 11);
                _seed.contentType = InputField.ContentType.IntegerNumber;
                UiKit.Button(root, "Reset", "초기화", 784, 628, 120, 48, ButtonKind.Text, () => Load(default, 1));
                UiKit.Button(root, "Apply", "적용", 920, 628, 120, 48, ButtonKind.Primary, Apply);
            }

            /// <summary>항목 한 줄: 이름(왼쪽) · 값(시안의 x 864) · 그 아래 슬라이더.</summary>
            private static Slider Row(RectTransform root, string label, float y, int max, Func<int, string> format, string tooltip)
            {
                Text name = UiKit.Text(root, "Label_" + label, label, 240, y, 600, 28, 20, UiKit.Ink);
                name.rectTransform.sizeDelta = new Vector2(name.preferredWidth, 28);
                UiKit.Tooltip(name, tooltip);
                Text value = UiKit.Text(root, "Value_" + label, format(0), 864, y + 3, 150, 22, 22, UiKit.Ink,
                    TextAnchor.MiddleLeft, UiKit.DisplayFont);
                return UiKit.Slider(root, "Slider_" + label, 240, y + 41, 800, 0, max, v => value.text = format(v));
            }

            public void Open()
            {
                NetworkSimulationSettings s = _view._lobby.Simulation;
                Load(s, s.Seed);
            }

            private void Load(NetworkSimulationSettings s, int seed)
            {
                _delay.value = s.DelayMs;
                _jitter.value = s.JitterMs;
                _loss.value = s.LossPercent;
                _seed.text = seed.ToString(CultureInfo.InvariantCulture);
            }

            private void Apply()
            {
                LobbyController lobby = _view._lobby;
                if (!int.TryParse(_seed.text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int seed))
                {
                    lobby.ShowError("Seed는 정수로 입력하세요");
                    return;
                }
                lobby.SetSimulation(new NetworkSimulationSettings(Mathf.RoundToInt(_delay.value), Mathf.RoundToInt(_jitter.value),
                    Mathf.RoundToInt(_loss.value), seed));
                _view.Show(LobbyScreen.Connect);
            }
        }

        /// <summary>02 방 목록 (6:65): 공개 방 표, 비공개 코드 입장, 갱신, 빠른 입장.</summary>
        private sealed class ListScreen
        {
            private const float RowHeight = 88;
            private readonly LobbyView _view;
            private readonly RectTransform _content;
            private readonly Text _empty;
            private readonly InputField _code;
            private readonly Button _joinCode, _quick;
            private readonly List<GameObject> _rows = new List<GameObject>();
            private readonly List<(Button Join, RoomEntry Room)> _joins = new List<(Button Join, RoomEntry Room)>();

            public ListScreen(LobbyView view, RectTransform root)
            {
                _view = view;
                LobbyController lobby = view._lobby;
                Caption(root, "방", 64, 221);
                Caption(root, "Transport", 440, 221, "그 방의 게임 입력 · 상태가 오가는 길. UDP 방은 UDP가 연결된 플레이어만 들어갈 수 있습니다.");
                Caption(root, "Input Buffer", 616, 221, "서버의 입력 큐 처리 방식. 방 목록에는 실려 오지 않아 들어간 뒤 대기 화면에서 보입니다.");
                Caption(root, "인원", 872, 221);

                // 방이 화면보다 많으면 표 안에서만 굴린다. 투명 판이 휠 · 끌기를 받는다.
                RectTransform viewport = UiKit.Rect(root, "Rooms", 64, 256, 1152, 344);
                Image hit = viewport.gameObject.AddComponent<Image>();
                hit.color = Color.clear;
                hit.canvasRenderer.cullTransparentMesh = false;
                viewport.gameObject.AddComponent<RectMask2D>();
                _content = UiKit.Rect(viewport, "Content", 0, 0, 1152, 0);
                var scroll = viewport.gameObject.AddComponent<ScrollRect>();
                scroll.viewport = viewport;
                scroll.content = _content;
                scroll.horizontal = false;
                scroll.movementType = ScrollRect.MovementType.Clamped;
                scroll.scrollSensitivity = 30f;
                _empty = UiKit.Text(root, "Empty", "방 없음", 64, 286, 300, 28, 20, UiKit.Muted);

                _code = UiKit.Field(root, "비공개 코드", 64, 612, 336, Protocol.RoomCodeLength);
                _code.onValidateInput = (text, index, c) => char.ToUpperInvariant(c);
                _joinCode = UiKit.Button(root, "CodeJoin", "코드 입장", 416, 652, 160, 48, ButtonKind.Secondary,
                    () => lobby.JoinByCode(_code.text));
                UiKit.Button(root, "Refresh", "갱신", 888, 652, 120, 48, ButtonKind.Text, lobby.RequestRoomList);
                _quick = UiKit.Button(root, "QuickJoin", "빠른 입장", 1024, 652, 192, 48, ButtonKind.Primary,
                    () => lobby.QuickJoin(view.Transport));
                UiKit.Tooltip(_quick, "가장 오래 기다린 공개 방에 들어갑니다. 없으면 기본 규칙으로 새 방을 만듭니다. " +
                    "Transport는 방 생성의 네트워크 설정에서 고른 값을 씁니다.");
            }

            public void ShowRooms(RoomList list)
            {
                foreach (GameObject row in _rows) UnityEngine.Object.Destroy(row);
                _rows.Clear();
                _joins.Clear();
                _empty.gameObject.SetActive(list.Rooms.Count == 0);
                LobbyController lobby = _view._lobby;
                for (int i = 0; i < list.Rooms.Count; i++)
                {
                    RoomEntry room = list.Rooms[i];
                    uint id = room.RoomId;
                    RoomTransport transport = room.Transport;
                    RectTransform row = UiKit.Rect(_content, "Room" + id, 0, i * RowHeight, 1152, RowHeight);
                    UiKit.Text(row, "Name", "방 #" + id, 0, 27, 360, 34, 24, UiKit.Ink, TextAnchor.MiddleLeft, UiKit.BoldFont);
                    UiKit.Text(row, "Transport", transport.DisplayName(), 376, 30, 160, 28, 20, UiKit.Ink);
                    UiKit.Text(row, "Policy", "—", 552, 30, 240, 28, 20, UiKit.Ink);
                    UiKit.Text(row, "Players", $"{room.Players} / {room.MaxPlayers}", 808, 30, 144, 28, 20, UiKit.Muted);
                    Button join = UiKit.Button(row, "Join", "입장", 968, 20, 144, 48, ButtonKind.Secondary,
                        () => lobby.JoinRoom(id, transport));
                    _joins.Add((join, room));
                    _rows.Add(row.gameObject);
                }
                _content.sizeDelta = new Vector2(1152, list.Rooms.Count * RowHeight);
            }

            /// <summary>
            /// UDP 확인 결과가 나오기 전에는 방 행동을 모두 막는다(7장 묶기 1번). 결과가 실패여도 UDP 방 버튼은 눌린다:
            /// 누르면 'UDP 연결 실패' 화면이 까닭과 재시도를 보인다.
            /// </summary>
            public void Refresh()
            {
                bool settled = _view._lobby.RoomActionBlock(null) == null;
                foreach ((Button join, RoomEntry room) in _joins)
                    UiKit.Enable(join, settled && room.Players < room.MaxPlayers);
                UiKit.Enable(_joinCode, settled); // 코드가 틀리면 누른 뒤 오류 한 줄로 알린다
                UiKit.Enable(_quick, settled);
            }
        }

        /// <summary>방 생성 (6:118): 공개 범위, 게임 규칙 칸(게임이 그린다), 네트워크 요약, 취소 · 생성.</summary>
        private sealed class CreateScreen
        {
            private readonly LobbyView _view;
            private readonly Text _summary;
            private readonly Button _create;
            private bool _private;

            public CreateScreen(LobbyView view, RectTransform root)
            {
                _view = view;
                LobbyController lobby = view._lobby;
                Caption(root, "공개 범위", 64, 208, "공개 방은 방 목록에 보입니다. 비공개 방은 입장 코드로만 들어옵니다.");
                UiChoice visibility = UiKit.Segment(root, "Visibility", 64, 238, 440, 52, 8, new[] { "공개", "비공개" },
                    ButtonKind.Plain, 4f, index => _private = index == 1);
                visibility.Select(0);
                lobby.BuildRoomBasics(UiKit.Rect(root, "GameBasics", 64, 336, 440, 240));

                Caption(root, "네트워크", 640, 208, "이 방의 Transport와 입력 큐 처리 방식. 서버가 방의 모든 플레이어에게 같게 적용합니다.");
                _summary = UiKit.Text(root, "NetworkSummary", "", 640, 238, 400, 28, 20, UiKit.Ink);
                UiKit.Button(root, "NetworkButton", "네트워크 설정", 640, 274, 160, 48, ButtonKind.Secondary,
                    () => view.Show(LobbyScreen.Network));
                UiKit.Button(root, "Cancel", "취소", 64, 688, 192, 48, ButtonKind.Secondary, () => view.Show(LobbyScreen.List));
                _create = UiKit.Button(root, "Create", "생성", 1024, 688, 192, 48, ButtonKind.Primary,
                    () => lobby.CreateRoom(_private, view.Transport));
            }

            public void Open() =>
                _summary.text = _view.Transport.DisplayName() + " · " + _view._lobby.RoomNetworkSummary;

            public void Refresh() => UiKit.Enable(_create, _view._lobby.RoomActionBlock(null) == null);
        }

        /// <summary>네트워크 설정 (66:53): 방 공통 Transport와 게임의 네트워크 규칙. 확인을 눌러야 방 생성에 쓰인다.</summary>
        private sealed class NetworkScreen
        {
            private readonly LobbyView _view;
            private readonly UiChoice _transport;
            private RoomTransport _draft;

            public NetworkScreen(LobbyView view, RectTransform root)
            {
                _view = view;
                LobbyController lobby = view._lobby;
                UiKit.Text(root, "Title", "네트워크 설정", 64, 112, 400, 45, 32, UiKit.Ink, TextAnchor.MiddleLeft, UiKit.BoldFont);
                UiKit.Text(root, "Subtitle", "방 참가자 모두에게 같게 적용", 64, 161, 400, 22, 16, UiKit.Muted);
                Caption(root, "Transport", 64, 224, "게임 입력 · 상태가 오가는 길입니다. 방 · 득점 등 신뢰 메시지는 항상 TCP입니다.");
                _transport = UiKit.Segment(root, "TransportChoice", 64, 256, 440, 48, 12, new[] { "TCP", "UDP" },
                    ButtonKind.Secondary, 6f, index => _draft = index == 1 ? RoomTransport.Udp : RoomTransport.Tcp);
                UiKit.Tooltip(_transport[0], "입력 · 상태를 모두 TCP로 주고받습니다. UDP 연결 여부와 상관없이 누구나 들어올 수 있습니다.");
                UiKit.Tooltip(_transport[1], "입력 · 상태를 UDP로 주고받습니다. UDP가 연결된 플레이어만 들어올 수 있습니다.");
                lobby.BuildRoomNetwork(UiKit.Rect(root, "GameNetwork", 640, 224, 576, 340));
                UiKit.Button(root, "Back", "이전", 64, 688, 192, 48, ButtonKind.Secondary, () => view.Show(LobbyScreen.Create));
                UiKit.Button(root, "Confirm", "확인", 1024, 688, 192, 48, ButtonKind.Primary, () =>
                {
                    view.Transport = _draft;
                    lobby.ApplyRoomNetwork(true);
                    view.Show(LobbyScreen.Create);
                });
            }

            public void Open()
            {
                _draft = _view.Transport;
                _transport.Select(_draft == RoomTransport.Udp ? 1 : 0);
            }

            public void Discard() => _view._lobby.ApplyRoomNetwork(false);
        }

        /// <summary>03 대기 (6:167): 방 이름, 비공개 방의 입장 코드, 나 · 상대, 방 규칙, 방 나가기.</summary>
        private sealed class WaitingScreen
        {
            private readonly LobbyView _view;
            private readonly RectTransform _codeRow;
            private readonly Text _title, _code, _otherStatus, _transport, _count;
            private readonly Text[] _factLabels = new Text[2], _factValues = new Text[2];
            private readonly Image _otherBar;
            private readonly Button _copy;
            private RoomJoined _room;
            private int _mask = -1, _players;
            private bool _otherLeft;
            private float _copiedUntil;

            public WaitingScreen(LobbyView view, RectTransform root)
            {
                _view = view;
                _title = UiKit.Text(root, "Title", "", 64, 128, 600, 39, 28, UiKit.Ink, TextAnchor.MiddleLeft, UiKit.BoldFont);
                _codeRow = UiKit.Rect(root, "Code", 0, 0, UiKit.DesignWidth, UiKit.DesignHeight);
                UiKit.Text(_codeRow, "Label", "입장 코드", 64, 224, 176, 25, 18, UiKit.Muted);
                _code = UiKit.Text(_codeRow, "Value", "", 264, 212, 140, 48, 48, UiKit.Ink, TextAnchor.MiddleLeft, UiKit.DisplayFont);
                _copy = UiKit.Button(_codeRow, "Copy", "복사", 418, 216, 96, 40, ButtonKind.Secondary, Copy);

                UiKit.Box(root, "MeCard", 64, 340, 560, 152, UiKit.Panel);
                UiKit.Box(root, "MeBar", 88, 380, 7, 72, UiKit.Mine);
                UiKit.Text(root, "MeName", "나", 119, 375, 300, 39, 28, UiKit.Ink, TextAnchor.MiddleLeft, UiKit.BoldFont);
                UiKit.Text(root, "MeStatus", "접속 완료", 119, 422, 300, 28, 20, UiKit.Mine);
                UiKit.Box(root, "OtherCard", 656, 340, 560, 152, UiKit.Panel);
                _otherBar = UiKit.Box(root, "OtherBar", 680, 380, 7, 72, UiKit.Muted);
                UiKit.Text(root, "OtherName", "상대", 711, 375, 300, 39, 28, UiKit.Ink, TextAnchor.MiddleLeft, UiKit.BoldFont);
                _otherStatus = UiKit.Text(root, "OtherStatus", "", 711, 422, 300, 28, 20, UiKit.Muted);

                _transport = UiKit.Meter(root, "Transport", "—", 64, 572, 240);
                for (int i = 0; i < _factLabels.Length; i++)
                {
                    float x = 360 + i * 296;
                    _factLabels[i] = UiKit.Text(root, "FactLabel" + i, "", x, 572, 240, 20, 14, UiKit.Muted);
                    _factValues[i] = UiKit.Text(root, "FactValue" + i, "", x, 594, 240, 31, 22, UiKit.Ink,
                        TextAnchor.MiddleLeft, UiKit.BoldFont);
                }
                UiKit.Button(root, "Leave", "방 나가기", 64, 688, 176, 48, ButtonKind.Secondary, view._lobby.LeaveRoom);
                _count = UiKit.Text(root, "Count", "", 1092, 688, 120, 36, 36, UiKit.Muted, TextAnchor.MiddleLeft, UiKit.DisplayFont);
            }

            private void Copy()
            {
                if (_room == null || !_room.IsPrivate) return;
                GUIUtility.systemCopyBuffer = _room.Code;
                UiKit.Label(_copy).text = "복사됨";
                _copiedUntil = Time.unscaledTime + 1.5f;
            }

            public void Refresh()
            {
                if (_copiedUntil > 0 && Time.unscaledTime > _copiedUntil)
                {
                    _copiedUntil = 0;
                    UiKit.Label(_copy).text = "복사";
                }
                LobbyController lobby = _view._lobby;
                RoomJoined room = lobby.Room;
                if (room == null || (room == _room && lobby.PlayerMask == _mask)) return;
                int players = 0;
                for (int i = 0; i < 8; i++)
                    if ((lobby.PlayerMask & (1 << i)) != 0) players++;
                // 같은 방에서 사람이 줄었으면 상대가 나간 것이다. 다음 사람이 들어올 때까지 그렇게 적어 둔다.
                _otherLeft = room == _room && (players < _players || (_otherLeft && players < 2));
                _room = room;
                _mask = lobby.PlayerMask;
                _players = players;

                _title.text = (room.IsPrivate ? "비공개 #" : "공개 #") + room.RoomId;
                _codeRow.gameObject.SetActive(room.IsPrivate);
                _code.text = room.IsPrivate ? room.Code : "";
                bool other = players > 1;
                _otherBar.color = other ? UiKit.Ink : UiKit.Muted;
                _otherStatus.color = other ? UiKit.Ink : UiKit.Muted;
                _otherStatus.text = other ? "접속 완료" : _otherLeft ? "퇴장" : "입장 대기";
                _transport.text = room.Transport.DisplayName();
                IReadOnlyList<KeyValuePair<string, string>> facts = lobby.RoomFacts;
                for (int i = 0; i < _factLabels.Length; i++)
                {
                    bool has = i < facts.Count;
                    _factLabels[i].text = has ? facts[i].Key : "";
                    _factValues[i].text = has ? facts[i].Value : "";
                }
                _count.text = $"{players} / {room.MaxPlayers}";
            }
        }

        /// <summary>
        /// UDP 연결 실패 (6:406): UDP가 연결되지 않은 채 UDP 방 행동을 했을 때. 방 나가기는 그 행동을 접고 방 목록으로,
        /// 재시도는 다시 접속해 UDP를 한 번 더 확인한 뒤 같은 행동을 다시 한다.
        /// </summary>
        private sealed class UdpFailedScreen
        {
            private readonly Text _what;

            public UdpFailedScreen(LobbyView view, RectTransform root)
            {
                UiKit.Text(root, "Title", "UDP 연결 실패", 400, 236, 400, 50, 36, UiKit.Mine, TextAnchor.MiddleLeft, UiKit.BoldFont);
                _what = UiKit.Text(root, "What", "", 400, 306, 400, 28, 20, UiKit.Muted);
                UiKit.Text(root, "Message", "UDP 연결이 필요합니다", 400, 358, 400, 31, 22, UiKit.Ink);
                UiKit.Button(root, "Leave", "방 나가기", 400, 480, 216, 48, ButtonKind.Secondary, () => view.Show(LobbyScreen.List));
                UiKit.Button(root, "Retry", "재시도", 664, 480, 216, 48, ButtonKind.Primary, view._lobby.RetryUdp);
            }

            public void Set(string what) => _what.text = what;
        }
    }
}
