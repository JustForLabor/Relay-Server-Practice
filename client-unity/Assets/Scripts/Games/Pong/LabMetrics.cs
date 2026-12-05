using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Pong.Protocol;
using Relay.Net;

namespace Pong.Game
{
    public sealed class MetricSeries
    {
        public readonly struct Point
        {
            public readonly double Time, Value;
            public Point(double time, double value) { Time = time; Value = value; }
        }
        private readonly Point[] _points = new Point[1024];
        private int _start;
        public int Count { get; private set; }
        public Point this[int index] => _points[(_start + index) % _points.Length];
        public double Latest => Count == 0 ? double.NaN : this[Count - 1].Value;
        /// <summary>
        /// 최근 1초 표본의 평균. 화면에 쓰는 한 숫자다. 한 STATE가 표본 여러 개를 만들 때(건너뛴 번호) 마지막 하나만 보이면
        /// 가장 짧은 값만 보이게 된다. 최근 1초에 표본이 없으면 마지막 값.
        /// </summary>
        public double Shown(double now)
        {
            double sum = 0;
            int n = 0;
            for (int i = Count - 1; i >= 0 && now - this[i].Time <= 1; i--) { sum += this[i].Value; n++; }
            return n == 0 ? Latest : sum / n;
        }
        public bool Recent(double now) => Count > 0 && now - this[Count - 1].Time <= 10;
        public void Add(double now, double value)
        {
            if (Count == _points.Length) { _start = (_start + 1) % _points.Length; Count--; }
            _points[(_start + Count) % _points.Length] = new Point(now, value);
            Count++;
            while (Count > 0 && now - this[0].Time > 10) { _start = (_start + 1) % _points.Length; Count--; }
        }
        public void Clear() { _start = Count = 0; }
    }

    /// <summary>
    /// 한 입력의 응답 시간을 나눈 값(6.1절 지연 분해용 값). 모두 직접 잰 값이고 나머지 계산으로 지어낸 몫은 없다.
    /// Response(입력 생성 → 그 입력을 확인한 STATE가 수신 스레드에 도착) = Server + Network.
    /// Server(서버 도착 → 소비, input_wait_us) = Align(다음 진행 경계까지 기다린 몫) + Queue(큐에서 놓친 진행 수 × 진행 간격).
    /// Network = Response − Server: 이 입력이 서버 밖에서 보낸 시간(가는 길 + 오는 길). 같은 시계의 차이라 RTT 표본을 빌리지 않는다.
    /// Client = STATE 도착 → 메인 스레드가 처리한 시각(화면 프레임 대기). Response에 들지 않는다.
    /// Visible = Response + Client + 보간 지연: 그 입력이 반영된 STATE가 화면에 그려지기 시작하는 대략의 시각.
    /// </summary>
    public readonly struct ResponseBreakdown
    {
        public readonly uint Seq;
        public readonly double ResponseMs, ServerMs, AlignMs, QueueMs, NetworkMs, ClientMs, VisibleMs;
        /// <summary>입력이 큐에 있는 동안 놓친 진행 수. 진행 간격을 모르면 -1.</summary>
        public readonly int QueueTicks;

        /// <param name="responseMs">입력 생성 → STATE 도착(수신 스레드).</param>
        /// <param name="tickUs">진행 간격(µs). 1e6 / tick_hz.</param>
        /// <param name="clientMs">STATE 도착 → 메인 스레드 처리.</param>
        public ResponseBreakdown(uint seq, double responseMs, uint inputWaitUs, uint tickLateUs, double tickUs,
            double clientMs, double interpolationDelayMs)
        {
            Seq = seq;
            ResponseMs = responseMs;
            ServerMs = inputWaitUs / 1000.0;
            // 도착 a는 예정 진행 사이에 있다. 소비한 진행 j는 S_j + tick_late에 시작하므로 wait - tick_late = S_j - a.
            // 이것을 진행 간격으로 내림하면 큐에서 놓친 진행 수다. 나머지는 다음 경계까지 기다린 몫이다.
            if (double.IsNaN(tickUs) || tickUs <= 0)
            {
                QueueTicks = -1;
                AlignMs = QueueMs = double.NaN;
            }
            else
            {
                QueueTicks = QueueTicksOf(inputWaitUs, tickLateUs, tickUs);
                double queueUs = QueueTicks * tickUs;
                QueueMs = queueUs / 1000.0;
                AlignMs = (inputWaitUs - queueUs) / 1000.0;
            }
            NetworkMs = responseMs - ServerMs;
            ClientMs = clientMs;
            VisibleMs = responseMs + clientMs + interpolationDelayMs;
        }

        /// <summary>max(0, floor((wait - tick_late) / tick)).</summary>
        public static int QueueTicksOf(uint inputWaitUs, uint tickLateUs, double tickUs)
        {
            double behind = (double)inputWaitUs - tickLateUs;
            return behind <= 0 ? 0 : (int)Math.Floor(behind / tickUs);
        }
    }

    /// <summary>
    /// 응답 시간은 입력 생성에서 시작해, 그 입력의 결과(반영 또는 폐기)가 처음 보인 STATE가 수신 스레드에 도착한 시각에 끝난다.
    /// 확인 번호가 a에서 b로 늘면 a+1..b 모두가 표본이다(누적 확인). 측정 도구(loadgen)의 lat_cum과 같은 규칙이라
    /// 건너뛴 번호가 빠져 CatchUp · Budget이 짧게 보이는 일이 없다. 서버 대기(input_wait_us)는 b의 것이라 분해는 b 하나로만 한다.
    /// 시각은 모두 한 시계(초)이고, 도착 시각은 수신 스레드가 찍은 값이라 화면 프레임 대기가 응답 시간에 들지 않는다.
    /// </summary>
    public sealed class LabMetrics
    {
        private struct Record
        {
            public double Time, Value;
            public string Kind;
            /// <summary>그 값이 오간 길. 게임 데이터는 방의 전송 방식, PING은 실제로 PONG이 온 길, 신뢰 피드백은 TCP.</summary>
            public string Transport;
            public bool Valid;
            public uint Seq, Tick, Skips;
            public int AckSamples, Unknown;
            public bool FeedbackValid;
            public PongFeedback Feedback;
        }
        private const int PendingCapacity = 8192;
        private readonly uint[] _pendingSeq = new uint[PendingCapacity];
        private readonly double[] _generatedAt = new double[PendingCapacity];
        private readonly List<Record> _records = new List<Record>();
        private double _start, _lastState = double.NaN, _feedbackAt;
        /// <summary>정책 4 송신 간격 배수. 마지막 피드백이 정한다(AdaptivePace).</summary>
        private double _pace = 1;
        private double _interpolationDelayMs = double.NaN, _tickUs = double.NaN;
        private DateTime _utcStart;
        private int _policy;
        /// <summary>방의 전송 방식("TCP" 또는 "UDP"). 줄마다 다른 arrived_via(그 값이 실제로 온 길)와 달리 경기 내내 같다.</summary>
        public string RoomTransport { get; set; } = "-";
        public readonly MetricSeries Rtt = new MetricSeries();
        public readonly MetricSeries Response = new MetricSeries();
        public readonly MetricSeries Interarrival = new MetricSeries();
        public readonly MetricSeries Queue = new MetricSeries();
        /// <summary>정확한 번호 표본 수(STATE가 명시한 번호의 생성 시각을 아는 경우). 분해의 표본이다.</summary>
        public int AckSamples { get; private set; }
        /// <summary>누적 확인 표본 수. Response 그래프와 표본 비율의 표본이다.</summary>
        public int CumSamples { get; private set; }
        public int UnknownAcknowledgements { get; private set; }
        public uint LastAcknowledged { get; private set; }
        public uint SkippedSequences { get; private set; }
        public uint GeneratedTotal { get; private set; }
        /// <summary>응답 표본 비율: 누적 확인 표본 / 보낸 입력. 보낸 입력이 없으면 NaN.</summary>
        public double ResponseCoverage => GeneratedTotal == 0 ? double.NaN : (double)CumSamples / GeneratedTotal;
        public bool HasFeedback { get; private set; }
        public PongFeedback LastFeedback { get; private set; }
        /// <summary>가장 최근에 표본이 된(시각을 아는) 확인 입력의 분해. 아직 없으면 HasBreakdown이 false.</summary>
        public bool HasBreakdown { get; private set; }
        public ResponseBreakdown LastBreakdown { get; private set; }
        public bool Started { get; private set; }
        public int RecordCount => _records.Count;

        /// <summary>STATE를 과거로 보간해 그리는 지연(ms). Visible에 더한다. 경기 중에 바꾸면 다음 표본부터 쓴다.</summary>
        public double InterpolationDelayMs { get => _interpolationDelayMs; set => _interpolationDelayMs = value; }

        /// <param name="interpolationDelayMs">STATE를 과거로 보간해 그리는 지연(ms). Visible = Response + 이 값.</param>
        /// <param name="tickHz">서버 진행 빈도. 서버 대기를 Align · Queue로 나눌 때 쓴다.</param>
        public void Reset(double now, int policy, double interpolationDelayMs, int tickHz)
        {
            Clear();
            _start = now;
            _utcStart = DateTime.UtcNow;
            _policy = policy;
            _interpolationDelayMs = interpolationDelayMs;
            _tickUs = tickHz > 0 ? 1e6 / tickHz : double.NaN;
            Started = true;
            Add("match_begin", now, "-", false, 0);
        }

        public void Clear()
        {
            _lastState = double.NaN;
            _feedbackAt = 0;
            _interpolationDelayMs = _tickUs = double.NaN;
            AckSamples = CumSamples = UnknownAcknowledgements = 0;
            LastAcknowledged = SkippedSequences = GeneratedTotal = 0;
            HasFeedback = false;
            LastFeedback = default;
            HasBreakdown = false;
            LastBreakdown = default;
            Array.Clear(_pendingSeq, 0, _pendingSeq.Length);
            _records.Clear();
            Rtt.Clear(); Response.Clear(); Interarrival.Clear(); Queue.Clear();
            Started = false;
        }

        public void InputGenerated(uint seq, double now, string transport)
        {
            int slot = (int)(seq % PendingCapacity);
            _pendingSeq[slot] = seq;
            _generatedAt[slot] = now;
            GeneratedTotal = seq;
            Add("input_generated", now, transport, false, 0, seq);
        }

        /// <summary>
        /// 받은 STATE 하나. arrival은 수신 스레드에 도착한 시각, now는 메인 스레드가 처리하는 지금(같은 시계, 초).
        /// 도착 시각을 모르면(NaN) now를 쓴다. 같은 확인 번호가 다시 오면 표본을 만들지 않는다.
        /// </summary>
        public void State(PongState s, double arrival, double now, string transport)
        {
            if (double.IsNaN(arrival) || arrival > now) arrival = now;
            uint ack = s.LastInputSeq, tick = s.Tick;
            bool intervalValid = !double.IsNaN(_lastState);
            double interval = intervalValid ? (arrival - _lastState) * 1000 : 0;
            if (intervalValid) Interarrival.Add(now, interval);
            _lastState = arrival;
            Add("state_interarrival_ms", now, transport, intervalValid, interval, ack, tick);
            Add("tick_late_ms", now, transport, true, s.TickLateUs / 1000.0, ack, tick);
            if (ack <= LastAcknowledged) return;
            uint first = LastAcknowledged + 1;
            SkippedSequences += ack - first;
            LastAcknowledged = ack;
            // 기록이 남아 있을 수 있는 범위만 본다: 그보다 오래된 번호는 생성 시각이 이미 덮였다.
            if (ack - first >= PendingCapacity) first = ack - PendingCapacity + 1;
            for (uint seq = first; seq != ack; seq++)
                if (TryGenerated(seq, arrival, out double at)) AddCumulative(seq, (arrival - at) * 1000, now, transport, tick);
            if (!TryGenerated(ack, arrival, out double generated))
            {
                UnknownAcknowledgements++;
                Add("ack_unknown", now, transport, false, 0, ack, tick);
                return;
            }
            double latency = (arrival - generated) * 1000;
            AckSamples++;
            AddCumulative(ack, latency, now, transport, tick);
            var breakdown = new ResponseBreakdown(ack, latency, s.InputWaitUs, s.TickLateUs, _tickUs, (now - arrival) * 1000, _interpolationDelayMs);
            LastBreakdown = breakdown;
            HasBreakdown = true;
            Add("input_response_ms", now, transport, true, latency, ack, tick);
            Add("server_wait_ms", now, transport, true, breakdown.ServerMs, ack, tick);
            bool splitValid = breakdown.QueueTicks >= 0;
            Add("server_align_ms", now, transport, splitValid, splitValid ? breakdown.AlignMs : 0, ack, tick);
            Add("server_queue_ms", now, transport, splitValid, splitValid ? breakdown.QueueMs : 0, ack, tick);
            Add("network_ms", now, transport, true, breakdown.NetworkMs, ack, tick);
            Add("client_wait_ms", now, transport, true, breakdown.ClientMs, ack, tick);
            bool visibleValid = !double.IsNaN(breakdown.VisibleMs);
            Add("visible_ms", now, transport, visibleValid, visibleValid ? breakdown.VisibleMs : 0, ack, tick);
        }

        private bool TryGenerated(uint seq, double arrival, out double at)
        {
            int slot = (int)(seq % PendingCapacity);
            at = _generatedAt[slot];
            return _pendingSeq[slot] == seq && at <= arrival;
        }

        private void AddCumulative(uint seq, double latency, double now, string transport, uint tick)
        {
            CumSamples++;
            Response.Add(now, latency);
            Add("input_response_cum_ms", now, transport, true, latency, seq, tick);
        }

        /// <summary>PONG 하나. transport는 그 PONG이 실제로 온 길("TCP" · "UDP").</summary>
        public void Ping(double milliseconds, double now, string transport)
        {
            Rtt.Add(now, milliseconds);
            Add("ping_rtt_ms", now, transport, true, milliseconds);
        }

        public void Feedback(PongFeedback feedback, double now)
        {
            // 계수는 경기마다 0부터라 첫 피드백은 0과의 차이가 이번 구간 값이다.
            uint previousRepeated = HasFeedback ? LastFeedback.RepeatedTotal : 0;
            _pace = AdaptivePace(feedback.RepeatedTotal - previousRepeated, feedback.WindowTicks, feedback.QueueDepthSum);
            HasFeedback = true;
            LastFeedback = feedback;
            _feedbackAt = now;
            Queue.Add(now, feedback.QueueDepth);
            Add("server_queue", now, "TCP", true, feedback.QueueDepth, feedback.LastReceivedSeq, feedback.Tick);
            bool window = feedback.WindowTicks > 0;
            Add("queue_window_mean", now, "TCP", window, window ? feedback.QueueWindowMean : 0, feedback.LastReceivedSeq, feedback.Tick);
            Add("queue_window_max", now, "TCP", window, feedback.QueueDepthMax, feedback.LastReceivedSeq, feedback.Tick);
        }

        /// <summary>
        /// 정책 4 송신 간격 배수(protocol.md 6.1절). 피드백 구간에 빈 진행(반복)이 있었으면 0.97배로 빨리 보내 큐를 채우고,
        /// 없고 구간 평균 큐 길이가 0.5를 넘으면 1.03배로 늦게 보내 줄인다. 굶지 않을 만큼만 큐를 남긴다.
        /// 한 구간(15진행)에 입력 반 개 정도만 움직여, 큰 배수처럼 채우기와 비우기를 오가지 않는다.
        /// </summary>
        public static double AdaptivePace(uint repeatedDelta, byte windowTicks, ushort windowSum)
        {
            if (repeatedDelta > 0) return .97;
            if (windowTicks > 0 && 2 * windowSum > windowTicks) return 1.03;
            return 1;
        }

        public double IntervalScale(double now)
        {
            if (_policy != 4 || !HasFeedback || now - _feedbackAt > 2) return 1;
            return _pace;
        }

        private void Add(string kind, double now, string transport, bool valid, double value, uint seq = 0, uint tick = 0)
        {
            _records.Add(new Record
            {
                Time = now - _start, Kind = kind, Transport = transport, Valid = valid, Value = value,
                Seq = seq, Tick = tick, Skips = SkippedSequences, AckSamples = AckSamples,
                Unknown = UnknownAcknowledgements, FeedbackValid = HasFeedback, Feedback = LastFeedback,
            });
        }

        public void WriteCsv(TextWriter writer, NetworkSimulationSettings simulation)
        {
            writer.WriteLine("utc_timestamp,match_seconds,arrived_via,policy_id,policy,delay_ms,jitter_ms,udp_loss_percent,seed,metric,valid,value,seq,tick,observed_ack_samples,skipped_sequences,unknown_ack_samples,feedback_valid,queue_depth,last_received_seq,applied_total,repeated_total,extra_total,late_dropped_total,overflow_dropped_total,stopped_total,input_clock_origin,room_transport");
            foreach (Record r in _records)
            {
                writer.Write(_utcStart.AddSeconds(r.Time).ToString("O", CultureInfo.InvariantCulture));
                writer.Write(','); writer.Write(r.Time.ToString("F6", CultureInfo.InvariantCulture));
                writer.Write(','); writer.Write(r.Transport);
                writer.Write(','); writer.Write(_policy);
                writer.Write(','); writer.Write(PongPolicies.Name(_policy));
                writer.Write(','); writer.Write(simulation.DelayMs);
                writer.Write(','); writer.Write(simulation.JitterMs);
                writer.Write(','); writer.Write(simulation.LossPercent);
                writer.Write(','); writer.Write(simulation.Seed);
                writer.Write(','); writer.Write(r.Kind);
                writer.Write(','); writer.Write(r.Valid ? '1' : '0');
                writer.Write(','); if (r.Valid) writer.Write(r.Value.ToString("F6", CultureInfo.InvariantCulture));
                writer.Write(','); writer.Write(r.Seq);
                writer.Write(','); writer.Write(r.Tick);
                writer.Write(','); writer.Write(r.AckSamples);
                writer.Write(','); writer.Write(r.Skips);
                writer.Write(','); writer.Write(r.Unknown);
                writer.Write(','); writer.Write(r.FeedbackValid ? '1' : '0');
                if (r.FeedbackValid)
                {
                    writer.Write(','); writer.Write(r.Feedback.QueueDepth);
                    writer.Write(','); writer.Write(r.Feedback.LastReceivedSeq);
                    writer.Write(','); writer.Write(r.Feedback.AppliedTotal);
                    writer.Write(','); writer.Write(r.Feedback.RepeatedTotal);
                    writer.Write(','); writer.Write(r.Feedback.ExtraTotal);
                    writer.Write(','); writer.Write(r.Feedback.LateDroppedTotal);
                    writer.Write(','); writer.Write(r.Feedback.OverflowDroppedTotal);
                    writer.Write(','); writer.Write(r.Feedback.StoppedTotal);
                }
                else writer.Write(",,,,,,,,");
                writer.Write(",input_generation_before_app_simulation");
                writer.Write(','); writer.WriteLine(RoomTransport);
            }
        }
    }
}
