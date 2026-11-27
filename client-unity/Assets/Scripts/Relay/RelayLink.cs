using System;

namespace Relay.Net
{
    /// <summary>
    /// 연결 하나(RelayConnection)와 그 연결에 고정된 네트워크 조건(NetworkSimulationSettings)을 묶는다.
    /// 조건이 켜져 있으면 보내는 프레임과 받은 TCP · UDP 프레임을 SimulatedFrameQueue에 넣었다가 기한이 되면 내보내고,
    /// 꺼져 있으면 그대로 보내고 받는다. 메인 스레드에서만 부른다. now는 호출자의 단조 시계(초)다.
    /// 수신 순서 보장: remote Closed도 TCP FIFO에 들어가 앞선 신뢰 프레임(ERROR · MATCH_END 등) 뒤에 전달된다.
    /// UDP 묶기 결과(UdpBound · UdpFailed)와 Connected는 지연하지 않는다.
    /// 받은 프레임의 ArrivalMs(RelayClock)는 조건이 꺼져 있으면 수신 스레드의 도착 시각, 켜져 있으면 그 시각 + 흉내 낸 지연이다.
    /// 보내기는 조건이 꺼져 있으면 Send 즉시 나가고, 켜져 있으면 기한이 지난 뒤 다음 Poll(화면 프레임 단위)에 나간다:
    /// 그때 PING의 RTT에는 흉내 낸 지연에 더해 최대 한 프레임의 송신 대기가 들어간다(GAME_IN도 같은 길이라 같은 대기를 겪는다).
    /// </summary>
    public sealed class RelayLink
    {
        private readonly struct PendingSend
        {
            public readonly byte[] Frame;
            public readonly bool Udp;
            public PendingSend(byte[] frame, bool udp) { Frame = frame; Udp = udp; }
        }

        private readonly RelayConnection _conn = new RelayConnection();
        private readonly SimulatedFrameQueue<PendingSend> _send;
        private readonly SimulatedFrameQueue<RelayEvent> _receive;

        public RelayLink(NetworkSimulationSettings simulation)
        {
            Simulation = simulation;
            _send = simulation.Enabled ? new SimulatedFrameQueue<PendingSend>(simulation, 0) : null;
            _receive = simulation.Enabled ? new SimulatedFrameQueue<RelayEvent>(simulation, 1) : null;
        }

        public NetworkSimulationSettings Simulation { get; }

        public bool IsConnected => _conn.IsConnected;

        /// <summary>접속을 시작한다. 결과는 Poll로 Connected 또는 Closed가 온다. 한 번만 부른다.</summary>
        public void Start(string host, int port) => _conn.Start(host, port);

        /// <summary>
        /// 완성된 프레임을 TCP(viaUdp=false) 또는 UDP로 보낸다. 연결이 없으면 false.
        /// 조건이 켜져 있으면 큐에 넣고 true: 흉내 낸 UDP 손실도 UDP 송신이며 TCP로 다시 보내지 않는다.
        /// 조건이 꺼져 있으면 실제 송신 결과다.
        /// </summary>
        public bool Send(byte[] frame, bool viaUdp, double now)
        {
            if (!_conn.IsConnected)
                return false;
            if (_send == null)
                return viaUdp ? _conn.SendUdp(frame) : _conn.Send(frame);
            _send.Enqueue(new PendingSend(frame, viaUdp), now, viaUdp, frame[1] == MsgType.GameIn);
            return true;
        }

        /// <summary>
        /// 기한이 된 송신을 내보내고, 받은 일을 순서대로 handle에 넘긴다: 지연 큐에서 기한이 된 것 →
        /// 새로 받은 것(조건이 켜져 있으면 프레임 · Closed는 큐로) → 다시 지연 큐. handle 안에서 Send · FlushGame · Close를 불러도 된다.
        /// </summary>
        public void Poll(double now, Action<RelayEvent> handle)
        {
            Pump(now, handle);
            while (_conn.TryReceive(out RelayEvent e))
            {
                if (_receive != null && e.Kind == RelayEventKind.Closed)
                    _receive.Enqueue(e, now, false, false); // Remote close follows every preceding TCP frame.
                else if (_receive != null && e.Kind == RelayEventKind.Frame)
                    _receive.Enqueue(e, now, e.ViaUdp, e.Frame.Type == MsgType.GameOut);
                else
                    handle(e);
            }
            Pump(now, handle);
        }

        private void Pump(double now, Action<RelayEvent> handle)
        {
            while (_send != null && _send.TryDequeue(now, out PendingSend send))
            {
                if (send.Udp) _conn.SendUdp(send.Frame);
                else _conn.Send(send.Frame);
            }
            // 흉내 낸 도착 시각 = 수신 스레드가 찍은 실제 도착 + 흉내 낸 지연. 꺼낸 프레임의 시각(now)을 쓰지 않는다.
            while (_receive != null && _receive.TryDequeue(now, out RelayEvent received, out double heldSeconds))
                handle(received.WithArrival(received.ArrivalMs + heldSeconds * 1000));
        }

        /// <summary>
        /// 지연 중인 게임 프레임(GAME_IN · GAME_OUT)을 버린다. preserveNewerReceived면 받는 쪽은
        /// 마지막으로 내보낸 수신 프레임(MATCH_START · MATCH_END) 앞에 들어온 것만 버려 새 경기 프레임을 지킨다.
        /// </summary>
        public void FlushGame(bool preserveNewerReceived)
        {
            _send?.ClearGame();
            if (preserveNewerReceived && _receive != null)
                _receive.ClearGameBefore(_receive.LastDequeuedOrdinal);
            else
                _receive?.ClearGame();
        }

        /// <summary>지연 중인 모든 프레임을 버린다(연결이 끝났을 때).</summary>
        public void ClearPending()
        {
            _send?.Clear();
            _receive?.Clear();
        }

        /// <summary>연결을 닫는다. Closed("closed locally")는 다음 Poll로 온다.</summary>
        public void Close() => _conn.Close();

        /// <summary>연결을 닫고 아직 Poll하지 않은 일을 버린다. 이 연결의 Closed 등이 다음 연결의 화면을 흔들지 않게 한다.</summary>
        public void Abandon()
        {
            _conn.Close();
            while (_conn.TryReceive(out _)) { }
        }
    }
}
