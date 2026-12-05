using NUnit.Framework;
using Relay.Lobby;
using Relay.Net;

namespace Relay.Tests
{
    /// <summary>
    /// 7장 묶기 1번 · 5.3절: 클라이언트는 묶기 결과 전에는 방을 만들거나 들어가지 않고,
    /// 묶이지 않았으면 UDP 방 행동만 막는다(TCP로 바꾸지 않는다).
    /// </summary>
    public class RoomTransportTests
    {
        [Test]
        public void RoomActions_BlockedUntilConnectedAndBindSettled()
        {
            foreach (LobbyState offline in new[] { LobbyState.Offline, LobbyState.Connecting })
                Assert.AreEqual("서버에 연결되어 있지 않습니다",
                    LobbyController.RoomActionBlock(offline, UdpState.Off, RoomTransport.Tcp));
            // WELCOME 뒤 묶기 결과 전(Binding)에는 TCP 방 · 코드 입장도 막는다.
            foreach (RoomTransport? t in new RoomTransport?[] { RoomTransport.Tcp, RoomTransport.Udp, null })
                Assert.AreEqual("UDP 연결을 확인하는 중입니다. 잠시 뒤 다시 시도하세요",
                    LobbyController.RoomActionBlock(LobbyState.Lobby, UdpState.Binding, t), $"transport {t}");
        }

        [Test]
        public void RoomActions_UdpRoomNeedsBound_TcpRoomAlwaysAllowedAfterResult()
        {
            Assert.IsNull(LobbyController.RoomActionBlock(LobbyState.Lobby, UdpState.Bound, RoomTransport.Udp));
            Assert.IsNull(LobbyController.RoomActionBlock(LobbyState.Lobby, UdpState.Bound, RoomTransport.Tcp));
            Assert.AreEqual("UDP 연결이 없어 UDP 방을 쓸 수 없습니다",
                LobbyController.RoomActionBlock(LobbyState.Lobby, UdpState.Failed, RoomTransport.Udp));
            Assert.IsNull(LobbyController.RoomActionBlock(LobbyState.Lobby, UdpState.Failed, RoomTransport.Tcp));
            // 코드 입장은 방의 전송 방식을 모르므로 결과만 나왔으면 보낸다: UDP 방이면 서버가 UDP_REQUIRED로 답한다.
            Assert.IsNull(LobbyController.RoomActionBlock(LobbyState.Lobby, UdpState.Failed, null));
        }

        [Test]
        public void Transport_FallsBackToTcpOnFailure_AndReturnsToChoiceWhenBound()
        {
            // UDP가 막힌 서버: 고른 값이 UDP여도 TCP로 내려간다.
            RoomTransport t = LobbyView.TransportAfterBind(UdpState.Failed, RoomTransport.Udp, RoomTransport.Udp);
            Assert.AreEqual(RoomTransport.Tcp, t);
            // 다시 접속해 결과를 기다리는 동안은 그대로 둔다.
            t = LobbyView.TransportAfterBind(UdpState.Binding, RoomTransport.Udp, t);
            Assert.AreEqual(RoomTransport.Tcp, t);
            // UDP가 되는 서버: 고른 값(UDP)으로 돌아온다.
            Assert.AreEqual(RoomTransport.Udp, LobbyView.TransportAfterBind(UdpState.Bound, RoomTransport.Udp, t));
            // TCP를 고른 사람은 UDP가 돼도 TCP다.
            Assert.AreEqual(RoomTransport.Tcp, LobbyView.TransportAfterBind(UdpState.Bound, RoomTransport.Tcp, RoomTransport.Tcp));
        }
    }
}
