using System.Collections.Generic;
using NUnit.Framework;
using Pong.Protocol;
using Relay.Net;

namespace Relay.Tests
{
    /// <summary>
    /// 실제 서버(Docker, -p 7777:7777 -p 7777:7777/udp)와 protocol.md 7장 UDP를 확인한다.
    /// 게임 데이터의 길은 방의 transport가 정한다: UDP 방은 STATE · GAME_IN이 UDP(GOAL은 TCP),
    /// TCP 방은 묶인 연결이라도 모두 TCP다. 다른 길로 온 GAME_IN은 서버가 조용히 버린다.
    /// UDP 방은 묶인 연결만 만들거나 들어갈 수 있다(UDP_REQUIRED, 5.3절).
    /// </summary>
    [Category("Server")]
    public class UdpServerTests
    {
        private readonly List<ServerPeer> _peers = new List<ServerPeer>();

        private ServerPeer Connect(string name, bool bindUdp)
        {
            ServerPeer p = ServerPeer.Connect(name, bindUdp);
            _peers.Add(p);
            return p;
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var p in _peers)
                p.Conn.Close();
            _peers.Clear();
        }

        // 서브 대기 3초 동안 공이 멈춰 있어 패들 이동만 볼 수 있고, 첫 득점으로 끝난다.
        private static readonly PongSettings Rules = new PongSettings { win_score = 1, serve_wait_ticks = 90 };

        private static void StartMatch(ServerPeer a, ServerPeer b, RoomTransport transport)
        {
            a.Send(ClientMessages.CreateRoom(PongIds.GameId, Protocol.VisibilityPrivate, transport, Rules.ToBytes()));
            var ja = RoomJoined.Parse(a.WaitFor(MsgType.RoomJoined).Payload);
            Assert.AreEqual(transport, ja.Transport, "creator sees the room transport it asked for");
            b.Send(ClientMessages.JoinByCode(ja.Code));
            var jb = RoomJoined.Parse(b.WaitFor(MsgType.RoomJoined).Payload);
            Assert.AreEqual(1, jb.MySlot);
            Assert.AreEqual(transport, jb.Transport, "joiner sees the same room transport");
            a.WaitFor(MsgType.MatchStart);
            b.WaitFor(MsgType.MatchStart);
        }

        private static System.Action<ServerPeer> Via(bool udp, byte axis) =>
            udp ? (System.Action<ServerPeer>)(p => p.SendInputUdp(axis)) : p => p.SendInput(axis);

        /// <summary>ERROR를 기다려 종류를 확인하고, 연결이 살아 있는지 PING으로 본다(UDP_REQUIRED는 연결 유지, 5.4절).</summary>
        private static void ExpectErrorKeepsConnection(ServerPeer p, ErrorCode code, uint ping)
        {
            var err = ErrorMessage.Parse(p.WaitFor(MsgType.Error).Payload);
            Assert.AreEqual(code, err.Kind, $"{p.Name}: {err}");
            p.Send(ClientMessages.Ping(ping));
            Assert.AreEqual(ping, PongReply.Parse(p.WaitFor(MsgType.Pong).Payload).ClientTimeMs);
            Assert.IsTrue(p.Conn.IsConnected, $"{p.Name}: connection kept after {code}");
        }

        /// <summary>
        /// A(slot 0)는 위, B(slot 1)는 아래로 1.5초(45진행, 끝까지 가는 데 21진행이면 충분) 보낸 뒤
        /// 두 패들이 벽에 붙었는지 본다. 이어서 정지 입력으로 경기를 끝까지 돌린다.
        /// </summary>
        private static void MovePaddlesThenFinish(ServerPeer a, ServerPeer b, bool udp)
        {
            Assert.IsFalse(ServerPeer.Run(a, Via(udp, PongIds.AxisUp), b, Via(udp, PongIds.AxisDown), untilMs: 1500),
                "match must not end during the serve wait");
            // 마지막 입력이 반영된 STATE를 받을 시간을 조금 둔다(정지 입력을 보내며).
            ServerPeer.Run(a, Via(udp, PongIds.AxisNone), b, Via(udp, PongIds.AxisNone), untilMs: 300);
            int top = Rules.paddle_h / 2, bottom = Rules.field_h - Rules.paddle_h / 2;
            foreach (ServerPeer p in new[] { a, b })
            {
                Assert.IsTrue(p.HasState, $"{p.Name}: no STATE");
                Assert.AreEqual(top, p.Latest.Paddle0Y, $"{p.Name} sees paddle0 (A, up)");
                Assert.AreEqual(bottom, p.Latest.Paddle1Y, $"{p.Name} sees paddle1 (B, down)");
                Assert.AreEqual(PongIds.PhaseServe, p.Latest.Phase, $"{p.Name}: still serve wait");
                Assert.Greater(p.Latest.LastInputSeq, 40u, $"{p.Name}: server used this peer's inputs");
                // 6.1절 지연 분해용 값: 확인된 입력은 서버에 도착한 뒤 다음 진행에서 소비되므로 0보다 크고, 30Hz · 큐 상한 4면 1초를 넘지 않는다.
                Assert.Greater(p.Latest.InputWaitUs, 0u, $"{p.Name}: acked input waited inside the server");
                Assert.Less(p.Latest.InputWaitUs, 1_000_000u, $"{p.Name}: input_wait_us bounded");
                Assert.Less(p.Latest.TickLateUs, 1_000_000u, $"{p.Name}: tick_late_us bounded on an idle server");
                AssertFeedbackWindows(p);
            }
            Assert.IsTrue(ServerPeer.Run(a, Via(udp, PongIds.AxisNone), b, Via(udp, PongIds.AxisNone)), "MATCH_END(0)");
            Assert.AreEqual(1, a.GoalsTcp, "A: GOAL is reliable → TCP");
            Assert.AreEqual(1, b.GoalsTcp, "B: GOAL is reliable → TCP");
            Assert.AreEqual(0, a.GoalsUdp + b.GoalsUdp, "GOAL never via UDP");
        }

        /// <summary>
        /// INPUT_FEEDBACK 구간 통계(6.1절): 첫 피드백 뒤로는 15진행마다 오고 구간도 15진행이다. 최댓값은 이번 진행 값 이상,
        /// 합은 진행 수 × 최댓값 이하.
        /// </summary>
        private static void AssertFeedbackWindows(ServerPeer p)
        {
            Assert.Greater(p.Feedbacks.Count, 2, $"{p.Name}: several INPUT_FEEDBACK");
            for (int i = 0; i < p.Feedbacks.Count; i++)
            {
                PongFeedback f = p.Feedbacks[i];
                if (i == 0)
                    Assert.That((int)f.WindowTicks, Is.InRange(1, 15), $"{p.Name}: first window starts at match start");
                else
                {
                    Assert.AreEqual(15u, f.Tick - p.Feedbacks[i - 1].Tick, $"{p.Name}: feedback every 15 ticks");
                    Assert.AreEqual(15, (int)f.WindowTicks, $"{p.Name}: window = ticks since previous feedback");
                }
                Assert.LessOrEqual(f.QueueDepth, f.QueueDepthMax, $"{p.Name}: this tick is inside the window");
                Assert.LessOrEqual(f.QueueDepthMax, 4, $"{p.Name}: queue cap");
                Assert.LessOrEqual(f.QueueDepthSum, f.WindowTicks * f.QueueDepthMax, $"{p.Name}: sum ≤ ticks × max");
            }
        }

        [Test, Timeout(30000)]
        public void UdpPing_AnsweredOverUdpToBoundAddress_InLobbyAndMatch()
        {
            ServerPeer a = Connect("A", bindUdp: true), b = Connect("B", bindUdp: true);
            Assert.IsTrue(a.Conn.SendUdp(ClientMessages.Ping(501)), "A: UDP PING sent");
            RelayEvent lobby = a.WaitForEvent(MsgType.Pong);
            Assert.IsTrue(lobby.ViaUdp, "UDP PING → PONG via UDP (lobby)");
            Assert.AreEqual(501u, PongReply.Parse(lobby.Frame.Payload).ClientTimeMs);

            a.Send(ClientMessages.Ping(502));
            RelayEvent tcp = a.WaitForEvent(MsgType.Pong);
            Assert.IsFalse(tcp.ViaUdp, "TCP PING → PONG via TCP");
            Assert.AreEqual(502u, PongReply.Parse(tcp.Frame.Payload).ClientTimeMs);

            StartMatch(a, b, RoomTransport.Udp);
            Assert.IsTrue(a.Conn.SendUdp(ClientMessages.Ping(503)), "A: UDP PING sent in match");
            RelayEvent match = a.WaitForEvent(MsgType.Pong);
            Assert.IsTrue(match.ViaUdp, "UDP PING → PONG via UDP (match)");
            Assert.AreEqual(503u, PongReply.Parse(match.Frame.Payload).ClientTimeMs);
            Assert.AreEqual(0, a.Conn.UdpDropped, "A: UDP PONG is a well-formed server datagram");
        }

        [Test, Timeout(60000)]
        public void UdpRoom_StateViaUdp_GameInViaUdpMovesPaddles()
        {
            ServerPeer a = Connect("A", bindUdp: true), b = Connect("B", bindUdp: true);
            Assert.AreEqual(UdpState.Bound, a.Conn.UdpState);
            Assert.AreEqual(UdpState.Bound, b.Conn.UdpState);
            StartMatch(a, b, RoomTransport.Udp);
            MovePaddlesThenFinish(a, b, udp: true);

            foreach (ServerPeer p in new[] { a, b })
            {
                Assert.Greater(p.StatesUdp, 60, $"{p.Name}: STATE via UDP");
                Assert.AreEqual(0, p.StatesTcp, $"{p.Name}: UDP room → unreliable GAME_OUT only via UDP");
                Assert.AreEqual(0, p.Conn.UdpDropped, $"{p.Name}: server datagrams well-formed");
            }
        }

        [Test, Timeout(60000)]
        public void TcpRoom_BoundPeersStillUseTcpForAllGameData()
        {
            ServerPeer a = Connect("A", bindUdp: true), b = Connect("B", bindUdp: true);
            StartMatch(a, b, RoomTransport.Tcp);
            MovePaddlesThenFinish(a, b, udp: false);

            foreach (ServerPeer p in new[] { a, b })
            {
                Assert.Greater(p.StatesTcp, 60, $"{p.Name}: STATE via TCP");
                Assert.AreEqual(0, p.StatesUdp, $"{p.Name}: TCP room → nothing via UDP even though bound");
            }
        }

        [Test, Timeout(30000)]
        public void TcpRoom_UdpGameInDroppedSilently()
        {
            ServerPeer a = Connect("A", bindUdp: true), b = Connect("B", bindUdp: true);
            StartMatch(a, b, RoomTransport.Tcp);

            // A는 UDP로만 위 입력을 보낸다: TCP 방이므로 서버는 버리고 A의 패들은 가운데 그대로다.
            ServerPeer.Run(a, Via(true, PongIds.AxisUp), b, Via(false, PongIds.AxisDown), untilMs: 1500);
            Assert.IsTrue(a.HasState, "A: no STATE");
            Assert.AreEqual(Rules.field_h / 2, a.Latest.Paddle0Y, "A's UDP GAME_IN ignored in a TCP room");
            Assert.AreEqual(0u, a.Latest.LastInputSeq, "no input from A was applied");
            Assert.AreEqual(Rules.field_h - Rules.paddle_h / 2, a.Latest.Paddle1Y, "B's TCP GAME_IN used");
            Assert.AreEqual(0, a.StatesUdp + b.StatesUdp, "TCP room → no STATE via UDP");
            a.Send(ClientMessages.Ping(77));
            Assert.AreEqual(77u, PongReply.Parse(a.WaitFor(MsgType.Pong).Payload).ClientTimeMs);
        }

        [Test, Timeout(30000)]
        public void UdpRoom_TcpGameInDroppedSilently()
        {
            ServerPeer a = Connect("A", bindUdp: true), b = Connect("B", bindUdp: true);
            StartMatch(a, b, RoomTransport.Udp);

            // A는 TCP 단일 형식으로만 위 입력을 보낸다: UDP 방이므로 서버는 ERROR 없이 버린다.
            ServerPeer.Run(a, Via(false, PongIds.AxisUp), b, Via(true, PongIds.AxisDown), untilMs: 1500);
            Assert.IsTrue(b.HasState, "B: no STATE");
            Assert.AreEqual(Rules.field_h / 2, b.Latest.Paddle0Y, "A's TCP GAME_IN ignored in a UDP room");
            Assert.AreEqual(Rules.field_h - Rules.paddle_h / 2, b.Latest.Paddle1Y, "B's UDP GAME_IN used");
            Assert.AreEqual(0, a.StatesTcp + b.StatesTcp, "UDP room → STATE only via UDP");
            a.Send(ClientMessages.Ping(78));
            Assert.AreEqual(78u, PongReply.Parse(a.WaitFor(MsgType.Pong).Payload).ClientTimeMs);
            Assert.IsTrue(a.Conn.IsConnected, "A: dropped silently, not disconnected");
        }

        [Test, Timeout(30000)]
        public void UdpRoom_UnboundConnectionGetsUdpRequired_TcpRoomStillAllowed()
        {
            ServerPeer a = Connect("A", bindUdp: true), b = Connect("B", bindUdp: false);
            Assert.AreEqual(UdpState.Off, b.Conn.UdpState);

            // 공개 UDP 방: 목록에 transport와 함께 나오고, 묶이지 않은 B의 JOIN_ROOM은 UDP_REQUIRED.
            a.Send(ClientMessages.CreateRoom(PongIds.GameId, Protocol.VisibilityPublic, RoomTransport.Udp, null));
            var pub = RoomJoined.Parse(a.WaitFor(MsgType.RoomJoined).Payload);
            Assert.AreEqual(RoomTransport.Udp, pub.Transport);
            b.Send(ClientMessages.ListRooms(PongIds.GameId));
            var list = RoomList.Parse(b.WaitFor(MsgType.RoomList).Payload);
            Assert.IsTrue(list.Rooms.Exists(r => r.RoomId == pub.RoomId && r.Transport == RoomTransport.Udp),
                "UDP room listed with its transport");
            b.Send(ClientMessages.JoinRoom(pub.RoomId));
            ExpectErrorKeepsConnection(b, ErrorCode.UdpRequired, 1);
            a.Send(ClientMessages.LeaveRoom());

            // 비공개 UDP 방: 맞는 코드라도 UDP_REQUIRED. 틀린 코드 횟수(5번이면 끊김)로 세지 않는다.
            a.Send(ClientMessages.CreateRoom(PongIds.GameId, Protocol.VisibilityPrivate, RoomTransport.Udp, null));
            var priv = RoomJoined.Parse(a.WaitFor(MsgType.RoomJoined).Payload);
            for (uint i = 0; i < 5; i++)
            {
                b.Send(ClientMessages.JoinByCode(priv.Code));
                ExpectErrorKeepsConnection(b, ErrorCode.UdpRequired, 10 + i);
            }

            // 묶이지 않은 연결은 UDP 방을 만들 수도, UDP로 빠른 입장할 수도 없다.
            b.Send(ClientMessages.CreateRoom(PongIds.GameId, Protocol.VisibilityPublic, RoomTransport.Udp, null));
            ExpectErrorKeepsConnection(b, ErrorCode.UdpRequired, 20);
            b.Send(ClientMessages.QuickJoin(PongIds.GameId, RoomTransport.Udp));
            ExpectErrorKeepsConnection(b, ErrorCode.UdpRequired, 21);

            // TCP 방은 묶기와 상관없이 들어갈 수 있다.
            b.Send(ClientMessages.CreateRoom(PongIds.GameId, Protocol.VisibilityPrivate, RoomTransport.Tcp, null));
            var tcp = RoomJoined.Parse(b.WaitFor(MsgType.RoomJoined).Payload);
            Assert.AreEqual(RoomTransport.Tcp, tcp.Transport);
        }

        [Test, Timeout(30000)]
        public void QuickJoin_GetsRoomWithRequestedTransport()
        {
            // 다른 테스트 · 사람이 남긴 대기 방에 들어갈 수 있으므로 방 번호가 아니라 transport만 본다(5.3절).
            foreach (RoomTransport transport in new[] { RoomTransport.Udp, RoomTransport.Tcp })
            {
                ServerPeer p = Connect("Q" + transport, bindUdp: true);
                p.Send(ClientMessages.QuickJoin(PongIds.GameId, transport));
                var j = RoomJoined.Parse(p.WaitFor(MsgType.RoomJoined).Payload);
                Assert.AreEqual(transport, j.Transport, $"QUICK_JOIN {transport}");
                Assert.IsFalse(j.IsPrivate);
                p.Send(ClientMessages.LeaveRoom());
            }
        }

        [Test, Timeout(30000)]
        public void MalformedUdpGameIn_DroppedSilently_ConnectionKept()
        {
            ServerPeer a = Connect("A", bindUdp: true), b = Connect("B", bindUdp: true);
            StartMatch(a, b, RoomTransport.Udp);

            // 7장 묶기 3번: 형식이 틀린 UDP GAME_IN은 버리기만 한다(TCP였다면 BAD_GAME_INPUT으로 끊는다).
            var wrongN = new byte[11];
            wrongN[0] = 3; // 길이 11은 n = 2
            Assert.IsTrue(a.Conn.SendUdp(FrameEncoder.Encode(MsgType.GameIn, wrongN)));
            Assert.IsTrue(a.Conn.SendUdp(FrameEncoder.Encode(MsgType.GameIn, new byte[] { 0, 0, 0, 1, 7 }))); // axis 7
            byte[] badVersion = ClientMessages.GameIn(PongInput.Encode(1, PongIds.AxisUp));
            badVersion[0] = 2;
            Assert.IsTrue(a.Conn.SendUdp(badVersion));

            // 그 뒤 정상 입력은 그대로 쓰이고, TCP 연결도 살아 있다(ERROR 없이 PONG).
            ServerPeer.Run(a, p => p.SendInputUdp(PongIds.AxisUp), b, p => p.SendInputUdp(), untilMs: 600);
            Assert.Greater(a.Latest.LastInputSeq, 0u, "valid UDP input after malformed ones is used");
            Assert.Less(a.Latest.Paddle0Y, Rules.field_h / 2, "paddle moved up");
            a.Send(ClientMessages.Ping(4321));
            Assert.AreEqual(4321u, PongReply.Parse(a.WaitFor(MsgType.Pong).Payload).ClientTimeMs);
            Assert.IsTrue(a.Conn.IsConnected);
        }
    }
}
