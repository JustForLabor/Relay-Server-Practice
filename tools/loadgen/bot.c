/* bot.c - 봇 하나의 프로토콜 동작 (소켓 입출력은 botio.c).
 *
 * 흐름: 접속 → WELCOME → (udp 모드면 UDP 묶기. UDP_BOUND 전에는 방을 만들거나 들어가지 않고,
 * 묶기에 실패하면 TCP로 바꾸지 않고 그 봇을 실패로 끝낸다) → 짝수 봇은 비공개 방(모드와 같은
 * transport) 만들기, 홀수 봇은 짝의 코드로 입장 → MATCH_START부터 1/30초마다 입력(UDP 방은 UDP
 * 묶음, TCP 방은 TCP 단일) → MATCH_END면 REMATCH.
 * QUICK_JOIN을 쓰지 않는 까닭: 봇 수백 개가 동시에 빠른 입장을 하면 누가 누구와 짝이
 * 될지 정해지지 않아, 홀로 남는 방이 생기고 봇 수와 경기 수의 관계가 회차마다 달라진다. */
#include <string.h>

#include "lg.h"
#include "proto.h"

/* n번째 입력 시각 = 시작 + n × 1000/30ms. 반올림 간격을 더해 가면 오차가 쌓인다
 * (protocol.md 6.1절). */
#define INPUT_OFFSET_NS(n) ((n) * 1000000000ull / TICK_HZ)

/* Default settings: u16[12], win_score, input_policy. */
static const uint16_t SETTINGS_U16[12] = {800, 600, 10, 100, 20, 12, 10, 6, 3, 14, 8, 30};

static uint32_t rng_next(bot *b)
{
    uint32_t x = b->rng;
    x ^= x << 13;
    x ^= x >> 17;
    x ^= x << 5;
    b->rng = x;
    return x;
}

static int16_t roll_aim(bot *b)
{
    return (int16_t)((int)(rng_next(b) % (2 * AIM_SPREAD + 1)) - AIM_SPREAD);
}

static void send_join(bot *guest, const bot *host)
{
    bot_send_frame(guest, P_JOIN_BY_CODE, (const uint8_t *)host->code, P_CODE_LEN);
    g.st.joins_sent++;
}

/* 로비에 섰다: 방장은 방을 만들고, 짝은 방장의 코드가 있으면 바로 들어간다. */
static void become_ready(bot *b)
{
    b->state = B_READY;
    if (b->idx % 2 == 0) {
        uint8_t p[P_CREATE_FIXED + PONG_SETTINGS_LEN];
        put_u16(p, P_GAME_PONG);
        p[2] = 1; /* 비공개 */
        p[3] = g.cfg.mode == MODE_UDP ? P_TRANSPORT_UDP : P_TRANSPORT_TCP;
        p[4] = PONG_SETTINGS_LEN;
        uint8_t *s = p + P_CREATE_FIXED;
        for (int i = 0; i < 12; i++)
            put_u16(s + 2 * i, SETTINGS_U16[i]);
        s[24] = g.cfg.win_score;
        s[25] = g.cfg.input_policy;
        bot_send_frame(b, P_CREATE_ROOM, p, sizeof p);
    } else if (g.bots[b->idx - 1].has_code) {
        send_join(b, &g.bots[b->idx - 1]);
    }
}

static void start_bind(bot *b, uint64_t now)
{
    if (bot_open_udp(b) != 0) {
        bot_fail(b, F_UDP_BIND);
        return;
    }
    b->state = B_BINDING;
    b->bind_start = now;
    b->bind_at = now + BIND_RETRY_NS;
    bot_send_udp(b, P_UDP_BIND, NULL, 0);
    timer_push(b->bind_at, b->idx, T_BIND);
}

static uint8_t choose_axis(const bot *b)
{
    int target = (int)b->ball_y + b->aim;
    if (target + 6 < (int)b->my_y)
        return 1; /* 위(y가 작아지는 쪽) */
    if (target > (int)b->my_y + 6)
        return 2;
    return 0;
}

/* 서버 move_paddle과 같은 규칙(6.1절): 속도만큼 움직이고 경기장 안으로 자른다. 기본 규칙 값을 쓴다. */
static int32_t ideal_step(int32_t y, uint8_t axis)
{
    if (axis == 1)
        y -= SETTINGS_U16[5];
    else if (axis == 2)
        y += SETTINGS_U16[5];
    int32_t half = SETTINGS_U16[3] / 2;
    return y < half ? half : y > SETTINGS_U16[1] - half ? SETTINGS_U16[1] - half : y;
}

/* 패들 위치 오차: 직전 STATE(진행 prev_tick, 실제 위치 b->my_y, 확인 번호 prev_ack)부터 이번
 * 진행까지, 진행마다 그다음 입력을 하나씩(prev_ack + 1, + 2, ...) 적용한 위치와 실제 위치 y의 차이.
 * 기준을 STATE마다 실제 확인 번호에 다시 맞추므로 큐 때문에 늦기만 한 것(순서대로 1진행 1개)은
 * 오차가 아니다: 그 대가는 응답 시간에 있다. 남는 것은 반복 · 멈춤 · 두 번 처리 · 버림으로 생긴
 * 이동 차이다. 아직 보내지 않은 번호, 그리고 확인 번호가 링(SEQ_RING) 밖으로 밀릴 만큼 멈춘 경우
 * (예: 정책 2가 입력을 계속 늦은 것으로 버림)에는 가장 최근에 보낸 입력의 방향을 기준으로 쓴다:
 * 그때 사용자가 원하는 방향이다. 멈춘 경우는 STATE 수를 따로 센다.
 * 첫 확인 번호가 오기 전(prev_ack 0)에는 비교하지 않는다. */
static void paddle_error(bot *b, int64_t prev_tick, int64_t tick, uint32_t prev_ack, uint16_t y)
{
    if (!g.measuring || prev_ack == 0 || b->seq == 0)
        return;
    int32_t ideal = b->my_y;
    int stale = 0;
    for (int64_t t = prev_tick + 1; t <= tick; t++) {
        uint64_t k = (uint64_t)prev_ack + (uint64_t)(t - prev_tick);
        if (k > b->seq || b->seq - k >= SEQ_RING) {
            stale |= k <= b->seq;
            k = b->seq;
        }
        ideal = ideal_step(ideal, b->axis[k % SEQ_RING]);
    }
    uint64_t err = (uint64_t)(y > ideal ? y - ideal : ideal - y);
    g.st.paddle_err_ticks += (uint64_t)(tick - prev_tick);
    g.st.paddle_err_states++;
    g.st.paddle_err_stale_ack += (uint64_t)stale;
    g.st.paddle_err_nonzero += err != 0;
    g.st.paddle_err_sum_px += err;
    if (err > g.st.paddle_err_max_px)
        g.st.paddle_err_max_px = err;
}

/* 정책 4 송신 간격(protocol.md 6.1절): 마지막 피드백이 정한 배수(pace, 100 = 1배)를 쓴다. 피드백이 2초 넘게
 * 없으면 1배. 예측 시계 동기화가 아닌 단순 제어다. 연속 유리수 마감 시각으로 33ms 반올림 오차가 없다. */
static void advance_input(bot *b, uint64_t now)
{
    unsigned factor = 100;
    if (b->input_policy == 4 && b->feedback_valid && now - b->feedback_at <= 2000000000ull)
        factor = b->pace;
    uint64_t numerator = 1000000000ull * factor + b->input_remainder;
    b->input_at += numerator / (TICK_HZ * 100);
    b->input_remainder = (uint32_t)(numerator % (TICK_HZ * 100));
}

/* 정책 4 배수: 이번 피드백 구간에 빈 진행(반복)이 있었으면 0.97배로 빨리 보내 큐를 채우고, 없고 구간 평균
 * 큐 길이가 0.5를 넘으면 1.03배로 늦게 보내 큐를 줄인다. 굶지 않을 만큼만 남긴다. 한 구간(15진행)에
 * 움직이는 양이 입력 반 개 정도라, 0.9 · 1.1배(1.5개)처럼 목표를 넘어 채우기와 비우기를 오가지 않는다. */
static uint8_t adaptive_pace(uint32_t repeated_delta, uint8_t window_ticks, uint16_t window_sum)
{
    if (repeated_delta > 0)
        return 97;
    if (window_ticks > 0 && 2u * window_sum > window_ticks)
        return 103;
    return 100;
}

static void on_feedback(bot *b, const uint8_t *p, uint64_t now)
{
    if (b->state != B_PLAYING)
        return;
    uint32_t tick = get_u32(p + 1);
    if (b->feedback_valid && tick <= b->feedback_tick)
        return;
    uint64_t *totals[] = {&g.st.applied_total, &g.st.repeated_total, &g.st.extra_total,
                         &g.st.late_dropped_total, &g.st.overflow_dropped_total,
                         &g.st.stopped_total};
    static const uint8_t at[] = {10, 14, 18, 22, 26, PONG_FB_STOPPED_AT};
    int interval = b->feedback_valid && b->feedback_measuring && g.measuring;
    /* 계수는 경기마다 0부터라 첫 피드백도 직전 값(0)과의 차이가 이번 구간 값이다 */
    b->pace = adaptive_pace(get_u32(p + 14) - b->feedback_total[1], p[PONG_FB_WINDOW_TICKS_AT],
                            get_u16(p + PONG_FB_WINDOW_SUM_AT));
    for (unsigned i = 0; i < 6; i++) {
        uint32_t value = get_u32(p + at[i]);
        if (interval)
            *totals[i] += (uint32_t)(value - b->feedback_total[i]);
        b->feedback_total[i] = value;
    }
    if (g.measuring) {
        g.st.feedback_samples++;
        g.st.feedback_intervals += interval;
        g.st.queue_depth_sum += p[5];
        if (p[5] > g.st.queue_depth_max)
            g.st.queue_depth_max = p[5];
        g.st.queue_window_ticks += p[PONG_FB_WINDOW_TICKS_AT];
        g.st.queue_window_sum += get_u16(p + PONG_FB_WINDOW_SUM_AT);
        if (p[PONG_FB_WINDOW_MAX_AT] > g.st.queue_window_max)
            g.st.queue_window_max = p[PONG_FB_WINDOW_MAX_AT];
    }
    b->queue_depth = p[5];
    b->feedback_tick = tick;
    b->feedback_received_seq = get_u32(p + 6);
    b->feedback_at = now;
    b->feedback_valid = 1;
    b->feedback_measuring = (uint8_t)g.measuring;
}

/* 예정 시각이 지난 입력을 모두 보낸다. 도구가 밀려 여러 개가 밀렸으면 몰아 보내 개수를
 * 맞추고, 밀린 정도는 send_lag로 남겨 도구가 병목인지 보인다. */
static void send_inputs(bot *b, uint64_t now)
{
    while (b->state == B_PLAYING && b->input_at != 0 && b->input_at <= now) {
        uint64_t sched = b->input_at;
        uint8_t axis = choose_axis(b);
        uint32_t seq = ++b->seq;
        b->sent_ns[seq % SEQ_RING] = now;
        b->axis[seq % SEQ_RING] = axis;
        if (g.cfg.mode == MODE_UDP) {
            /* 묶음: 방금 입력과 그 앞 최대 3개, 오래된 것부터 (6.1절) */
            /* 겹쳐 보내는 개수는 --redundancy로 줄일 수 있다(실험용). 기본은 명세의 4개 */
            uint32_t keep = g.cfg.redundancy ? g.cfg.redundancy : PONG_BUNDLE_MAX;
            uint32_t first = seq > keep - 1 ? seq - (keep - 1) : 1;
            uint8_t p[1 + 5 * PONG_BUNDLE_MAX];
            uint8_t n = (uint8_t)(seq - first + 1);
            p[0] = n;
            for (uint8_t i = 0; i < n; i++) {
                put_u32(p + 1 + 5 * i, first + i);
                p[5 + 5 * i] = b->axis[(first + i) % SEQ_RING];
            }
            bot_send_udp(b, P_GAME_IN, p, (uint16_t)(1 + 5 * n));
        } else {
            uint8_t p[5];
            put_u32(p, seq);
            p[4] = axis;
            bot_send_frame(b, P_GAME_IN, p, sizeof p);
        }
        hist_add(&g.st.send_lag_all, now - sched);
        g.st.inputs_late_tick_all += now - sched >= INPUT_OFFSET_NS(1);
        if (g.measuring) {
            g.st.inputs_sent++;
            g.st.inputs_sent_udp += g.cfg.mode == MODE_UDP;
            hist_add(&g.st.send_lag, now - sched);
        }
        advance_input(b, now);
    }
    if (b->state == B_PLAYING)
        timer_push(b->input_at, b->idx, T_INPUT);
}

/* 누적 확인 응답 시간: 확인 번호가 last_reflected에서 reflected로 늘면 그 사이 번호(last_reflected + 1
 * 부터 reflected까지)는 모두 이 STATE에서 결과(반영 또는 폐기)가 처음 보인 입력이다. 번호마다 보낸
 * 때부터 지금까지를 표본으로 넣는다. 한 진행에 둘을 쓴 입력, 버린 입력, 잃은 STATE의 입력도 표본이 되어
 * 정책끼리 같은 규칙으로 고른 표본이 된다. 링(SEQ_RING) 밖으로 밀린 번호는 보낸 시각이 없어 세기만 한다. */
static void cum_latency(bot *b, uint32_t reflected, uint64_t now)
{
    for (uint32_t s = b->last_reflected + 1; s <= reflected; s++) {
        if (b->seq - s >= SEQ_RING) {
            g.st.latency_cum_untracked++;
            continue;
        }
        uint64_t ns = now - b->sent_ns[s % SEQ_RING];
        double ms = (double)ns / 1e6;
        hist_add(&g.st.lat_cum, ns);
        b->cum_n++;
        b->cum_sum_ms += ms;
        b->cum_sumsq_ms2 += ms * ms;
        if (ns > b->cum_max_ns)
            b->cum_max_ns = ns;
    }
}

static void on_state(bot *b, const uint8_t *p, int via_udp, uint64_t now)
{
    if (b->state != B_PLAYING)
        return; /* 경기가 끝난 뒤 늦게 온 UDP 상태 */
    int m = g.measuring;
    g.st.states_rx += (uint64_t)m;
    g.st.states_rx_udp += (uint64_t)(m && via_udp);
    int64_t tick = get_u32(p + 1);
    uint32_t reflected = get_u32(p + 5);
    /* 7장: 이미 받은 것보다 tick이 작거나 같은 STATE는 버린다. 이번 경기에 아직 보내지 않은
     * 번호를 담은 STATE는 앞 경기에서 늦게 온 UDP 데이터그램이라 같이 버린다(seq는 경기마다 1부터). */
    if (tick <= b->last_tick || reflected > b->seq) {
        g.st.states_reordered += (uint64_t)m;
        return;
    }
    if (m) {
        g.st.states_ok++;
        g.st.ticks_skipped += (uint64_t)(tick - b->last_tick - 1);
        if (b->last_state != 0)
            hist_add(&g.st.interval, now - b->last_state);
        hist_add(&g.st.tick_late, (uint64_t)get_u32(p + PONG_STATE_LATE_AT) * 1000u);
    }
    paddle_error(b, b->last_tick, tick, b->last_reflected, get_u16(p + (b->slot ? 15 : 13)));
    b->last_tick = tick;
    b->last_state = now;
    /* 정확한 번호 표본(lat): STATE가 명시한 번호 하나만. 건너뛴 번호는 표본이 없다(한 진행에 둘 쓰기 ·
     * 버림 · 잃은 STATE). 서버 대기(input_wait)가 이 번호의 것이라 분해는 이 표본으로 한다.
     * 건너뛴 번호까지 넣은 표본은 cum_latency(lat_cum)이고, 정책 비교의 주 지표다. */
    if (reflected > b->last_reflected) {
        if (m) {
            g.st.ack_sequence_skips += reflected - b->last_reflected - 1;
            g.st.ack_observations++;
            cum_latency(b, reflected, now);
            if (b->seq - reflected < SEQ_RING) {
                uint64_t lat_ns = now - b->sent_ns[reflected % SEQ_RING];
                hist_add(&g.st.lat, lat_ns);
                /* 같은 표본의 서버 안 몫: 응답 시간 − 이 값 = 서버 밖(네트워크 + 도구) */
                uint64_t wait_ns = (uint64_t)get_u32(p + PONG_STATE_WAIT_AT) * 1000u;
                hist_add(&g.st.input_wait, wait_ns);
                hist_add(&g.st.outside, lat_ns > wait_ns ? lat_ns - wait_ns : 0);
                /* 대기 나누기: 도착 뒤 놓친 진행 수 x 진행 간격이 큐 대기,
                 * 나머지(다음 진행 경계까지 + 그 진행의 늦음)가 진행 맞춤 대기 */
                uint64_t late_ns = (uint64_t)get_u32(p + PONG_STATE_LATE_AT) * 1000u;
                uint64_t queue_ticks = wait_ns > late_ns ? (wait_ns - late_ns) * TICK_HZ / 1000000000u : 0;
                uint64_t queue_ns = queue_ticks * 1000000000u / TICK_HZ;
                hist_add(&g.st.input_queue, queue_ns);
                hist_add(&g.st.input_align, wait_ns - queue_ns);
            } else
                g.st.latency_untracked++;
        }
        b->last_reflected = reflected;
    }
    /* 공이 내 쪽으로 오기 시작하면 노림 오차를 새로 뽑는다. 한 번 뽑은 오차를 경기 내내 쓰면
     * 오차가 패들 범위 안인 봇은 영영 놓치지 않아 득점 · 경기 끝 · 다시 하기가 일어나지 않는다. */
    uint16_t ball_x = get_u16(p + 9);
    uint8_t incoming = b->slot ? ball_x > b->ball_x : ball_x < b->ball_x;
    if (incoming && !b->incoming)
        b->aim = roll_aim(b);
    b->incoming = incoming;
    b->ball_x = ball_x;
    b->ball_y = get_u16(p + 11);
    b->my_y = get_u16(p + (b->slot ? 15 : 13));
}

static void begin_match(bot *b, uint32_t start_tick, uint64_t now)
{
    if (b->idx % 2 == 0)
        g.st.matches_started++;
    b->state = B_PLAYING;
    b->last_tick = (int64_t)start_tick - 1;
    b->last_state = 0;
    /* input_seq는 경기마다 1부터(6.1절, Unity 클라이언트와 같음). 이어서 늘리면 UDP 묶음의
     * "직전 3개"에 앞 경기 입력이 실려 새 경기 큐에 한꺼번에 4개가 들어가고, 입력이 3진행 늦게
     * 반영되는 상태로 굳는다. */
    b->seq = 0;
    b->last_reflected = 0;
    b->input_remainder = 0;
    b->feedback_valid = b->feedback_measuring = 0;
    b->feedback_at = 0;
    b->feedback_received_seq = 0;
    memset(b->feedback_total, 0, sizeof b->feedback_total);
    b->aim = roll_aim(b);
    b->ball_x = SETTINGS_U16[0] / 2; /* 시작 상태: 공은 가운데(6.1절) */
    b->incoming = 0;
    b->my_y = SETTINGS_U16[1] / 2; /* 시작 상태: 패들은 가운데(6.1절). 패들 위치 오차의 첫 기준 */
    /* 위상 흩기(--phase-spread): 첫 입력을 [0, 한 진행) 안에서 봇마다 다르게 미룬다. 미루지 않으면 모든
     * 봇의 입력이 진행 경계 뒤 (RTT mod 진행 간격)에 도착해 서버 대기가 RTT 한 값에 묶인다.
     * 6.1절의 "MATCH_START + n × 1000/30ms"에서 벗어나는 실험 제어라 기본은 끈다. */
    b->input_at = now;
    if (g.cfg.phase_spread)
        b->input_at += rng_next(b) % (1000000000u / TICK_HZ);
    send_inputs(b, now);
}

void bot_on_msg(bot *b, uint8_t type, const uint8_t *p, uint16_t len, int via_udp)
{
    uint64_t now = now_ns();
    switch (type) {
    case P_WELCOME:
        if (len < 9 || b->welcomed)
            break;
        b->welcomed = 1;
        g.st.conn_ok++;
        b->udp_token = get_u32(p + 4);
        b->ping_at = now;
        timer_push(now, b->idx, T_PING);
        if (g.cfg.mode == MODE_UDP)
            start_bind(b, now);
        else
            become_ready(b);
        return;
    case P_ROOM_JOINED: {
        /* 방의 transport가 모드와 다르면 서버가 명세를 어긴 것이다(방장이 고른 값이 고정된다). */
        const uint8_t *s = p + P_JOINED_FIXED;
        uint8_t want = g.cfg.mode == MODE_UDP ? P_TRANSPORT_UDP : P_TRANSPORT_TCP;
        if (len != P_JOINED_FIXED + PONG_SETTINGS_LEN ||
            p[P_JOINED_SETTINGS_LEN] != PONG_SETTINGS_LEN || p[P_JOINED_TRANSPORT] != want ||
            s[25] > 4)
            break;
        b->input_policy = s[25];
        b->slot = p[P_JOINED_SLOT];
        b->state = B_IN_ROOM;
        if (b->idx % 2 == 0) {
            memcpy(b->code, p + P_JOINED_CODE, P_CODE_LEN);
            b->has_code = 1;
            g.st.rooms_created++;
            if (b->idx + 1 < g.cfg.bots && g.bots[b->idx + 1].state == B_READY)
                send_join(&g.bots[b->idx + 1], b);
        }
        return;
    }
    case P_MATCH_START:
        if (len != 4)
            break;
        begin_match(b, get_u32(p), now);
        return;
    case P_MATCH_END:
        if (b->idx % 2 == 0)
            g.st.matches_ended++;
        b->state = B_IN_ROOM;
        b->input_at = 0;
        bot_send_frame(b, P_REMATCH, NULL, 0);
        g.st.rematch_sent++;
        return;
    case P_PONG:
        /* 보낸 길로 온 답만 표본이다(7장 UDP PING). 사라진 UDP PONG은 표본 없이 지나간다. */
        if (len == 8 && b->ping_sent != 0 && get_u32(p) == b->ping_val &&
            via_udp == b->ping_udp) {
            if (g.measuring) {
                g.st.pongs_rx++;
                g.st.pongs_rx_udp += (uint64_t)via_udp;
                hist_add(&g.st.rtt, now - b->ping_sent);
            }
            b->ping_sent = 0;
        }
        return;
    case P_ERROR: {
        uint16_t code = len >= 2 ? get_u16(p) : 0;
        g.st.errors_rx[code < 15 ? code : 15]++;
        if (code == P_ERR_SERVER_FULL)
            bot_fail(b, F_SERVER_FULL);
        else if (code == P_ERR_UDP_REQUIRED)
            bot_fail(b, F_UDP_REQUIRED); /* 묶기 전에 UDP 방에 들어가지 않으므로 오면 도구 잘못 */
        return;
    }
    case P_UDP_BOUND:
        if (via_udp && b->state == B_BINDING) {
            b->bind_at = 0;
            g.st.udp_bound++;
            become_ready(b);
        }
        return;
    case P_GAME_OUT:
        if (len == PONG_STATE_LEN && p[0] == PONG_STATE) {
            on_state(b, p, via_udp, now);
        } else if (len == PONG_FEEDBACK_LEN && p[0] == PONG_INPUT_FEEDBACK && !via_udp) {
            on_feedback(b, p, now);
        } else if (len == 4 && p[0] == PONG_GOAL) {
            g.st.goals += (b->idx % 2 == 0);
        }
        return;
    default:
        return; /* PLAYER_JOINED · PLAYER_LEFT · REMATCH_VOTED 등은 동작에 쓰지 않는다 */
    }
    bot_fail(b, F_PROTOCOL);
}

static void on_ping_timer(bot *b, uint64_t now)
{
    b->ping_val = (uint32_t)(now / 1000000u); /* 클라이언트 시계 ms 하위 32비트 */
    uint8_t p[4];
    put_u32(p, b->ping_val);
    b->ping_sent = now;
    /* 7장: UDP 방 안에서는 게임 데이터와 같은 길(UDP)로 잰다. 로비 · 묶기 전 · TCP 모드는 TCP. */
    b->ping_udp = g.cfg.mode == MODE_UDP && (b->state == B_IN_ROOM || b->state == B_PLAYING);
    g.st.pings_sent += (uint64_t)g.measuring;
    g.st.pings_sent_udp += (uint64_t)(g.measuring && b->ping_udp);
    if (b->ping_udp)
        bot_send_udp(b, P_PING, p, sizeof p);
    else
        bot_send_frame(b, P_PING, p, sizeof p);
    if (b->state != B_DEAD) {
        b->ping_at += PING_INTERVAL_NS;
        timer_push(b->ping_at, b->idx, T_PING);
    }
}

static void on_bind_timer(bot *b, uint64_t now)
{
    if (now - b->bind_start >= BIND_GIVEUP_NS) {
        /* 7장 1번: 2초 안에 묶이지 않으면 묶기 실패. UDP 방을 TCP로 바꿔 쓰지 않으므로 이 봇은
         * 경기할 수 없다: 실패로 세고 끝낸다. */
        bot_fail(b, F_UDP_BIND);
        return;
    }
    bot_send_udp(b, P_UDP_BIND, NULL, 0);
    b->bind_at += BIND_RETRY_NS;
    timer_push(b->bind_at, b->idx, T_BIND);
}

void bot_on_timer(bot *b, uint8_t kind, uint64_t when)
{
    uint64_t now = now_ns();
    if (kind == T_CONNECT && b->connect_at == when && b->state == B_IDLE)
        bot_connect(b);
    else if (kind == T_INPUT && b->input_at == when)
        send_inputs(b, now);
    else if (kind == T_PING && b->ping_at == when && b->state != B_DEAD)
        on_ping_timer(b, now);
    else if (kind == T_BIND && b->bind_at == when && b->state == B_BINDING)
        on_bind_timer(b, now);
}
