using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using NUnit.Framework;
using Pong.Protocol;
using Relay.Net;

namespace Relay.Tests
{
    /// <summary>
    /// RelayLink가 실제 TCP 연결(루프백의 가짜 서버) 위에서 네트워크 조건의 수신 순서 보장을 지키는지 본다.
    /// 서버가 보낸 바이트는 모두 now=0에 받은 것으로 넣고, 그 뒤의 now로 지연 큐를 비운다.
    /// </summary>
    public class RelayLinkTests
    {
        private TcpListener _listener;
        private Thread _server;
        private readonly ManualResetEventSlim _serverDone = new ManualResetEventSlim();

        [TearDown]
        public void TearDown()
        {
            _listener?.Stop();
            _server?.Join(2000);
        }

        /// <summary>한 연결을 받아 frames를 차례로 쓰고 닫는 가짜 서버. 포트를 돌려준다.</summary>
        private int Serve(params byte[][] frames)
        {
            _serverDone.Reset(); // NUnit은 한 fixture 객체를 여러 테스트에 쓴다: 이전 테스트의 완료 표시를 지운다
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            _server = new Thread(() =>
            {
                using (TcpClient client = _listener.AcceptTcpClient())
                {
                    NetworkStream stream = client.GetStream();
                    foreach (byte[] frame in frames)
                        stream.Write(frame, 0, frame.Length);
                }
                _serverDone.Set();
            }) { IsBackground = true };
            _server.Start();
            return ((IPEndPoint)_listener.LocalEndpoint).Port;
        }

        /// <summary>서버가 다 보내고 닫을 때까지 now=0으로 Poll한다. 그동안 곧바로 넘어온 일을 돌려준다.</summary>
        private List<RelayEvent> PollAtZeroUntilServerDone(RelayLink link)
        {
            var events = new List<RelayEvent>();
            var clock = Stopwatch.StartNew();
            long doneAt = -1;
            while (clock.ElapsedMilliseconds < 5000)
            {
                link.Poll(0, events.Add);
                if (doneAt < 0 && _serverDone.IsSet) doneAt = clock.ElapsedMilliseconds;
                if (doneAt >= 0 && clock.ElapsedMilliseconds - doneAt > 300) break;
                Thread.Sleep(10);
            }
            Assert.IsTrue(_serverDone.IsSet, "fake server never finished");
            return events;
        }

        [Test, Timeout(10000)]
        public void Link_RemoteClosedIsDeliveredAfterEarlierReliableErrorAndMatchEnd()
        {
            int port = Serve(
                FrameEncoder.Encode(MsgType.Error, new ErrorMessage { Code = (ushort)ErrorCode.BadState }.ToPayload()),
                FrameEncoder.Encode(MsgType.MatchEnd, new byte[] { Protocol.MatchEndByGame }));
            var link = new RelayLink(new NetworkSimulationSettings(300, 200, 30, 42));
            link.Start("127.0.0.1", port);

            List<RelayEvent> early = PollAtZeroUntilServerDone(link);
            Assert.AreEqual(1, early.Count, "remote close must not bypass application delay");
            Assert.AreEqual(RelayEventKind.Connected, early[0].Kind);

            var late = new List<RelayEvent>();
            link.Poll(10, late.Add);
            Assert.AreEqual(3, late.Count);
            Assert.AreEqual(MsgType.Error, late[0].Frame.Type);
            Assert.AreEqual(MsgType.MatchEnd, late[1].Frame.Type);
            Assert.AreEqual(RelayEventKind.Closed, late[2].Kind);
        }

        [Test, Timeout(10000)]
        public void Link_MatchStartFlushPreservesAlreadyQueuedNewMatchFrames()
        {
            int port = Serve(
                FrameEncoder.Encode(MsgType.MatchStart, new byte[4]),
                FrameEncoder.Encode(MsgType.GameOut, new byte[] { PongIds.OutInputFeedback }),
                FrameEncoder.Encode(MsgType.GameOut, new byte[] { PongIds.OutState }));
            var link = new RelayLink(new NetworkSimulationSettings(200, 0, 0, 1));
            link.Start("127.0.0.1", port);
            PollAtZeroUntilServerDone(link);

            var delivered = new List<RelayEvent>();
            link.Poll(1, e =>
            {
                delivered.Add(e);
                if (e.Kind == RelayEventKind.Frame && e.Frame.Type == MsgType.MatchStart)
                    link.FlushGame(preserveNewerReceived: true); // the session's MATCH_START handling
            });
            Assert.AreEqual(4, delivered.Count, "tick-0 feedback and current-match STATE queued behind MATCH_START must survive");
            Assert.AreEqual(MsgType.MatchStart, delivered[0].Frame.Type);
            Assert.AreEqual(PongIds.OutInputFeedback, delivered[1].Frame.Payload[0]);
            Assert.AreEqual(PongIds.OutState, delivered[2].Frame.Payload[0]);
            Assert.AreEqual(RelayEventKind.Closed, delivered[3].Kind);
        }

        private static readonly byte[] PongFrame = FrameEncoder.Encode(MsgType.Pong, new PayloadWriter(8).U32(1000).U32(5).Done());

        [Test, Timeout(10000)]
        public void Link_FrameArrivalIsReceiveThreadTimeNotLaterHandleTime()
        {
            double before = RelayClock.NowMs;
            int port = Serve(PongFrame);
            var link = new RelayLink(new NetworkSimulationSettings(0, 0, 0, 1));
            link.Start("127.0.0.1", port);
            Assert.IsTrue(_serverDone.Wait(5000), "fake server never finished");
            Thread.Sleep(250); // 메인 스레드가 늦게 처리하는 경우(화면 프레임 대기의 과장)
            double handledAt = RelayClock.NowMs;
            var events = new List<RelayEvent>();
            link.Poll(0, events.Add);
            RelayEvent pong = events.Find(e => e.Kind == RelayEventKind.Frame && e.Frame.Type == MsgType.Pong);
            Assert.AreEqual(MsgType.Pong, pong.Frame.Type, "PONG delivered");
            Assert.GreaterOrEqual(pong.ArrivalMs, before);
            Assert.Less(pong.ArrivalMs, handledAt - 200, "arrival is stamped on the receive thread, not when the main thread handles it");
        }

        [Test, Timeout(10000)]
        public void Link_SimulatedArrivalIsReceiveTimePlusSimulatedDelayNotPollTime()
        {
            double before = RelayClock.NowMs;
            int port = Serve(PongFrame);
            var link = new RelayLink(new NetworkSimulationSettings(200, 0, 0, 1));
            link.Start("127.0.0.1", port);
            PollAtZeroUntilServerDone(link); // 모두 now=0에 큐로 들어간다
            double serverDoneBy = RelayClock.NowMs;
            var late = new List<RelayEvent>();
            link.Poll(10, late.Add); // 기한(0.2초)보다 훨씬 늦게 꺼낸다
            RelayEvent pong = late.Find(e => e.Kind == RelayEventKind.Frame && e.Frame.Type == MsgType.Pong);
            Assert.AreEqual(MsgType.Pong, pong.Frame.Type, "PONG delivered after the simulated delay");
            Assert.GreaterOrEqual(pong.ArrivalMs, before + 200, "real arrival + simulated 200 ms");
            Assert.LessOrEqual(pong.ArrivalMs, serverDoneBy + 200, "never the later dequeue/handle time");
        }

        [Test]
        public void Queue_HeldTimeIsSimulatedDelayIncludingTcpFifoClamp()
        {
            var udp = new SimulatedFrameQueue<RelayEvent>(new NetworkSimulationSettings(50, 0, 0, 1), 1);
            // 수신 스레드가 9,984ms에 받았고, 메인 스레드가 16ms 뒤(10.0초 프레임)에 큐에 넣었다.
            udp.Enqueue(new RelayEvent(RelayEventKind.Frame, new Frame(MsgType.Pong, new byte[8]), null, true, 9_984), 10.0, true, false);
            Assert.IsTrue(udp.TryDequeue(10.2, out RelayEvent e, out double held));
            Assert.AreEqual(.05, held, 1e-9, "held = due − enqueue, not dequeue time − enqueue");
            Assert.AreEqual(10_034, e.ArrivalMs + held * 1000, 1e-6);

            var tcp = new SimulatedFrameQueue<int>(new NetworkSimulationSettings(50, 40, 0, 3), 1);
            for (int i = 0; i < 30; i++) tcp.Enqueue(i, i * .001, false, false);
            double lastDue = double.NegativeInfinity;
            for (int i = 0; i < 30; i++)
            {
                Assert.IsTrue(tcp.TryDequeue(10, out int value, out double tcpHeld));
                Assert.AreEqual(i, value, "TCP FIFO");
                double due = i * .001 + tcpHeld;
                Assert.GreaterOrEqual(due, lastDue - 1e-12, "FIFO clamp is part of the simulated arrival");
                Assert.GreaterOrEqual(tcpHeld, .01 - 1e-12, "at least delay − jitter");
                lastDue = due;
            }
        }

        [Test]
        public void PingTracker_RttIsArrivalMinusPreciseSendTimeAndNeverInvented()
        {
            var pings = new PingTracker();
            uint stamp = pings.Stamp(1000.4);
            Assert.AreEqual(1000u, stamp, "client_time_ms is the integer ms");
            Assert.IsTrue(pings.TryRtt(stamp, 1001.2, out double rtt));
            Assert.AreEqual(.8, rtt, 1e-9, "sub-millisecond RTT kept from the precise send time");
            Assert.IsFalse(pings.TryRtt(stamp, 1002, out _), "one PONG per PING");
            Assert.IsFalse(pings.TryRtt(999, 1002, out _), "unknown PING");
            uint second = pings.Stamp(2000);
            Assert.IsFalse(pings.TryRtt(second, double.NaN, out _), "unknown arrival → no sample");
            uint third = pings.Stamp(3000);
            Assert.IsFalse(pings.TryRtt(third, 2999, out _), "negative RTT → no sample");
            uint fourth = pings.Stamp(4000);
            pings.Clear();
            Assert.IsFalse(pings.TryRtt(fourth, 4001, out _), "previous connection's PING is forgotten");
        }
    }
}
