using System;
using System.Collections.Generic;

namespace Relay.Net
{
    /// <summary>Application-frame simulation, not OS packet loss or TCP retransmission emulation.</summary>
    public readonly struct NetworkSimulationSettings
    {
        public readonly int DelayMs, JitterMs, LossPercent, Seed;
        public bool Enabled => DelayMs != 0 || JitterMs != 0 || LossPercent != 0;

        public NetworkSimulationSettings(int delayMs, int jitterMs, int lossPercent, int seed)
        {
            if (delayMs < 0 || delayMs > 500 || jitterMs < 0 || jitterMs > 200 || lossPercent < 0 || lossPercent > 30)
                throw new ArgumentOutOfRangeException(nameof(delayMs), "delay 0..500, jitter 0..200, UDP loss 0..30");
            DelayMs = delayMs;
            JitterMs = jitterMs;
            LossPercent = lossPercent;
            Seed = seed;
        }

        public override string ToString() => $"app-frame delay={DelayMs}ms jitter=±{JitterMs}ms UDP-loss={LossPercent}% seed={Seed}";
    }

    /// <summary>
    /// Main-thread complete-frame scheduler. TCP gets nondecreasing deadlines and is NEVER dropped.
    /// UDP frames get independent deadlines/loss. Stream IDs isolate directions while retaining repeatable seeded draws.
    /// UdpChannel token/bind traffic is outside this layer; GAME_IN/GAME_OUT are complete UDP frame boundaries.
    /// </summary>
    public sealed class SimulatedFrameQueue<T>
    {
        private struct Entry
        {
            public T Value;
            public double Due, Enqueued;
            public bool Game, Udp;
            public long Ordinal;
        }

        private readonly NetworkSimulationSettings _settings;
        private readonly int _seed;
        private Random _random;
        private readonly List<Entry> _pending = new List<Entry>();
        private double _tcpDeadline = double.NegativeInfinity;
        private long _nextOrdinal;
        public long LastDequeuedOrdinal { get; private set; }
        public int Dropped { get; private set; }
        public int Count => _pending.Count;

        public SimulatedFrameQueue(NetworkSimulationSettings settings, int streamId)
        {
            _settings = settings;
            _seed = unchecked(settings.Seed * 397 ^ streamId);
            _random = new Random(_seed);
        }

        public bool Enqueue(T value, double now, bool udp, bool game)
        {
            if (udp && _settings.LossPercent > 0 && _random.NextDouble() * 100 < _settings.LossPercent)
            {
                Dropped++;
                return false;
            }
            double jitter = _settings.JitterMs == 0 ? 0 : (2 * _random.NextDouble() - 1) * _settings.JitterMs;
            double due = now + Math.Max(0, _settings.DelayMs + jitter) / 1000.0;
            if (!udp)
            {
                due = Math.Max(due, _tcpDeadline);
                _tcpDeadline = due;
            }
            var entry = new Entry { Value = value, Due = due, Enqueued = now, Game = game, Udp = udp, Ordinal = ++_nextOrdinal };
            int index = _pending.Count;
            while (index > 0 && _pending[index - 1].Due > due) index--;
            _pending.Insert(index, entry);
            return true;
        }

        public bool TryDequeue(double now, out T value) => TryDequeue(now, out value, out _);

        /// <summary>
        /// heldSeconds = 흉내 낸 지연(넣은 시각부터 기한까지, TCP FIFO로 밀린 몫 포함). 실제로 꺼낸 시각(now)은 프레임 단위라
        /// 기한보다 늦을 수 있으므로, 흉내 낸 도착 시각은 now가 아니라 실제 도착 + heldSeconds다.
        /// </summary>
        public bool TryDequeue(double now, out T value, out double heldSeconds)
        {
            if (_pending.Count == 0 || _pending[0].Due > now)
            {
                value = default;
                heldSeconds = 0;
                return false;
            }
            value = _pending[0].Value;
            heldSeconds = _pending[0].Due - _pending[0].Enqueued;
            LastDequeuedOrdinal = _pending[0].Ordinal;
            _pending.RemoveAt(0);
            return true;
        }

        public void ClearGame() => ClearGameBefore(long.MaxValue);

        /// <summary>A lifecycle frame must not erase newer frames already queued behind that boundary.</summary>
        public void ClearGameBefore(long ordinal)
        {
            for (int i = _pending.Count - 1; i >= 0; i--)
                if (_pending[i].Game && _pending[i].Ordinal < ordinal) _pending.RemoveAt(i);
            _tcpDeadline = double.NegativeInfinity;
            for (int i = 0; i < _pending.Count; i++)
                if (!_pending[i].Udp) _tcpDeadline = Math.Max(_tcpDeadline, _pending[i].Due);
        }

        public void Clear()
        {
            _pending.Clear();
            _tcpDeadline = double.NegativeInfinity;
            Dropped = 0;
            _nextOrdinal = LastDequeuedOrdinal = 0;
            _random = new Random(_seed);
        }
    }
}
