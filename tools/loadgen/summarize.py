#!/usr/bin/env python3
"""summarize.py - docs/report-data/의 회차별 원자료를 summary.csv · summary_agg.csv · tables.md로 모은다.

회차 폴더 하나 = meta.json(조건) + loadgen.json(도구 측정) + server_stats.jsonl(서버 1초 줄).
서버 줄은 loadgen의 측정 구간(window_unix_ms) 안에 끝나는 줄만 쓴다: 접속을 여는 동안과
끝난 뒤 정리하는 동안의 값이 섞이지 않게 한다.

집계 규칙:
- 유효 조건(validity)을 어긴 회차는 status가 stalled다. 평균 · 합친 분위수 · 짝 비교는 status가
  ok인 회차만 쓴다.
- 조건의 분위수는 정상 회차의 히스토그램 칸을 합쳐 hist.c와 같은 규칙으로 구한다. 회차별 분위수의
  평균이 아니다.
- 표본 비율이 q보다 낮으면 q 분위수는 "판정 불가"다: 빠진 표본이 모두 위쪽일 수 있다.

  python3 summarize.py <report-data 폴더>
  python3 summarize.py --validate <회차 폴더>   (bench.sh가 회차마다 부른다: meta.json에 status와
                                               invalid_reasons를 적고 status를 출력한다)
"""
import csv
import json
import math
import os
import statistics
import sys

TICK_MS = 1000 / 30        # 한 진행 간격(33.3ms). 이보다 긴 멈춤이 있으면 무효 회차다
FEEDBACK_TICKS = 15        # INPUT_FEEDBACK 주기(진행). 피드백 구간 하나 = 플레이어 진행 15번
INTERP_DELAY_MS = 100      # Unity 클라이언트의 고정 보간 지연(GameManager.interpolationDelay 0.1초)
VALIDITY_EXEMPT = ("S1",)  # 규모 시나리오는 버린 진행 · 송신 밀림이 재려는 결과라 무효로 보지 않는다
POLICY_NAMES = {0: "FIFO", 1: "CatchUp", 2: "Deadline", 3: "BudgetBurst", 4: "Adaptive"}
# 양쪽 95% 신뢰구간의 t(0.975, 자유도). NIST/SEMATECH e-Handbook 1.3.6.7.2절 표. 자유도가 9를 넘으면
# 9의 값을 쓴다(구간이 조금 넓게 나오는 쪽).
T975 = {1: 12.706, 2: 4.303, 3: 3.182, 4: 2.776, 5: 2.571, 6: 2.447, 7: 2.365, 8: 2.306, 9: 2.262}
# 분모가 "보낸 입력"인 히스토그램: 표본 비율이 q보다 낮으면 q 분위수를 정할 수 없다
COVERAGE_HISTS = ("lat_cum", "lat", "wait", "outside")
# 회차 행에 칸째로 들고 다니는 히스토그램(조건 분위수를 합친 칸에서 구할 때 쓴다): 이름 → JSON 키
POOL_HISTS = {"lat_cum": "input_latency_cum_ms", "lat": "input_latency_ms",
              "wait": "input_wait_ms", "outside": "input_outside_ms",
              "interval": "state_interval_ms", "rtt": "rtt_ms", "send_lag": "input_send_lag_ms"}
META_COLS = ["run_index", "attempt", "start_utc", "git_commit", "git_dirty_files",
             "server_bin_sha256", "server_src_sha256", "loadgen_src_sha256", "netem_seed"]
BW_COLS = ["bw_tcp_up_bps", "bw_tcp_up_fps", "bw_tcp_up_size", "bw_tcp_down_bps", "bw_tcp_down_fps",
           "bw_tcp_down_size", "bw_udp_up_bps", "bw_udp_up_pps", "bw_udp_up_size",
           "bw_udp_down_bps", "bw_udp_down_pps", "bw_udp_down_size", "bw_up_bps", "bw_down_bps"]

RUN_COLS = [
    "scenario", "run", "rep", "mode", "input_policy", "bots", "delay_ms", "jitter_ms", "loss_pct", "input_redundancy", "status",
    "invalid_reasons", "phase_spread", *META_COLS,
    "loadavg_start", "loadavg_end",
    "conn_ok", "conn_fail", "dropped", "udp_bound", "udp_bind_failed", "matches_started",
    "window_s", "inputs_sent", "states_rx",
    "lat_cum_n", "lat_cum_mean", "lat_cum_p50", "lat_cum_p95", "lat_cum_p99", "lat_cum_max",
    "cum_coverage", "lat_cum_untracked",
    "lat_n", "lat_mean", "lat_p50", "lat_p95", "lat_p99", "lat_max",
    "ack_coverage",
    "int_p50", "int_p95", "int_p99", "int_max", "state_gap_over_100ms_pct", "tick_skip_ratio",
    "states_reordered",
    "ack_sequence_skips", "ack_observations", "rtt_n", "rtt_mean", "rtt_p50", "rtt_p99",
    "send_lag_p99", "send_lag_max",
    "send_lag_all_max", "late_tick_all", "tool_cpu", "srv_lines", "srv_conns_max", "srv_ticks",
    "srv_ticks_dropped",
    "srv_tick_us_p99_med", "srv_tick_us_p99_max", "srv_tick_us_max", "srv_loop_us_p99_med",
    "srv_rss_kb_max", "srv_cpu", "srv_udp_tx_dropped", *BW_COLS,
    "feedback_samples", "feedback_intervals", "fb_ticks", "queue_depth_mean", "queue_depth_max",
    "queue_depth_window_mean", "queue_depth_window_max",
    "wait_n", "wait_mean", "wait_p50", "wait_p95", "wait_p99", "wait_max",
    "align_p50", "align_mean", "queue_wait_mean", "queue_wait_p99",
    "outside_mean", "outside_p50", "outside_p99", "other_mean",
    "tick_late_n", "tick_late_p50", "tick_late_p99", "tick_late_max", "pongs_rx_udp",
    "applied_total", "repeated_total", "extra_total", "late_dropped_total", "overflow_dropped_total",
    "stopped_total", "repeated_pk", "extra_pk", "stopped_pk", "late_dropped_pk", "overflow_dropped_pk",
    "dropped_input_pct",
    "paddle_err_pk", "paddle_err_nonzero_pct", "paddle_err_max", "paddle_err_stale",
]

# 회차 평균 · 최소 · 최대를 낼 열(같은 조건의 정상 회차끼리)
AGG_COLS = [
    "conn_ok", "matches_started",
    "lat_cum_mean", "lat_cum_p50", "lat_cum_p95", "lat_cum_p99", "lat_cum_max", "cum_coverage",
    "lat_mean", "lat_p50", "lat_p95", "lat_p99", "lat_max", "ack_coverage", "int_p50",
    "int_p99", "int_max", "state_gap_over_100ms_pct", "tick_skip_ratio", "rtt_mean", "rtt_p50",
    "rtt_p99", "send_lag_p99",
    "send_lag_all_max", "late_tick_all", "ack_sequence_skips", "tool_cpu",
    "srv_ticks_dropped", "srv_tick_us_p99_med", "srv_tick_us_p99_max", "srv_tick_us_max",
    "srv_rss_kb_max", "srv_cpu", *BW_COLS,
    "queue_depth_mean", "queue_depth_max", "queue_depth_window_mean", "queue_depth_window_max",
    "wait_mean", "wait_p50", "wait_p99", "align_p50", "align_mean", "queue_wait_mean", "queue_wait_p99",
    "outside_mean", "other_mean",
    "tick_late_p99", "tick_late_max",
    "applied_total", "repeated_total", "extra_total", "late_dropped_total", "overflow_dropped_total",
    "stopped_total", "repeated_pk", "extra_pk", "stopped_pk", "late_dropped_pk", "overflow_dropped_pk",
    "dropped_input_pct",
    "paddle_err_pk", "paddle_err_nonzero_pct", "paddle_err_max",
]
# 조건의 분위수(합친 칸)를 summary_agg.csv에 싣는 히스토그램과 분위수
POOLED_AGG = [(h, q) for h in ("lat_cum", "lat") for q in (0.5, 0.95, 0.99)]
# input_redundancy는 맨 뒤에 둔다: 앞 자리 번호(k[0]-k[6])를 쓰는 표 코드가 그대로 맞는다
GROUP = ["scenario", "mode", "bots", "delay_ms", "loss_pct", "jitter_ms", "input_policy", "input_redundancy"]


def hist_quantile(h, q):
    """hist.c hist_quantile_ms와 같은 규칙: 순위는 올림, 그 칸의 위쪽 끝, max보다 크면 max.
    표본이 없으면 None."""
    count = h.get("count") or 0
    if not count:
        return None
    rank = int(count * q)
    if rank < count * q:
        rank += 1
    rank = max(rank, 1)
    bin_ns = round(h.get("bin_ms", 0.1) * 1e6)
    seen = 0
    for i, n in sorted(h["bins"]):
        seen += n
        if seen >= rank:
            return round(min((i + 1) * bin_ns / 1e6, h["max"]), 3)
    return h["max"]  # 넘침 칸


def pool_hists(hs):
    """여러 회차의 히스토그램을 칸끼리 더한다. 평균은 회차의 합(평균 x 개수)을 더해 구한다."""
    bins, count, overflow, top, total = {}, 0, 0, 0.0, 0.0
    for h in hs:
        if not h.get("count"):
            continue
        for i, n in h["bins"]:
            bins[i] = bins.get(i, 0) + n
        count += h["count"]
        overflow += h.get("overflow", 0)
        top = max(top, h["max"])
        total += h["mean"] * h["count"]
    return {"count": count, "bins": sorted(bins.items()), "max": top, "overflow": overflow,
            "bin_ms": hs[0].get("bin_ms", 0.1) if hs else 0.1,
            "mean": total / count if count else None}


def share_over(h, ms):
    """히스토그램에서 ms 이상인 칸의 표본 비율 %. 칸이 없으면 빈칸."""
    if not h or not h.get("count") or "bins" not in h:
        return ""
    first = round(ms / h.get("bin_ms", 0.1))
    over = sum(n for i, n in h["bins"] if i >= first) + h.get("overflow", 0)
    return round(100 * over / h["count"], 3)


def server_row(path, win):
    rows = []
    if not os.path.exists(path):
        return {}
    with open(path, encoding="utf-8") as f:
        for line in f:
            line = line.strip()
            if not line.startswith("{"):
                continue
            try:
                d = json.loads(line)
            except json.JSONDecodeError:
                continue
            # 구간 [ts - interval, ts]가 측정 구간 안에 들어간 줄만
            if win and d["ts_ms"] - d["interval_ms"] >= win[0] - 50 and d["ts_ms"] <= win[1] + 50:
                rows.append(d)
    if not rows:
        return {"srv_lines": 0}
    p99s = [r["tick_us_p99"] for r in rows if r["tick_samples"] > 0]
    loops = [r["loop_us_p99"] for r in rows if r["loop_samples"] > 0]
    ms = sum(r["interval_ms"] for r in rows)
    out = {
        "srv_lines": len(rows),
        "srv_conns_max": max(r["conns"] for r in rows),
        "srv_ticks": sum(r["ticks"] for r in rows),
        "srv_ticks_dropped": sum(r["ticks_dropped"] for r in rows),
        # 표본이 없는 값은 0이 아니라 빈칸(없음)
        "srv_tick_us_p99_med": statistics.median(p99s) if p99s else "",
        "srv_tick_us_p99_max": max(p99s) if p99s else "",
        "srv_tick_us_max": max(r["tick_us_max"] for r in rows),
        "srv_loop_us_p99_med": statistics.median(loops) if loops else "",
        "srv_rss_kb_max": max(r["rss_kb"] for r in rows),
        "srv_cpu": round(sum(r["cpu_user_ms"] + r["cpu_sys_ms"] for r in rows) / ms, 4) if ms else "",
        "srv_udp_tx_dropped": sum(r.get("udp_tx_dropped", 0) for r in rows),
    }
    # 대역: 접속한 플레이어 1명 · 1초당. 분모는 서버 줄마다 접속 수 x 줄 길이를 더한 플레이어-초.
    # 올림 = 클라이언트 → 서버(서버가 받은 것), 내림 = 서버 → 클라이언트(서버가 보낸 것).
    # 서버가 소켓에서 읽고 쓴 애플리케이션 바이트다(IP · TCP · UDP 헤더와 TCP 재전송은 들어 있지 않다).
    player_s = sum(r["conns"] * r["interval_ms"] for r in rows) / 1000

    def total(key):
        return sum(r.get(key, 0) for r in rows)

    for name, bytes_key, count_key, unit in (
            ("tcp_up", "tcp_rx_bytes", "tcp_rx_frames", "fps"),
            ("tcp_down", "tcp_tx_bytes", "tcp_tx_frames", "fps"),
            ("udp_up", "udp_rx_bytes", "udp_rx_datagrams", "pps"),
            ("udp_down", "udp_tx_bytes", "udp_tx_datagrams", "pps")):
        b, n = total(bytes_key), total(count_key)
        out[f"bw_{name}_bps"] = round(b / player_s, 1) if player_s else ""
        out[f"bw_{name}_{unit}"] = round(n / player_s, 2) if player_s else ""
        out[f"bw_{name}_size"] = round(b / n, 2) if n else ""
    if player_s:
        out["bw_up_bps"] = round((total("tcp_rx_bytes") + total("udp_rx_bytes")) / player_s, 1)
        out["bw_down_bps"] = round((total("tcp_tx_bytes") + total("udp_tx_bytes")) / player_s, 1)
    return out


def load_run(run_dir):
    """(meta, loadgen 결과 또는 None, 측정 구간의 서버 값)."""
    with open(os.path.join(run_dir, "meta.json"), encoding="utf-8") as f:
        meta = json.load(f)
    lg = None
    lg_path = os.path.join(run_dir, "loadgen.json")
    if os.path.exists(lg_path):
        with open(lg_path, encoding="utf-8") as f:
            lg = json.load(f)
    srv = server_row(os.path.join(run_dir, "server_stats.jsonl"),
                     lg.get("window_unix_ms") if lg else None)
    return meta, lg, srv


def validity(meta, lg, srv):
    """이 회차를 측정으로 쓸 수 없는 까닭 목록. 비어 있으면 유효하다.

    유효 조건: 도구 · 서버가 정상으로 끝남, UDP 묶기 실패 0, 측정 구간에 서버가 버린 진행 0,
    tick_late 최대와 도구 송신 밀림 최대(실행 전체)가 한 진행 간격(33.3ms) 이하.
    한 진행을 넘는 멈춤은 큐 상태를 바꿔 그 뒤 응답 시간을 진행 단위로 흔든다.
    S1(규모)은 버린 진행 · 밀림이 재려는 결과라 종료 상태만 본다."""
    reasons = []
    status = meta.get("status", "")
    if status not in ("", "ok", "stalled"):
        reasons.append(f"status={status}")
    if meta.get("scenario") in VALIDITY_EXEMPT:
        return reasons
    dropped = srv.get("srv_ticks_dropped", "")
    if dropped != "" and dropped > 0:
        reasons.append(f"ticks_dropped={dropped}")
    if lg:
        for key, label in (("tick_late_ms", "tick_late_max_ms"),
                           ("input_send_lag_all_ms", "send_lag_all_max_ms")):
            h = lg.get(key)
            if h and h.get("count") and h["max"] > TICK_MS:
                reasons.append(f"{label}={h['max']}")
        udp = lg.get("udp", {})
        failed = udp.get("bind_failed", udp.get("fallback_tcp", 0))
        if failed:
            reasons.append(f"udp_bind_failed={failed}")
        # 접속에 실패했거나 접속 뒤 끊긴 봇이 있으면 경기 수가 조건과 다르다
        conn = lg.get("connect", {})
        lost = (conn.get("fail") or 0) + (conn.get("dropped_after_welcome") or 0)
        if lost:
            reasons.append(f"conn_lost={lost}")
    return reasons


def final_status(status, reasons):
    """실패 이름(loadgen_rc1 등)은 그대로 두고, 끝까지 돈 회차만 ok 또는 stalled로 가른다."""
    if status in ("ok", "stalled"):
        return "stalled" if reasons else "ok"
    return status


def validate_run(run_dir):
    """bench.sh용: 회차 폴더의 meta.json에 status와 invalid_reasons를 적고 status를 돌려준다."""
    meta, lg, srv = load_run(run_dir)
    reasons = validity(meta, lg, srv)
    meta["status"] = final_status(meta.get("status", ""), reasons)
    meta["invalid_reasons"] = reasons
    with open(os.path.join(run_dir, "meta.json"), "w", encoding="utf-8") as f:
        f.write(json.dumps(meta, ensure_ascii=False, separators=(",", ":")) + "\n")
    return meta["status"]


def run_row(run_dir):
    meta, lg, srv = load_run(run_dir)
    row = {k: meta.get(k, "") for k in ["scenario", "run", "rep", "mode", "bots", "delay_ms",
                                        "loss_pct", "status", "loadavg_start", "loadavg_end"]}
    # 무효로 다시 잰 시도는 폴더 이름(_invalidN)으로 구분한다
    folder = os.path.basename(os.path.normpath(run_dir))
    if row["run"] and folder != row["run"] and folder.startswith(str(row["run"])):
        row["run"] = folder
    row["jitter_ms"] = meta.get("jitter_ms", 0)  # 흔들림 조건 전의 회차에는 없다(= 0)
    row["input_policy"] = meta.get("input_policy", 1)  # historical server was CatchUp
    row["input_redundancy"] = meta.get("input_redundancy", 4)  # UDP 묶음 입력 수. 옛 회차는 명세의 4
    for key in META_COLS + ["phase_spread"]:
        value = meta.get(key)
        row[key] = value if value is not None else ""
    # 유효 조건은 원자료로 다시 따진다: bench가 적기 전의 옛 회차도 같은 규칙으로 가른다
    reasons = validity(meta, lg, srv)
    row["status"] = final_status(row["status"], reasons)
    row["invalid_reasons"] = ";".join(reasons)
    if lg is None:
        return row
    row["input_policy"] = meta.get("input_policy", lg.get("config", {}).get("input_policy", 1))
    if "phase_spread" in lg.get("config", {}):
        row["phase_spread"] = lg["config"]["phase_spread"]
    w = lg["window"]

    def hv(name, key):
        """히스토그램 값. 히스토그램이 없거나 표본이 0이면 빈칸(옛 형식은 표본 0에 0을 적었다)."""
        h = lg.get(name)
        return h[key] if h is not None and h.get("count") else ""

    def count(name):
        h = lg.get(name)
        return h["count"] if h is not None else ""

    row["_hists"] = {short: lg[name] for short, name in POOL_HISTS.items() if lg.get(name) is not None}
    row.update({
        "conn_ok": lg["connect"]["ok"], "conn_fail": lg["connect"]["fail"],
        "dropped": lg["connect"]["dropped_after_welcome"],
        "udp_bound": lg["udp"]["bound"],
        # Older runs fell back to TCP after a failed bind; that count is the same bind failures.
        "udp_bind_failed": lg["udp"].get("bind_failed", lg["udp"].get("fallback_tcp", "")),
        "matches_started": lg["matches_started"], "window_s": lg["window_s"],
        "inputs_sent": w["inputs_sent"], "states_rx": w["states_rx"],
        "lat_n": count("input_latency_ms"),
        "lat_cum_n": count("input_latency_cum_ms"),
        "lat_cum_untracked": w.get("latency_cum_untracked", ""),
        "state_gap_over_100ms_pct": share_over(lg.get("state_interval_ms"), INTERP_DELAY_MS),
        "tick_skip_ratio": w["tick_skip_ratio"] if w.get("tick_skip_ratio") is not None else "",
        "states_reordered": w["states_reordered"],
        "ack_sequence_skips": w.get("ack_sequence_skips", w.get("inputs_unreflected", "")),
        "ack_observations": w.get("ack_observations",
                                  lg["input_latency_ms"]["count"] + w.get("latency_untracked", 0)),
        "rtt_n": count("rtt_ms"),
        "send_lag_all_max": hv("input_send_lag_all_ms", "max"),
        "late_tick_all": lg["inputs_late_tick_all"],
        "tool_cpu": lg["tool"]["cpu_util"],
    })
    # 지연 분해용 값(서버 안 대기 · 진행 맞춤 · 큐 대기 · 진행 지연)과 누적 확인 응답이 생기기 전
    # 회차에는 히스토그램이 없다: 빈칸(없음)
    for prefix, name, keys in (
            ("lat_cum", "input_latency_cum_ms", ("mean", "p50", "p95", "p99", "max")),
            ("lat", "input_latency_ms", ("mean", "p50", "p95", "p99", "max")),
            ("int", "state_interval_ms", ("p50", "p95", "p99", "max")),
            ("rtt", "rtt_ms", ("mean", "p50", "p99")),
            ("send_lag", "input_send_lag_ms", ("p99", "max")),
            ("wait", "input_wait_ms", ("mean", "p50", "p95", "p99", "max")),
            ("align", "input_align_ms", ("p50", "mean")),
            ("queue_wait", "input_queue_ms", ("mean", "p99")),
            ("outside", "input_outside_ms", ("mean", "p50", "p99")),
            ("tick_late", "tick_late_ms", ("p50", "p99", "max"))):
        for key in keys:
            row[f"{prefix}_{key}"] = hv(name, key)
    row["wait_n"] = count("input_wait_ms")
    row["tick_late_n"] = count("tick_late_ms")
    # 표본 비율: 측정 구간에 보낸 입력 중 응답 시간 표본이 된 몫. 누적 확인(cum_coverage)은 결과가 보인
    # 모든 번호, 정확한 번호(ack_coverage)는 STATE가 명시한 번호만이라 건너뛴 만큼 낮다
    sent = w["inputs_sent"]
    row["ack_coverage"] = round(row["lat_n"] / sent, 4) if sent else ""
    row["cum_coverage"] = round(row["lat_cum_n"] / sent, 4) if sent and row["lat_cum_n"] != "" else ""
    # 평균으로 닫는 분해: 정확한 번호 응답 평균 = 서버 대기 평균 + RTT 평균 + 기타.
    # 분위수는 더해지지 않으므로 평균으로만 한다
    parts = [row["lat_mean"], row["wait_mean"], row["rtt_mean"]]
    row["other_mean"] = round(parts[0] - parts[1] - parts[2], 3) if "" not in parts else ""
    feedback = lg.get("input_feedback", {})
    for key in ("samples", "intervals"):
        row["feedback_" + key] = feedback.get(key, "")
    for key in ("queue_depth_mean", "queue_depth_max", "queue_depth_window_mean",
                "queue_depth_window_max", "applied_total", "repeated_total",
                "extra_total", "late_dropped_total", "overflow_dropped_total", "stopped_total"):
        value = feedback.get(key)
        row[key] = value if value is not None else ""
    # 피드백 계수의 분모. 진행당 비율은 피드백 구간의 플레이어 진행 수(구간 x 15),
    # 버린 입력 비율은 그 구간에 서버가 처리를 끝낸 입력(반영 + 늦어서 버림 + 넘쳐서 버림)이다
    fb_ticks = feedback.get("intervals", 0) * FEEDBACK_TICKS if feedback.get("intervals") else 0
    row["fb_ticks"] = fb_ticks if fb_ticks else ""
    for key in ("repeated", "extra", "stopped", "late_dropped", "overflow_dropped"):
        value = row[key + "_total"]
        row[key + "_pk"] = round(1000 * value / fb_ticks, 2) if fb_ticks and value != "" else ""
    handled = [row["applied_total"], row["late_dropped_total"], row["overflow_dropped_total"]]
    row["dropped_input_pct"] = (round(100 * (handled[1] + handled[2]) / sum(handled), 3)
                                if "" not in handled and sum(handled) else "")
    row["pongs_rx_udp"] = w.get("pongs_rx_udp", "")
    # 패들 위치 오차: 비교한 플레이어 진행 1000번당 어긋난 px, 오차가 있던 STATE 비율 %, 한 STATE 최대 px.
    # 이 값이 생기기 전 회차에는 없다(빈칸)
    pe = lg.get("paddle_error")
    has_pe = pe is not None and pe.get("ticks")
    row["paddle_err_pk"] = round(1000 * pe["sum_px"] / pe["ticks"], 2) if has_pe else ""
    row["paddle_err_nonzero_pct"] = round(100 * pe["nonzero_states"] / pe["states"], 2) if has_pe else ""
    row["paddle_err_max"] = pe["max_px"] if has_pe else ""
    # 확인 번호가 링 밖으로 밀릴 만큼 멈춘 STATE 수(최근 입력으로 비교). 입력이 계속 버려지는 상태의 신호
    row["paddle_err_stale"] = pe.get("stale_ack_states", "") if has_pe else ""
    row.update(srv)
    return row


def ok_runs(rs):
    return [r for r in rs if r.get("status") == "ok"]


def values(rs, col, scale=1.0):
    """정상 회차의 값 목록(빈칸 제외)."""
    return [float(r[col]) * scale for r in ok_runs(rs) if r.get(col, "") != ""]


def fmt(value, digits, plus=False):
    """소수 digits자리 글자. 반올림해서 0이 되는 음수는 -0.0이 아니라 0.0으로 쓴다."""
    text = f"{value:+.{digits}f}" if plus else f"{value:.{digits}f}"
    if float(text) == 0:
        text = ("+" if plus else "") + f"{0:.{digits}f}"
    return text


def spread(value, per_run, digits):
    """값, 회차가 여럿이고 값이 다르면 괄호에 회차 최소-최대(음수가 있으면 띄어 쓴다)."""
    text, lo, hi = (fmt(v, digits) for v in (value, min(per_run), max(per_run)))
    if len(per_run) == 1 or lo == hi == text:
        return text
    sep = " - " if lo.startswith("-") or hi.startswith("-") else "-"
    return f"{text} ({lo}{sep}{hi})"


def cell(rs, col, digits=1, scale=1.0):
    """정상 회차의 평균, 괄호에 회차 최소-최대. 값이 없으면 없음."""
    vals = values(rs, col, scale)
    if not vals:
        return "없음"
    return spread(statistics.fmean(vals), vals, digits)


def pooled_quantile(rs, hist, q):
    """정상 회차의 칸을 합쳐 구한 조건의 q 분위수.
    (값, 회차별 값 목록)을 돌려준다. 칸이 없으면 "없음", 표본 비율이 q보다 낮으면 "판정 불가"."""
    pairs = [(r, r.get("_hists", {}).get(hist)) for r in ok_runs(rs)]
    pairs = [(r, h) for r, h in pairs if h is not None and (not h.get("count") or "bins" in h)]
    hs = [h for _, h in pairs if h.get("count")]
    if not hs:
        return "없음"
    pooled = pool_hists(hs)
    if hist in COVERAGE_HISTS:
        sent = sum(r["inputs_sent"] for r, _ in pairs if r.get("inputs_sent", "") != "")
        if sent and pooled["count"] / sent < q:
            return "판정 불가"
    return hist_quantile(pooled, q), [hist_quantile(h, q) for h in hs]


def qcell(rs, hist, q, digits=1):
    """합친 칸의 분위수, 괄호에 회차별 분위수의 최소-최대. 없음 · 판정 불가는 글자 그대로."""
    result = pooled_quantile(rs, hist, q)
    if isinstance(result, str):
        return result
    return spread(result[0], result[1], digits)


def paired_diff(rs_x, rs_base, col):
    """같은 회차 번호(같은 시드)끼리 d = 정책 X - 기준. 둘 다 정상인 회차만 짝이 된다.
    (짝 수 n, d의 평균, 95% 신뢰구간 반폭 t(0.975, n-1) x sd / sqrt(n)). n이 2보다 작으면 반폭은 None."""
    base = {r["rep"]: float(r[col]) for r in ok_runs(rs_base) if r.get(col, "") != ""}
    mine = {r["rep"]: float(r[col]) for r in ok_runs(rs_x) if r.get(col, "") != ""}
    ds = [mine[rep] - base[rep] for rep in mine if rep in base]
    n = len(ds)
    if n == 0:
        return 0, None, None
    mean = statistics.fmean(ds)
    if n < 2:
        return n, mean, None
    return n, mean, T975[min(n - 1, 9)] * statistics.stdev(ds) / math.sqrt(n)


def paired_cells(rs_x, rs_base, col, digits=1):
    """짝 비교 칸 둘: "평균 차이 ± 반폭 (n=짝 수)"와 신뢰구간이 0을 빼는지."""
    n, mean, half = paired_diff(rs_x, rs_base, col)
    if n == 0:
        return "없음", "판정 불가"
    if half is None:
        return f"{fmt(mean, digits, True)} (n=1, 구간 없음)", "판정 불가"
    return (f"{fmt(mean, digits, True)} ± {half:.{digits}f} (n={n})",
            "예" if abs(mean) > half else "아니오")


def reps_cell(rs):
    return f"{len(ok_runs(rs))}/{len(rs)}"


def policy_label(k):
    return f"{k[6]} {POLICY_NAMES[k[6]]}" if k[6] in POLICY_NAMES else str(k[6])


def cond_label(k):
    return f"흔들림 {k[5]}ms" if k[0] == "S3" else f"손실 {k[4]}%"


def table(items, cols):
    """cols = (머리글, 칸 함수(조건 키, 회차 목록)) 목록 → 마크다운 표 줄."""
    out = ["| " + " | ".join(head for head, _ in cols) + " |", "|" + "---|" * len(cols)]
    for k, rs in items:
        out.append("| " + " | ".join(str(fn(k, rs)) for _, fn in cols) + " |")
    return out


def mean_col(head, col, digits=1, scale=1.0):
    return head, lambda k, rs: cell(rs, col, digits, scale)


def q_col(head, hist, q, digits=1):
    return head, lambda k, rs: qcell(rs, hist, q, digits)


KEY_COLS = [("정책", lambda k, rs: policy_label(k)), ("조건", lambda k, rs: cond_label(k)),
            ("방식", lambda k, rs: k[1])]


def main_table(items, cond_head, cond_fn):
    """S2 · S3 주 표: 누적 확인 응답(주 지표), 정확한 번호 응답, 버린 입력, 패들 위치 오차, 보간 추정."""
    return table(items, [
        ("정책", lambda k, rs: policy_label(k)), (cond_head, cond_fn), ("방식", lambda k, rs: k[1]),
        ("정상 회차 / 시도", lambda k, rs: reps_cell(rs)),
        mean_col("누적 확인 응답 평균 ms", "lat_cum_mean"),
        q_col("누적 확인 응답 p50 ms", "lat_cum", 0.5),
        q_col("누적 확인 응답 p95 ms", "lat_cum", 0.95),
        q_col("누적 확인 응답 p99 ms", "lat_cum", 0.99),
        mean_col("누적 확인 표본 비율 %", "cum_coverage", 2, 100),
        mean_col("정확한 번호 응답 평균 ms", "lat_mean"),
        q_col("정확한 번호 응답 p50 ms", "lat", 0.5),
        q_col("정확한 번호 응답 p95 ms", "lat", 0.95),
        q_col("정확한 번호 응답 p99 ms", "lat", 0.99),
        mean_col("정확한 번호 표본 비율 %", "ack_coverage", 2, 100),
        mean_col("버린 입력 % (분모: 처리를 끝낸 입력)", "dropped_input_pct", 2),
        mean_col("패들 위치 오차 px / 1000 플레이어 진행", "paddle_err_pk"),
        mean_col("오차가 있던 STATE %", "paddle_err_nonzero_pct", 2),
        mean_col("STATE 간격 100ms 초과 % (보간 끊김 추정)", "state_gap_over_100ms_pct", 2),
        q_col("RTT p50 ms", "rtt", 0.5),
    ])


def write_tables(root, groups):
    """README가 그대로 싣는 표. 손으로 옮기다 숫자가 어긋나지 않게 여기서 만든다."""
    s1 = sorted(((k, rs) for k, rs in groups.items() if k[0] == "S1"),
                key=lambda kv: (int(kv[0][2]), kv[0][6]))
    s2 = sorted(((k, rs) for k, rs in groups.items() if k[0] == "S2"),
                key=lambda kv: (float(kv[0][4]), kv[0][1], kv[0][6]))
    s3 = sorted(((k, rs) for k, rs in groups.items() if k[0] == "S3"),
                key=lambda kv: (int(kv[0][5]), kv[0][1], kv[0][6]))
    s4 = sorted(((k, rs) for k, rs in groups.items() if k[0] == "S4"),
                key=lambda kv: (float(kv[0][4]), kv[0][6], kv[0][7]))
    s5 = sorted(((k, rs) for k, rs in groups.items() if k[0] == "S5"),
                key=lambda kv: (kv[0][1], kv[0][6], int(kv[0][3])))
    net = s2 + s3
    out = ["# 측정 표 (summarize.py가 만듦, 손으로 고치지 않는다)", "",
           "읽는 법:",
           "- 정책: 0 FIFO, 1 CatchUp, 2 Deadline, 3 BudgetBurst, 4 Adaptive (로컬 실험).",
           "- 평균 · 개수 · 비율 칸은 같은 조건 정상 회차 값의 평균이고, 괄호는 회차 최소-최대다.",
           "- 분위수(p50 · p95 · p99) 칸은 정상 회차의 히스토그램 칸(0.1ms)을 합쳐 구한 조건의 분위수이고, 괄호는 "
           "회차별 분위수의 최소-최대다. 회차별 분위수의 평균이 아니다. 칸의 위쪽 끝이라 최대 0.1ms 크다.",
           "- 판정 불가: 표본 비율(표본 / 측정 구간에 보낸 입력)이 q보다 낮아 q 분위수를 정할 수 없다. "
           "빠진 표본이 모두 위쪽일 수 있다.",
           "- 정상 회차 / 시도: 유효 조건을 지킨 회차 수 / 그 조건으로 잰 모든 시도(무효 · 실패 포함). "
           "무효 · 실패 시도는 모든 칸에서 뺀다(맨 아래 절).",
           "- 누적 확인 응답(주 지표) = 입력을 보낸 때부터 그 입력의 결과(반영 또는 폐기)가 처음 보인 STATE를 "
           "받은 때까지. 확인 번호가 a에서 b로 늘면 a+1부터 b까지 모든 번호가 표본이다. "
           "단방향 지연도 화면 표시 지연도 아니다.",
           "- 정확한 번호 응답 = STATE가 명시한 번호 하나만 표본이다. 한 진행에 둘을 쓴 입력, 버린 입력, 잃은 "
           "STATE의 입력은 표본이 없어 정책마다 다르게 걸러진다. 서버 대기 분해에만 쓴다.",
           "- ACK 관측 건너뜀은 명시적 ACK 표본 사이 번호의 빈틈이며 실행/폐기 수가 아니다.",
           "- 피드백 계수(반복 · 추가 소비 · 멈춤 · 버림)는 측정 구간 안 연속 피드백의 누적 카운터 차분만 합산한다. "
           "진행당 비율의 분모는 피드백 구간의 플레이어 진행 수(구간 x 15)다. 마지막 피드백 뒤 꼬리는 빠진다.",
           "- 버린 입력 % = (늦어서 버림 + 넘쳐서 버림) / 피드백 구간에 서버가 처리를 끝낸 입력"
           "(반영 + 늦어서 버림 + 넘쳐서 버림). 버린 입력은 반영되지 않았다.",
           "- 패들 위치 오차 = 받아들인 STATE마다, 직전 STATE의 실제 위치에서 진행마다 직전 확인 번호 다음 입력을 "
           "하나씩 적용한 위치와 실제 위치의 차이 합을 비교한 플레이어 진행 1000번으로 나눈 px. 반복 · 멈춤 · "
           "두 번 처리 · 버림이 잡히고, 순서대로 늦기만 한 큐는 잡히지 않는다.",
           "- STATE 간격 100ms 초과 % = 받아들인 STATE 사이 도착 간격 중 100ms(Unity 클라이언트의 고정 보간 지연)를 "
           "넘은 몫. 보간할 다음 상태가 없던 구간의 추정이다. 도착 간격으로 본 값이고 클라이언트에서 잰 값이 아니다.",
           "- 피드백/표본이 없으면 없음(N/A).", ""]
    if s1:
        out += ["## S1 규모 (tcp, 손실 0)", ""]
        out += table(s1, [
            ("정책", lambda k, rs: policy_label(k)), ("봇", lambda k, rs: k[2]),
            ("정상 회차 / 시도", lambda k, rs: reps_cell(rs)),
            mean_col("접속 성공", "conn_ok", 0), mean_col("접속 실패", "conn_fail", 0),
            mean_col("접속 뒤 끊김", "dropped", 0),
            mean_col("서버 진행 처리 µs (초별 p99의 중앙값)", "srv_tick_us_p99_med", 0),
            mean_col("서버 진행 처리 µs (초별 p99의 최대)", "srv_tick_us_p99_max", 0),
            mean_col("서버가 버린 진행 (측정 구간)", "srv_ticks_dropped", 0),
            q_col("누적 확인 응답 p50 ms", "lat_cum", 0.5), q_col("누적 확인 응답 p99 ms", "lat_cum", 0.99),
            mean_col("누적 확인 표본 비율 %", "cum_coverage", 2, 100),
            q_col("정확한 번호 응답 p50 ms", "lat", 0.5), q_col("정확한 번호 응답 p99 ms", "lat", 0.99),
            mean_col("정확한 번호 표본 수", "lat_n", 0),
            mean_col("정확한 번호 표본 비율 %", "ack_coverage", 2, 100),
            mean_col("ACK 관측 건너뜀", "ack_sequence_skips", 0),
            mean_col("서버 RSS MB", "srv_rss_kb_max", 1, 1 / 1024),
            mean_col("서버 CPU % (코어 하나 기준)", "srv_cpu", 1, 100),
            mean_col("도구 CPU % (코어 하나 기준)", "tool_cpu", 1, 100),
            q_col("도구 송신 밀림 p99 ms", "send_lag", 0.99, 2),
            mean_col("한 진행 넘게 늦게 보낸 입력 (실행 전체)", "late_tick_all", 0),
        ])
        out.append("")
    if s2:
        out += ["## S2 전송 비교 (봇 200, netem 지연 20ms)", ""]
        out += main_table(s2, "손실 %", lambda k, rs: k[4])
        out.append("")
    if s3:
        out += ["## S3 지연 흔들림 (봇 200, netem 지연 20ms ± 흔들림, 손실 0)", ""]
        out += main_table(s3, "흔들림 ms", lambda k, rs: k[5])
        out.append("")
    if s4:
        out += ["## S4 입력 겹쳐 보내기 개수 (udp, 봇 200, netem 지연 20ms)", "",
                "UDP 데이터그램 하나에 넣는 입력 수(방금 입력 포함). 4가 명세의 기본이다. "
                "올림 B/s는 서버가 받은 애플리케이션 바이트를 플레이어-초로 나눈 값이다.", ""]
        out += table(s4, [
            ("정책", lambda k, rs: policy_label(k)), ("손실 %", lambda k, rs: k[4]),
            ("묶음 입력 수", lambda k, rs: k[7]), ("정상 회차 / 시도", lambda k, rs: reps_cell(rs)),
            mean_col("누적 확인 응답 평균 ms", "lat_cum_mean"),
            q_col("누적 확인 응답 p99 ms", "lat_cum", 0.99),
            mean_col("큐 대기 평균 ms", "queue_wait_mean"),
            mean_col("패들 위치 오차 px / 1000 플레이어 진행", "paddle_err_pk"),
            mean_col("반복 / 1000 플레이어 진행", "repeated_pk"),
            mean_col("올림 B/s (플레이어 1명)", "bw_up_bps"),
        ])
        out.append("")
    if s5:
        out += ["## S5 지연 크기 (봇 200, 손실 1%)", "",
                "netem 지연은 한 방향 값이다. 왕복은 그 두 배다.", ""]
        out += table(s5, [
            ("정책", lambda k, rs: policy_label(k)), ("방식", lambda k, rs: k[1]),
            ("netem 지연 ms", lambda k, rs: k[3]), ("정상 회차 / 시도", lambda k, rs: reps_cell(rs)),
            mean_col("누적 확인 응답 평균 ms", "lat_cum_mean"),
            q_col("누적 확인 응답 p99 ms", "lat_cum", 0.99),
            mean_col("RTT 평균 ms", "rtt_mean"),
            mean_col("진행 맞춤 평균 ms", "align_mean"),
            mean_col("큐 대기 평균 ms", "queue_wait_mean"),
            mean_col("패들 위치 오차 px / 1000 플레이어 진행", "paddle_err_pk"),
        ])
        out.append("")
    if net:
        out += ["## 응답 분해 (S2 · S3, 평균으로 닫는다)", "",
                "정확한 번호 응답 평균 = 서버 대기 평균(진행 맞춤 + 큐 대기) + RTT 평균 + 기타. "
                "분위수는 더해지지 않아 평균으로만 나눈다.",
                "기타에는 잃은 STATE를 기다린 시간, 재전송을 기다린 시간, 도구 처리 시간이 들어 있다. "
                "TCP 손실 조건에서는 기타가 음수가 될 수 있다: RTT는 1초에 한 번 보내는 PING으로 재고 PING도 재전송을 "
                "기다리므로, 그 입력의 왕복을 대표하지 못한다.",
                "서버 대기는 정확한 번호 표본에만 있다. 표본 비율이 낮은 조건의 분해는 걸러진 표본의 값이다.", ""]
        out += table(net, KEY_COLS + [
            mean_col("정확한 번호 응답 평균 ms", "lat_mean"),
            mean_col("= 서버 대기 평균 ms", "wait_mean"),
            mean_col("(진행 맞춤 평균 ms", "align_mean"),
            mean_col("+ 큐 대기 평균 ms)", "queue_wait_mean"),
            mean_col("+ RTT 평균 ms", "rtt_mean"),
            mean_col("+ 기타 ms", "other_mean"),
            mean_col("서버 밖 평균 ms (표본마다 응답 - 서버 대기)", "outside_mean"),
            mean_col("정확한 번호 표본 비율 %", "ack_coverage", 2, 100),
            mean_col("누적 확인 응답 평균 ms (참고)", "lat_cum_mean"),
        ])
        out.append("")
        out += ["## 정책 짝 비교 (S2 · S3, FIFO와의 차이)", "",
                "같은 회차 번호(같은 봇 시드 · 같은 netem 시드)끼리 d = 정책 값 - FIFO 값을 구하고, "
                "d의 평균 ± 95% 신뢰구간 반폭 t(0.975, n-1) x 표준편차 / √n을 싣는다. n = 둘 다 정상인 회차 수. "
                "구간이 0을 빼는 행만 차이가 있다고 본다. n이 1 이하면 판정 불가다.", ""]
        conds = {}
        for k, rs in net:
            conds.setdefault(k[:6], {})[k[6]] = rs
        pairs = [(k, (rs, conds[k[:6]][0])) for k, rs in net if k[6] != 0 and 0 in conds[k[:6]]]

        def pair_col(col, index):
            return lambda k, both: paired_cells(both[0], both[1], col)[index]

        if pairs:
            out += table(pairs, KEY_COLS + [
                ("누적 확인 응답 평균 차이 ms", pair_col("lat_cum_mean", 0)),
                ("구간이 0을 뺌 (응답)", pair_col("lat_cum_mean", 1)),
                ("패들 위치 오차 차이 px / 1000 플레이어 진행", pair_col("paddle_err_pk", 0)),
                ("구간이 0을 뺌 (오차)", pair_col("paddle_err_pk", 1)),
            ])
        else:
            out.append("- FIFO와 짝이 되는 정책 회차 없음")
        out.append("")
        out += ["## 입력 큐 동작 (S2 · S3, 피드백 구간)", ""]
        out += table(net, KEY_COLS + [
            mean_col("큐 길이 평균 (피드백 구간의 매 진행)", "queue_depth_window_mean", 2),
            mean_col("큐 길이 최대", "queue_depth_window_max", 0),
            mean_col("반복 / 1000 플레이어 진행", "repeated_pk"),
            mean_col("추가 소비 / 1000 플레이어 진행", "extra_pk"),
            mean_col("멈춤 / 1000 플레이어 진행", "stopped_pk"),
            mean_col("늦어서 버림 / 1000 플레이어 진행", "late_dropped_pk"),
            mean_col("넘쳐서 버림 / 1000 플레이어 진행", "overflow_dropped_pk"),
            mean_col("버린 입력 % (분모: 처리를 끝낸 입력)", "dropped_input_pct", 2),
            mean_col("피드백 구간의 플레이어 진행 수", "fb_ticks", 0),
        ])
        out.append("")
        out += ["## 전송 상태 (S2 · S3)", ""]
        out += table(net, KEY_COLS + [
            mean_col("UDP 묶인 봇", "udp_bound", 0), mean_col("UDP 묶기 실패 봇", "udp_bind_failed", 0),
            mean_col("ACK 관측 건너뜀", "ack_sequence_skips", 0),
            q_col("STATE 간격 p99 ms", "interval", 0.99),
            mean_col("건너뛴 진행 % (분모: 받아들인 STATE + 건너뛴 진행)", "tick_skip_ratio", 2, 100),
            mean_col("순서가 뒤바뀌어 버린 STATE", "states_reordered", 0),
            q_col("RTT p99 ms", "rtt", 0.99),
        ])
        out.append("")
        out += ["## 대역 (S2 · S3, 접속한 플레이어 1명 · 1초당)", "",
                "서버가 소켓에서 읽고 쓴 애플리케이션 바이트를 측정 구간의 플레이어-초(접속 수 x 초)로 나눈 값이다. "
                "IP · TCP · UDP 헤더와 TCP 재전송은 들어 있지 않다. 올림 = 클라이언트 → 서버, 내림 = 서버 → 클라이언트. "
                "TCP 프레임은 메시지 하나(4바이트 헤더 포함)이고 TCP 세그먼트가 아니다.", ""]
        for mode, cols in (
                ("tcp", [mean_col("올림 B/s", "bw_tcp_up_bps"), mean_col("올림 프레임/s", "bw_tcp_up_fps"),
                         mean_col("올림 프레임 평균 B", "bw_tcp_up_size"),
                         mean_col("내림 B/s", "bw_tcp_down_bps"), mean_col("내림 프레임/s", "bw_tcp_down_fps"),
                         mean_col("내림 프레임 평균 B", "bw_tcp_down_size")]),
                ("udp", [mean_col("UDP 올림 B/s", "bw_udp_up_bps"),
                         mean_col("UDP 올림 데이터그램/s", "bw_udp_up_pps"),
                         mean_col("UDP 올림 데이터그램 평균 B", "bw_udp_up_size"),
                         mean_col("UDP 내림 B/s", "bw_udp_down_bps"),
                         mean_col("UDP 내림 데이터그램/s", "bw_udp_down_pps"),
                         mean_col("UDP 내림 데이터그램 평균 B", "bw_udp_down_size"),
                         mean_col("TCP 올림 B/s (같은 방의 TCP 연결)", "bw_tcp_up_bps"),
                         mean_col("TCP 내림 B/s (피드백 등)", "bw_tcp_down_bps"),
                         mean_col("합계 올림 B/s", "bw_up_bps"), mean_col("합계 내림 B/s", "bw_down_bps")])):
            items = [(k, rs) for k, rs in net if k[1] == mode]
            if items:
                out += [f"### {mode} 방", ""]
                out += table(items, [KEY_COLS[0], KEY_COLS[1]] + cols)
                out.append("")
        out += ["## 측정 건강 (S2 · S3, 정상 회차)", "",
                "서버 진행 처리 시간은 멈춤을 보지 못한다. 멈춤은 버린 진행 · tick_late 최대 · 송신 밀림 최대로 본다.", ""]
        out += table(net, KEY_COLS + [
            ("정상 회차 / 시도", lambda k, rs: reps_cell(rs)),
            mean_col("서버가 버린 진행 (측정 구간)", "srv_ticks_dropped", 0),
            mean_col("tick_late 최대 ms", "tick_late_max", 2),
            mean_col("도구 송신 밀림 최대 ms (실행 전체)", "send_lag_all_max", 2),
            mean_col("한 진행 넘게 늦게 보낸 입력 (실행 전체)", "late_tick_all", 0),
            mean_col("서버 진행 처리 µs (초별 p99의 중앙값)", "srv_tick_us_p99_med", 0),
            mean_col("서버 CPU % (코어 하나 기준)", "srv_cpu", 1, 100),
            mean_col("도구 CPU % (코어 하나 기준)", "tool_cpu", 1, 100),
        ])
        out.append("")
    sc = sorted(((k, rs) for k, rs in groups.items() if k[0].startswith("selfcheck")),
                key=lambda kv: (kv[0][0], kv[0][1], int(kv[0][3]), kv[0][6]))
    if sc:
        out += ["## 자체 검증 (봇 2개 = 한 경기)", ""]
        out += table(sc, [
            ("정책", lambda k, rs: policy_label(k)), ("시나리오", lambda k, rs: k[0]),
            ("방식", lambda k, rs: k[1]), ("netem 지연 ms", lambda k, rs: k[3]),
            ("정상 회차 / 시도", lambda k, rs: reps_cell(rs)),
            mean_col("경기 시작", "matches_started", 0),
            q_col("누적 확인 응답 p50 ms", "lat_cum", 0.5), q_col("누적 확인 응답 p99 ms", "lat_cum", 0.99),
            q_col("정확한 번호 응답 p50 ms", "lat", 0.5), q_col("정확한 번호 응답 p99 ms", "lat", 0.99),
            mean_col("정확한 번호 표본 수", "lat_n", 0),
            mean_col("정확한 번호 표본 비율 %", "ack_coverage", 2, 100),
            mean_col("ACK 관측 건너뜀", "ack_sequence_skips", 0),
            q_col("RTT p50 ms", "rtt", 0.5, 2), q_col("RTT p99 ms", "rtt", 0.99, 2),
        ])
        out.append("")
    every = [r for _, rs in s1 + net + sc for r in rs]
    out += ["## 무효 · 실패 시도 (모든 칸에서 뺐다)", "",
            "유효 조건(S1 제외): 도구 · 서버가 정상으로 끝남, UDP 묶기 실패 0, 측정 구간에 서버가 버린 진행 0, "
            "tick_late 최대 33.3ms 이하, 도구 송신 밀림 최대(실행 전체) 33.3ms 이하. 어긴 시도는 status가 "
            "stalled다. bench.sh는 무효 시도를 같은 시드로 다시 재고, 무효 시도의 폴더를 _invalidN으로 남긴다.", ""]
    scenarios = sorted({r["scenario"] for r in every})
    if scenarios:
        out += ["| 시나리오 | 시도 | 정상 | 무효 (stalled) | 실패 |", "|---|---|---|---|---|"]
        for scen in scenarios:
            rs = [r for r in every if r["scenario"] == scen]
            stalled = sum(1 for r in rs if r.get("status") == "stalled")
            out.append(f"| {scen} | {len(rs)} | {len(ok_runs(rs))} | {stalled} "
                       f"| {len(rs) - len(ok_runs(rs)) - stalled} |")
        out.append("")
    bad = [r for r in every if r.get("status") != "ok"]
    out += [f"- {r['scenario']}/{r['run']}: {r['status']}"
            + (f" ({r['invalid_reasons']})" if r.get("invalid_reasons") else "") for r in bad] or ["- 없음"]
    out += ["", "## 빌드 · 실행 기록 (회차 meta.json)", ""]
    recorded = [r for r in every if r.get("server_bin_sha256", "") != ""]
    if recorded:
        for label, col in (("커밋", "git_commit"), ("커밋 안 된 파일 수", "git_dirty_files"),
                           ("서버 바이너리 sha256", "server_bin_sha256"),
                           ("서버 소스 sha256", "server_src_sha256"),
                           ("loadgen 소스 sha256", "loadgen_src_sha256"),
                           ("위상 흩기(phase_spread)", "phase_spread")):
            seen = sorted({str(r.get(col, "")) for r in recorded})
            out.append(f"- {label}: {len(seen)}가지 ({', '.join(seen)})")
        starts = sorted(r["start_utc"] for r in recorded if r.get("start_utc", "") != "")
        if starts:
            out.append(f"- 시작 시각(UTC): {starts[0]} - {starts[-1]}, 기록된 시도 {len(recorded)}개")
        seeded = sum(1 for r in recorded if r.get("netem_seed", "") != "")
        out.append(f"- netem 시드를 준 시도: {seeded}/{len(recorded)}")
    else:
        out.append("- 회차별 기록 없음(이 기록이 생기기 전 자료다. env.txt를 본다)")
    with open(os.path.join(root, "tables.md"), "w", encoding="utf-8") as f:
        f.write("\n".join(out) + "\n")


def main():
    if len(sys.argv) > 2 and sys.argv[1] == "--validate":
        print(validate_run(sys.argv[2]))
        return
    root = sys.argv[1] if len(sys.argv) > 1 else "docs/report-data"
    rows = []
    for scen in sorted(os.listdir(root)):
        sdir = os.path.join(root, scen)
        if not os.path.isdir(sdir):
            continue
        for run in sorted(os.listdir(sdir)):
            rdir = os.path.join(sdir, run)
            if os.path.exists(os.path.join(rdir, "meta.json")):
                rows.append(run_row(rdir))
    with open(os.path.join(root, "summary.csv"), "w", newline="", encoding="utf-8") as f:
        wr = csv.DictWriter(f, fieldnames=RUN_COLS, extrasaction="ignore")
        wr.writeheader()
        wr.writerows(rows)

    groups = {}
    for r in rows:
        groups.setdefault(tuple(r.get(k, "") for k in GROUP), []).append(r)
    agg_cols = GROUP + ["reps", "reps_ok", "reps_invalid"]
    for c in AGG_COLS:
        agg_cols += [c + "_mean", c + "_min", c + "_max"]
    for h, q in POOLED_AGG:
        agg_cols.append(f"{h}_p{round(q * 100)}_pooled")
    with open(os.path.join(root, "summary_agg.csv"), "w", newline="", encoding="utf-8") as f:
        wr = csv.DictWriter(f, fieldnames=agg_cols)
        wr.writeheader()
        for key, rs in groups.items():
            out = dict(zip(GROUP, key))
            out["reps"] = len(rs)
            out["reps_ok"] = len(ok_runs(rs))
            out["reps_invalid"] = out["reps"] - out["reps_ok"]
            for c in AGG_COLS:
                vals = values(rs, c)
                if vals:
                    out[c + "_mean"] = round(statistics.fmean(vals), 4)
                    out[c + "_min"] = min(vals)
                    out[c + "_max"] = max(vals)
            # 조건의 분위수(합친 칸). 없거나 판정 불가면 빈칸
            for h, q in POOLED_AGG:
                result = pooled_quantile(rs, h, q)
                out[f"{h}_p{round(q * 100)}_pooled"] = "" if isinstance(result, str) else result[0]
            wr.writerow(out)
    write_tables(root, groups)
    print(f"summarize: {len(rows)} runs ({len(ok_runs(rows))} ok), {len(groups)} groups -> "
          f"{root}/summary.csv, summary_agg.csv, tables.md")


if __name__ == "__main__":
    main()
