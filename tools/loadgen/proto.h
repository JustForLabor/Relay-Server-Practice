/* proto.h - loadgen이 쓰는 protocol.md의 번호 · 형식.
 *
 * 서버 헤더를 끌어오지 않고 명세에서 직접 옮긴다: 측정 도구는 서버 구현과 독립적으로
 * 명세의 바이트를 만들어야, 서버가 명세와 어긋날 때 같이 틀리지 않는다. */
#ifndef LOADGEN_PROTO_H
#define LOADGEN_PROTO_H

#include <stdint.h>

#define P_VERSION 1
#define P_HDR 4
#define P_MAX_PAYLOAD 512

/* 4.1 클라이언트 → 서버, 7장 UDP_BIND */
enum {
    P_CREATE_ROOM = 0x11,
    P_JOIN_BY_CODE = 0x14,
    P_PING = 0x16,
    P_REMATCH = 0x17,
    P_UDP_BIND = 0x18,
    P_GAME_IN = 0x40,
};

/* 4.2 서버 → 클라이언트, 7장 UDP_BOUND */
enum {
    P_WELCOME = 0x80,
    P_ROOM_JOINED = 0x82,
    P_PLAYER_JOINED = 0x83,
    P_PLAYER_LEFT = 0x84,
    P_MATCH_START = 0x85,
    P_MATCH_END = 0x86,
    P_PONG = 0x87,
    P_REMATCH_VOTED = 0x88,
    P_UDP_BOUND = 0x89,
    P_ERROR = 0x8F,
    P_GAME_OUT = 0xC0,
};

#define P_ERR_SERVER_FULL 8
#define P_ERR_UDP_REQUIRED 10
#define P_GAME_PONG 1
#define P_CODE_LEN 6

/* CREATE_ROOM · ROOM_JOINED의 transport (4.1, 4.2절) */
#define P_TRANSPORT_TCP 0
#define P_TRANSPORT_UDP 1

/* CREATE_ROOM: u16 game_id, u8 visibility, u8 transport, u8 settings_len, settings */
#define P_CREATE_FIXED 5
/* ROOM_JOINED: u32 room_id, u16 game_id, u8 my_slot, u8 max_players, u8 visibility, u8 transport,
 * code[6], u8 player_mask, u8 settings_len, settings */
#define P_JOINED_SLOT 6
#define P_JOINED_TRANSPORT 9
#define P_JOINED_CODE 10
#define P_JOINED_SETTINGS_LEN 17
#define P_JOINED_FIXED 18

/* 6.1 Pong GAME_OUT 종류와 길이(종류 바이트 포함). STATE의 input_wait_us · tick_late_us,
 * 피드백의 window_ticks · queue_depth_sum · queue_depth_max · stopped_total은 아래 위치(종류 바이트부터 센다) */
#define PONG_STATE 0x01
#define PONG_GOAL 0x02
#define PONG_STATE_LEN 28
#define PONG_SETTINGS_LEN 26
#define PONG_INPUT_FEEDBACK 0x03
#define PONG_FEEDBACK_LEN 38
#define PONG_BUNDLE_MAX 4
#define PONG_STATE_WAIT_AT 20
#define PONG_STATE_LATE_AT 24
#define PONG_FB_WINDOW_TICKS_AT 30
#define PONG_FB_WINDOW_SUM_AT 31
#define PONG_FB_WINDOW_MAX_AT 33
#define PONG_FB_STOPPED_AT 34

static inline uint16_t get_u16(const uint8_t *p)
{
    return (uint16_t)((p[0] << 8) | p[1]);
}

static inline uint32_t get_u32(const uint8_t *p)
{
    return ((uint32_t)p[0] << 24) | ((uint32_t)p[1] << 16) | ((uint32_t)p[2] << 8) | p[3];
}

static inline void put_u16(uint8_t *p, uint16_t v)
{
    p[0] = (uint8_t)(v >> 8);
    p[1] = (uint8_t)v;
}

static inline void put_u32(uint8_t *p, uint32_t v)
{
    p[0] = (uint8_t)(v >> 24);
    p[1] = (uint8_t)(v >> 16);
    p[2] = (uint8_t)(v >> 8);
    p[3] = (uint8_t)v;
}

/* 프레임 헤더를 쓴다. 페이로드는 호출한 쪽이 dst + P_HDR에 채운다. */
static inline void put_hdr(uint8_t *dst, uint8_t type, uint16_t len)
{
    dst[0] = P_VERSION;
    dst[1] = type;
    put_u16(dst + 2, len);
}

#endif /* LOADGEN_PROTO_H */
