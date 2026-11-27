/* scenarios_udp.c - 방 전송 방식 · UDP 시나리오 (j), (k), (n), (o), (p), (q), (r), (s)와 경기 도우미
 * (protocol.md 5.3절, 6.1절 지연 분해용 값, 7장). */
#include <poll.h>
#include <string.h>
#include <unistd.h>

#include "scenarios.h"
#include "wire.h"

#define GAME_PONG 1
#define INPUTS_PER_SEC 30
#define STATE_LEN 28
#define FEEDBACK_LEN 38
#define GOAL_LEN 4

int udp_pair(client *a, client *b, uint8_t transport, int bind_a, int bind_b,
             const uint8_t *settings, uint8_t settings_len)
{
    room_info ra, rb;
    msg m;
    if (client_connect(a, 0) != 0 || client_connect(b, 0) != 0)
        return 0;
    if ((bind_a && !client_udp_bind(a)) || (bind_b && !client_udp_bind(b)))
        return 0;
    send_create(a, GAME_PONG, ROOM_VISIBILITY_PRIVATE, transport, settings, settings_len);
    if (!client_expect_joined(a, &ra) || ra.slot != 0 || ra.transport != transport)
        return 0;
    client_send(b, MSG_JOIN_BY_CODE, ra.code, ROOM_CODE_LEN);
    if (!client_expect_joined(b, &rb) || rb.room_id != ra.room_id || rb.slot != 1 ||
        rb.transport != transport)
        return 0;
    if (!client_expect_u8(a, MSG_PLAYER_JOINED, 1))
        return 0;
    return client_wait_for(a, MSG_MATCH_START, &m, T_LONG) &&
           client_wait_for(b, MSG_MATCH_START, &m, T_LONG);
}

static void note(ulog *l, const msg *m, int via_udp)
{
    if (m->type != MSG_GAME_OUT) {
        l->bad_udp += via_udp;
        return;
    }
    if (m->len == STATE_LEN && m->p[0] == 0x01) {
        *(via_udp ? &l->udp_states : &l->tcp_states) += 1;
        uint32_t tick = wire_get_u32(m->p + 1), seq = wire_get_u32(m->p + 5);
        uint32_t wait = wire_get_u32(m->p + 20), late = wire_get_u32(m->p + 24);
        if (late > l->tick_late_max)
            l->tick_late_max = late;
        if (seq == 0 && wait != 0)
            l->wait_bad++;
        /* UDP는 순서가 바뀔 수 있어 7장대로 tick이 더 큰 STATE만 최신으로 본다. */
        if (!l->any_state || tick > l->last_tick) {
            if (l->any_state && seq < l->last_input_seq)
                l->seq_went_back++;
            if (seq > 0 && (!l->any_state || seq > l->last_input_seq)) {
                if (l->wait_samples == 0 || wait < l->wait_min)
                    l->wait_min = wait;
                if (wait > l->wait_max)
                    l->wait_max = wait;
                l->wait_samples++;
            }
            l->last_tick = tick;
            l->last_input_seq = seq;
            l->any_state = 1;
        }
    } else if (m->len == GOAL_LEN && m->p[0] == 0x02) {
        *(via_udp ? &l->udp_goals : &l->tcp_goals) += 1;
    } else if (m->len == FEEDBACK_LEN && m->p[0] == 0x03) {
        *(via_udp ? &l->udp_feedback : &l->tcp_feedback) += 1;
        l->applied_total = wire_get_u32(m->p + 10);
        /* 큐 길이 구간: 첫 피드백(tick 0)은 경기 시작부터 1진행, 그 뒤는 직전 피드백 다음부터 15진행.
         * 구간에는 이번 진행의 queue_depth가 들어 있고 큐 상한은 4다. */
        uint32_t tick = wire_get_u32(m->p + 1);
        unsigned depth = m->p[5], ticks = m->p[30], sum = wire_get_u16(m->p + 31), max = m->p[33];
        int ok = ticks == (tick == 0 ? 1u : 15u) && max >= depth && max <= 4 && sum >= depth &&
                 sum >= max && sum <= ticks * max;
        l->fb_bad += !ok;
        l->fb_full += ok && ticks == 15;
    }
}

/* 지금 와 있는 것을 모두 읽는다. TCP가 끊겼으면 0. */
static int drain(client *c, ulog *l, uint8_t stop_type)
{
    msg m;
    int r;
    while ((r = client_recv(c, &m, 0)) == 1) {
        if (m.type == MSG_GAME_OUT) {
            note(l, &m, 0);
        } else if (m.type == stop_type && !l->stopped) {
            l->stopped = 1;
            l->stop = m;
        }
    }
    if (r == -1)
        return 0;
    if (c->ufd != -1) {
        while ((r = udp_recv(c->ufd, &m, 0)) != 0) {
            if (r == 1)
                note(l, &m, 1);
            else
                l->bad_udp++;
        }
    }
    return 1;
}

int udp_pump(client *cs[], ulog logs[], int n, int duration_ms, uint8_t stop_type)
{
    memset(logs, 0, sizeof *logs * (size_t)n);
    uint64_t start = itest_now_ms();
    uint64_t end = start + (uint64_t)duration_ms;
    uint64_t sent = 0, next_send = start;
    for (;;) {
        uint64_t now = itest_now_ms();
        if (now >= end)
            return 1;
        int all = stop_type != 0;
        for (int i = 0; i < n; i++)
            all = all && logs[i].stopped;
        if (all)
            return 1;
        if (now >= next_send) {
            /* 6.1절: 진행 간격과 같은 1/30초마다, n번째 = 시작 + n × 1000/30ms */
            for (int i = 0; i < n; i++) {
                if (logs[i].stopped)
                    continue;
                if (cs[i]->input_udp)
                    send_pong_batch_udp(cs[i], 0);
                else
                    send_pong_input(cs[i], 0);
            }
            sent++;
            next_send = start + sent * 1000u / INPUTS_PER_SEC;
            continue;
        }
        struct pollfd pfd[16];
        int np = 0;
        for (int i = 0; i < n; i++) {
            pfd[np++] = (struct pollfd){.fd = cs[i]->fd, .events = POLLIN};
            if (cs[i]->ufd != -1)
                pfd[np++] = (struct pollfd){.fd = cs[i]->ufd, .events = POLLIN};
        }
        uint64_t wake = next_send < end ? next_send : end;
        poll(pfd, (nfds_t)np, (int)(wake - now));
        for (int i = 0; i < n; i++) {
            if (!drain(cs[i], &logs[i], stop_type))
                return 0;
        }
    }
}

/* 다른 type은 건너뛰고 type이 올 때까지 기다린다. */
static int wait_skipping(client *c, uint8_t type, msg *m)
{
    uint64_t deadline = itest_now_ms() + T_LONG;
    for (uint64_t now = itest_now_ms(); now < deadline; now = itest_now_ms()) {
        if (client_recv(c, m, (int)(deadline - now)) != 1)
            return 0;
        if (m->type == type)
            return 1;
    }
    return 0;
}

/* T_SHORT 동안 fd로 온 데이터그램 중 GAME_OUT이 아닌 것(UDP_BOUND 등)의 수. 하나도 없어야 할 때 쓴다. */
static int udp_non_game_out(int fd)
{
    int count = 0;
    msg m;
    int r;
    while ((r = udp_recv(fd, &m, T_SHORT)) != 0)
        count += r == -1 || m.type != MSG_GAME_OUT;
    return count;
}

/* 데이터그램이 하나라도 오면 1(이미 와 있던 것은 먼저 비운 뒤에 쓴다). */
static int udp_got_any(int fd, int timeout_ms)
{
    msg m;
    return udp_recv(fd, &m, timeout_ms) != 0;
}

static void udp_flush(int fd)
{
    msg m;
    while (udp_recv(fd, &m, 0) != 0) {
    }
}

void scenario_j_udp_bind(void)
{
    /* UDP 방, 둘 다 묶임: STATE는 UDP로만, GOAL(신뢰)은 TCP로만, MATCH_END도 TCP */
    client a, b;
    uint8_t s[26];
    fast_settings(s);
    REQUIRE(udp_pair(&a, &b, ROOM_TRANSPORT_UDP, 1, 1, s, sizeof s));
    client *cs[2] = {&a, &b};
    ulog L[2];
    REQUIRE(udp_pump(cs, L, 2, 10000, MSG_MATCH_END));
    for (int i = 0; i < 2; i++) {
        REQUIRE(L[i].stopped && L[i].stop.len == 1 && L[i].stop.p[0] == MATCH_END_BY_GAME);
        REQUIRE(L[i].udp_states >= 10 && L[i].tcp_states == 0);
        REQUIRE(L[i].tcp_goals == 1 && L[i].udp_goals == 0);
        /* 묶음 GAME_IN이 UDP로 들어가 진행에 쓰였다 */
        REQUIRE(L[i].last_input_seq >= 10 && L[i].seq_went_back == 0);
        REQUIRE(L[i].bad_udp == 0);
    }
    client_quit(&a);
    client_quit(&b);
}

/* 토큰 + 날 바이트 */
static void send_tok_bytes(int fd, uint32_t token, const uint8_t *bytes, size_t n)
{
    uint8_t d[700];
    wire_put_u32(d, token);
    memcpy(d + 4, bytes, n);
    udp_send_bytes(fd, d, 4 + n);
}

/* 규칙에 어긋난 데이터그램을 토큰 tok으로 fd에서 보낸다. 서버는 모두 조용히 버려야 한다. */
static void send_garbage(int fd, uint32_t tok)
{
    static const uint8_t big[600];
    static uint8_t over[FRAME_HEADER_LEN + 513];
    uint8_t g[64];
    memset(g, 0, sizeof g);
    udp_send_bytes(fd, "\x01\x18\x00", 3);                        /* 토큰도 다 안 됨 */
    udp_send_bytes(fd, g, 0);                                     /* 빈 데이터그램 */
    send_tok_bytes(fd, tok, (const uint8_t *)"\x01\x18\x00", 3);   /* 헤더가 모자람 */
    send_tok_bytes(fd, tok, (const uint8_t *)"\x02\x18\x00\x00", 4); /* 버전 2 */
    send_tok_bytes(fd, tok, (const uint8_t *)"\x01\x18\x00\x00\x01\x18\x00\x00", 8); /* 프레임 둘 */
    send_tok_bytes(fd, tok, (const uint8_t *)"\x01\x40\x00\x05\x00\x00\x00", 7); /* len 5, 3바이트 */
    send_tok_bytes(fd, tok, (const uint8_t *)"\x01\x00\x00\x00", 4); /* type 0 */
    send_tok_bytes(fd, tok, (const uint8_t *)"\x01\x89\x00\x00", 4); /* 서버 → 클라이언트 type */
    send_tok_bytes(fd, tok, (const uint8_t *)"\x01\x18\x00\x01\x00", 5); /* UDP_BIND 길이 1 */
    send_tok_bytes(fd, tok, (const uint8_t *)"\x01\x16\x00\x03\x00\x00\x07", 7); /* PING 길이 3 */
    send_tok_bytes(fd, tok, (const uint8_t *)"\x01\x40\x00\x00", 4); /* GAME_IN 길이 0 */
    udp_send_frame_tok(fd, tok, MSG_GAME_IN, g, 22); /* 게임 상한 21 초과 */
    over[0] = PROTO_VERSION; /* 프레임 상한 512 초과(len 513, 바이트도 그만큼) */
    over[1] = MSG_GAME_IN;
    wire_put_u16(over + 2, 513);
    send_tok_bytes(fd, tok, over, sizeof over);
    send_tok_bytes(fd, tok, big, sizeof big); /* 버전 0 */
    g[0] = 3; /* n = 3인데 길이 11(n = 2 자리) */
    udp_send_frame_tok(fd, tok, MSG_GAME_IN, g, 11);
    g[0] = 1; /* axis 9 */
    wire_put_u32(g + 1, 900000);
    g[5] = 9;
    udp_send_frame_tok(fd, tok, MSG_GAME_IN, g, 6);
}

void scenario_k_udp_ignored(void)
{
    client a, b, e;
    msg m;
    REQUIRE(udp_pair(&a, &b, ROOM_TRANSPORT_UDP, 1, 1, NULL, 0));
    int rogue = udp_socket_open();
    REQUIRE(rogue != -1);

    /* 모르는 토큰의 UDP_BIND에는 답하지 않는다 */
    uint32_t unknown = a.udp_token ^ 0x5A5A5A5Au;
    if (unknown == b.udp_token)
        unknown ^= 1u;
    udp_send_frame_tok(rogue, unknown, MSG_UDP_BIND, NULL, 0);
    REQUIRE(!udp_got_any(rogue, T_SHORT));

    /* 묶인 주소가 아닌 곳에서 a의 토큰으로 보낸 GAME_IN은 받지 않는다: 받았다면 100000이 소비되고
     * 그 뒤 작은 번호는 모두 중복으로 버려진다 */
    uint8_t forged[6] = {1, 0, 0x01, 0x86, 0xA0, 1}; /* n 1, seq 100000, 위 */
    udp_send_frame_tok(rogue, a.udp_token, MSG_GAME_IN, forged, sizeof forged);
    udp_send_frame_tok(rogue, a.udp_token, MSG_GAME_IN, forged + 1, 5);
    send_garbage(a.ufd, a.udp_token);
    send_garbage(rogue, a.udp_token);
    client *cs[2] = {&a, &b};
    ulog L[2];
    REQUIRE(udp_pump(cs, L, 2, 700, 0));
    REQUIRE(L[0].udp_states >= 10 && L[0].tcp_states == 0 && L[0].bad_udp == 0);
    REQUIRE(L[0].last_input_seq > 0 && L[0].last_input_seq < 100000);
    REQUIRE(L[1].udp_states >= 10 && L[1].tcp_states == 0 && L[1].bad_udp == 0);
    /* 어느 것에도 TCP로 ERROR를 보내지 않았고 연결도 그대로다 */
    send_u32(&a, MSG_PING, 4242);
    REQUIRE(client_wait_for(&a, MSG_PONG, &m, T_LONG) && wire_get_u32(m.p) == 4242);
    REQUIRE(!udp_got_any(rogue, 0));

    /* 다시 묶기: 같은 토큰으로 다른 주소(공유기가 포트를 바꾼 경우)에서 묶으면 그쪽으로 바뀐다 */
    int old = a.ufd;
    udp_flush(old);
    a.ufd = rogue;
    REQUIRE(client_udp_bind(&a));
    udp_flush(old); /* 묶기 전에 옛 주소로 이미 보낸 STATE */
    uint32_t before = L[0].last_input_seq;
    uint8_t forged2[6] = {1, 0, 0x03, 0x0D, 0x40, 2}; /* n 1, seq 200000: 옛 주소에서 */
    udp_send_frame_tok(old, a.udp_token, MSG_GAME_IN, forged2, sizeof forged2);
    REQUIRE(udp_pump(cs, L, 2, 700, 0));
    REQUIRE(L[0].udp_states >= 10 && L[0].tcp_states == 0 && L[0].bad_udp == 0);
    REQUIRE(L[0].last_input_seq > before && L[0].last_input_seq < 200000);
    REQUIRE(!udp_got_any(old, 0)); /* 옛 주소로는 더 오지 않는다 */
    close(old);

    /* 로비에 있는 묶인 연결의 UDP GAME_IN: BAD_STATE로 답하지 않고 버린다 */
    REQUIRE(client_connect(&e, 0) == 0 && client_udp_bind(&e));
    send_pong_batch_udp(&e, 1);
    send_garbage(e.ufd, e.udp_token);
    send_u32(&e, MSG_PING, 4343);
    REQUIRE(client_wait_for(&e, MSG_PONG, &m, T_LONG) && wire_get_u32(m.p) == 4343);
    REQUIRE(udp_non_game_out(e.ufd) == 0);
    client_quit(&e);

    /* TCP가 끊기면 토큰도 사라진다. b가 MATCH_END(1)을 받았으면 서버가 a를 정리한 뒤다
     * (같은 정리 단계에서 방을 나가고 표에서 지운다). */
    close(a.fd);
    a.fd = -1;
    REQUIRE(wait_skipping(&b, MSG_MATCH_END, &m) && m.len == 1 && m.p[0] == MATCH_END_TOO_FEW);
    udp_flush(a.ufd);
    udp_send_frame_tok(a.ufd, a.udp_token, MSG_UDP_BIND, NULL, 0);
    REQUIRE(!udp_got_any(a.ufd, T_SHORT));
    client_close(&a);
    client_quit(&b);
}

void scenario_n_input_policies(void)
{
    for (uint8_t policy = 0; policy <= 4; policy++) {
        for (int udp = 0; udp <= 1; udp++) {
            client a, b;
            uint8_t settings[26];
            fast_settings(settings);
            settings[25] = policy;
            uint8_t transport = udp ? ROOM_TRANSPORT_UDP : ROOM_TRANSPORT_TCP;
            REQUIRE(udp_pair(&a, &b, transport, udp, udp, settings, sizeof settings));
            client *cs[2] = {&a, &b};
            ulog logs[2];
            REQUIRE(udp_pump(cs, logs, 2, 10000, MSG_MATCH_END));
            for (int slot = 0; slot < 2; slot++) {
                REQUIRE(logs[slot].stopped && logs[slot].stop.len == 1);
                REQUIRE(logs[slot].stop.p[0] == MATCH_END_BY_GAME);
                REQUIRE(logs[slot].tcp_goals == 1 && logs[slot].udp_goals == 0);
                REQUIRE(logs[slot].tcp_feedback > 0 && logs[slot].udp_feedback == 0);
                REQUIRE(logs[slot].applied_total > 0 && logs[slot].seq_went_back == 0);
                REQUIRE(logs[slot].bad_udp == 0);
                /* 여러 개를 소비 · 버리는 정책에서도 지연 분해용 값의 규칙은 같다 */
                REQUIRE(logs[slot].wait_bad == 0 && logs[slot].fb_bad == 0);
                REQUIRE(logs[slot].wait_samples > 0 && logs[slot].wait_max <= 500000u);
                if (udp)
                    REQUIRE(logs[slot].udp_states > 0 && logs[slot].tcp_states == 0);
                else
                    REQUIRE(logs[slot].tcp_states > 0 && logs[slot].udp_states == 0);
            }
            client_quit(&a);
            client_quit(&b);
        }
    }
}

/* PING을 보내 다음 답이 그 PONG인지 본다(GAME_OUT만 건너뜀): 사이에 ERROR · 방 메시지가 없었다. */
static int ping_ok(client *c, uint32_t v)
{
    msg m;
    send_u32(c, MSG_PING, v);
    return client_wait_for(c, MSG_PONG, &m, T_LONG) && wire_get_u32(m.p) == v;
}

void scenario_o_udp_required(void)
{
    client h, p, q, u;
    room_info rh, rp, rq, ru;
    msg m;
    REQUIRE(client_connect(&h, 0) == 0 && client_udp_bind(&h));
    send_create(&h, GAME_PONG, ROOM_VISIBILITY_PRIVATE, ROOM_TRANSPORT_UDP, NULL, 0);
    REQUIRE(client_expect_joined(&h, &rh));
    REQUIRE(rh.transport == ROOM_TRANSPORT_UDP && rh.visibility == ROOM_VISIBILITY_PRIVATE);

    /* 묶이지 않은 u는 UDP 방을 만들 수 없다. 검사 순서 UNKNOWN_GAME → UDP_REQUIRED → BAD_SETTINGS */
    REQUIRE(client_connect(&u, 0) == 0);
    send_create(&u, GAME_PONG, ROOM_VISIBILITY_PUBLIC, ROOM_TRANSPORT_UDP, NULL, 0);
    REQUIRE(client_expect_error(&u, ERR_UDP_REQUIRED));
    const uint8_t bad[3] = {0};
    send_create(&u, GAME_PONG, ROOM_VISIBILITY_PUBLIC, ROOM_TRANSPORT_UDP, bad, sizeof bad);
    REQUIRE(client_expect_error(&u, ERR_UDP_REQUIRED));
    send_create(&u, 99, ROOM_VISIBILITY_PUBLIC, ROOM_TRANSPORT_UDP, NULL, 0);
    REQUIRE(client_expect_error(&u, ERR_UNKNOWN_GAME));
    /* QUICK_JOIN: UNKNOWN_GAME → UDP_REQUIRED */
    send_quick_join(&u, 99, ROOM_TRANSPORT_UDP);
    REQUIRE(client_expect_error(&u, ERR_UNKNOWN_GAME));
    send_quick_join(&u, GAME_PONG, ROOM_TRANSPORT_UDP);
    REQUIRE(client_expect_error(&u, ERR_UDP_REQUIRED));

    /* 맞는 코드라도 묶이지 않았으면 UDP_REQUIRED이고 틀린 코드 횟수에 세지 않는다:
     * 상한만큼 거절된 뒤에도 틀린 코드 4번은 BAD_CODE이고 연결은 남는다 */
    for (int i = 0; i < CODE_TRIES_MAX; i++) {
        client_send(&u, MSG_JOIN_BY_CODE, rh.code, ROOM_CODE_LEN);
        REQUIRE(client_expect_error(&u, ERR_UDP_REQUIRED));
    }
    char wrong[ROOM_CODE_LEN];
    memcpy(wrong, rh.code, ROOM_CODE_LEN);
    wrong[0] = rh.code[0] == 'A' ? 'B' : 'A';
    for (int i = 0; i < CODE_TRIES_MAX - 1; i++) {
        client_send(&u, MSG_JOIN_BY_CODE, wrong, ROOM_CODE_LEN);
        REQUIRE(client_expect_error(&u, ERR_BAD_CODE));
    }
    REQUIRE(ping_ok(&u, 61));

    /* 자리가 있는 공개 UDP 방도 번호로 들어갈 수 없고, 방 사람에게는 아무것도 가지 않는다 */
    REQUIRE(client_connect(&p, 0) == 0 && client_udp_bind(&p));
    send_create(&p, GAME_PONG, ROOM_VISIBILITY_PUBLIC, ROOM_TRANSPORT_UDP, NULL, 0);
    REQUIRE(client_expect_joined(&p, &rp) && rp.transport == ROOM_TRANSPORT_UDP);
    send_u32(&u, MSG_JOIN_ROOM, rp.room_id);
    REQUIRE(client_expect_error(&u, ERR_UDP_REQUIRED));
    REQUIRE(ping_ok(&p, 62)); /* PLAYER_JOINED가 왔다면 PONG보다 먼저 온다 */

    /* 입장 검사 순서: 꽉 찬 방이면 묶이지 않았어도 ROOM_FULL이 먼저다(이것도 틀린 코드가 아니다) */
    REQUIRE(client_connect(&q, 0) == 0 && client_udp_bind(&q));
    client_send(&q, MSG_JOIN_BY_CODE, rh.code, ROOM_CODE_LEN);
    REQUIRE(client_expect_joined(&q, &rq));
    REQUIRE(rq.room_id == rh.room_id && rq.transport == ROOM_TRANSPORT_UDP);
    REQUIRE(client_expect_u8(&h, MSG_PLAYER_JOINED, 1));
    REQUIRE(client_wait_for(&h, MSG_MATCH_START, &m, T_LONG));
    REQUIRE(client_wait_for(&q, MSG_MATCH_START, &m, T_LONG));
    client_send(&u, MSG_JOIN_BY_CODE, rh.code, ROOM_CODE_LEN);
    REQUIRE(client_expect_error(&u, ERR_ROOM_FULL));

    /* 묶은 뒤에는 같은 연결이 UDP 방에 들어간다: UDP 빠른 입장은 p의 공개 UDP 방으로 */
    REQUIRE(client_udp_bind(&u));
    send_quick_join(&u, GAME_PONG, ROOM_TRANSPORT_UDP);
    REQUIRE(client_expect_joined(&u, &ru));
    REQUIRE(ru.room_id == rp.room_id && ru.slot == 1 && ru.transport == ROOM_TRANSPORT_UDP);
    client_quit(&u);
    client_quit(&p);
    client_quit(&q);
    client_quit(&h);
}

void scenario_p_quick_join_transport(void)
{
    client t, u, x, v, w, l;
    room_info rt, ru, rx, rv, rw;
    msg m;
    REQUIRE(client_connect(&t, 0) == 0);
    REQUIRE(client_connect(&u, 0) == 0 && client_udp_bind(&u));
    REQUIRE(client_connect(&x, 0) == 0);
    send_quick_join(&t, GAME_PONG, ROOM_TRANSPORT_TCP);
    REQUIRE(client_expect_joined(&t, &rt) && rt.slot == 0 && rt.transport == ROOM_TRANSPORT_TCP);
    /* TCP 방이 기다리고 있어도 UDP 빠른 입장은 거기 들어가지 않고 UDP 방을 새로 만든다 */
    send_quick_join(&u, GAME_PONG, ROOM_TRANSPORT_UDP);
    REQUIRE(client_expect_joined(&u, &ru));
    REQUIRE(ru.room_id != rt.room_id && ru.slot == 0 && ru.transport == ROOM_TRANSPORT_UDP);
    REQUIRE(ru.visibility == ROOM_VISIBILITY_PUBLIC && ru.settings_len == 26);
    send_create(&x, GAME_PONG, ROOM_VISIBILITY_PUBLIC, ROOM_TRANSPORT_TCP, NULL, 0);
    REQUIRE(client_expect_joined(&x, &rx) && rx.transport == ROOM_TRANSPORT_TCP);

    /* 목록에는 두 전송 방식이 기다린 순서(t, u, x)로 섞여 나오고 방마다 transport가 실린다 */
    uint8_t players = 0, max = 0, tr = 0xFF;
    REQUIRE(client_connect(&l, 0) == 0);
    send_u16(&l, MSG_LIST_ROOMS, GAME_PONG);
    REQUIRE(client_wait_for(&l, MSG_ROOM_LIST, &m, T_LONG));
    REQUIRE(m.p[2] == 3 && m.len == 3 + 7 * 3);
    REQUIRE(room_list_index(&m, rt.room_id, &players, &max, &tr) == 0);
    REQUIRE(players == 1 && max == 2 && tr == ROOM_TRANSPORT_TCP);
    REQUIRE(room_list_index(&m, ru.room_id, &players, &max, &tr) == 1);
    REQUIRE(players == 1 && max == 2 && tr == ROOM_TRANSPORT_UDP);
    REQUIRE(room_list_index(&m, rx.room_id, &players, &max, &tr) == 2);
    REQUIRE(players == 1 && max == 2 && tr == ROOM_TRANSPORT_TCP);

    /* 묶인 연결도 TCP 빠른 입장은 가장 오래 기다린 TCP 방(t)으로, UDP 빠른 입장은 UDP 방으로 */
    REQUIRE(client_connect(&v, 0) == 0 && client_udp_bind(&v));
    send_quick_join(&v, GAME_PONG, ROOM_TRANSPORT_TCP);
    REQUIRE(client_expect_joined(&v, &rv));
    REQUIRE(rv.room_id == rt.room_id && rv.slot == 1 && rv.transport == ROOM_TRANSPORT_TCP);
    REQUIRE(client_connect(&w, 0) == 0 && client_udp_bind(&w));
    send_quick_join(&w, GAME_PONG, ROOM_TRANSPORT_UDP);
    REQUIRE(client_expect_joined(&w, &rw));
    REQUIRE(rw.room_id == ru.room_id && rw.slot == 1 && rw.transport == ROOM_TRANSPORT_UDP);
    client_quit(&w);
    client_quit(&v);
    client_quit(&l);
    client_quit(&x);
    client_quit(&u);
    client_quit(&t);
}

void scenario_q_room_transport(void)
{
    /* TCP 방: a는 UDP로 묶였어도 STATE는 TCP로만 온다. a가 UDP로 보낸 입력은 쓰이지 않는다 */
    client a, b;
    REQUIRE(udp_pair(&a, &b, ROOM_TRANSPORT_TCP, 1, 0, NULL, 0));
    REQUIRE(!a.input_udp && !b.input_udp);
    a.input_udp = 1;
    client *cs[2] = {&a, &b};
    ulog L[2];
    REQUIRE(udp_pump(cs, L, 2, 1200, 0));
    REQUIRE(L[0].tcp_states >= 20 && L[0].udp_states == 0 && L[0].bad_udp == 0);
    REQUIRE(L[0].last_input_seq == 0);
    REQUIRE(L[1].tcp_states >= 20 && L[1].udp_states == 0 && L[1].last_input_seq > 0);
    REQUIRE(ping_ok(&a, 71));
    /* 같은 연결이 TCP로 보내면 쓰인다 */
    a.input_udp = 0;
    REQUIRE(udp_pump(cs, L, 2, 700, 0));
    REQUIRE(L[0].tcp_states >= 10 && L[0].udp_states == 0 && L[0].last_input_seq > 0);
    client_quit(&a);
    client_quit(&b);

    /* UDP 방: d가 TCP로 보낸 입력은 조용히 버린다(ERROR도 끊김도 없다) */
    client c, d;
    REQUIRE(udp_pair(&c, &d, ROOM_TRANSPORT_UDP, 1, 1, NULL, 0));
    REQUIRE(c.input_udp && d.input_udp);
    d.input_udp = 0;
    cs[0] = &c;
    cs[1] = &d;
    REQUIRE(udp_pump(cs, L, 2, 1200, 0));
    REQUIRE(L[0].udp_states >= 20 && L[0].tcp_states == 0 && L[0].last_input_seq > 0);
    REQUIRE(L[1].udp_states >= 20 && L[1].tcp_states == 0 && L[1].last_input_seq == 0);
    REQUIRE(ping_ok(&d, 72));
    /* 같은 연결이 UDP로 보내면 쓰인다 */
    d.input_udp = 1;
    REQUIRE(udp_pump(cs, L, 2, 700, 0));
    REQUIRE(L[1].udp_states >= 10 && L[1].tcp_states == 0 && L[1].last_input_seq > 0);
    client_quit(&c);
    client_quit(&d);
}

/* fd로 온 데이터그램 중 GAME_OUT은 건너뛰고 PONG(v)를 기다린다. 다른 것이 오면 0. */
static int udp_wait_pong(int fd, uint32_t v)
{
    uint64_t deadline = itest_now_ms() + T_LONG;
    msg m;
    for (uint64_t now = itest_now_ms(); now < deadline; now = itest_now_ms()) {
        if (udp_recv(fd, &m, (int)(deadline - now)) != 1)
            return 0;
        if (m.type == MSG_GAME_OUT)
            continue;
        return m.type == MSG_PONG && m.len == 8 && wire_get_u32(m.p) == v;
    }
    return 0;
}

static void udp_ping(int fd, uint32_t token, uint32_t v)
{
    uint8_t p[4];
    wire_put_u32(p, v);
    udp_send_frame_tok(fd, token, MSG_PING, p, sizeof p);
}

void scenario_r_udp_ping(void)
{
    client e, a, b;
    /* 묶이지 않은 토큰의 UDP PING에는 아무 길로도 답하지 않는다. 다음 TCP PONG이 TCP PING의 것이면
     * UDP PING이 TCP로 새지 않았다. */
    REQUIRE(client_connect(&e, 0) == 0);
    int other = udp_socket_open();
    REQUIRE(other != -1);
    udp_ping(other, e.udp_token, 501);
    REQUIRE(!udp_got_any(other, T_SHORT));
    REQUIRE(ping_ok(&e, 502));

    /* 묶은 뒤 로비: 묶인 주소에서 온 PING에 UDP로, 묶인 주소로 답한다 */
    REQUIRE(client_udp_bind(&e));
    udp_ping(e.ufd, e.udp_token, 503);
    REQUIRE(udp_wait_pong(e.ufd, 503));
    REQUIRE(ping_ok(&e, 504));

    /* 다른 주소에서 e의 토큰으로 보낸 PING은 버린다: 어느 주소로도 답이 없다 */
    udp_ping(other, e.udp_token, 505);
    REQUIRE(!udp_got_any(other, T_SHORT));
    REQUIRE(!udp_got_any(e.ufd, 0));
    REQUIRE(ping_ok(&e, 506));
    close(other);
    client_quit(&e);

    /* 경기 중 UDP 방: STATE 데이터그램 사이로 PONG이 UDP로 온다. TCP로는 오지 않는다. */
    REQUIRE(udp_pair(&a, &b, ROOM_TRANSPORT_UDP, 1, 1, NULL, 0));
    udp_ping(a.ufd, a.udp_token, 507);
    REQUIRE(udp_wait_pong(a.ufd, 507));
    REQUIRE(ping_ok(&a, 508));
    client_quit(&a);
    client_quit(&b);
}

void scenario_s_delay_fields(void)
{
    /* 입력이 흐르는 경기에서 STATE의 input_wait_us · tick_late_us와 피드백의 큐 길이 구간 */
    for (int udp = 0; udp <= 1; udp++) {
        client a, b;
        uint8_t transport = udp ? ROOM_TRANSPORT_UDP : ROOM_TRANSPORT_TCP;
        REQUIRE(udp_pair(&a, &b, transport, udp, udp, NULL, 0));
        client *cs[2] = {&a, &b};
        ulog L[2];
        /* 1.7초 ≈ 51진행: 피드백 tick 0, 15, 30, 45 */
        REQUIRE(udp_pump(cs, L, 2, 1700, 0));
        for (int i = 0; i < 2; i++) {
            /* 받은 뒤 다음 진행(≤ 33ms)과 큐 4개(≤ 133ms)를 기다린다. ASan · 스케줄 흔들림을 감안해 0.5초 */
            REQUIRE(L[i].wait_samples >= 10 && L[i].wait_bad == 0);
            REQUIRE(L[i].wait_min > 0 && L[i].wait_max <= 500000u);
            REQUIRE(L[i].tick_late_max < 1000000u);
            REQUIRE(L[i].fb_full >= 2 && L[i].fb_bad == 0);
            REQUIRE(L[i].bad_udp == 0);
        }
        client_quit(&a);
        client_quit(&b);
    }
}
