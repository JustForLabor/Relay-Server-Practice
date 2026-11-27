/* test_pong.c - Pong 입력 큐와 game_def 콜백 단위 테스트 (protocol.md 6.1절).
 *
 * 가짜 host가 send · broadcast · match_over를 부른 순서대로 기록한다. 시계(now_us · tick_late_us)는
 * 테스트가 직접 정하는 가짜 시계다. 네트워크 없이 입력 큐 규칙, 진행마다 보내는 STATE,
 * 득점 · 경기 끝 순서, 결정성, 지연 분해용 값(input_wait_us · tick_late_us · 큐 길이 구간)을 확인한다.
 * 규칙 값 · 한 번 진행 · 바이트 배치는 test_pong_rules.c가 맡는다. 실패가 있으면 1로 끝난다.
 */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include "../../server/src/games/pong.h"

static int g_checks, g_fails, g_tests;

#define CHECK(c)                                                                \
    do {                                                                        \
        g_checks++;                                                             \
        if (!(c)) {                                                             \
            g_fails++;                                                          \
            fprintf(stderr, "%s:%d: CHECK(%s) 실패\n", __FILE__, __LINE__, #c); \
        }                                                                       \
    } while (0)

#define CHECK_EQ(a, b)                                                          \
    do {                                                                        \
        long long va_ = (long long)(a), vb_ = (long long)(b);                   \
        g_checks++;                                                             \
        if (va_ != vb_) {                                                       \
            g_fails++;                                                          \
            fprintf(stderr, "%s:%d: %s == %s 실패 (%lld != %lld)\n", __FILE__, \
                    __LINE__, #a, #b, va_, vb_);                                \
        }                                                                       \
    } while (0)

/* ---- 가짜 host ---- */

enum { EV_SEND, EV_BROADCAST, EV_OVER };

typedef struct event {
    int kind, slot, mode; /* slot: send는 받는 사람, broadcast는 except_slot */
    size_t len;
    uint8_t data[PONG_INPUT_FEEDBACK_LEN];
} event;

#define MAX_EVENTS 4096

typedef struct fake {
    event ev[MAX_EVENTS];
    size_t n;
    int overflow, overs;
    uint64_t now_us;      /* 가짜 서버 시계: 테스트가 정한다 */
    uint32_t tick_late_us;
} fake;

static void record(fake *f, int kind, int slot, const uint8_t *data, size_t len, int mode)
{
    if (f->n == MAX_EVENTS || len > sizeof f->ev[0].data) {
        f->overflow = 1;
        return;
    }
    event *e = &f->ev[f->n++];
    e->kind = kind;
    e->slot = slot;
    e->mode = mode;
    e->len = len;
    if (len > 0)
        memcpy(e->data, data, len);
}

static void fake_send(void *ctx, int slot, const uint8_t *d, size_t len, enum game_send_mode m)
{
    record(ctx, EV_SEND, slot, d, len, (int)m);
}

static void fake_broadcast(void *ctx, int except, const uint8_t *d, size_t len,
                           enum game_send_mode m)
{
    record(ctx, EV_BROADCAST, except, d, len, (int)m);
}

static void fake_over(void *ctx)
{
    fake *f = ctx;
    f->overs++;
    record(f, EV_OVER, -1, NULL, 0, -1);
}

static uint64_t fake_now(void *ctx)
{
    return ((fake *)ctx)->now_us;
}

static uint32_t fake_late(void *ctx)
{
    return ((fake *)ctx)->tick_late_us;
}

/* 기록과 host를 함께 만든다. 기록 배열(4096개)이 커서 스택 대신 힙에 둔다. */
static fake *fake_new(game_host *h)
{
    fake *f = calloc(1, sizeof *f);
    if (f == NULL) {
        perror("calloc");
        exit(2);
    }
    h->ctx = f;
    h->send = fake_send;
    h->broadcast = fake_broadcast;
    h->match_over = fake_over;
    h->now_us = fake_now;
    h->tick_late_us = fake_late;
    return f;
}

static const uint8_t two_slots[GAME_MAX_SLOTS] = {1, 1};

static void *match_with(const game_host *h, const pong_settings *s)
{
    uint8_t buf[PONG_SETTINGS_LEN];
    pong_settings_write(s, buf);
    void *m = pong_game.match_create(h, two_slots, buf, sizeof buf);
    if (m == NULL) {
        fprintf(stderr, "match_create 실패\n");
        exit(2);
    }
    return m;
}

static int send_input(void *m, int slot, uint32_t seq, uint8_t axis)
{
    uint8_t b[PONG_INPUT_LEN] = {(uint8_t)(seq >> 24), (uint8_t)(seq >> 16),
                                 (uint8_t)(seq >> 8), (uint8_t)seq, axis};
    return pong_game.on_input(m, slot, b, sizeof b);
}

static uint32_t rd32(const uint8_t *p)
{
    return ((uint32_t)p[0] << 24) | ((uint32_t)p[1] << 16) | ((uint32_t)p[2] << 8) | p[3];
}

static unsigned rd16(const uint8_t *p)
{
    return ((unsigned)p[0] << 8) | p[1];
}

/* slot에게 간 가장 최근 STATE */
static const event *last_state(const fake *f, int slot)
{
    for (size_t i = f->n; i-- > 0;)
        if (f->ev[i].kind == EV_SEND && f->ev[i].slot == slot &&
            f->ev[i].data[0] == PONG_OUT_STATE)
            return &f->ev[i];
    return NULL;
}

/* ---- 입력 큐 ---- */

static void test_queue_rules(void)
{
    g_tests++;
    pong_input_queue q;
    pong_queue_init(&q);
    /* 아무 입력도 없으면 정지, 쓴 번호 0 */
    CHECK_EQ(pong_queue_take(&q, 0), PONG_AXIS_STOP);
    CHECK_EQ(q.last_used_seq, 0);

    /* 중복: 마지막으로 받은 번호보다 크지 않으면 버린다 */
    CHECK_EQ(pong_queue_push(&q, 5, PONG_AXIS_UP, 0), 1);
    CHECK_EQ(pong_queue_push(&q, 5, PONG_AXIS_DOWN, 0), 0);
    CHECK_EQ(pong_queue_push(&q, 3, PONG_AXIS_DOWN, 0), 0);
    CHECK_EQ(pong_queue_push(&q, 0, PONG_AXIS_DOWN, 0), 0);
    CHECK_EQ(q.count, 1);

    /* 넘침: 4개를 넘으면 가장 오래된 것을 버린다 (5를 버리고 6 7 8 9) */
    for (uint32_t seq = 6; seq <= 9; seq++)
        pong_queue_push(&q, seq, seq % 2 ? PONG_AXIS_UP : PONG_AXIS_DOWN, 0);
    CHECK_EQ(q.count, 4);

    /* 진행마다 하나씩 */
    CHECK_EQ(pong_queue_take(&q, 0), PONG_AXIS_DOWN);
    CHECK_EQ(q.last_used_seq, 6);
    CHECK_EQ(q.count, 3);
    CHECK_EQ(pong_queue_take(&q, 0), PONG_AXIS_UP);
    CHECK_EQ(q.last_used_seq, 7);
    pong_queue_take(&q, 0);
    CHECK_EQ(pong_queue_take(&q, 0), PONG_AXIS_UP);
    CHECK_EQ(q.last_used_seq, 9);

    /* 비면 직전 입력과 그 번호를 다시 쓴다 */
    CHECK_EQ(pong_queue_take(&q, 0), PONG_AXIS_UP);
    CHECK_EQ(q.last_used_seq, 9);
    CHECK_EQ(q.count, 0);
}

static void test_input_through_match(void)
{
    g_tests++;
    game_host h;
    fake *f = fake_new(&h);
    pong_settings s;
    pong_settings_default(&s);
    s.input_policy = PONG_POLICY_CATCHUP;
    void *m = match_with(&h, &s);

    /* 형식: 길이 5, axis 0 .. 2. 틀리면 음수(코어가 BAD_GAME_INPUT으로 끊는다) */
    CHECK(send_input(m, 0, 1, 3) < 0);
    CHECK(send_input(m, 0, 1, 255) < 0);
    uint8_t short_in[4] = {0, 0, 0, 1};
    CHECK(pong_game.on_input(m, 0, short_in, sizeof short_in) < 0);

    /* 거부된 입력은 번호를 남기지 않아 같은 번호 1을 다시 받을 수 있다 */
    CHECK_EQ(send_input(m, 0, 1, PONG_AXIS_UP), 0);
    CHECK_EQ(send_input(m, 0, 2, PONG_AXIS_UP), 0);
    CHECK_EQ(send_input(m, 0, 2, PONG_AXIS_DOWN), 0); /* 중복은 조용히 버린다 */

    /* 따라잡기: 큐에 1 · 2 두 개가 있으면 한 진행에 둘 다 쓴다(1은 패들 이동에만) */
    pong_game.on_tick(m, 0);
    const event *e0 = last_state(f, 0), *e1 = last_state(f, 1);
    CHECK(e0 != NULL && e1 != NULL);
    if (e0 != NULL && e1 != NULL) {
        CHECK_EQ(rd32(e0->data + 5), 2); /* slot 0은 입력 2까지 썼다 */
        CHECK_EQ(rd32(e1->data + 5), 0); /* slot 1은 입력이 없다 */
        CHECK_EQ(rd16(e0->data + 13), 300 - 24); /* 중복(아래)이 버려져 위로 두 번 */
    }
    pong_game.on_tick(m, 1);
    e0 = last_state(f, 0);
    if (e0 != NULL) {
        CHECK_EQ(rd32(e0->data + 5), 2); /* 큐가 비어 직전 입력(2, 위)을 다시 쓴다 */
        CHECK_EQ(rd16(e0->data + 13), 300 - 36);
    }

    /* 하나만 있으면 하나만 쓴다 */
    send_input(m, 0, 3, PONG_AXIS_UP);
    pong_game.on_tick(m, 2);
    e0 = last_state(f, 0);
    if (e0 != NULL) {
        CHECK_EQ(rd32(e0->data + 5), 3);
        CHECK_EQ(rd16(e0->data + 13), 300 - 48);
    }

    /* 넘침: 진행 사이에 3 .. 8 여섯 개가 오면 가장 오래된 3 · 4가 버려져 5 6 7 8이 남는다.
     * 따라잡기로 두 진행에 다 쓰고 큐가 빈다: 밀린 지연이 경기 끝까지 남지 않는다. */
    for (uint32_t seq = 3; seq <= 8; seq++)
        send_input(m, 1, seq, PONG_AXIS_DOWN);
    pong_game.on_tick(m, 3);
    e1 = last_state(f, 1);
    if (e1 != NULL)
        CHECK_EQ(rd32(e1->data + 5), 6);
    pong_game.on_tick(m, 4);
    e1 = last_state(f, 1);
    if (e1 != NULL)
        CHECK_EQ(rd32(e1->data + 5), 8);
    send_input(m, 1, 9, PONG_AXIS_DOWN);
    pong_game.on_tick(m, 5);
    e1 = last_state(f, 1);
    if (e1 != NULL)
        CHECK_EQ(rd32(e1->data + 5), 9); /* 새로 온 입력이 바로 다음 진행에 쓰인다 */
    CHECK(!f->overflow);
    pong_game.match_destroy(m);
    free(f);
}

/* 묶음 GAME_IN: u8 n + {u32 seq, u8 axis} n개. seqs · axes는 오래된 것부터. */
static int send_batch(void *m, int slot, size_t n, const uint32_t *seqs, const uint8_t *axes)
{
    uint8_t b[1 + PONG_INPUT_LEN * PONG_BATCH_MAX];
    b[0] = (uint8_t)n;
    for (size_t i = 0; i < n; i++) {
        uint8_t *it = b + 1 + i * PONG_INPUT_LEN;
        it[0] = (uint8_t)(seqs[i] >> 24);
        it[1] = (uint8_t)(seqs[i] >> 16);
        it[2] = (uint8_t)(seqs[i] >> 8);
        it[3] = (uint8_t)seqs[i];
        it[4] = axes[i];
    }
    return pong_game.on_input(m, slot, b, 1 + PONG_INPUT_LEN * n);
}

static void test_batch_input(void)
{
    g_tests++;
    game_host h;
    fake *f = fake_new(&h);
    pong_settings s;
    pong_settings_default(&s);
    s.input_policy = PONG_POLICY_CATCHUP;
    void *m = match_with(&h, &s);
    const uint8_t up4[4] = {PONG_AXIS_UP, PONG_AXIS_UP, PONG_AXIS_UP, PONG_AXIS_UP};

    /* 게임 상한은 묶음 n = 4의 21바이트 */
    CHECK_EQ(pong_game.max_input_len, 21);

    /* 길이 · n이 맞지 않으면 거부: 단일(5)과 1 + 5n(6, 11, 16, 21) 밖의 길이, n과 길이 불일치 */
    uint8_t raw[32] = {0};
    for (size_t len = 1; len <= 26; len++) {
        if (len == 5 || len == 6 || len == 11 || len == 16 || len == 21)
            continue;
        raw[0] = (uint8_t)((len - 1) / 5); /* 길이에 가장 가까운 n이어도 */
        CHECK(pong_game.on_input(m, 0, raw, len) < 0);
    }
    raw[0] = 2; /* 길이 6(n = 1 자리)에 n = 2 */
    CHECK(pong_game.on_input(m, 0, raw, 6) < 0);
    raw[0] = 1; /* 길이 11(n = 2 자리)에 n = 1 */
    CHECK(pong_game.on_input(m, 0, raw, 11) < 0);
    raw[0] = 0; /* n = 0 */
    CHECK(pong_game.on_input(m, 0, raw, 6) < 0);
    raw[0] = 5; /* n = 5는 상한 밖 */
    CHECK(pong_game.on_input(m, 0, raw, 26) < 0);

    /* 한 항목이라도 axis가 틀리면 묶음 전체를 거부하고 아무것도 넣지 않는다 */
    const uint32_t bad_seqs[2] = {1, 2};
    const uint8_t bad_axes[2] = {PONG_AXIS_UP, 3};
    CHECK(send_batch(m, 0, 2, bad_seqs, bad_axes) < 0);

    /* 1 2 3을 묶어 보낸 뒤, 겹치는 2 3 4가 오면 4만 새로 들어간다(중복 제거) */
    const uint32_t first[3] = {1, 2, 3};
    CHECK_EQ(send_batch(m, 0, 3, first, up4), 0);
    pong_game.on_tick(m, 0);
    const event *e0 = last_state(f, 0);
    CHECK(e0 != NULL);
    if (e0 != NULL) /* 거부된 묶음이 번호 1을 소비하지 않았다: 1 2 3 중 따라잡기로 1 · 2를 쓴다 */
        CHECK_EQ(rd32(e0->data + 5), 2);
    const uint32_t overlap[3] = {2, 3, 4};
    CHECK_EQ(send_batch(m, 0, 3, overlap, up4), 0);
    /* 큐는 3 4: 다음 진행에 둘 다 쓰고, 그 다음은 4를 다시 쓴다 */
    const uint32_t expect[2] = {4, 4};
    const int expect_y[2] = {300 - 48, 300 - 60};
    for (int t = 0; t < 2; t++) {
        pong_game.on_tick(m, (uint32_t)(t + 1));
        e0 = last_state(f, 0);
        if (e0 != NULL) {
            CHECK_EQ(rd32(e0->data + 5), expect[t]);
            /* 위 입력 4개(1–4)만 쓰였고 마지막 진행은 4를 다시 쓴다: 5번 위로 */
            CHECK_EQ(rd16(e0->data + 13), expect_y[t]);
        }
    }

    /* 묶음 n = 4 하나로 오래된 것부터 큐에 들어간다: 5 6 7 8 중 진행에 5 · 6이 먼저 쓰인다 */
    const uint32_t four[4] = {5, 6, 7, 8};
    const uint8_t mixed[4] = {PONG_AXIS_DOWN, PONG_AXIS_STOP, PONG_AXIS_UP, PONG_AXIS_DOWN};
    CHECK_EQ(send_batch(m, 1, 4, four, mixed), 0);
    pong_game.on_tick(m, 5);
    const event *e1 = last_state(f, 1);
    if (e1 != NULL) {
        CHECK_EQ(rd32(e1->data + 5), 6);
        CHECK_EQ(rd16(e1->data + 15), 300 + 12); /* 5(아래)로 한 번, 6(정지) */
    }

    /* 단일 형식과 묶음 형식을 섞어도 같은 번호 규칙: 이미 받은 8 이하는 버린다 */
    CHECK_EQ(send_input(m, 1, 8, PONG_AXIS_UP), 0);
    CHECK_EQ(send_input(m, 1, 9, PONG_AXIS_UP), 0);
    for (uint32_t t = 6; t < 10; t++)
        pong_game.on_tick(m, t);
    e1 = last_state(f, 1);
    if (e1 != NULL)
        CHECK_EQ(rd32(e1->data + 5), 9);
    CHECK(!f->overflow);
    pong_game.match_destroy(m);
    free(f);
}

/* ---- 진행 ---- */

static void test_state_per_tick(void)
{
    g_tests++;
    game_host h;
    fake *f = fake_new(&h);
    pong_settings s;
    pong_settings_default(&s);
    void *m = match_with(&h, &s);
    for (uint32_t t = 0; t < 31; t++)
        pong_game.on_tick(m, t);
    CHECK_EQ(f->n, 68); /* 62 STATE + feedback at ticks 0, 15, 30 per player */
    size_t states = 0, feedback = 0;
    for (size_t i = 0; i < f->n; i++) {
        const event *e = &f->ev[i];
        CHECK_EQ(e->kind, EV_SEND);
        if (e->data[0] == PONG_OUT_INPUT_FEEDBACK) {
            CHECK_EQ(e->mode, GAME_SEND_RELIABLE);
            CHECK_EQ(e->len, PONG_INPUT_FEEDBACK_LEN);
            CHECK_EQ(rd32(e->data + 1), (feedback / 2) * 15);
            CHECK_EQ(e->data[5], 0);
            CHECK_EQ(rd32(e->data + 14), rd32(e->data + 1) + 1);
            feedback++;
        } else {
            CHECK_EQ(e->slot, (int)(states % 2));
            CHECK_EQ(e->mode, GAME_SEND_UNRELIABLE);
            CHECK_EQ(e->len, PONG_STATE_LEN);
            CHECK_EQ(e->data[0], PONG_OUT_STATE);
            CHECK_EQ(rd32(e->data + 1), states / 2);
            states++;
        }
    }
    CHECK_EQ(states, 62);
    CHECK_EQ(feedback, 6);
    pong_game.match_destroy(m);
    free(f);
}

static void test_win(void)
{
    g_tests++;
    game_host h;
    fake *f = fake_new(&h);
    pong_settings s;
    pong_settings_default(&s);
    s.win_score = 2;
    s.serve_wait_ticks = 0;
    void *m = match_with(&h, &s);
    /* slot 0 패들을 맨 위에 두면 slot 0 쪽 서브 두 번을 다 놓친다 */
    CHECK_EQ(send_input(m, 0, 1, PONG_AXIS_UP), 0);
    uint32_t t = 0;
    while (f->overs == 0 && t < 2000 && !f->overflow)
        pong_game.on_tick(m, t++);
    CHECK_EQ(f->overs, 1);
    CHECK(f->n >= 4);

    /* 마지막 진행의 기록: GOAL(slot 1, 0:2) → slot 0 · 1 STATE → 경기 끝 */
    size_t goals = 0, last_goal = 0;
    for (size_t i = 0; i < f->n; i++)
        if (f->ev[i].kind == EV_BROADCAST) {
            goals++;
            last_goal = i;
            CHECK_EQ(f->ev[i].mode, GAME_SEND_RELIABLE);
            CHECK_EQ(f->ev[i].slot, GAME_SLOT_NONE);
            CHECK_EQ(f->ev[i].len, 4);
        }
    CHECK_EQ(goals, 2);
    if (f->n >= 4) {
        CHECK_EQ(f->ev[last_goal + 1].data[0], PONG_OUT_STATE);
        const uint8_t *g = f->ev[last_goal].data;
        CHECK(g[0] == 0x02 && g[1] == 1 && g[2] == 0 && g[3] == 2);
        CHECK_EQ(f->ev[last_goal + 1].kind, EV_SEND);
        CHECK_EQ(f->ev[last_goal + 2].kind, EV_SEND);
        CHECK_EQ(f->ev[last_goal + 2].data[18], 2);
        CHECK_EQ(f->ev[f->n - 1].kind, EV_OVER);
    }

    /* 끝난 경기에 진행이 더 와도 아무것도 보내지 않고 다시 끝내지 않는다 */
    size_t n = f->n;
    pong_game.on_tick(m, t++);
    CHECK_EQ(f->n, n);
    CHECK_EQ(f->overs, 1);
    pong_game.match_destroy(m);
    free(f);
}

/* ---- 결정성 ---- */

/* 같은 씨앗이면 같은 입력 열(진행 사이 0 .. 2개 도착, 방향 무작위)을 만든다. */
static void run_seeded(fake *f, uint32_t seed)
{
    game_host h = {f, fake_send, fake_broadcast, fake_over, fake_now, fake_late};
    pong_settings s;
    pong_settings_default(&s);
    s.serve_wait_ticks = 3;
    s.win_score = 21;
    void *m = match_with(&h, &s);
    uint32_t x = seed, seq[2] = {0, 0};
    for (uint32_t t = 0; t < 1300 && f->overs == 0; t++) {
        for (int slot = 0; slot < 2; slot++) {
            x = x * 1103515245u + 12345u;
            unsigned n = (x >> 16) % 3;
            for (unsigned k = 0; k < n; k++) {
                x = x * 1103515245u + 12345u;
                send_input(m, slot, ++seq[slot], (uint8_t)((x >> 16) % 3));
            }
        }
        pong_game.on_tick(m, t);
    }
    pong_game.match_destroy(m);
}

static int same_event(const event *a, const event *b)
{
    return a->kind == b->kind && a->slot == b->slot && a->mode == b->mode && a->len == b->len
        && memcmp(a->data, b->data, a->len) == 0;
}

static void test_determinism(void)
{
    g_tests++;
    fake *a = calloc(1, sizeof *a), *b = calloc(1, sizeof *b);
    if (a == NULL || b == NULL) {
        perror("calloc");
        exit(2);
    }
    run_seeded(a, 7);
    run_seeded(b, 7);
    CHECK(!a->overflow && !b->overflow);
    CHECK(a->n > 100);
    CHECK_EQ(a->n, b->n);
    size_t diff = 0, goals = 0;
    for (size_t i = 0; i < a->n && i < b->n; i++) {
        diff += !same_event(&a->ev[i], &b->ev[i]);
        goals += a->ev[i].kind == EV_BROADCAST;
    }
    CHECK_EQ(diff, 0);
    CHECK(goals > 0); /* 득점 경로까지 지나갔는지 */
    free(a);
    free(b);
}

/* Policies change consumed movement, never ball cadence or acknowledgements. */
static const event *last_feedback(const fake *f, int slot)
{
    for (size_t i = f->n; i-- > 0;)
        if (f->ev[i].kind == EV_SEND && f->ev[i].slot == slot &&
            f->ev[i].data[0] == PONG_OUT_INPUT_FEEDBACK)
            return &f->ev[i];
    return NULL;
}

static void test_policies(void)
{
    g_tests++;
    for (uint8_t policy = 0; policy <= 4; policy++) {
        game_host h;
        fake *f = fake_new(&h);
        pong_settings s;
        pong_settings_default(&s);
        s.input_policy = policy;
        s.serve_wait_ticks = 1;
        void *m = match_with(&h, &s);
        for (uint32_t seq = 1; seq <= 5; seq++)
            send_input(m, 0, seq, PONG_AXIS_UP);
        send_input(m, 1, 1, PONG_AXIS_DOWN);
        pong_game.on_tick(m, 0);
        const event *a = last_state(f, 0), *b = last_state(f, 1);
        /* 큐 {2,3,4,5}(5개 중 1번은 넘쳐 버림). 따라잡기는 2개를 쓰고, 늦은 입력 버림은 1개만 남기려고
         * 2 · 3을 버린 뒤 4를 쓴다. 나머지는 2를 쓴다. */
        int deadline = policy == PONG_POLICY_DEADLINE;
        unsigned consumed = policy == PONG_POLICY_CATCHUP ? 2 : 1;
        unsigned acked = deadline ? 4 : 1 + consumed;
        CHECK(a && b);
        if (a && b) {
            CHECK_EQ(rd32(a->data + 5), acked);
            CHECK_EQ(rd32(b->data + 5), 1);
            CHECK_EQ(rd16(a->data + 13), 300 - 12 * consumed);
            CHECK_EQ(rd16(a->data + 15), 312);
            CHECK_EQ(a->data[19], PONG_PHASE_SERVE);
        }
        const event *fb = last_feedback(f, 0);
        CHECK(fb != NULL);
        if (fb) {
            CHECK_EQ(fb->data[5], deadline ? 1 : 4 - consumed);
            CHECK_EQ(rd32(fb->data + 6), 5);
            CHECK_EQ(rd32(fb->data + 10), consumed);
            CHECK_EQ(rd32(fb->data + 18), consumed - 1);
            CHECK_EQ(rd32(fb->data + 22), deadline ? 2 : 0);
            CHECK_EQ(rd32(fb->data + 26), 1);
        }
        pong_game.on_tick(m, 1);
        a = last_state(f, 0);
        if (a) {
            CHECK_EQ(a->data[19], PONG_PHASE_PLAY);
            CHECK_EQ(rd16(a->data + 9), 400 - 6);
        }
        for (uint32_t tick = 2; tick <= 15; tick++)
            pong_game.on_tick(m, tick);
        fb = last_feedback(f, 0);
        CHECK(fb != NULL);
        if (fb) {
            CHECK_EQ(rd32(fb->data + 10), deadline ? 2 : 4);
            CHECK_EQ(rd32(fb->data + 14),
                     policy == PONG_POLICY_BUDGET_BURST ? 0 :
                     policy == PONG_POLICY_CATCHUP ? 14 : deadline ? 14 : 12);
            /* 큐가 빈 진행: 예산 정책만 멈춤(stopped), 나머지는 반복(repeated) */
            uint32_t stopped = rd32(fb->data + 34);
            if (policy == PONG_POLICY_BUDGET_BURST)
                CHECK(stopped > 0);
            else
                CHECK_EQ(stopped, 0);
            /* 진행 0-15의 16번: applied - extra + repeated + stopped == 진행 수 */
            CHECK_EQ(rd32(fb->data + 10) - rd32(fb->data + 18) + rd32(fb->data + 14) + stopped, 16);
        }
        pong_game.match_destroy(m);
        f->n = 0;
        m = match_with(&h, &s);
        pong_game.on_tick(m, 0);
        fb = last_feedback(f, 0);
        CHECK(fb != NULL);
        if (fb) {
            CHECK_EQ(fb->data[5], 0);
            CHECK_EQ(rd32(fb->data + 6), 0);
            CHECK_EQ(rd32(fb->data + 10), 0);
            CHECK_EQ(rd32(fb->data + 18), 0);
            CHECK_EQ(rd32(fb->data + 22), 0);
            CHECK_EQ(rd32(fb->data + 26), 0);
            /* 빈 큐인 진행 0: 예산 정책만 멈춤 1번 */
            CHECK_EQ(rd32(fb->data + 34), policy == PONG_POLICY_BUDGET_BURST ? 1 : 0);
        }
        pong_game.match_destroy(m);
        free(f);
    }
}

/* 정책 2: 큐 길이로 늦은 입력을 가린다. 한 번 늦은 입력도 큐에 혼자면 쓰고(예전 번호 기준 규칙은
 * 이 뒤 입력을 모두 버리며 갇혔다), 진행 뒤 2개 넘게 남을 입력과 15진행 동안 남은 1개는 버린다. */
static void test_deadline_backlog(void)
{
    g_tests++;
    game_host h;
    fake *f = fake_new(&h);
    pong_settings s;
    pong_settings_default(&s);
    s.input_policy = PONG_POLICY_DEADLINE;
    void *m = match_with(&h, &s);
    send_input(m, 0, 10, PONG_AXIS_UP);
    pong_game.on_tick(m, 0);
    pong_game.on_tick(m, 1); /* 11이 이 진행 뒤에 온다: 1진행 늦음 */
    send_input(m, 0, 11, PONG_AXIS_DOWN);
    pong_game.on_tick(m, 2);
    CHECK_EQ(rd32(last_state(f, 0)->data + 5), 11); /* 늦었어도 혼자면 쓴다 */
    send_input(m, 0, 12, PONG_AXIS_DOWN);
    pong_game.on_tick(m, 3);
    CHECK_EQ(rd32(last_state(f, 0)->data + 5), 12); /* 그 뒤에도 계속 쓴다(갇히지 않음) */
    CHECK_EQ(send_input(m, 0, 12, PONG_AXIS_DOWN), 0); /* 재전송은 늦은 입력이 아니다 */

    /* 한꺼번에 3개: 진행 뒤 1개만 남기려고 가장 오래된 것을 버린다 */
    send_input(m, 0, 13, PONG_AXIS_DOWN);
    send_input(m, 0, 14, PONG_AXIS_UP);
    send_input(m, 0, 15, PONG_AXIS_STOP);
    pong_game.on_tick(m, 4);
    const event *st = last_state(f, 0);
    CHECK(st != NULL);
    if (st) {
        CHECK_EQ(rd32(st->data + 5), 14);
        /* 300 → 288(10 위) → 276(반복) → 288(11 아래) → 300(12 아래) → 288(14 위). 13(아래)은 버렸다 */
        CHECK_EQ(rd16(st->data + 13), 288);
    }

    /* 1개가 남은 상태(15 대기)에서 진행마다 1개씩 오면 계속 1개가 남는다: 15진행째에 하나 버린다 */
    uint32_t seq = 16;
    for (uint32_t t = 5; t < 5 + PONG_LATE_STANDING_TICKS - 2; t++) {
        send_input(m, 0, seq++, PONG_AXIS_STOP);
        pong_game.on_tick(m, t);
    }
    uint32_t before = rd32(last_state(f, 0)->data + 5);
    send_input(m, 0, seq++, PONG_AXIS_STOP);
    pong_game.on_tick(m, 5 + PONG_LATE_STANDING_TICKS - 2);
    CHECK_EQ(rd32(last_state(f, 0)->data + 5), before + 2); /* 하나 건너뛰고 최신을 썼다 */
    send_input(m, 0, seq++, PONG_AXIS_STOP);
    pong_game.on_tick(m, 5 + PONG_LATE_STANDING_TICKS - 1);
    CHECK_EQ(rd32(last_state(f, 0)->data + 5), seq - 1); /* 이제 남는 입력이 없다 */
    for (uint32_t t = 5 + PONG_LATE_STANDING_TICKS; t <= 30; t++)
        pong_game.on_tick(m, t);
    const event *fb = last_feedback(f, 0);
    CHECK(fb != NULL);
    if (fb) {
        CHECK_EQ(fb->data[5], 0);
        CHECK_EQ(rd32(fb->data + 22), 2); /* 13과 남아 있던 하나 */
        CHECK_EQ(rd32(fb->data + 26), 0);
        /* 진행 0-30의 31번: applied - extra + repeated + stopped == 진행 수 */
        CHECK_EQ(rd32(fb->data + 10) - rd32(fb->data + 18) + rd32(fb->data + 14) + rd32(fb->data + 34), 31);
    }
    pong_game.match_destroy(m);

    /* UDP 묶음이 한꺼번에 4개 오면 오래된 2개를 버리고 진행 뒤 1개만 남긴다 */
    f->n = 0;
    m = match_with(&h, &s);
    CHECK_EQ(send_input(m, 0, 9, PONG_AXIS_STOP), 0);
    pong_game.on_tick(m, 0);
    const uint32_t seqs[4] = {10, 11, 12, 13};
    const uint8_t axes[4] = {PONG_AXIS_DOWN, PONG_AXIS_DOWN, PONG_AXIS_UP, PONG_AXIS_DOWN};
    CHECK_EQ(send_batch(m, 0, 4, seqs, axes), 0);
    pong_game.on_tick(m, 1);
    st = last_state(f, 0);
    CHECK(st != NULL);
    if (st) {
        CHECK_EQ(rd32(st->data + 5), 12);
        CHECK_EQ(rd16(st->data + 13), 288); /* 버린 두 DOWN은 쓰지 않았다 */
    }
    pong_game.on_tick(m, 2);
    st = last_state(f, 0);
    if (st)
        CHECK_EQ(rd32(st->data + 5), 13);
    pong_game.match_destroy(m);
    free(f);
}

static void test_budget_cap_and_match_reset(void)
{
    g_tests++;
    game_host h;
    fake *f = fake_new(&h);
    pong_settings s;
    pong_settings_default(&s);
    s.input_policy = PONG_POLICY_BUDGET_BURST;
    s.field_h = 4000;
    void *m = match_with(&h, &s);
    for (uint32_t t = 0; t < 10; t++)
        pong_game.on_tick(m, t);
    for (uint32_t seq = 1; seq <= 4; seq++)
        send_input(m, 0, seq, PONG_AXIS_UP);
    pong_game.on_tick(m, 10);
    CHECK_EQ(rd16(last_state(f, 0)->data + 13), 2000 - 48);
    for (uint32_t seq = 5; seq <= 8; seq++)
        send_input(m, 0, seq, PONG_AXIS_UP);
    pong_game.on_tick(m, 11);
    CHECK_EQ(rd32(last_state(f, 0)->data + 5), 5);
    CHECK_EQ(rd16(last_state(f, 0)->data + 13), 2000 - 60);
    for (uint32_t t = 12; t <= 15; t++)
        pong_game.on_tick(m, t);
    CHECK_EQ(rd16(last_state(f, 0)->data + 13), 2000 - 96);
    const event *fb = last_feedback(f, 0);
    CHECK(fb != NULL);
    if (fb) {
        CHECK_EQ(rd32(fb->data + 10), 8);
        CHECK_EQ(rd32(fb->data + 14), 0);
        CHECK_EQ(rd32(fb->data + 18), 3);
        /* 빈 진행 0-9와 15에서 멈춘다: 8 - 3 + 0 + 11 == 16 */
        CHECK_EQ(rd32(fb->data + 34), 11);
    }
    pong_game.match_destroy(m);
    f->n = 0;
    m = match_with(&h, &s);
    for (uint32_t seq = 1; seq <= 4; seq++)
        send_input(m, 0, seq, PONG_AXIS_UP);
    pong_game.on_tick(m, 0);
    CHECK_EQ(rd32(last_state(f, 0)->data + 5), 1);
    fb = last_feedback(f, 0);
    CHECK(fb != NULL);
    if (fb) {
        CHECK_EQ(rd32(fb->data + 10), 1);
        CHECK_EQ(rd32(fb->data + 18), 0);
        CHECK_EQ(rd32(fb->data + 22), 0);
        CHECK_EQ(rd32(fb->data + 26), 0);
        CHECK_EQ(rd32(fb->data + 34), 0);
    }
    pong_game.match_destroy(m);
    free(f);
}

/* ---- 지연 분해용 값 (protocol.md 6.1절) ---- */

/* STATE: input_wait_us = 소비한 진행의 시각 − 그 입력이 도착한 시각. tick_late_us는 host 값 그대로. */
static void test_input_wait_fifo(void)
{
    g_tests++;
    game_host h;
    fake *f = fake_new(&h);
    pong_settings s;
    pong_settings_default(&s);
    void *m = match_with(&h, &s);

    f->now_us = 1000;
    send_input(m, 0, 1, PONG_AXIS_UP);
    f->now_us = 1500;
    send_input(m, 0, 2, PONG_AXIS_UP);
    f->now_us = 11000;
    f->tick_late_us = 250;
    pong_game.on_tick(m, 0);
    const event *e0 = last_state(f, 0), *e1 = last_state(f, 1);
    CHECK(e0 != NULL && e1 != NULL);
    if (e0 != NULL && e1 != NULL) {
        CHECK_EQ(e0->len, 28);
        CHECK_EQ(rd32(e0->data + 5), 1);
        CHECK_EQ(rd32(e0->data + 20), 10000); /* 11000 − 1000 */
        CHECK_EQ(rd32(e0->data + 24), 250);
        CHECK_EQ(rd32(e1->data + 5), 0); /* 확인 번호가 없으면 대기도 0 */
        CHECK_EQ(rd32(e1->data + 20), 0);
        CHECK_EQ(rd32(e1->data + 24), 250); /* 진행 지연은 두 사람이 같다 */
    }

    /* 2는 1500에 와서 큐에서 앞 입력과 다음 진행을 기다렸다 */
    f->now_us = 44000;
    f->tick_late_us = 0;
    pong_game.on_tick(m, 1);
    e0 = last_state(f, 0);
    if (e0 != NULL) {
        CHECK_EQ(rd32(e0->data + 5), 2);
        CHECK_EQ(rd32(e0->data + 20), 42500);
        CHECK_EQ(rd32(e0->data + 24), 0);
    }

    /* 큐가 비어 같은 번호를 다시 실으면 같은 대기 값을 다시 싣는다 */
    f->now_us = 77000;
    f->tick_late_us = 7;
    pong_game.on_tick(m, 2);
    e0 = last_state(f, 0);
    if (e0 != NULL) {
        CHECK_EQ(rd32(e0->data + 5), 2);
        CHECK_EQ(rd32(e0->data + 20), 42500);
        CHECK_EQ(rd32(e0->data + 24), 7);
    }
    CHECK(!f->overflow);
    pong_game.match_destroy(m);

    /* 다시 하기(새 경기)는 대기 값도 0부터 */
    f->n = 0;
    m = match_with(&h, &s);
    pong_game.on_tick(m, 0);
    e0 = last_state(f, 0);
    if (e0 != NULL) {
        CHECK_EQ(rd32(e0->data + 5), 0);
        CHECK_EQ(rd32(e0->data + 20), 0);
    }
    pong_game.match_destroy(m);
    free(f);
}

/* 한 진행에 여러 개를 쓰는 정책: 확인 번호(마지막으로 쓴 입력)의 도착 시각으로 잰다. */
static void test_input_wait_multi_consume(void)
{
    g_tests++;
    game_host h;
    fake *f = fake_new(&h);
    pong_settings s;
    pong_settings_default(&s);
    s.input_policy = PONG_POLICY_CATCHUP;
    void *m = match_with(&h, &s);

    f->now_us = 100;
    send_input(m, 0, 1, PONG_AXIS_UP);
    f->now_us = 200;
    send_input(m, 0, 2, PONG_AXIS_UP);
    f->now_us = 300;
    send_input(m, 0, 3, PONG_AXIS_UP);
    f->now_us = 1000;
    pong_game.on_tick(m, 0); /* 1 · 2를 쓴다 */
    const event *e0 = last_state(f, 0);
    if (e0 != NULL) {
        CHECK_EQ(rd32(e0->data + 5), 2);
        CHECK_EQ(rd32(e0->data + 20), 800); /* 2의 도착 200 기준 */
    }
    f->now_us = 2000;
    pong_game.on_tick(m, 1); /* 3 하나 */
    e0 = last_state(f, 0);
    if (e0 != NULL) {
        CHECK_EQ(rd32(e0->data + 5), 3);
        CHECK_EQ(rd32(e0->data + 20), 1700);
    }

    /* 묶음 하나로 온 입력들은 같은 도착 시각이다 */
    const uint32_t seqs[2] = {4, 5};
    const uint8_t axes[2] = {PONG_AXIS_DOWN, PONG_AXIS_DOWN};
    f->now_us = 2500;
    send_batch(m, 0, 2, seqs, axes);
    f->now_us = 3000;
    pong_game.on_tick(m, 2);
    e0 = last_state(f, 0);
    if (e0 != NULL) {
        CHECK_EQ(rd32(e0->data + 5), 5);
        CHECK_EQ(rd32(e0->data + 20), 500);
    }

    /* 4,294초를 넘게 기다리면 u32 최댓값에서 멈춘다 */
    send_input(m, 0, 6, PONG_AXIS_UP);
    f->now_us = 3000 + UINT64_C(5000000000);
    pong_game.on_tick(m, 3);
    e0 = last_state(f, 0);
    if (e0 != NULL) {
        CHECK_EQ(rd32(e0->data + 5), 6);
        CHECK_EQ(rd32(e0->data + 20), UINT32_MAX);
    }
    CHECK(!f->overflow);
    pong_game.match_destroy(m);
    free(f);
}

/* 피드백의 큐 길이 구간: 직전 피드백 다음 진행부터 이번 진행까지, 첫 피드백은 경기 시작부터. */
static void test_feedback_queue_window(void)
{
    g_tests++;
    game_host h;
    fake *f = fake_new(&h);
    pong_settings s;
    pong_settings_default(&s);
    void *m = match_with(&h, &s);

    for (uint32_t seq = 1; seq <= 3; seq++)
        send_input(m, 0, seq, PONG_AXIS_UP);
    pong_game.on_tick(m, 0); /* 소비 후 2 */
    const event *fb = last_feedback(f, 0);
    CHECK(fb != NULL);
    if (fb) {
        CHECK_EQ(fb->len, 38);
        CHECK_EQ(fb->data[5], 2);
        CHECK_EQ(fb->data[30], 1); /* 경기 시작부터 이 진행까지 1번 */
        CHECK_EQ(rd16(fb->data + 31), 2);
        CHECK_EQ(fb->data[33], 2);
    }
    fb = last_feedback(f, 1);
    if (fb) {
        CHECK_EQ(fb->data[30], 1);
        CHECK_EQ(rd16(fb->data + 31), 0);
        CHECK_EQ(fb->data[33], 0);
    }

    /* 진행 1–15: 1 0 0 0, 진행 5 앞에 넷이 와서 3 2 1 0 … → 합 1+3+2+1 = 7, 최댓값 3 */
    for (uint32_t t = 1; t <= 15; t++) {
        if (t == 5)
            for (uint32_t seq = 4; seq <= 7; seq++)
                send_input(m, 0, seq, PONG_AXIS_DOWN);
        pong_game.on_tick(m, t);
    }
    fb = last_feedback(f, 0);
    if (fb) {
        CHECK_EQ(rd32(fb->data + 1), 15);
        CHECK_EQ(fb->data[5], 0);
        CHECK_EQ(fb->data[30], 15);
        CHECK_EQ(rd16(fb->data + 31), 7);
        CHECK_EQ(fb->data[33], 3);
    }

    /* 피드백마다 구간을 비운다: 입력 없는 다음 15진행은 합 0, 최댓값 0 */
    for (uint32_t t = 16; t <= 30; t++)
        pong_game.on_tick(m, t);
    fb = last_feedback(f, 0);
    if (fb) {
        CHECK_EQ(rd32(fb->data + 1), 30);
        CHECK_EQ(fb->data[30], 15);
        CHECK_EQ(rd16(fb->data + 31), 0);
        CHECK_EQ(fb->data[33], 0);
    }
    CHECK(!f->overflow);
    pong_game.match_destroy(m);
    free(f);

    /* 상한: 진행 수는 u8, 합은 u16에서 멈춘다 */
    pong_input_queue q;
    pong_queue_init(&q);
    for (uint32_t seq = 1; seq <= 4; seq++)
        pong_queue_push(&q, seq, PONG_AXIS_UP, 0);
    for (int i = 0; i < 20000; i++)
        pong_queue_window_add(&q);
    CHECK_EQ(q.window_ticks, 255);
    CHECK_EQ(q.window_depth_sum, 65535);
    CHECK_EQ(q.window_depth_max, 4);
}

int main(void)
{
    test_queue_rules();
    test_input_through_match();
    test_batch_input();
    test_state_per_tick();
    test_win();
    test_determinism();
    test_policies();
    test_deadline_backlog();
    test_budget_cap_and_match_reset();
    test_input_wait_fifo();
    test_input_wait_multi_consume();
    test_feedback_queue_window();
    printf("test_pong: 테스트 %d개, 검사 %d개, 실패 %d개\n", g_tests, g_checks, g_fails);
    return g_fails == 0 ? 0 : 1;
}
