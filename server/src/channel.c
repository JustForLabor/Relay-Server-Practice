/* channel.c - game_host의 send · broadcast · match_over와 시계(now_us · tick_late_us). */
#include "channel.h"

#include <stdio.h>

#include "udp.h"

static bool valid_len(size_t len)
{
    /* 게임 모듈의 잘못을 그대로 내보내면 클라이언트가 프레임 위반으로 끊긴다. 버리고 기록한다. */
    if (len >= 1 && len <= GAME_MAX_PAYLOAD)
        return true;
    fprintf(stderr, "game sent GAME_OUT of bad length %zu, dropped\n", len);
    return false;
}

/* 방의 전송 방식이 길을 정한다(protocol.md 7장 표). UDP 방의 비신뢰 메시지만 UDP로 가고,
 * 신뢰 메시지와 TCP 방의 모든 메시지는 TCP다. TCP 방이면 UDP로 묶인 연결에도 TCP로 보낸다.
 * UDP 방에는 묶인 연결만 들어가므로(5.3절 UDP_REQUIRED) TCP로 바꿔 보낼 일이 없다. */
static void deliver(const room *r, conn *c, const uint8_t *data, size_t len,
                    enum game_send_mode mode)
{
    if (mode == GAME_SEND_UNRELIABLE && r->transport == ROOM_TRANSPORT_UDP)
        udp_send_frame(c, MSG_GAME_OUT, data, len);
    else
        conn_send_frame(c, MSG_GAME_OUT, data, len);
}

static void host_send(void *ctx, int slot, const uint8_t *data, size_t len,
                      enum game_send_mode mode)
{
    room *r = ctx;
    if (slot < 0 || slot >= GAME_MAX_SLOTS || r->members[slot] == NULL || !valid_len(len))
        return;
    deliver(r, r->members[slot], data, len, mode);
}

static void host_broadcast(void *ctx, int except_slot, const uint8_t *data, size_t len,
                           enum game_send_mode mode)
{
    room *r = ctx;
    if (!valid_len(len))
        return;
    for (int i = 0; i < GAME_MAX_SLOTS; i++) {
        if (i != except_slot && r->members[i] != NULL)
            deliver(r, r->members[i], data, len, mode);
    }
}

static void host_match_over(void *ctx)
{
    /* 표시만 한다. 실제 MATCH_END · match_destroy는 콜백이 돌아온 뒤 match_settle이 한다.
     * 두 번 불려도 표시는 하나라 한 번만 처리된다. */
    room *r = ctx;
    r->over_pending = true;
}

static uint64_t host_now_us(void *ctx)
{
    (void)ctx;
    return tick_now_ns() / 1000;
}

static uint32_t host_tick_late_us(void *ctx)
{
    const room *r = ctx;
    return r->tick_late_us; /* match_tick이 on_tick 직전에 채우고 직후 0으로 되돌린다 */
}

void channel_bind(room *r)
{
    r->host.ctx = r;
    r->host.send = host_send;
    r->host.broadcast = host_broadcast;
    r->host.match_over = host_match_over;
    r->host.now_us = host_now_us;
    r->host.tick_late_us = host_tick_late_us;
    r->tick_late_us = 0;
}
