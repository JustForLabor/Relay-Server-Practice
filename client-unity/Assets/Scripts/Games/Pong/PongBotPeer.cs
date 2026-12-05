using System;
using Pong.Protocol;
using Relay.Net;

namespace Pong.Game
{
    /// <summary>
    /// 봇 상대: 같은 프로그램 안에서 서버에 두 번째로 접속해, 내가 만든 방에 들어와 경기하는 플레이어.
    /// 서버에게는 보통 클라이언트와 같다(프로토콜 · 서버는 바뀌지 않는다). 방의 전송 방식이 UDP면 묶기를 마친 뒤 들어가고
    /// GAME_IN을 묶음 형식으로 UDP에, TCP면 단일 형식으로 TCP에 보낸다(6.1절 · 7장). 입력은 진행 간격마다 PongBot이 정한다.
    /// 경기가 끝나면 바로 다시 하기에 동의해 둔다: 사람이 재경기를 누르면 곧 시작한다.
    /// 네트워크 조건(지연 · 손실 흉내)은 걸지 않는다. Tick은 Unity 메인 스레드에서 매 프레임 부른다.
    /// </summary>
    public sealed class PongBotPeer : IDisposable
    {
        private readonly RelayConnection _conn = new RelayConnection();
        private readonly PongInputHistory _history = new PongInputHistory();
        private readonly PongBot _bot = new PongBot(Environment.TickCount);
        private readonly RoomJoined _room;
        private readonly PongSettings _rules;
        private readonly double _tickInterval;
        private readonly bool _udp;
        private bool _welcomed, _bound, _joinSent, _inMatch, _hasState;
        private int _slot;
        private uint _seq;
        private double _nextInput;
        private PongState _latest;

        /// <summary>방에 들어왔나(ROOM_JOINED를 받았나).</summary>
        public bool Joined { get; private set; }

        /// <summary>더 진행할 수 없게 된 까닭(접속 실패 · UDP 묶기 실패 · 서버 오류 · 끊김). 없으면 null.</summary>
        public string Failure { get; private set; }

        /// <param name="room">내가 받은 ROOM_JOINED. 방 번호 · 입장 코드 · 전송 방식을 여기서 읽는다.</param>
        public PongBotPeer(string host, int port, RoomJoined room, PongSettings rules, int tickHz)
        {
            _room = room;
            _rules = rules;
            _tickInterval = 1.0 / tickHz;
            _udp = room.Transport == RoomTransport.Udp;
            _conn.Start(host, port, bindUdp: _udp);
        }

        /// <param name="now">단조 시계(초). 입력 보낼 때를 정하는 데만 쓴다.</param>
        public void Tick(double now)
        {
            if (Failure != null)
                return;
            while (_conn.TryReceive(out RelayEvent e))
            {
                switch (e.Kind)
                {
                    case RelayEventKind.Closed:
                        Failure = "봇과 서버의 연결이 끊겼습니다: " + e.Reason;
                        return;
                    case RelayEventKind.UdpFailed:
                        Failure = "봇이 UDP로 연결하지 못했습니다: " + e.Reason;
                        return;
                    case RelayEventKind.UdpBound:
                        _bound = true;
                        break;
                    case RelayEventKind.Frame:
                        Handle(e.Frame, now);
                        if (Failure != null)
                            return;
                        break;
                }
            }
            // UDP 방은 묶인 연결만 들어갈 수 있다(7장 묶기 1번).
            if (_welcomed && !_joinSent && (!_udp || _bound))
            {
                _joinSent = true;
                _conn.Send(_room.IsPrivate ? ClientMessages.JoinByCode(_room.Code) : ClientMessages.JoinRoom(_room.RoomId));
            }
            if (!_inMatch)
                return;
            if (now - _nextInput > _tickInterval * 3)
                _nextInput = now; // 긴 멈춤 뒤 몰아 보내지 않는다
            for (int sent = 0; now >= _nextInput && sent < 3; sent++)
            {
                byte axis = _hasState ? _bot.Decide(_latest, _rules, _slot) : PongIds.AxisNone;
                _history.Add(++_seq, axis);
                if (_udp) _conn.SendUdp(ClientMessages.GameIn(_history.EncodeBundle()));
                else _conn.Send(ClientMessages.GameIn(PongInput.Encode(_seq, axis)));
                _nextInput += _tickInterval;
            }
        }

        private void Handle(Frame f, double now)
        {
            switch (f.Type)
            {
                case MsgType.Welcome:
                    _welcomed = true;
                    break;
                case MsgType.RoomJoined:
                    _slot = RoomJoined.Parse(f.Payload).MySlot;
                    Joined = true;
                    break;
                case MsgType.MatchStart:
                    _inMatch = true;
                    _hasState = false;
                    _seq = 0;
                    _history.Clear();
                    _nextInput = now;
                    break;
                case MsgType.MatchEnd:
                    _inMatch = false;
                    if (SimpleMessages.ParseU8(f.Payload) == Relay.Net.Protocol.MatchEndByGame)
                        _conn.Send(ClientMessages.Rematch());
                    break;
                case MsgType.GameOut:
                    if (f.Payload.Length > 0 && f.Payload[0] == PongIds.OutState)
                    {
                        PongState s = PongState.Parse(f.Payload);
                        if (!_hasState || s.Tick > _latest.Tick) // UDP는 순서가 바뀌어 올 수 있다
                        {
                            _latest = s;
                            _hasState = true;
                        }
                    }
                    break;
                case MsgType.Error:
                    Failure = "봇이 방에 들어오지 못했습니다: " + ErrorMessage.Parse(f.Payload).Reason;
                    break;
            }
        }

        public void Dispose() => _conn.Close();
    }
}
