/* game_api.h - 서버 공통 영역(코어)과 게임 모듈 사이의 약속.
 *
 * 코어는 접속 · 메시지 자르기 · 로비 · 방 · 진행 시계를 맡고, 게임 규칙은 모른다.
 * 게임 모듈은 game_def 하나를 내놓고, 플레이어에게는 game_host가 준 함수로만 보낸다.
 * 코어는 GAME_IN 페이로드와 방 규칙 값(settings)을 해석하지 않고 게임에 그대로 넘기며,
 * 게임이 보내는 바이트는 GAME_OUT 페이로드로 그대로 감싼다.
 *
 * 바이트 형식: docs/protocol.md 4장(CREATE_ROOM, ROOM_JOINED, GAME_IN, GAME_OUT), 6장(게임별 명세).
 * 이유: docs/adr/0002-game-interface.md.
 */
#ifndef GAME_API_H
#define GAME_API_H

#include <stddef.h>
#include <stdint.h>

/* 방 하나의 최대 인원. slot은 0 .. max_players-1. */
#define GAME_MAX_SLOTS 8

/* GAME_IN · GAME_OUT 페이로드 상한. 프레임 페이로드 상한(512)보다 작게 둔다. */
#define GAME_MAX_PAYLOAD 500

/* 방 규칙 값(settings) 상한. CREATE_ROOM의 settings_len 상한과 같다. */
#define GAME_MAX_SETTINGS 64

/* broadcast에서 아무도 빼지 않을 때. */
#define GAME_SLOT_NONE (-1)

/* 보내기 방식. 어느 길로 나갈지는 방의 전송 방식(protocol.md 7장)이 정한다: UDP 방이면
 * UNRELIABLE만 UDP, 나머지는 모두 TCP다. 게임은 메시지의 성격만 고르고 실제 전송 계층은 모른다. */
enum game_send_mode {
    GAME_SEND_RELIABLE = 0,   /* 반드시 도착해야 함: 득점, 경기 결과, Relay 데이터 */
    GAME_SEND_UNRELIABLE = 1, /* 최신 것만 중요함: 매 진행의 상태 */
};

/* 코어가 게임에게 주는 기능. 게임은 ctx를 건드리지 않고 그대로 넘긴다.
 * 이 함수들은 메인 루프 스레드에서, game_def 콜백 안에서만 부른다. */
typedef struct game_host {
    void *ctx;

    /* slot 한 명에게 GAME_OUT 하나를 보낸다. 비어 있는 slot이면 아무것도 하지 않는다.
     * len은 1 .. GAME_MAX_PAYLOAD. 받는 쪽 송신 버퍼가 넘치면 코어가 그 연결을 끊는다. */
    void (*send)(void *ctx, int slot, const uint8_t *data, size_t len,
                 enum game_send_mode mode);

    /* except_slot을 뺀 방의 모든 사람에게 보낸다. 다 보내려면 GAME_SLOT_NONE. */
    void (*broadcast)(void *ctx, int except_slot, const uint8_t *data, size_t len,
                      enum game_send_mode mode);

    /* 게임이 경기를 끝낸다. 코어는 현재 콜백이 돌아온 뒤 MATCH_END(0)를 보내고
     * match_destroy를 부른다. 방은 남아 다시 하기를 기다리고, 모두 동의하면 match_create로
     * 새 경기를 만든다(protocol.md 5.5절). 같은 경기에서 두 번 불러도 한 번만 처리한다. */
    void (*match_over)(void *ctx);

    /* 서버 단조 시계(µs). 시작점은 정해지지 않았고 차이만 의미가 있다. 게임 모듈은 자기 시계가 없어
     * 시간을 재야 하면 이것만 쓴다(예: Pong input_wait_us, protocol.md 6.1절). */
    uint64_t (*now_us)(void *ctx);

    /* 지금 on_tick이 예정 시각보다 늦게 불린 µs(u32 최댓값에서 멈춤). on_tick 안에서만 뜻이 있고
     * 다른 콜백에서는 0이다. */
    uint32_t (*tick_late_us)(void *ctx);
} game_host;

/* 게임 하나의 정의. 게임 모듈은 이 구조체 하나를 const로 내놓는다. */
typedef struct game_def {
    uint16_t id;           /* protocol.md 1장의 game_id. 0은 쓰지 않는다 */
    const char *name;      /* WELCOME에 실리는 이름. UTF-8, 255바이트 이하 */
    uint8_t min_players;   /* 이 인원이 처음 차면 경기 시작. 1 이상 */
    uint8_t max_players;   /* min_players 이상, GAME_MAX_SLOTS 이하 */
    uint16_t tick_hz;      /* 진행 간격(초당 횟수). 0이면 on_tick을 부르지 않는다 */
    uint16_t max_input_len;/* GAME_IN 페이로드 상한. 1 .. GAME_MAX_PAYLOAD */

    /* 방을 만들 때 한 번 부른다. 클라이언트가 보낸 규칙 값 in(in_len이 0이면 기본값을 뜻함)을
     * 검사하고, 방에 고정할 규칙 값 전체를 out에 쓴 뒤 *out_len에 길이를 넣는다
     * (out은 GAME_MAX_SETTINGS바이트). 길이나 범위가 틀리면 음수를 돌려준다:
     * 코어가 ERROR(BAD_SETTINGS)를 보내고 방을 만들지 않는다.
     * 규칙 값이 없는 게임은 NULL. 그때 코어는 in_len이 0일 때만 받아 주고 out_len을 0으로 둔다. */
    int (*settings_resolve)(const uint8_t *in, size_t in_len, uint8_t *out, size_t *out_len);

    /* 경기 시작 · 다시 하기 때마다 부른다. 경기 상태를 새로 만들어 돌려준다(실패하면 NULL, 코어가 방을 닫는다).
     * settings는 settings_resolve가 만든 방 규칙 값이며 이미 검사를 통과했다.
     * host 포인터는 match_destroy까지 유효하다. slots[i]가 1이면 slot i에 사람이 있다. */
    void *(*match_create)(const game_host *host, const uint8_t slots[GAME_MAX_SLOTS],
                          const uint8_t *settings, size_t settings_len);

    /* 경기 상태를 해제한다. 이 안에서 host 함수를 부르지 않는다. */
    void (*match_destroy)(void *match);

    /* 경기 중 들어오고 나간 사람. 없어도 되면 NULL.
     * 인원이 min_players 아래로 떨어지는 퇴장은 on_leave 대신 match_destroy만 부른다. */
    void (*on_join)(void *match, int slot);
    void (*on_leave)(void *match, int slot);

    /* GAME_IN 하나. 코어가 길이(1 .. max_input_len)를 이미 검사했다.
     * 형식이 틀리면 음수를 돌려준다: 코어가 ERROR(BAD_GAME_INPUT)를 보내고 연결을 끊는다.
     * data는 이 호출 안에서만 유효하다. 보관하려면 복사한다. */
    int (*on_input)(void *match, int slot, const uint8_t *data, size_t len);

    /* 진행 한 번. tick은 MATCH_START의 start_tick부터 1씩 늘어난다. tick_hz가 0이면 NULL. */
    void (*on_tick)(void *match, uint32_t tick);
} game_def;

/* 등록 목록. 게임 쪽(games/registry.c)이 내놓고, 코어는 구체 게임을 이 목록으로만 안다.
 * 순서가 WELCOME에 실리는 순서다. 새 게임은 registry.c에 한 줄을 더하고 코어는 고치지 않는다. */
extern const game_def *const game_registry[];
extern const size_t game_registry_count;

#endif /* GAME_API_H */
