/* games.c - 등록 목록 조회. 목록 자체는 게임 쪽 games/registry.c가 game_api.h의 약속으로 내놓는다.
 * 코어는 구체 게임 헤더를 include하지 않는다(tools/check_layers.py). */
#include "games.h"

size_t games_count(void)
{
    return game_registry_count;
}

const game_def *games_at(size_t i)
{
    return i < game_registry_count ? game_registry[i] : NULL;
}

const game_def *games_find(uint16_t id, size_t *index)
{
    for (size_t i = 0; i < game_registry_count; i++) {
        if (game_registry[i]->id == id) {
            if (index != NULL)
                *index = i;
            return game_registry[i];
        }
    }
    return NULL;
}
