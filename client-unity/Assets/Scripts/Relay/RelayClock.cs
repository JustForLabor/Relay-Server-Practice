using System.Diagnostics;

namespace Relay.Net
{
    /// <summary>
    /// 이 프로세스의 단조 시계(ms, 실수). 수신 스레드가 프레임 도착 시각을 찍고 메인 스레드가 PING 보낸 시각을 찍는
    /// 같은 시계라, 둘의 차이가 화면 프레임 대기 없이 왕복 시간이 된다. 어느 스레드에서 불러도 된다.
    /// </summary>
    public static class RelayClock
    {
        private static readonly Stopwatch Clock = Stopwatch.StartNew();

        public static double NowMs => Clock.Elapsed.TotalMilliseconds;
    }

    /// <summary>
    /// PING 보낸 시각을 기억했다가 PONG 도착 시각으로 RTT를 잰다. PING의 client_time_ms는 ms 정수(u32)라
    /// 보낸 시각의 소수부는 여기 보관해 1ms 미만 왕복도 그대로 잰다. 메인 스레드에서만 쓴다.
    /// </summary>
    public sealed class PingTracker
    {
        // 1초마다 한 번 보내므로 최근 8개면 사라진 UDP PONG이 몇 개 있어도 늦게 온 답을 맞춘다.
        private const int Capacity = 8;
        private readonly uint[] _stamps = new uint[Capacity];
        private readonly double[] _sentMs = new double[Capacity];
        private readonly bool[] _used = new bool[Capacity];
        private int _next;

        /// <summary>sentMs(RelayClock 기준)에 보낼 PING의 client_time_ms 값. 그 시각을 기억한다.</summary>
        public uint Stamp(double sentMs)
        {
            uint stamp = unchecked((uint)(ulong)sentMs);
            _stamps[_next] = stamp;
            _sentMs[_next] = sentMs;
            _used[_next] = true;
            _next = (_next + 1) % Capacity;
            return stamp;
        }

        /// <summary>
        /// PONG의 client_time_ms와 그 PONG의 도착 시각(RelayClock 기준, 수신 스레드에서 찍은 값 또는 흉내 낸 도착 시각)으로 RTT(ms).
        /// 보낸 기록이 없거나(이전 연결 · 이미 쓴 답) 도착 시각을 모르거나 음수면 false: 표본을 만들지 않는다.
        /// </summary>
        public bool TryRtt(uint clientTimeMs, double arrivalMs, out double rttMs)
        {
            rttMs = double.NaN;
            for (int i = 0; i < Capacity; i++)
            {
                if (!_used[i] || _stamps[i] != clientTimeMs)
                    continue;
                _used[i] = false;
                double rtt = arrivalMs - _sentMs[i];
                if (double.IsNaN(rtt) || rtt < 0)
                    return false;
                rttMs = rtt;
                return true;
            }
            return false;
        }

        /// <summary>새 연결: 이전 연결의 PING 기록을 버린다.</summary>
        public void Clear()
        {
            System.Array.Clear(_used, 0, Capacity);
            _next = 0;
        }
    }
}
