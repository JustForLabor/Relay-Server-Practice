/* Protocol/measurement regression checks; no sockets or wall-clock dependency. */
#include <assert.h>
#include <string.h>
#include "lg.h"
#include "proto.h"

loadgen g;
static uint64_t clock_ns = 1000000000ull;
static uint8_t frame[P_MAX_PAYLOAD], frame_type;
static uint16_t frame_len;
static int frame_udp; /* 마지막 프레임을 UDP로 보냈나 */
uint64_t now_ns(void) { return clock_ns; }
int timer_push(uint64_t w, uint32_t i, uint8_t k) { (void)w; (void)i; (void)k; return 0; }
void bot_send_frame(bot *b, uint8_t t, const uint8_t *p, uint16_t n)
{ (void)b; frame_type=t; frame_len=n; frame_udp=0; if(n) memcpy(frame,p,n); }
void bot_send_udp(bot *b, uint8_t t, const uint8_t *p, uint16_t n)
{ bot_send_frame(b,t,p,n); frame_udp=1; }
static int open_udp_ok, fail_reason = -1;
int bot_open_udp(bot *b) { (void)b; return open_udp_ok ? 0 : -1; }
void bot_close_udp(bot *b) { (void)b; }
void bot_connect(bot *b) { (void)b; }
void bot_fail(bot *b, int r) { fail_reason=r; b->state=B_DEAD; }

static void feedback(bot *b, uint32_t tick, uint8_t depth, uint32_t applied)
{
    uint8_t p[PONG_FEEDBACK_LEN]={3}; put_u32(p+1,tick); p[5]=depth;
    p[30]=15; put_u16(p+31,(uint16_t)(depth*15)); p[33]=depth;
    put_u32(p+6,b->seq); put_u32(p+10,applied);
    put_u32(p+14,2); put_u32(p+18,1); put_u32(p+22,3); put_u32(p+26,4);
    bot_on_msg(b,P_GAME_OUT,p,sizeof p,0);
}
static void test_feedback_window_and_transport(void)
{
    bot b = {0}; b.state = B_PLAYING;
    uint64_t applied = g.st.applied_total, intervals = g.st.feedback_intervals;
    g.measuring = 0;
    feedback(&b, 0, 2, 40);
    g.measuring = 1;
    feedback(&b, 15, 2, 50); /* first in-window sample is a baseline, not a delta */
    assert(g.st.applied_total == applied && g.st.feedback_intervals == intervals);
    feedback(&b, 30, 1, 65);
    assert(g.st.applied_total == applied + 15 && g.st.feedback_intervals == intervals + 1);
    uint64_t samples = g.st.feedback_samples;
    uint8_t udp_feedback[PONG_FEEDBACK_LEN] = {PONG_INPUT_FEEDBACK};
    put_u32(udp_feedback + 1, 45); udp_feedback[5] = 4;
    put_u32(udp_feedback + 6, 99); put_u32(udp_feedback + 10, 100);
    bot_on_msg(&b, P_GAME_OUT, udp_feedback, sizeof udp_feedback, 1);
    assert(b.feedback_tick == 30 && b.queue_depth == 1 && b.feedback_received_seq == 0);
    assert(b.feedback_total[0] == 65 && g.st.feedback_samples == samples);
    assert(g.st.applied_total == applied + 15 && g.st.feedback_intervals == intervals + 1);
    g.measuring = 0;
}

static void test_ack_gaps_are_not_latency_samples(void)
{
    bot b = {0}; b.state = B_PLAYING; b.seq = 5; b.last_reflected = 1;
    b.sent_ns[5] = clock_ns - 20000000;
    uint64_t skips = g.st.ack_sequence_skips, samples = g.st.lat.count;
    uint64_t observations = g.st.ack_observations;
    uint8_t state[PONG_STATE_LEN] = {PONG_STATE};
    put_u32(state + 1, 1); put_u32(state + 5, 5);
    g.measuring = 1;
    bot_on_msg(&b, P_GAME_OUT, state, sizeof state, 0);
    assert(g.st.ack_sequence_skips == skips + 3);
    assert(g.st.ack_observations == observations + 1 && g.st.lat.count == samples + 1);
    put_u32(state + 1, 2); /* repeated acknowledgement does not create a second sample */
    bot_on_msg(&b, P_GAME_OUT, state, sizeof state, 0);
    assert(g.st.ack_sequence_skips == skips + 3 && g.st.lat.count == samples + 1);
    b.seq = 7; b.sent_ns[7] = clock_ns - 10000000;
    put_u32(state + 1, 3); put_u32(state + 5, 7);
    bot_on_msg(&b, P_GAME_OUT, state, sizeof state, 0);
    assert(g.st.ack_sequence_skips == skips + 4);
    assert(g.st.ack_observations == observations + 2 && g.st.lat.count == samples + 2);
    g.measuring = 0;
}

/* udp 모드: 묶이기 전에는 방을 만들지 않고, 묶기 실패 · UDP_REQUIRED는 TCP로 바꾸지 않고 실패다. */
static void test_udp_mode_waits_for_bind_and_never_falls_back(void)
{
    bot bots[2]={{0}}; g.bots=bots; g.cfg.bots=2; g.cfg.mode=MODE_UDP;
    bot *b=&bots[0];
    uint8_t welcome[9]={0};
    open_udp_ok=0; frame_type=0;
    bot_on_msg(b,P_WELCOME,welcome,sizeof welcome,0);
    assert(b->state==B_DEAD && fail_reason==F_UDP_BIND && frame_type!=P_CREATE_ROOM);

    memset(b,0,sizeof *b); open_udp_ok=1; frame_type=0;
    bot_on_msg(b,P_WELCOME,welcome,sizeof welcome,0);
    assert(b->state==B_BINDING && frame_type==P_UDP_BIND);
    clock_ns+=BIND_GIVEUP_NS; bot_on_timer(b,T_BIND,b->bind_at);
    assert(b->state==B_DEAD && fail_reason==F_UDP_BIND && frame_type==P_UDP_BIND);

    memset(b,0,sizeof *b); fail_reason=-1;
    bot_on_msg(b,P_WELCOME,welcome,sizeof welcome,0);
    bot_on_msg(b,P_UDP_BOUND,NULL,0,0); /* TCP로 온 UDP_BOUND는 묶기가 아니다 */
    assert(b->state==B_BINDING);
    bot_on_msg(b,P_UDP_BOUND,NULL,0,1);
    assert(frame_type==P_CREATE_ROOM && frame_len==31 && frame[3]==P_TRANSPORT_UDP && frame[4]==26);
    uint8_t tcp_room[44]={0}; tcp_room[17]=26; /* transport 0: 모드와 다른 방 */
    bot_on_msg(b,P_ROOM_JOINED,tcp_room,sizeof tcp_room,0);
    assert(b->state==B_DEAD && fail_reason==F_PROTOCOL);

    memset(b,0,sizeof *b);
    bot_on_msg(b,P_WELCOME,welcome,sizeof welcome,0);
    bot_on_msg(b,P_UDP_BOUND,NULL,0,1);
    uint8_t udp_required[2]={0,P_ERR_UDP_REQUIRED};
    bot_on_msg(b,P_ERROR,udp_required,sizeof udp_required,0);
    assert(b->state==B_DEAD && fail_reason==F_UDP_REQUIRED);
    g.cfg.mode=MODE_TCP; open_udp_ok=0;
}

/* STATE의 input_wait_us는 입력 지연과 같은 표본(확인 번호가 늘 때)에만, tick_late_us는 받아들인
 * STATE마다. 옛 20바이트 STATE는 명세 위반이다. */
static void test_delay_fields(void)
{
    bot b = {0}; b.state = B_PLAYING; b.seq = 3; b.last_tick = -1;
    b.sent_ns[2] = clock_ns - 40000000;
    uint64_t waits = g.st.input_wait.count, lates = g.st.tick_late.count, lats = g.st.lat.count;
    double wait_sum = g.st.input_wait.sum_ms, late_sum = g.st.tick_late.sum_ms;
    uint8_t state[PONG_STATE_LEN] = {PONG_STATE};
    put_u32(state + 1, 0); put_u32(state + 5, 2);
    put_u32(state + PONG_STATE_WAIT_AT, 21500); put_u32(state + PONG_STATE_LATE_AT, 120);
    g.measuring = 1;
    bot_on_msg(&b, P_GAME_OUT, state, sizeof state, 1);
    assert(g.st.lat.count == lats + 1 && g.st.input_wait.count == waits + 1);
    assert(g.st.input_wait.sum_ms - wait_sum > 21.49 && g.st.input_wait.sum_ms - wait_sum < 21.51);
    assert(g.st.tick_late.count == lates + 1);
    assert(g.st.tick_late.sum_ms - late_sum > 0.119 && g.st.tick_late.sum_ms - late_sum < 0.121);
    put_u32(state + 1, 1); /* 같은 확인 번호: 대기 표본은 없고 진행 지연 표본만 */
    bot_on_msg(&b, P_GAME_OUT, state, sizeof state, 1);
    assert(g.st.input_wait.count == waits + 1 && g.st.tick_late.count == lates + 2);
    put_u32(state + 1, 0); /* 이미 받은 tick: 둘 다 표본 아님 */
    bot_on_msg(&b, P_GAME_OUT, state, sizeof state, 1);
    assert(g.st.input_wait.count == waits + 1 && g.st.tick_late.count == lates + 2);
    uint8_t old_state[20] = {PONG_STATE};
    bot_on_msg(&b, P_GAME_OUT, old_state, sizeof old_state, 1);
    assert(g.st.tick_late.count == lates + 2);
    g.measuring = 0;
}

/* 대기 나누기: 큐 대기 = floor((wait - late) / 진행 간격) 진행, 진행 맞춤 대기 = 나머지.
 * wait < late는 큐 대기 0이고 대기 전체가 진행 맞춤이다. */
static void split_case(uint32_t wait_us, uint32_t late_us, double queue_ms, double align_ms)
{
    static uint32_t seq;
    bot b = {0}; b.state = B_PLAYING; b.last_tick = -1; b.seq = ++seq;
    b.sent_ns[seq % SEQ_RING] = clock_ns - 80000000;
    uint64_t queues = g.st.input_queue.count, aligns = g.st.input_align.count;
    double queue_sum = g.st.input_queue.sum_ms, align_sum = g.st.input_align.sum_ms;
    uint8_t state[PONG_STATE_LEN] = {PONG_STATE};
    put_u32(state + 5, seq);
    put_u32(state + PONG_STATE_WAIT_AT, wait_us); put_u32(state + PONG_STATE_LATE_AT, late_us);
    g.measuring = 1;
    bot_on_msg(&b, P_GAME_OUT, state, sizeof state, 1);
    g.measuring = 0;
    assert(g.st.input_queue.count == queues + 1 && g.st.input_align.count == aligns + 1);
    double q = g.st.input_queue.sum_ms - queue_sum, a = g.st.input_align.sum_ms - align_sum;
    assert(q > queue_ms - 0.001 && q < queue_ms + 0.001);
    assert(a > align_ms - 0.001 && a < align_ms + 0.001);
}
static void test_wait_split(void)
{
    split_case(21500, 120, 0.0, 21.5);
    split_case(60000, 0, 33.333333, 26.666667);
    split_case(100, 500, 0.0, 0.1); /* wait < late: 음수가 아니라 0 */
    split_case(66667, 0, 66.666666, 0.000334); /* 정확히 2진행(µs 반올림 값) */
    split_case(66666, 0, 33.333333, 33.332667); /* 2진행에 1µs 모자람 */
    split_case(33434, 100, 33.333333, 0.100667); /* 늦음을 빼면 1진행을 막 넘음 */
    split_case(33433, 100, 0.0, 33.433); /* 늦음을 빼면 1진행에 모자람 */
}

/* stopped_total(예산 몰아쓰기의 빈 큐 정지)도 다른 다섯 계수처럼 측정 구간 피드백 사이의 차이만
 * 더한다. 매 플레이어 applied - extra + repeated + stopped = 진행 수. 옛 34바이트 피드백은 버린다. */
static void fb_counts(bot *b, uint32_t tick, uint32_t applied, uint32_t repeated, uint32_t extra,
                      uint32_t stopped, uint16_t len)
{
    uint8_t p[PONG_FEEDBACK_LEN] = {PONG_INPUT_FEEDBACK};
    put_u32(p + 1, tick); put_u32(p + 6, b->seq);
    put_u32(p + 10, applied); put_u32(p + 14, repeated); put_u32(p + 18, extra);
    p[PONG_FB_WINDOW_TICKS_AT] = 15;
    if (len >= PONG_FB_STOPPED_AT + 4)
        put_u32(p + PONG_FB_STOPPED_AT, stopped);
    bot_on_msg(b, P_GAME_OUT, p, len, 0);
}
static void test_stopped_total(void)
{
    bot b = {0}; b.state = B_PLAYING;
    uint64_t applied = g.st.applied_total, repeated = g.st.repeated_total;
    uint64_t extra = g.st.extra_total, stopped = g.st.stopped_total;
    g.measuring = 1;
    fb_counts(&b, 15, 10, 0, 2, 7, PONG_FEEDBACK_LEN); /* 10 - 2 + 0 + 7 = 15 */
    assert(g.st.stopped_total == stopped && b.feedback_total[5] == 7);
    fb_counts(&b, 30, 18, 0, 3, 15, PONG_FEEDBACK_LEN); /* 18 - 3 + 0 + 15 = 30 */
    uint64_t d_applied = g.st.applied_total - applied, d_extra = g.st.extra_total - extra;
    uint64_t d_repeated = g.st.repeated_total - repeated, d_stopped = g.st.stopped_total - stopped;
    assert(d_stopped == 8 && d_applied == 8 && d_extra == 1 && d_repeated == 0);
    assert(d_applied - d_extra + d_repeated + d_stopped == 30 - 15);
    uint64_t samples = g.st.feedback_samples;
    fb_counts(&b, 45, 30, 0, 3, 15, 34); /* 옛 34바이트: 표본도 계수도 아님 */
    assert(b.feedback_tick == 30 && g.st.feedback_samples == samples);
    assert(g.st.applied_total - applied == 8 && b.feedback_total[5] == 15);
    g.measuring = 0;
}

/* 피드백의 큐 길이 구간은 측정 구간의 피드백만 진행 수 · 합 · 최댓값으로 모은다. */
static void test_feedback_queue_window(void)
{
    bot b = {0}; b.state = B_PLAYING;
    uint64_t ticks = g.st.queue_window_ticks, sum = g.st.queue_window_sum;
    g.measuring = 0;
    feedback(&b, 0, 4, 0);
    assert(g.st.queue_window_ticks == ticks && g.st.queue_window_sum == sum);
    g.measuring = 1;
    feedback(&b, 15, 2, 15);
    feedback(&b, 30, 3, 30);
    assert(g.st.queue_window_ticks == ticks + 30 && g.st.queue_window_sum == sum + 75);
    assert(g.st.queue_window_max >= 3);
    g.measuring = 0;
}

/* UDP 방 안의 PING은 UDP로, 로비 · TCP 모드는 TCP로. PONG은 보낸 길로 온 것만 표본이다. */
static void test_ping_path(void)
{
    bot b = {0}; b.state = B_PLAYING;
    g.cfg.mode = MODE_UDP; g.measuring = 1;
    uint64_t pongs = g.st.pongs_rx, pongs_udp = g.st.pongs_rx_udp, rtts = g.st.rtt.count;
    b.ping_at = clock_ns; bot_on_timer(&b, T_PING, b.ping_at);
    assert(frame_type == P_PING && frame_udp && b.ping_udp && b.ping_sent == clock_ns);
    uint8_t pong[8]; put_u32(pong, b.ping_val); put_u32(pong + 4, 0);
    bot_on_msg(&b, P_PONG, pong, sizeof pong, 0); /* TCP로 온 답은 이 PING의 것이 아니다 */
    assert(g.st.pongs_rx == pongs && b.ping_sent != 0);
    clock_ns += 3000000;
    bot_on_msg(&b, P_PONG, pong, sizeof pong, 1);
    assert(g.st.pongs_rx == pongs + 1 && g.st.pongs_rx_udp == pongs_udp + 1);
    assert(g.st.rtt.count == rtts + 1 && b.ping_sent == 0);

    b.state = B_READY; /* 로비: UDP 모드여도 TCP */
    b.ping_at = clock_ns; bot_on_timer(&b, T_PING, b.ping_at);
    assert(frame_type == P_PING && !frame_udp && !b.ping_udp);
    g.cfg.mode = MODE_TCP; b.state = B_PLAYING;
    b.ping_at = clock_ns; bot_on_timer(&b, T_PING, b.ping_at);
    assert(frame_type == P_PING && !frame_udp && !b.ping_udp);
    g.measuring = 0;
}

/* 패들 위치 오차: STATE마다 직전 확인 번호 다음 입력을 진행마다 하나씩 적용한 위치와 비교한다.
 * 첫 확인 번호 전에는 비교하지 않는다. 반복 이동과 두 번 처리는 각각 오차, 잃은 STATE 구간은 이어
 * 적용, 아직 안 보낸 번호와 링 밖 번호(확인 번호 멈춤)는 최근 입력 방향, 벽에서는 서버처럼 자른다. */
static void paddle_state(bot *b, uint32_t tick, uint32_t ack, uint16_t y)
{
    uint8_t s[PONG_STATE_LEN] = {PONG_STATE};
    put_u32(s + 1, tick); put_u32(s + 5, ack); put_u16(s + 13, y);
    bot_on_msg(b, P_GAME_OUT, s, sizeof s, 1);
}
static void test_paddle_error(void)
{
    bot b = {0}; b.state = B_PLAYING; b.slot = 0; b.last_tick = -1; b.my_y = 300; b.seq = 10;
    const uint8_t axes[11] = {0, 2, 2, 0, 1, 1, 1, 0, 0, 0, 0}; /* 1·2 아래, 3 정지, 4-6 위 */
    for (int i = 1; i <= 10; i++) b.axis[i] = axes[i];
    uint64_t ticks = g.st.paddle_err_ticks, states = g.st.paddle_err_states;
    uint64_t nonzero = g.st.paddle_err_nonzero, sum = g.st.paddle_err_sum_px;
    uint64_t stale = g.st.paddle_err_stale_ack;
    g.measuring = 1;
    paddle_state(&b, 0, 1, 312); /* 첫 확인 번호 전 구간: 비교하지 않음 */
    assert(g.st.paddle_err_states == states);
    paddle_state(&b, 1, 2, 324); /* 입력 2 아래: 맞음 */
    paddle_state(&b, 2, 2, 336); /* 큐가 비어 직전 방향 반복: 기준은 입력 3 정지 → 12px */
    paddle_state(&b, 3, 4, 324); /* 두 번 처리(3 정지 + 4 위): 기준은 입력 3 하나 → 12px */
    paddle_state(&b, 5, 6, 300); /* 진행 4의 STATE를 잃음: 입력 5 · 6을 이어 적용, 맞음 */
    assert(g.st.paddle_err_states == states + 4 && g.st.paddle_err_ticks == ticks + 5);
    assert(g.st.paddle_err_nonzero == nonzero + 2 && g.st.paddle_err_sum_px == sum + 24);
    assert(g.st.paddle_err_max_px >= 12);
    paddle_state(&b, 20, 6, 300); /* 입력 11 이후는 아직 안 보냄: 최근 입력(10, 정지) 방향 */
    assert(g.st.paddle_err_states == states + 5 && g.st.paddle_err_ticks == ticks + 20);
    assert(g.st.paddle_err_sum_px == sum + 24);
    bot w = {0}; w.state = B_PLAYING; w.slot = 0; w.last_tick = 0; w.last_reflected = 1;
    w.my_y = 56; w.seq = 2; w.axis[2] = 1;
    paddle_state(&w, 1, 2, 50); /* 벽: 56 - 12는 50에서 잘린다(패들 높이 100의 절반) */
    assert(g.st.paddle_err_sum_px == sum + 24 && g.st.paddle_err_states == states + 6);
    bot r = {0}; r.state = B_PLAYING; r.last_tick = 0; r.last_reflected = 1; r.my_y = 300;
    r.seq = SEQ_RING + 5; r.axis[(SEQ_RING + 5) % SEQ_RING] = 2;
    paddle_state(&r, 1, 2, 312); /* 기준 입력 2가 링 밖(확인 번호 멈춤): 최근 입력(아래)으로 비교 */
    assert(g.st.paddle_err_stale_ack == stale + 1 && g.st.paddle_err_states == states + 7);
    assert(g.st.paddle_err_sum_px == sum + 24);
    g.measuring = 0;
}

static int close_to(double a, double b) { return a > b - 0.001 && a < b + 0.001; }

/* 누적 확인 응답: 확인 번호가 2에서 5로 뛰면 3 · 4 · 5가 모두 표본(3개)이고, 정확한 번호 표본은
 * 5 하나다. 봇별 요약(개수 · 합 · 제곱합 · 최대)도 같은 표본으로 쌓인다. 측정 구간 밖과 같은 확인
 * 번호는 표본이 아니고, 링 밖으로 밀린 번호는 세기만 한다. */
static void test_cumulative_ack_latency(void)
{
    bot b = {0}; b.state = B_PLAYING; b.seq = 5; b.last_reflected = 2; b.last_tick = -1;
    b.sent_ns[3] = clock_ns - 90000000; b.sent_ns[4] = clock_ns - 60000000;
    b.sent_ns[5] = clock_ns - 30000000;
    uint64_t cum = g.st.lat_cum.count, exact = g.st.lat.count, outside = g.st.outside.count;
    uint64_t untracked = g.st.latency_cum_untracked;
    double cum_sum = g.st.lat_cum.sum_ms, exact_sum = g.st.lat.sum_ms;
    double outside_sum = g.st.outside.sum_ms;
    uint8_t state[PONG_STATE_LEN] = {PONG_STATE};
    put_u32(state + 1, 0); put_u32(state + 5, 5); put_u32(state + PONG_STATE_WAIT_AT, 10000);
    g.measuring = 1;
    bot_on_msg(&b, P_GAME_OUT, state, sizeof state, 0);
    assert(g.st.lat_cum.count == cum + 3 && g.st.lat.count == exact + 1);
    assert(close_to(g.st.lat_cum.sum_ms - cum_sum, 90.0 + 60.0 + 30.0));
    assert(close_to(g.st.lat.sum_ms - exact_sum, 30.0));
    /* 서버 밖 = 정확한 번호 응답 30ms - 서버 대기 10ms */
    assert(g.st.outside.count == outside + 1 && close_to(g.st.outside.sum_ms - outside_sum, 20.0));
    assert(b.cum_n == 3 && close_to(b.cum_sum_ms, 180.0) && b.cum_max_ns == 90000000);
    assert(close_to(b.cum_sumsq_ms2, 90.0 * 90.0 + 60.0 * 60.0 + 30.0 * 30.0));
    put_u32(state + 1, 1); /* 같은 확인 번호: 누적 표본도 없다 */
    bot_on_msg(&b, P_GAME_OUT, state, sizeof state, 0);
    assert(g.st.lat_cum.count == cum + 3 && b.cum_n == 3);
    g.measuring = 0; /* 측정 구간 밖: 확인 번호만 따라가고 표본은 없다 */
    b.seq = 6; b.sent_ns[6] = clock_ns - 10000000;
    put_u32(state + 1, 2); put_u32(state + 5, 6);
    bot_on_msg(&b, P_GAME_OUT, state, sizeof state, 0);
    assert(g.st.lat_cum.count == cum + 3 && b.cum_n == 3 && b.last_reflected == 6);
    g.measuring = 1;
    bot r = {0}; r.state = B_PLAYING; r.last_tick = -1; r.seq = SEQ_RING + 2; r.last_reflected = 1;
    r.sent_ns[3] = clock_ns - 5000000;
    put_u32(state + 1, 0); put_u32(state + 5, 3); /* 번호 2는 링 밖, 3은 링 안 */
    bot_on_msg(&r, P_GAME_OUT, state, sizeof state, 0);
    assert(g.st.lat_cum.count == cum + 4 && g.st.latency_cum_untracked == untracked + 1);
    assert(r.cum_n == 1 && close_to(r.cum_sum_ms, 5.0));
    g.measuring = 0;
}

/* 위상 흩기: 켜면 첫 입력을 [0, 한 진행) 안에서 미루고, 미룬 값은 봇 시드로 정해져 다시 해도 같다.
 * 봇마다 값이 다르다. 끄면(기본) MATCH_START를 받은 순간 보낸다. */
static void test_phase_spread(void)
{
    enum { N = 64 };
    uint64_t offset[N];
    uint8_t start[4] = {0};
    int distinct = 0;
    g.cfg.mode = MODE_TCP; g.cfg.phase_spread = 1;
    for (int round = 0; round < 2; round++) {
        for (uint32_t i = 0; i < N; i++) {
            bot b = {0}; b.state = B_IN_ROOM; b.rng = (i + 1) * 2246822519u;
            frame_type = 0;
            bot_on_msg(&b, P_MATCH_START, start, 4, 0);
            uint64_t off = b.input_at - clock_ns;
            assert(b.input_at >= clock_ns && off <= 33333333);
            assert(b.seq == 0 && frame_type != P_GAME_IN); /* 미룬 동안에는 보내지 않는다 */
            if (round == 0) {
                offset[i] = off;
                distinct += i > 0 && off != offset[0];
            } else {
                assert(off == offset[i]);
            }
            if (i == 0 && off > 0) { /* 미룬 시각이 되면 첫 입력을 보내고 그 뒤는 1/30초마다 */
                uint64_t saved = clock_ns;
                clock_ns = b.input_at; bot_on_timer(&b, T_INPUT, b.input_at);
                assert(b.seq == 1 && frame_type == P_GAME_IN && b.input_at == clock_ns + 33333333);
                clock_ns = saved;
            }
        }
    }
    assert(distinct > N / 2);
    g.cfg.phase_spread = 0;
    bot b = {0}; b.state = B_IN_ROOM; b.rng = 2246822519u;
    bot_on_msg(&b, P_MATCH_START, start, 4, 0);
    assert(b.seq == 1 && frame_type == P_GAME_IN && b.input_at == clock_ns + 33333333);
}

int main(void)
{
    test_feedback_window_and_transport();
    test_ack_gaps_are_not_latency_samples();
    test_udp_mode_waits_for_bind_and_never_falls_back();
    test_delay_fields();
    test_feedback_queue_window();
    test_wait_split();
    test_stopped_total();
    test_ping_path();
    test_paddle_error();
    test_cumulative_ack_latency();
    test_phase_spread();
    bot bots[2]={{0}}; g.bots=bots; g.cfg.bots=2; g.cfg.win_score=1;
    for(uint8_t policy=0;policy<5;policy++) {
        bot *b=&bots[0]; memset(b,0,sizeof *b); g.cfg.input_policy=policy;
        uint8_t welcome[9]={0}; bot_on_msg(b,P_WELCOME,welcome,sizeof welcome,0);
        assert(frame_type==P_CREATE_ROOM && frame_len==31 && frame[3]==P_TRANSPORT_TCP &&
               frame[4]==26 && frame[30]==policy);
        uint8_t room[44]={0}; room[17]=26; room[43]=policy;
        bot_on_msg(b,P_ROOM_JOINED,room,sizeof room,0); assert(b->input_policy==policy);
        uint8_t start[4]={0}; bot_on_msg(b,P_MATCH_START,start,4,0);
        assert(b->seq==1 && b->input_at==clock_ns+33333333);
        uint64_t before = g.st.applied_total;
        g.measuring=1; feedback(b,0,0,0); feedback(b,15,0,10);
        assert(b->feedback_total[0]==10);
        feedback(b,15,4,99); /* duplicate tick cannot change counters or pacing */
        assert(g.st.applied_total == before + 10 && b->feedback_total[0] == 10);
        if(policy==4) {
            /* 구간 15: 반복 증가 0, 큐 평균 0 → 1배 */
            clock_ns=b->input_at; bot_on_timer(b,T_INPUT,b->input_at);
            assert(b->input_at==clock_ns+33333333);
            /* 구간 30: 반복 증가 0, 큐 평균 4 > 0.5 → 1.03배(큐를 줄인다) */
            feedback(b,30,4,11); clock_ns=b->input_at;
            bot_on_timer(b,T_INPUT,b->input_at); assert(b->input_at==clock_ns+34333334);
            /* 구간 45: 빈 진행(반복)이 늘었다 → 큐가 있어도 0.97배(굶지 않게 채운다) */
            uint8_t starve[PONG_FEEDBACK_LEN]={3}; put_u32(starve+1,45); starve[5]=1;
            starve[PONG_FB_WINDOW_TICKS_AT]=15; put_u16(starve+PONG_FB_WINDOW_SUM_AT,15);
            put_u32(starve+10,12); put_u32(starve+14,b->feedback_total[1]+3);
            bot_on_msg(b,P_GAME_OUT,starve,sizeof starve,0); clock_ns=b->input_at;
            bot_on_timer(b,T_INPUT,b->input_at); assert(b->input_at==clock_ns+32333333);
            clock_ns+=3000000000ull; bot_on_timer(b,T_INPUT,b->input_at);
            assert(b->input_at>clock_ns && b->input_at-clock_ns<=33333334);
        }
        uint8_t state[PONG_STATE_LEN]={1}; put_u32(state+1,50); put_u32(state+5,b->seq);
        bot_on_msg(b,P_GAME_OUT,state,sizeof state,0);
        assert(g.st.ack_sequence_skips>=b->seq-1);
        bot_on_msg(b,P_MATCH_START,start,4,0);
        assert(!b->feedback_valid && b->feedback_total[0]==0);
        g.measuring=0;
    }
    /* 옛 ROOM_JOINED(transport 없음, 17 + 26바이트)는 명세 위반이다 */
    bot *b=&bots[0]; uint8_t old_room[43]={0}; old_room[16]=26;
    bot_on_msg(b,P_ROOM_JOINED,old_room,sizeof old_room,0); assert(b->state==B_DEAD);
    uint8_t invalid_room[44]={0}; invalid_room[17]=26; invalid_room[43]=5;
    b->state=B_READY; bot_on_msg(b,P_ROOM_JOINED,invalid_room,sizeof invalid_room,0);
    assert(b->state==B_DEAD);
    assert(g.st.feedback_intervals>=5 && g.st.applied_total>=50);
    hist empty = {0}; FILE *f = tmpfile(); assert(f);
    hist_write_json(&empty,f); rewind(f); char json[256]={0};
    assert(fread(json,1,sizeof json-1,f)>0); fclose(f);
    assert(strstr(json,"\"p50\":null") && strstr(json,"\"max\":null"));
    return 0;
}
