using System.Diagnostics;
using System.Threading;
using NUnit.Framework;
using Pong.Game;
using Pong.Protocol;
using Relay.Net;

namespace Relay.Tests
{
    /// <summary>봇 상대(PongBotPeer)를 실제 서버(127.0.0.1:7777, Docker)에 붙여 본다.</summary>
    public class BotPeerTests
    {
        [TestCase(false, TestName = "BotPeer_JoinsMyRoomPlaysAndVotesRematch(TCP)")]
        [TestCase(true, TestName = "BotPeer_JoinsMyRoomPlaysAndVotesRematch(UDP)")]
        [Timeout(60000)]
        public void BotPeer_JoinsMyRoomPlaysAndVotesRematch(bool udp)
        {
            RoomTransport transport = udp ? RoomTransport.Udp : RoomTransport.Tcp;
            ServerPeer host = ServerPeer.Connect("host", bindUdp: udp);
            try
            {
                var settings = new PongSettings { win_score = 3 };
                host.Send(ClientMessages.CreateRoom(PongIds.GameId, Protocol.VisibilityPrivate, transport, settings.ToBytes()));
                RoomJoined joined = RoomJoined.Parse(host.WaitFor(MsgType.RoomJoined).Payload);
                using (var bot = new PongBotPeer(ServerPeer.Host, ServerPeer.Port, joined, PongSettings.Parse(joined.Settings), PongIds.TickHz))
                {
                    var sw = Stopwatch.StartNew();
                    double nextInput = 0;
                    int firstBotY = -1;
                    bool botMoved = false, ended = false;
                    while (!ended)
                    {
                        Assert.Less(sw.ElapsedMilliseconds, 45000, "match against the bot did not end");
                        bot.Tick(sw.Elapsed.TotalSeconds);
                        Assert.IsNull(bot.Failure, "bot peer failed");
                        if (host.HasState && sw.Elapsed.TotalMilliseconds >= nextInput)
                        {
                            nextInput = sw.Elapsed.TotalMilliseconds + 1000.0 / PongIds.TickHz;
                            if (udp) host.SendInputUdp(); else host.SendInput();
                        }
                        ended = host.Poll();
                        if (host.HasState)
                        {
                            if (firstBotY < 0) firstBotY = host.Latest.PaddleY(1);
                            botMoved |= host.Latest.PaddleY(1) != firstBotY;
                        }
                        Thread.Sleep(1);
                    }
                    Assert.IsTrue(bot.Joined, "bot got ROOM_JOINED");
                    Assert.AreEqual(udp ? 0 : host.States, host.StatesTcp, "STATE came on the room's transport");
                    Assert.IsTrue(botMoved, "the server applied the bot's inputs: its paddle moved");
                    // 경기가 끝나면 봇이 먼저 다시 하기에 동의한다(자리 1).
                    sw.Restart();
                    Frame voted = default;
                    bool gotVote = false;
                    while (!gotVote && sw.ElapsedMilliseconds < 5000)
                    {
                        bot.Tick(sw.Elapsed.TotalSeconds);
                        while (host.Conn.TryReceive(out RelayEvent e))
                            if (e.Kind == RelayEventKind.Frame && e.Frame.Type == MsgType.RematchVoted)
                            {
                                voted = e.Frame;
                                gotVote = true;
                            }
                        Thread.Sleep(1);
                    }
                    Assert.IsTrue(gotVote, "bot voted for a rematch");
                    Assert.AreEqual(1, SimpleMessages.ParseU8(voted.Payload), "the vote is from the bot's slot");
                }
            }
            finally
            {
                host.Conn.Close();
            }
        }
    }
}
