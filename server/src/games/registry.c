/* registry.c - 서버에 붙는 게임 목록(game_api.h의 game_registry). 순서가 WELCOME에 실리는 순서다.
 * 새 게임은 여기에 한 줄을 더한다. 코어 파일은 고치지 않는다. */
#include "pong.h"
#include "relay.h"

const game_def *const game_registry[] = {
    &pong_game,
    &relay_game,
};

const size_t game_registry_count = sizeof game_registry / sizeof game_registry[0];
