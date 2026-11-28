/* report.c - 결과 JSON 쓰기. 키 이름은 bench.sh · summarize.py가 읽는다. */
#include <stdio.h>

#include "lg.h"
#include "proto.h"

static const char *const FAIL_NAMES[F_COUNT] = {
    "socket", "connect", "server_full", "closed", "protocol", "tool_tx_overflow", "no_welcome",
    "udp_bind_failed", "udp_required",
};

static void reasons(FILE *f, const uint64_t *v)
{
    fputc('{', f);
    for (int i = 0; i < F_COUNT; i++)
        fprintf(f, "%s\"%s\":%llu", i ? "," : "", FAIL_NAMES[i], (unsigned long long)v[i]);
    fputc('}', f);
}

static void hist_field(FILE *f, const char *name, const hist *h)
{
    fprintf(f, ",\n  \"%s\":", name);
    hist_write_json(h, f);
}

int report_write(const char *path, double window_s, double cpu_user_s, double cpu_sys_s,
                 long max_rss_kb, uint64_t loop_iters, uint64_t timers_fired)
{
    FILE *f = fopen(path, "w");
    if (f == NULL) {
        perror(path);
        return 1;
    }
    const config *c = &g.cfg;
    const stats *s = &g.st;
    uint64_t expected = s->states_ok + s->ticks_skipped;
    char tick_skip_ratio[32] = "null";
    if (expected)
        snprintf(tick_skip_ratio, sizeof tick_skip_ratio, "%.6f",
                 (double)s->ticks_skipped / (double)expected);
    fprintf(f,
            "{\n  \"config\":{\"host\":\"%s\",\"port\":%u,\"bots\":%u,\"mode\":\"%s\","
            "\"duration_s\":%.1f,\"ramp_s\":%.1f,\"warmup_s\":%.1f,\"seed\":%u,\"win_score\":%u,"
            "\"input_policy\":%u,\"phase_spread\":%u,\"redundancy\":%u,\"tick_hz\":%d},\n",
            c->host, (unsigned)c->port, c->bots, c->mode == MODE_UDP ? "udp" : "tcp",
            c->duration_s, c->ramp_s, c->warmup_s, c->seed, (unsigned)c->win_score,
            (unsigned)c->input_policy, (unsigned)c->phase_spread,
            (unsigned)(c->redundancy ? c->redundancy : PONG_BUNDLE_MAX), TICK_HZ);
    fprintf(f, "  \"window_s\":%.3f,\"window_unix_ms\":[%llu,%llu],\n", window_s,
            (unsigned long long)g.win_unix_ms[0], (unsigned long long)g.win_unix_ms[1]);
    fprintf(f, "  \"connect\":{\"ok\":%llu,\"fail\":%llu,\"fail_reasons\":",
            (unsigned long long)s->conn_ok, (unsigned long long)s->conn_fail);
    reasons(f, s->fail);
    fprintf(f, ",\"dropped_after_welcome\":%llu,\"drop_reasons\":", (unsigned long long)s->dropped);
    reasons(f, s->drop);
    /* 묶기 실패는 WELCOME 뒤에만 생기므로 drop_reasons.udp_bind_failed와 같다. UDP 방을 TCP로
     * 바꿔 쓰지 않으므로 그 봇은 경기하지 않는다. */
    fprintf(f, "},\n  \"udp\":{\"bound\":%llu,\"bind_failed\":%llu,\"tx_err\":%llu},\n",
            (unsigned long long)s->udp_bound, (unsigned long long)s->drop[F_UDP_BIND],
            (unsigned long long)s->udp_tx_err);
    fprintf(f,
            "  \"rooms_created\":%llu,\"joins_sent\":%llu,\"matches_started\":%llu,"
            "\"matches_ended\":%llu,\"rematch_sent\":%llu,\"goals\":%llu,\n",
            (unsigned long long)s->rooms_created, (unsigned long long)s->joins_sent,
            (unsigned long long)s->matches_started, (unsigned long long)s->matches_ended,
            (unsigned long long)s->rematch_sent, (unsigned long long)s->goals);
    fputs("  \"errors_rx\":{", f);
    int first = 1;
    for (int i = 0; i < 16; i++) {
        if (s->errors_rx[i] == 0)
            continue;
        fprintf(f, "%s\"%d\":%llu", first ? "" : ",", i, (unsigned long long)s->errors_rx[i]);
        first = 0;
    }
    fprintf(f, "},\n  \"inputs_late_tick_all\":%llu,\n",
            (unsigned long long)s->inputs_late_tick_all);
    fprintf(f,
            "  \"window\":{\"inputs_sent\":%llu,\"inputs_sent_udp\":%llu,\"states_rx\":%llu,"
            "\"states_rx_udp\":%llu,\"states_accepted\":%llu,\"ticks_skipped\":%llu,"
            "\"tick_skip_ratio\":%s,\"states_reordered\":%llu,\"ack_sequence_skips\":%llu,"
            "\"ack_observations\":%llu,\"latency_untracked\":%llu,\"latency_cum_untracked\":%llu,"
            "\"pings_sent\":%llu,\"pongs_rx\":%llu,\"pings_sent_udp\":%llu,\"pongs_rx_udp\":%llu}",
            (unsigned long long)s->inputs_sent, (unsigned long long)s->inputs_sent_udp,
            (unsigned long long)s->states_rx, (unsigned long long)s->states_rx_udp,
            (unsigned long long)s->states_ok, (unsigned long long)s->ticks_skipped,
            tick_skip_ratio,
            (unsigned long long)s->states_reordered, (unsigned long long)s->ack_sequence_skips,
            (unsigned long long)s->ack_observations,
            (unsigned long long)s->latency_untracked, (unsigned long long)s->latency_cum_untracked,
            (unsigned long long)s->pings_sent,
            (unsigned long long)s->pongs_rx, (unsigned long long)s->pings_sent_udp,
            (unsigned long long)s->pongs_rx_udp);
    fputs(",\n  \"measurement_notes\":{\"input_latency\":\"exact-sequence samples: monotonic send/enqueue to first STATE explicitly acknowledging that sequence; not one-way or render latency. Skipped sequences have no sample, so use input_latency_cum to compare policies\","
          "\"input_latency_cum\":\"cumulative-acknowledgement samples (primary): when the acknowledged sequence advances from a to b, every sequence a+1..b gets a sample from its send/enqueue to this STATE, the first STATE showing its outcome (applied or dropped); sequences older than the ring are counted in latency_cum_untracked\","
          "\"input_outside\":\"per exact-sequence sample, input_latency minus input_wait (network plus tool); clamped at 0\","
          "\"per_bot_latency_cum\":\"one array per bot in bot index order (bots 2k and 2k+1 share a room): [count, sum_ms, sumsq_ms2, max_ms] of that bot's input_latency_cum samples\","
          "\"phase_spread\":\"1: each bot delays its first input of a match by a per-bot uniform offset in [0, one tick); an experiment control outside the protocol's MATCH_START + n/30 s schedule\","
          "\"ack_sequence_skips\":\"sequence gaps between observed acknowledgements; not dropped/unexecuted inputs\","
          "\"feedback\":\"counter deltas only between two feedback samples within measurement window; excludes unsampled tails\","
          "\"adaptive\":\"simplified queue control, not prediction-clock synchronization\","
          "\"input_wait\":\"server-clock wait from arrival at the game to consumption of the acknowledged input, same samples as input_latency; input_latency minus this is outside the server\","
          "\"input_queue\":\"part of input_wait spent queued past tick opportunities: floor((input_wait_us - tick_late_us) / tick interval) ticks times the tick interval, clamped at 0; same samples as input_wait\","
          "\"input_align\":\"input_wait minus input_queue: wait for the next tick boundary (under one tick) plus that tick's lateness; same samples as input_wait\","
          "\"stopped_total\":\"budget burst policy only: ticks with an empty queue where the paddle stopped; other policies count empty ticks as repeated_total\","
          "\"tick_late\":\"per accepted STATE, how late the server started that tick\","
          "\"paddle_error\":\"per accepted STATE: |actual paddle y - y from the previous STATE's actual y after applying, for each tick in between, the next input after the previous STATE's acknowledged sequence (prev_ack + 1, + 2, ...; the latest sent input when that one is not sent yet or is older than the ring because the acknowledgement stalled, counted in stale_ack_states; server move rule with default settings)|. Re-anchored every STATE, so a queue that only delays inputs in order does not count; repeats, stops, double moves and drops do\","
          "\"rtt\":\"udp mode rooms ping over UDP (same path as game data, pongs_rx_udp), otherwise TCP\"}", f);
    fprintf(f, ",\n  \"input_feedback\":{\"samples\":%llu,\"intervals\":%llu,\"queue_depth_mean\":",
            (unsigned long long)s->feedback_samples, (unsigned long long)s->feedback_intervals);
    if (s->feedback_samples)
        fprintf(f, "%.3f,\"queue_depth_max\":%llu", (double)s->queue_depth_sum / s->feedback_samples,
                (unsigned long long)s->queue_depth_max);
    else
        fputs("null,\"queue_depth_max\":null", f);
    /* 피드백 구간(직전 피드백 뒤 매 진행)의 큐 길이: 진행 수로 나눈 평균과 최댓값 */
    fputs(",\"queue_depth_window_mean\":", f);
    if (s->queue_window_ticks)
        fprintf(f, "%.3f,\"queue_depth_window_max\":%llu",
                (double)s->queue_window_sum / s->queue_window_ticks,
                (unsigned long long)s->queue_window_max);
    else
        fputs("null,\"queue_depth_window_max\":null", f);
    const char *names[] = {"applied_total", "repeated_total", "extra_total",
                           "late_dropped_total", "overflow_dropped_total", "stopped_total"};
    const uint64_t values[] = {s->applied_total, s->repeated_total, s->extra_total,
                              s->late_dropped_total, s->overflow_dropped_total, s->stopped_total};
    for (unsigned i = 0; i < 6; i++) {
        fprintf(f, ",\"%s\":", names[i]);
        if (s->feedback_intervals)
            fprintf(f, "%llu", (unsigned long long)values[i]);
        else
            fputs("null", f);
    }
    fputc('}', f);
    fprintf(f,
            ",\n  \"paddle_error\":{\"ticks\":%llu,\"states\":%llu,\"nonzero_states\":%llu,"
            "\"sum_px\":%llu,\"max_px\":%llu,\"stale_ack_states\":%llu}",
            (unsigned long long)s->paddle_err_ticks, (unsigned long long)s->paddle_err_states,
            (unsigned long long)s->paddle_err_nonzero, (unsigned long long)s->paddle_err_sum_px,
            (unsigned long long)s->paddle_err_max_px, (unsigned long long)s->paddle_err_stale_ack);
    hist_field(f, "input_latency_ms", &s->lat);
    hist_field(f, "input_latency_cum_ms", &s->lat_cum);
    hist_field(f, "input_outside_ms", &s->outside);
    hist_field(f, "state_interval_ms", &s->interval);
    hist_field(f, "input_wait_ms", &s->input_wait);
    hist_field(f, "input_align_ms", &s->input_align);
    hist_field(f, "input_queue_ms", &s->input_queue);
    hist_field(f, "tick_late_ms", &s->tick_late);
    hist_field(f, "rtt_ms", &s->rtt);
    hist_field(f, "input_send_lag_ms", &s->send_lag);
    hist_field(f, "input_send_lag_all_ms", &s->send_lag_all);
    /* 봇별 누적 확인 응답 요약: [개수, 합 ms, 제곱합 ms², 최대 ms]. 봇 번호 순서, 2k와 2k+1이 한 방 */
    fputs(",\n  \"per_bot_latency_cum\":[", f);
    for (uint32_t i = 0; g.bots != NULL && i < c->bots; i++) {
        const bot *b = &g.bots[i];
        fprintf(f, "%s[%llu,%.6f,%.6f,%.3f]", i ? "," : "", (unsigned long long)b->cum_n,
                b->cum_sum_ms, b->cum_sumsq_ms2, (double)b->cum_max_ns / 1e6);
    }
    fputc(']', f);
    fprintf(f,
            ",\n  \"tool\":{\"cpu_user_s\":%.3f,\"cpu_sys_s\":%.3f,\"cpu_util\":%.4f,"
            "\"max_rss_kb\":%ld,\"loop_iterations\":%llu,\"timers_fired\":%llu}\n}\n",
            cpu_user_s, cpu_sys_s, window_s > 0 ? (cpu_user_s + cpu_sys_s) / window_s : 0.0,
            max_rss_kb, (unsigned long long)loop_iters, (unsigned long long)timers_fired);
    return fclose(f) == 0 ? 0 : 1;
}
