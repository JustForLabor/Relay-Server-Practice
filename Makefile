# Relay Server 빌드
#   make          : 디버그 빌드(ASan · UBSan) build/relay-server
#   make release  : -O2, sanitizer 없음 build/release/relay-server
#   make dist     : release와 같은 목적 파일을 정적 링크 build/dist/relay-server(배포 VM에 파일 하나로 올린다)
#   make test     : 코어 · 게임 경계 검사 → 단위 테스트 전부 → 통합 테스트(서버를 --port 0으로 띄워 시나리오 (a)–(s) 실행)
#   make check-layers : 코어 · 게임 경계 검사만(tools/check_layers.py)
#   make soak     : 접속 · 끊기 되풀이. 릴리스 서버 SOAK_SECONDS(300)초 RSS 추세,
#                   ASan 서버 SOAK_ASAN_SECONDS(60)초 누수 검사. 오래 걸려 test에 넣지 않는다
#   make clean    : build/ 삭제
# 산출물과 내려받은 uthash.h는 모두 build/ 아래에만 둔다(커밋하지 않는다).

CC := gcc
WARN := -std=c11 -Wall -Wextra -Wpedantic -Werror -D_GNU_SOURCE
DEBUG_FLAGS := -g -fsanitize=address,undefined -fno-sanitize-recover=all -fno-omit-frame-pointer
RELEASE_FLAGS := -O2

B := build
UTHASH_URL := https://raw.githubusercontent.com/troydhanson/uthash/v2.3.0/src/uthash.h
UTHASH := $(B)/uthash/uthash.h
INC := -Iserver/src -I$(B)/uthash

# 코어(server/src/*.c)와 게임 모듈(server/src/games/**/*.c)을 나눠 빌드한다.
# 게임 모듈은 코어 include 경로 없이 컴파일하고, 게임 단위 테스트는 게임 목적 파일만으로 링크한다:
# 게임이 game_api.h 밖의 코어에 기대면 빌드가 깨진다(ADR 0002).
CORE_SRCS := $(sort $(wildcard server/src/*.c))
GAME_SRCS := $(shell find server/src/games -name '*.c' | sort)
SRCS := $(CORE_SRCS) $(GAME_SRCS)
OBJS := $(SRCS:%.c=$(B)/obj/%.o)
REL_OBJS := $(SRCS:%.c=$(B)/release/obj/%.o)
GAME_OBJS := $(GAME_SRCS:%.c=$(B)/obj/%.o)
# 코어 테스트는 main.o만 빼고 서버 목적 파일 전부와 링크한다.
LIB_OBJS := $(filter-out $(B)/obj/server/src/main.o,$(OBJS))

UNIT_SRCS := $(sort $(wildcard tests/unit/test_*.c))
UNIT_BINS := $(UNIT_SRCS:tests/unit/%.c=$(B)/tests/%)
# 게임 단위 테스트: 게임 헤더만 include하고 코어 없이 돈다.
GAME_UNIT_SRCS := tests/unit/test_pong.c tests/unit/test_pong_rules.c tests/unit/test_relay.c
GAME_UNIT_BINS := $(GAME_UNIT_SRCS:tests/unit/%.c=$(B)/tests/%)
CORE_UNIT_BINS := $(filter-out $(GAME_UNIT_BINS),$(UNIT_BINS))
ITEST_SRCS := $(sort $(wildcard tests/integration/*.c))
ITEST_OBJS := $(ITEST_SRCS:%.c=$(B)/obj/%.o)
ITEST_BIN := $(B)/tests/integration_test
SOAK_OBJS := $(B)/obj/tests/soak/soak_main.o $(B)/obj/tests/integration/client.o \
	$(B)/obj/tests/integration/udp_client.o $(B)/obj/tests/integration/server_proc.o
SOAK_BIN := $(B)/tests/soak
SOAK_SECONDS ?= 300
SOAK_ASAN_SECONDS ?= 60

# sanitizer가 무엇이든 찾으면 바로 0이 아닌 코드로 끝나게 한다. 누수 검사(LeakSanitizer)도 켠다.
export ASAN_OPTIONS := detect_leaks=1:abort_on_error=0:strict_string_checks=1
export UBSAN_OPTIONS := halt_on_error=1:print_stacktrace=1

.PHONY: all release dist test check-layers soak clean

all: $(B)/relay-server

# 패턴 규칙으로 만든 테스트 목적 파일을 make가 중간 산출물로 보고 지우지 않게 한다.
.SECONDARY:

release: $(B)/release/relay-server

dist: $(B)/dist/relay-server

$(UTHASH):
	@mkdir -p $(dir $@)
	curl -fsSL -o $@ $(UTHASH_URL)

$(B)/obj/%.o: %.c | $(UTHASH)
	@mkdir -p $(dir $@)
	$(CC) $(WARN) $(DEBUG_FLAGS) $(INC) -MMD -MP -c $< -o $@

$(B)/release/obj/%.o: %.c | $(UTHASH)
	@mkdir -p $(dir $@)
	$(CC) $(WARN) $(RELEASE_FLAGS) $(INC) -MMD -MP -c $< -o $@

# 게임 모듈과 게임 테스트는 코어 헤더를 찾을 수 없게 include 경로를 비운다.
$(B)/obj/server/src/games/%.o $(B)/release/obj/server/src/games/%.o: INC :=
$(GAME_UNIT_SRCS:%.c=$(B)/obj/%.o): INC :=

$(B)/relay-server: $(OBJS)
	$(CC) $(DEBUG_FLAGS) $^ -o $@

$(B)/release/relay-server: $(REL_OBJS)
	$(CC) $^ -o $@

# 배포 VM의 glibc 버전과 상관없이 돌도록 정적 링크한다. file로 "statically linked"를 보여 준다.
$(B)/dist/relay-server: $(REL_OBJS)
	@mkdir -p $(dir $@)
	$(CC) -static $^ -o $@
	file $@

$(GAME_UNIT_BINS): $(B)/tests/%: $(B)/obj/tests/unit/%.o $(GAME_OBJS)
	@mkdir -p $(dir $@)
	$(CC) $(DEBUG_FLAGS) $^ -o $@

$(CORE_UNIT_BINS): $(B)/tests/%: $(B)/obj/tests/unit/%.o $(LIB_OBJS)
	@mkdir -p $(dir $@)
	$(CC) $(DEBUG_FLAGS) $^ -o $@

$(ITEST_BIN): $(ITEST_OBJS) $(LIB_OBJS)
	@mkdir -p $(dir $@)
	$(CC) $(DEBUG_FLAGS) $^ -o $@

# soak는 통합 테스트 클라이언트를 그대로 쓴다.
$(B)/obj/tests/soak/soak_main.o: INC += -Itests/integration

$(SOAK_BIN): $(SOAK_OBJS)
	@mkdir -p $(dir $@)
	$(CC) $(DEBUG_FLAGS) $^ -o $@

check-layers:
	python3 tools/check_layers.py server/src

test: check-layers $(UNIT_BINS) $(ITEST_BIN) $(B)/relay-server
	@set -e; for t in $(UNIT_BINS); do echo "== $$t"; ./$$t; done
	@echo "== $(ITEST_BIN)"
	./$(ITEST_BIN) ./$(B)/relay-server

soak: $(SOAK_BIN) $(B)/release/relay-server $(B)/relay-server
	./$(SOAK_BIN) ./$(B)/release/relay-server $(SOAK_SECONDS) release
	./$(SOAK_BIN) ./$(B)/relay-server $(SOAK_ASAN_SECONDS) asan

clean:
	rm -rf $(B)

-include $(OBJS:.o=.d) $(REL_OBJS:.o=.d) $(ITEST_OBJS:.o=.d) $(SOAK_OBJS:.o=.d) \
	$(UNIT_SRCS:%.c=$(B)/obj/%.d)
