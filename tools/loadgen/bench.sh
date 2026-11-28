#!/usr/bin/env bash
# bench.sh - 부하 측정 시나리오를 돌려 docs/report-data/에 회차별 원자료와 요약을 남긴다.
#
#   tools/loadgen/bench.sh selfcheck|s1|s2|s3|all ...
#
# 호스트에서 실행하면 gcc:14 컨테이너를 tc 권한(NET_ADMIN)과 fd 상한 65536으로 띄우고 이
# 스크립트를 그 안에서 다시 실행한다. 서버와 loadgen은 같은 컨테이너(같은 기계, 같은 CPU)에서
# 돈다. 지연 · 손실은 tc netem으로 루프백(lo)에 건다. lo는 보내는 쪽과 받는 쪽이 같은 장치라
# 지연 · 손실이 서버로 갈 때와 돌아올 때 두 번 걸린다(지연 20ms = 왕복 약 40ms).
#
# 환경 변수: REPS(기본 3), DUR(측정 초, 기본 60), SC_DUR(selfcheck 측정 초, 기본 20),
#            OUT(기본 /src/docs/report-data),
#            POLICIES(잴 입력 큐 정책 목록, 예 "0 1 2 3 4". 기본은 INPUT_POLICY 하나, 그것도 없으면 0),
#            PHASE_SPREAD(기본 1: s2 · s3에서 봇마다 입력 위상을 흩는다. 0이면 끈다),
#            MAX_RETRY(무효 회차를 다시 재는 횟수, 기본 2)
# 시나리오: selfcheck, s1(규모), s2(손실), s3(지연 흔들림 jitter), all
#
# 정책 비교(s2 · s3)는 한 번의 실행 안에서 순서를 섞어 잰다: 고른 시나리오의 모든 칸(정책 x 방식 x
# 망 조건)을 모아 회차마다 회차 번호를 시드로 섞는다. 정책마다 다른 시각에 묶어 재면 시간 · 빌드
# 차이가 정책 차이로 보인다. 같은 회차 번호는 봇 시드(--seed)와 netem 시드가 같아 정책끼리 짝이 된다.
# 회차가 끝나면 summarize.py --validate로 유효 조건을 따지고, 어긴 회차(S1 제외)는 모든 칸이 끝난 뒤
# 같은 시드로 다시 잰다. 무효였던 시도의 폴더는 이름에 _invalidN을 붙여 남긴다.
set -uo pipefail

if [ ! -f /.dockerenv ]; then
    repo=$(cd "$(dirname "$0")/../.." && { pwd -W 2>/dev/null || pwd; })
    export MSYS_NO_PATHCONV=1
    exec docker run --rm --cap-add NET_ADMIN --ulimit nofile=65536:65536 \
        -e REPS -e DUR -e SC_DUR -e OUT -e INPUT_POLICY -e POLICIES -e PHASE_SPREAD -e MAX_RETRY \
        -v "$repo:/src" -w /src gcc:14 \
        bash /src/tools/loadgen/bench.sh "$@"
fi

REPS=${REPS:-3}
DUR=${DUR:-60}
OUT=${OUT:-/src/docs/report-data}
POLICIES=${POLICIES:-${INPUT_POLICY:-0}}
for p in $POLICIES; do
    case "$p" in 0|1|2|3|4) ;; *) echo "POLICIES must be a list of 0..4" >&2; exit 2 ;; esac
done
PHASE_SPREAD=${PHASE_SPREAD:-1}
MAX_RETRY=${MAX_RETRY:-2}
PORT=7777
WARMUP=3
SRV=/tmp/rb/dist/relay-server
LG=/tmp/lg/loadgen
SUMMARIZE=/src/tools/loadgen/summarize.py

POLICY=${POLICIES%% *} # run_one이 재는 정책. 시나리오가 회차마다 바꾼다
RUN_INDEX=0            # 이번 실행에서 몇 번째로 잰 회차인가(다시 잰 시도 포함)
ATTEMPT=0              # 0 처음, 1 이상은 무효 회차를 다시 재는 중
NETEM_SEED=null        # 지금 걸린 netem의 시드. 시드를 못 주면 null
CELLS=()               # 섞어 잴 칸: "시나리오 방식 지연ms 손실% 흔들림ms 정책"
RETRY=()               # 다시 잴 무효 회차: "정책 흔들림ms 시나리오 회차 방식 봇수 지연ms 손실% [인자...]"

log() { echo "[bench $(date +%H:%M:%S)] $*" >&2; }

# 커밋 해시. git이 없거나 못 읽으면 .git/HEAD를 직접 따라간다.
git_commit() {
    local h head ref
    h=$(git -c safe.directory=/src -C /src rev-parse HEAD 2>/dev/null)
    if [ -n "$h" ]; then echo "$h"; return; fi
    head=$(cat /src/.git/HEAD 2>/dev/null) || { echo unknown; return; }
    case "$head" in
    "ref: "*)
        ref=${head#ref: }
        if [ -f "/src/.git/$ref" ]; then
            cat "/src/.git/$ref"
        else
            h=$(awk -v r="$ref" '$2 == r { print $1 }' /src/.git/packed-refs 2>/dev/null)
            echo "${h:-unknown}"
        fi ;;
    *) echo "$head" ;;
    esac
}

setup() {
    if ! command -v tc >/dev/null; then
        log "iproute2 설치"
        apt-get update -qq >/dev/null 2>&1 && apt-get install -y -qq iproute2 >/dev/null 2>&1 ||
            { log "iproute2 설치 실패"; exit 1; }
    fi
    # 호스트와 공유하는 build/를 건드리지 않게 산출물은 컨테이너의 /tmp에 둔다.
    # 서버는 배포본(make dist: release와 같은 -O2 목적 파일을 정적 링크)을 잰다.
    make -s -C /src B=/tmp/rb dist >/tmp/build.log 2>&1 || { cat /tmp/build.log; exit 1; }
    make -s -C /src/tools/loadgen O=/tmp/lg >>/tmp/build.log 2>&1 || { cat /tmp/build.log; exit 1; }
    mkdir -p "$OUT"
    # 빌드 기록은 빌드 직후 한 번 잡아 회차마다 meta.json에 적는다: 회차가 같은 빌드였는지 확인한다.
    # 커밋 전 작업 트리로 잴 수 있어 소스 내용의 해시를 함께 남긴다(커밋 해시만으로는 못 가린다).
    SRV_BIN_SHA=$(sha256sum "$SRV" | cut -d' ' -f1)
    SRV_SRC_SHA=$(find /src/server/src -name '*.[ch]' | sort | xargs cat | sha256sum | cut -d' ' -f1)
    LG_SRC_SHA=$(cat /src/tools/loadgen/*.[ch] | sha256sum | cut -d' ' -f1)
    GIT_COMMIT=$(git_commit)
    GIT_DIRTY=$(git -c safe.directory=/src -C /src status --porcelain 2>/dev/null | wc -l) || GIT_DIRTY=null
    # 같은 OUT으로 다시 실행해도 앞 실행의 기록이 남게 덧붙인다
    { echo "=== bench.sh $* ==="; write_env; echo; } >>"$OUT/env.txt"
}

write_env() {
    echo "date_utc: $(date -u +%Y-%m-%dT%H:%M:%SZ)"
    echo "cpu_model: $(grep -m1 'model name' /proc/cpuinfo | cut -d: -f2- | sed 's/^ //')"
    echo "cpu_cores_visible: $(nproc)"
    echo "mem_total_kb (Docker VM): $(grep MemTotal /proc/meminfo | awk '{print $2}')"
    echo "cgroup_memory_max: $(cat /sys/fs/cgroup/memory.max 2>/dev/null || echo unknown)"
    echo "kernel: $(uname -r)"
    echo "os: $(. /etc/os-release && echo "$PRETTY_NAME")"
    echo "gcc: $(gcc --version | head -1)"
    echo "python: $(python3 --version 2>&1)"
    echo "tc: $(tc -V 2>&1 | head -1)"
    echo "server_build: make dist (-O2, sanitizer 없음, 정적 링크), same container as loadgen"
    echo "server_bin_sha256: $SRV_BIN_SHA"
    echo "server_src_sha256: $SRV_SRC_SHA"
    echo "loadgen_build: -O2, single thread epoll"
    echo "loadgen_src_sha256: $LG_SRC_SHA"
    echo "git_commit: $GIT_COMMIT"
    echo "git_dirty_files: $GIT_DIRTY"
    echo "nofile_limit: $(ulimit -n)"
    echo "policies: $POLICIES (0 FIFO, 1 CatchUp, 2 Deadline, 3 BudgetBurst, 4 Adaptive)"
    echo "reps: $REPS, duration_s: $DUR, max_retry: $MAX_RETRY"
    echo "phase_spread (s2, s3): $PHASE_SPREAD"
    echo "order: s2/s3 cells shuffled per rep with python random.Random(rep)"
    echo "netem: tc qdisc on lo (both directions pass lo, so delay and loss apply twice per round trip), seed = rep"
}

# netem 지연ms 손실% [흔들림ms] [시드] : 지연 · 손실 · 흔들림이 모두 0이면 규칙을 지운다.
# 시드를 주면 netem의 난수(손실 · 흔들림)가 회차마다 같은 값에서 시작한다. 패킷 순서가 정책마다
# 달라 완전히 같은 손실 패턴은 아니다. tc나 커널이 seed를 모르면 시드 없이 걸고 NETEM_SEED는 null.
netem() {
    local jit=${3:-0} seed=${4:-} args
    NETEM_SEED=null
    tc qdisc del dev lo root 2>/dev/null
    if [ "$1" != 0 ] || [ "$2" != 0 ] || [ "$jit" != 0 ]; then
        # limit: 기본 1000패킷이면 지연 동안 쌓인 패킷이 넘쳐 손실이 더해진다
        args=(delay "${1}ms" "${jit}ms" loss "${2}%" limit 100000)
        if [ -n "$seed" ] && tc qdisc add dev lo root netem "${args[@]}" seed "$seed" 2>/dev/null; then
            if tc qdisc show dev lo | grep -q "seed $seed"; then
                NETEM_SEED=$seed
                return 0
            fi
            tc qdisc del dev lo root 2>/dev/null
        fi
        tc qdisc add dev lo root netem "${args[@]}" || { log "netem 설정 실패"; return 1; }
    fi
}

start_server() { # 폴더
    "$SRV" --port $PORT --stats-interval 1 --quiet >"$1/server_stats.jsonl" 2>"$1/server_err.log" &
    SPID=$!
    for _ in $(seq 50); do
        grep -q '^listening' "$1/server_stats.jsonl" 2>/dev/null && return 0
        kill -0 $SPID 2>/dev/null || return 1
        sleep 0.1
    done
    return 1
}

# run_one 시나리오 회차 모드 봇수 지연ms 손실% [추가 loadgen 인자...]
# 정책은 POLICY, 지연 흔들림(jitter)은 JIT(ms, 기본 0)로 준다. JIT가 0이 아니면 회차 이름에 _jNN이 붙는다.
# ATTEMPT가 1 이상이면 앞 시도의 폴더를 _invalidN으로 옮겨 두고 같은 이름으로 다시 잰다.
run_one() {
    local scen=$1 rep=$2 mode=$3 bots=$4 delay=$5 loss=$6 jit=${JIT:-0} red=${RED:-4}
    shift 6
    local name d ramp status=ok lrc src la0 la1 jtag="" ktag="" start phase=0 seed
    [ "$jit" != 0 ] && jtag=$(printf '_j%02d' "$jit")
    # UDP 묶음에 넣는 입력 수(RED, 기본 4)가 기본과 다르면 회차 이름에 _kN이 붙는다
    [ "$red" != 4 ] && ktag="_k$red"
    name=$(printf '%s_p%d_b%04d_d%02d%s%s_l%s_r%d' "$mode" "$POLICY" "$bots" "$delay" "$jtag" "$ktag" "$loss" "$rep")
    d="$OUT/$scen/$name"
    if [ "$ATTEMPT" -gt 0 ] && [ -d "$d" ]; then
        rm -rf "${d}_invalid$ATTEMPT" && mv "$d" "${d}_invalid$ATTEMPT"
    else
        rm -rf "$d" "$d"_invalid*
    fi
    mkdir -p "$d"
    RUN_INDEX=$((RUN_INDEX + 1))
    case " $* " in *" --phase-spread "*) phase=1 ;; esac
    # 접속을 초당 약 400개로 나눠 연다(SYN 대기열이 넘쳐 재시도 지연이 섞이지 않게)
    ramp=$(( bots / 400 )); [ "$ramp" -lt 2 ] && ramp=2
    netem "$delay" "$loss" "$jit" "$rep" || status=netem_failed
    if [ "$status" = ok ] && ! start_server "$d"; then
        status=server_start_failed
    fi
    # Docker VM 전체의 1 · 5 · 15분 부하. 같은 기계의 다른 컨테이너가 돌면 여기서 드러난다.
    la0=$(cut -d' ' -f1-3 /proc/loadavg)
    start=$(date -u +%Y-%m-%dT%H:%M:%SZ)
    if [ "$status" = ok ]; then
        log "$scen $name 시작 (순번 $RUN_INDEX, 시도 $ATTEMPT, 측정 ${DUR}s, ramp ${ramp}s, loadavg $la0)"
        timeout $((DUR + ramp + WARMUP + 60)) "$LG" --port $PORT --bots "$bots" --mode "$mode" \
            --duration "$DUR" --ramp "$ramp" --warmup $WARMUP --seed "$rep" --input-policy "$POLICY" --redundancy "$red" \
            --out "$d/loadgen.json" "$@" 2>"$d/loadgen.log"
        lrc=$?
        if ! kill -0 $SPID 2>/dev/null; then
            wait $SPID; src=$?
            status="server_died_rc$src"
        else
            kill -TERM $SPID; wait $SPID; src=$?
            [ "$src" != 0 ] && status="server_rc$src"
        fi
        # loadgen 종료 코드(lg.h LG_EXIT_*): 3 UDP 묶기 실패 · UDP_REQUIRED 봇 있음, 4 경기 0개.
        # 결과 JSON은 남지만 측정으로 쓸 수 없는 회차라 ok로 적지 않는다.
        if [ "$lrc" != 0 ] && [ "$status" = ok ]; then
            case "$lrc" in
                3) status=loadgen_udp_failed ;;
                4) status=loadgen_no_match ;;
                *) status="loadgen_rc$lrc" ;;
            esac
        fi
    fi
    la1=$(cut -d' ' -f1-3 /proc/loadavg)
    seed=$NETEM_SEED # 아래에서 규칙을 지우면 null로 돌아간다
    netem 0 0
    printf '{"scenario":"%s","run":"%s","rep":%d,"mode":"%s","bots":%d,"delay_ms":%d,"jitter_ms":%d,"loss_pct":%s,"input_policy":%d,"input_redundancy":%d,"duration_s":%d,"ramp_s":%d,"warmup_s":%d,"status":"%s","extra_args":"%s","loadavg_start":"%s","loadavg_end":"%s","run_index":%d,"attempt":%d,"start_utc":"%s","phase_spread":%d,"netem_seed":%s,"git_commit":"%s","git_dirty_files":%s,"server_bin_sha256":"%s","server_src_sha256":"%s","loadgen_src_sha256":"%s"}\n' \
        "$scen" "$name" "$rep" "$mode" "$bots" "$delay" "$jit" "$loss" "$POLICY" "$red" "$DUR" "$ramp" "$WARMUP" \
        "$status" "$*" "$la0" "$la1" "$RUN_INDEX" "$ATTEMPT" "$start" "$phase" "$seed" \
        "$GIT_COMMIT" "$GIT_DIRTY" "$SRV_BIN_SHA" "$SRV_SRC_SHA" "$LG_SRC_SHA" >"$d/meta.json"
    # 유효 조건(summarize.py validity): 어기면 status가 stalled가 되고 까닭이 invalid_reasons에 적힌다
    status=$(python3 "$SUMMARIZE" --validate "$d") || { log "유효 조건 검사 실패: $d"; status=validate_failed; }
    log "$scen $name 끝: $status $(tail -1 "$d/loadgen.log" 2>/dev/null)"
    if [ "$status" != ok ] && [ "$scen" != S1 ]; then
        RETRY+=("$POLICY $jit $red $scen $rep $mode $bots $delay $loss $*")
    fi
    sleep 2
}

selfcheck() {
    # 봇 2개(한 경기)로 도구가 상식적인 값을 내는지: 입력 반영 지연은 진행 간격 안팎,
    # netem 20ms를 넣으면 RTT가 약 40ms 늘어야 한다.
    local saved=$DUR
    DUR=${SC_DUR:-20}
    for rep in $(seq "$REPS"); do
        for POLICY in $POLICIES; do
            for mode in tcp udp; do
                for delay in 0 20; do
                    run_one selfcheck "$rep" $mode 2 $delay 0
                done
            done
        done
    done
    # 다시 하기 경로: 1점 경기를 여러 번 하는지, 다시 한 경기에서도 입력 지연이 그대로인지.
    # udp는 묶음에 앞 경기 입력이 섞이면 3진행 늦게 굳어서 따로 본다.
    for POLICY in $POLICIES; do
        for mode in tcp udp; do
            run_one selfcheck_rematch 1 $mode 2 0 0 --win-score 1
        done
    done
    DUR=$saved
}

s1() {
    for rep in $(seq "$REPS"); do
        for POLICY in $POLICIES; do
            for bots in 100 500 1000 2000 4000; do
                run_one S1 "$rep" tcp $bots 0 0
            done
        done
    done
}

# s2 · s3는 바로 재지 않고 칸만 모은다. run_cells가 회차마다 섞어서 잰다.
cells_s2() {
    local pol loss mode
    for pol in $POLICIES; do
        for loss in 0 1 5; do
            for mode in tcp udp; do
                CELLS+=("S2 $mode 20 $loss 0 $pol")
            done
        done
    done
}

# 지연이 흔들리면 입력 도착 시각이 진행 경계를 넘나든다: 입력 큐 규칙이 드러나는 조건.
cells_s3() {
    local pol jit mode
    for pol in $POLICIES; do
        for jit in 5 10; do
            for mode in tcp udp; do
                CELLS+=("S3 $mode 20 0 $jit $pol")
            done
        done
    done
}

# 입력을 겹쳐 보내는 개수: UDP 묶음에 방금 입력만(1) · 직전 1개 더(2) · 직전 3개 더(4, 기본)를 넣는다.
# 손실이 있을 때 겹쳐 보내기가 얼마나 메우는지와 그 값(올려 보내는 바이트)을 본다.
cells_s4() {
    local pol loss red
    for pol in $POLICIES; do
        for loss in 1 5; do
            for red in 1 2 4; do
                CELLS+=("S4 udp 20 $loss 0 $pol $red")
            done
        done
    done
}

# 지연 크기: 한 방향 5 · 20 · 50ms(왕복 10 · 40 · 100ms), 손실 1%. 지연이 커질 때 응답 시간이 어떻게 느는지 본다.
cells_s5() {
    local pol delay mode
    for pol in $POLICIES; do
        for delay in 5 20 50; do
            for mode in tcp udp; do
                CELLS+=("S5 $mode $delay 1 0 $pol")
            done
        done
    done
}

# 모은 칸(봇 200)을 회차마다 회차 번호를 시드로 섞어 잰다. 시드가 고정이라 다시 실행해도 순서가 같다.
run_cells() {
    [ ${#CELLS[@]} -eq 0 ] && return
    local rep cell scen mode delay loss jit red order extra=()
    [ "$PHASE_SPREAD" = 1 ] && extra=(--phase-spread)
    for rep in $(seq "$REPS"); do
        mapfile -t order < <(printf '%s\n' "${CELLS[@]}" | python3 -c '
import random, sys
cells = sys.stdin.read().splitlines()
random.Random(int(sys.argv[1])).shuffle(cells)
print("\n".join(cells))' "$rep")
        log "회차 $rep 순서(${#order[@]}칸): $(printf '[%s] ' "${order[@]}")"
        for cell in "${order[@]}"; do
            read -r scen mode delay loss jit POLICY red <<<"$cell"
            JIT=$jit RED=${red:-4} run_one "$scen" "$rep" "$mode" 200 "$delay" "$loss" "${extra[@]}"
        done
    done
}

# 무효 · 실패 회차를 같은 시드로 다시 잰다. 다시 잰 것이 또 무효면 MAX_RETRY번까지 되풀이한다.
retry_invalid() {
    local first=${#RETRY[@]} reruns=0 round entry pending jit red scen rep mode bots delay loss extra
    for round in $(seq "$MAX_RETRY"); do
        [ ${#RETRY[@]} -eq 0 ] && break
        pending=("${RETRY[@]}")
        RETRY=()
        log "무효 회차 ${#pending[@]}개를 다시 잰다 (${round}번째)"
        for entry in "${pending[@]}"; do
            read -r POLICY jit red scen rep mode bots delay loss extra <<<"$entry"
            # shellcheck disable=SC2086  # extra는 loadgen 인자 여러 개다
            ATTEMPT=$round JIT=$jit RED=$red run_one "$scen" "$rep" "$mode" "$bots" "$delay" "$loss" $extra
            reruns=$((reruns + 1))
        done
    done
    log "무효 회차: 처음 ${first}개, 다시 잰 횟수 ${reruns}번, 끝까지 무효 ${#RETRY[@]}개"
    for entry in "${RETRY[@]}"; do
        log "  끝까지 무효: $entry"
    done
}

setup "$@"
for what in "$@"; do
    case $what in
    selfcheck) selfcheck ;;
    s1) s1 ;;
    s2) cells_s2 ;;
    s3) cells_s3 ;;
    s4) cells_s4 ;;
    s5) cells_s5 ;;
    all) selfcheck; s1; cells_s2; cells_s3 ;;
    *) log "알 수 없는 시나리오: $what"; exit 2 ;;
    esac
done
run_cells
retry_invalid
python3 "$SUMMARIZE" "$OUT"
