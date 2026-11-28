using System;
using System.Collections.Generic;
using Relay.Net;

namespace Pong.Protocol
{
    /// <summary>protocol.md 6.1절 Pong의 번호들.</summary>
    public static class PongIds
    {
        public const ushort GameId = 1;
        public const int TickHz = 30;
        public const int SettingsLength = 26;

        public const byte OutState = 0x01;
        public const byte OutGoal = 0x02;
        public const byte OutInputFeedback = 0x03;
        public const int FeedbackLength = 38;
        public const int StateLength = 28;
        public const int GoalLength = 4;

        public const byte AxisNone = 0;
        public const byte AxisUp = 1;   // 서버 좌표에서 y가 줄어드는 쪽(화면 위)
        public const byte AxisDown = 2;

        public const byte PhaseServe = 0;
        public const byte PhasePlay = 1;
    }

    /// <summary>
    /// 방 규칙 값 14개(6.1절 표). 이름 · 순서 · 기본값은 표와 같다. 필드 이름을 표 그대로 두어
    /// 문서 · 서버(pong_settings) · Inspector에서 같은 이름으로 찾을 수 있게 했다.
    /// </summary>
    public sealed class PongSettings
    {
        public int field_w = 800;
        public int field_h = 600;
        public int paddle_w = 10;
        public int paddle_h = 100;
        public int paddle_inset = 20;
        public int paddle_speed = 12;
        public int ball_size = 10;
        public int serve_vx = 6;
        public int serve_vy = 3;
        public int max_vx = 14;
        public int max_vy = 8;
        public int serve_wait_ticks = 30;
        public int win_score = 5;
        public int input_policy = 0;

        public PongSettings Clone() => (PongSettings)MemberwiseClone();

        /// <summary>
        /// 범위를 벗어난 첫 필드를 "이름 값 (범위)"로 돌려준다. 맞으면 null.
        /// 서버(pong_settings_parse)와 같은 순서로 본다: 의존 범위(paddle_h ≤ field_h/2 등)는
        /// 앞에서 이미 통과한 값으로만 계산해야 서버와 판정이 같다.
        /// </summary>
        public string Validate()
        {
            return Check("field_w", field_w, 200, 4000)
                ?? Check("field_h", field_h, 150, 4000)
                ?? Check("paddle_w", paddle_w, 2, 100)
                ?? Check("paddle_h", paddle_h, 10, field_h / 2)
                ?? Check("paddle_inset", paddle_inset, paddle_w, field_w / 4)
                ?? Check("paddle_speed", paddle_speed, 1, 100)
                ?? Check("ball_size", ball_size, 2, 100)
                ?? Check("max_vx", max_vx, 1, ball_size + paddle_w)
                ?? Check("max_vy", max_vy, 0, 100)
                ?? Check("serve_vx", serve_vx, 1, max_vx)
                ?? Check("serve_vy", serve_vy, 0, max_vy)
                ?? Check("serve_wait_ticks", serve_wait_ticks, 0, 300)
                ?? Check("win_score", win_score, 1, 21)
                ?? Check("input_policy", input_policy, 0, 4);
        }

        private static string Check(string name, int v, int lo, int hi) =>
            v >= lo && v <= hi ? null : $"{name} {v} ({lo}-{hi})";

        /// <summary>
        /// 26바이트(u16 12개 + u8 2개, big-endian). 형에 담기지 않는 값은 잘라 넣지 않고 그대로 맞춰 넣는다:
        /// 범위 검사는 서버가 하며(BAD_SETTINGS), 범위 밖 값을 보내 오류를 확인하는 테스트도 이 경로를 쓴다.
        /// </summary>
        public byte[] ToBytes()
        {
            return new PayloadWriter(PongIds.SettingsLength)
                .U16((ushort)field_w).U16((ushort)field_h).U16((ushort)paddle_w).U16((ushort)paddle_h)
                .U16((ushort)paddle_inset).U16((ushort)paddle_speed).U16((ushort)ball_size)
                .U16((ushort)serve_vx).U16((ushort)serve_vy).U16((ushort)max_vx).U16((ushort)max_vy)
                .U16((ushort)serve_wait_ticks).U8((byte)win_score).U8((byte)input_policy).Done();
        }

        /// <summary>ROOM_JOINED의 settings를 읽는다. 0바이트는 서버 기본값, 25바이트 구형 형식은 거부한다.</summary>
        public static PongSettings Parse(byte[] b)
        {
            if (b == null || b.Length == 0)
                return new PongSettings();
            if (b.Length != PongIds.SettingsLength)
                throw new ProtocolException($"pong settings length {b.Length} != {PongIds.SettingsLength}");
            var r = new PayloadReader(b);
            var s = new PongSettings
            {
                field_w = r.U16(), field_h = r.U16(), paddle_w = r.U16(), paddle_h = r.U16(),
                paddle_inset = r.U16(), paddle_speed = r.U16(), ball_size = r.U16(),
                serve_vx = r.U16(), serve_vy = r.U16(), max_vx = r.U16(), max_vy = r.U16(),
                serve_wait_ticks = r.U16(), win_score = r.U8(), input_policy = r.U8(),
            };
            r.End("pong settings");
            string bad = s.Validate();
            if (bad != null)
                throw new ProtocolException("invalid pong settings: " + bad);
            return s;
        }

        public override string ToString() =>
            $"field {field_w}x{field_h} paddle {paddle_w}x{paddle_h} inset {paddle_inset} speed {paddle_speed} " +
            $"ball {ball_size} serve {serve_vx},{serve_vy} max {max_vx},{max_vy} wait {serve_wait_ticks} win {win_score} policy {PongPolicies.Name(input_policy)}";
    }

    public static class PongPolicies
    {
        /// <summary>명령줄 · 로그 · CSV에 쓰는 이름. 측정 자료와 맞물려 있어 바꾸지 않는다.</summary>
        public static readonly string[] Names = { "FIFO", "CatchUp", "Deadline", "BudgetBurst", "Adaptive" };
        /// <summary>화면에 보이는 이름(Figma 시안). 순서는 정책 번호 0–4.</summary>
        public static readonly string[] Labels = { "FIFO + Hold", "Catch-up", "Drop Late", "Burst Budget", "Adaptive Send Rate" };
        public static string Name(int policy) => policy >= 0 && policy < Names.Length ? Names[policy] : "Unknown";
        public static string Label(int policy) => policy >= 0 && policy < Labels.Length ? Labels[policy] : "—";

        public static bool TryParse(string text, out int policy)
        {
            if (int.TryParse(text, out policy) && policy >= 0 && policy < Names.Length)
                return true;
            for (int i = 0; i < Names.Length; i++)
                if (string.Equals(text, Names[i], StringComparison.OrdinalIgnoreCase))
                {
                    policy = i;
                    return true;
                }
            policy = 0;
            return false;
        }
    }

    /// <summary>신뢰 TCP INPUT_FEEDBACK(38바이트). 이동 거리에서 추정하지 않은 실제 서버 누계와 직전 피드백 뒤 구간의 큐 길이 통계.</summary>
    public struct PongFeedback
    {
        public uint Tick, LastReceivedSeq, AppliedTotal, RepeatedTotal, ExtraTotal, LateDroppedTotal, OverflowDroppedTotal;
        public byte QueueDepth;
        /// <summary>구간에 든 진행 수. 직전 피드백 다음 진행부터 이번 진행까지(첫 피드백은 경기 시작부터).</summary>
        public byte WindowTicks;
        /// <summary>구간 매 진행의 소비 후 큐 길이 합(서버에서 u16 상한으로 자름).</summary>
        public ushort QueueDepthSum;
        /// <summary>구간 매 진행의 소비 후 큐 길이 최댓값.</summary>
        public byte QueueDepthMax;
        /// <summary>Budget burst 정책에서 큐가 비어 패들을 멈춘 진행 수(경기 시작부터). 다른 정책은 빈 진행이 Repeated라 0.</summary>
        public uint StoppedTotal;

        /// <summary>구간 평균 큐 길이. 구간에 진행이 없으면 값이 없으므로 NaN.</summary>
        public double QueueWindowMean => WindowTicks == 0 ? double.NaN : (double)QueueDepthSum / WindowTicks;

        public static PongFeedback Parse(byte[] payload)
        {
            var r = new PayloadReader(payload);
            if (r.U8() != PongIds.OutInputFeedback)
                throw new ProtocolException("not INPUT_FEEDBACK");
            var f = new PongFeedback
            {
                Tick = r.U32(), QueueDepth = r.U8(), LastReceivedSeq = r.U32(),
                AppliedTotal = r.U32(), RepeatedTotal = r.U32(), ExtraTotal = r.U32(),
                LateDroppedTotal = r.U32(), OverflowDroppedTotal = r.U32(),
                WindowTicks = r.U8(), QueueDepthSum = r.U16(), QueueDepthMax = r.U8(), StoppedTotal = r.U32(),
            };
            r.End("INPUT_FEEDBACK");
            if (f.QueueDepth > 4)
                throw new ProtocolException("INPUT_FEEDBACK queue depth > 4");
            if (f.QueueDepthMax > 4)
                throw new ProtocolException("INPUT_FEEDBACK queue depth max > 4");
            return f;
        }

        public byte[] ToGameOut()
        {
            return new PayloadWriter(PongIds.FeedbackLength).U8(PongIds.OutInputFeedback).U32(Tick).U8(QueueDepth)
                .U32(LastReceivedSeq).U32(AppliedTotal).U32(RepeatedTotal).U32(ExtraTotal).U32(LateDroppedTotal)
                .U32(OverflowDroppedTotal).U8(WindowTicks).U16(QueueDepthSum).U8(QueueDepthMax).U32(StoppedTotal).Done();
        }
    }

    /// <summary>
    /// GAME_OUT STATE(종류 0x01, 28바이트). 좌표는 서버 좌표(원점 왼쪽 위, y 아래로 증가).
    /// InputWaitUs · TickLateUs는 서버 단조 시계로 잰 구간이라 클라이언트 시계와 맞출 필요가 없다(6.1절 지연 분해용 값).
    /// </summary>
    public struct PongState
    {
        public uint Tick;
        public uint LastInputSeq;
        public int BallX;
        public int BallY;
        public int Paddle0Y;
        public int Paddle1Y;
        public int Score0;
        public int Score1;
        public byte Phase;
        /// <summary>LastInputSeq 입력이 서버에 도착한 뒤 이 진행에서 소비되기까지(µs). LastInputSeq가 0이면 0.</summary>
        public uint InputWaitUs;
        /// <summary>이 진행이 예정 시각보다 늦게 시작한 시간(µs).</summary>
        public uint TickLateUs;

        public int PaddleY(int slot) => slot == 0 ? Paddle0Y : Paddle1Y;

        public static PongState Parse(byte[] gameOut)
        {
            var r = new PayloadReader(gameOut);
            if (r.U8() != PongIds.OutState)
                throw new ProtocolException("not a STATE");
            var s = new PongState
            {
                Tick = r.U32(), LastInputSeq = r.U32(),
                BallX = r.U16(), BallY = r.U16(), Paddle0Y = r.U16(), Paddle1Y = r.U16(),
                Score0 = r.U8(), Score1 = r.U8(), Phase = r.U8(),
                InputWaitUs = r.U32(), TickLateUs = r.U32(),
            };
            r.End("STATE");
            return s;
        }

        public byte[] ToGameOut()
        {
            return new PayloadWriter(PongIds.StateLength).U8(PongIds.OutState).U32(Tick).U32(LastInputSeq)
                .U16((ushort)BallX).U16((ushort)BallY).U16((ushort)Paddle0Y).U16((ushort)Paddle1Y)
                .U8((byte)Score0).U8((byte)Score1).U8(Phase).U32(InputWaitUs).U32(TickLateUs).Done();
        }
    }

    /// <summary>GAME_OUT GOAL(종류 0x02, 4바이트).</summary>
    public struct PongGoal
    {
        public int ScorerSlot;
        public int Score0;
        public int Score1;

        public static PongGoal Parse(byte[] gameOut)
        {
            var r = new PayloadReader(gameOut);
            if (r.U8() != PongIds.OutGoal)
                throw new ProtocolException("not a GOAL");
            var g = new PongGoal { ScorerSlot = r.U8(), Score0 = r.U8(), Score1 = r.U8() };
            r.End("GOAL");
            return g;
        }
    }

    public static class PongInput
    {
        /// <summary>묶음 형식에 담는 입력 수 상한(6.1절: 방금 입력 + 직전 3개).</summary>
        public const int MaxBundle = 4;
        public const int EntryLength = 5;

        /// <summary>단일 형식 GAME_IN 페이로드 5바이트: u32 input_seq, u8 axis. TCP에서 쓴다.</summary>
        public static byte[] Encode(uint inputSeq, byte axis) =>
            new PayloadWriter(EntryLength).U32(inputSeq).U8(axis).Done();

        /// <summary>
        /// 서버가 하는 해석(6.1절 두 형식). 길이 5면 단일, 1 + 5n(n = 1–4)이고 첫 바이트가 n이면 묶음.
        /// 그 밖이면 ProtocolException(서버의 BAD_GAME_INPUT). 결과는 오래된 것부터.
        /// </summary>
        public static List<(uint seq, byte axis)> Parse(byte[] p)
        {
            var list = new List<(uint, byte)>();
            int offset;
            int n;
            if (p.Length == EntryLength)
            {
                offset = 0;
                n = 1;
            }
            else
            {
                n = p.Length > 0 ? p[0] : 0;
                if (n < 1 || n > MaxBundle || p.Length != 1 + EntryLength * n)
                    throw new ProtocolException($"GAME_IN length {p.Length}");
                offset = 1;
            }
            for (int i = 0; i < n; i++, offset += EntryLength)
            {
                byte axis = p[offset + 4];
                if (axis > PongIds.AxisDown)
                    throw new ProtocolException($"axis {axis}");
                list.Add((BigEndian.ReadU32(p, offset), axis));
            }
            return list;
        }
    }

    /// <summary>
    /// 최근 입력 4개(input_seq, axis). UDP 방은 데이터그램이 사라질 수 있어 매번 방금 입력과 직전 3개를
    /// 묶음 형식으로 보낸다(6.1절 · 7장). 서버는 이미 받은 번호를 버리므로 겹쳐 보내도 한 번만 쓰인다.
    /// </summary>
    public sealed class PongInputHistory
    {
        private readonly uint[] _seq = new uint[PongInput.MaxBundle];
        private readonly byte[] _axis = new byte[PongInput.MaxBundle];
        private int _count;
        private int _next; // 다음에 쓸 자리(고리 버퍼)

        public int Count => _count;

        public void Clear()
        {
            _count = 0;
            _next = 0;
        }

        public void Add(uint seq, byte axis)
        {
            _seq[_next] = seq;
            _axis[_next] = axis;
            _next = (_next + 1) % PongInput.MaxBundle;
            if (_count < PongInput.MaxBundle)
                _count++;
        }

        /// <summary>u8 n + {u32 input_seq, u8 axis} × n, 오래된 것부터. 비어 있으면 예외(n은 1 이상).</summary>
        public byte[] EncodeBundle()
        {
            if (_count == 0)
                throw new InvalidOperationException("no input to bundle");
            var w = new PayloadWriter(1 + PongInput.EntryLength * _count).U8((byte)_count);
            int start = (_next - _count + PongInput.MaxBundle) % PongInput.MaxBundle;
            for (int i = 0; i < _count; i++)
            {
                int k = (start + i) % PongInput.MaxBundle;
                w.U32(_seq[k]).U8(_axis[k]);
            }
            return w.Done();
        }
    }
}
