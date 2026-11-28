import csv
import json
import math
import os
import sys
import tempfile
import unittest
import summarize


def make_hist(samples):
    """표본(ms)으로 loadgen.json 형식 히스토그램을 만든다. 칸은 hist.c처럼 0.1ms."""
    if not samples:
        return dict(count=0, p50=None, p95=None, p99=None, max=None, mean=None, overflow=0,
                    bin_ms=0.1, bins=[])
    bins = {}
    for v in samples:
        i = int(round(v * 1000)) // 100
        bins[i] = bins.get(i, 0) + 1
    h = dict(count=len(samples), max=max(samples), mean=sum(samples) / len(samples), overflow=0,
             bin_ms=0.1, bins=[[i, n] for i, n in sorted(bins.items())])
    for name, q in (('p50', 0.5), ('p95', 0.95), ('p99', 0.99)):
        h[name] = summarize.hist_quantile(h, q)
    return h


def make_lg(cum, exact, sent, tick_late_max=0.2, policy=0):
    """지금 형식의 loadgen.json. cum · exact는 응답 표본(ms) 목록, sent는 측정 구간에 보낸 입력."""
    small = make_hist([0.1, 0.2])
    return {
        'config': {'mode': 'tcp', 'input_policy': policy, 'phase_spread': 1},
        'window_unix_ms': [1000, 4000],
        'window': dict(inputs_sent=sent, states_rx=sent, tick_skip_ratio=0, states_reordered=0,
                       ack_sequence_skips=sent - len(exact), ack_observations=len(exact),
                       latency_cum_untracked=0, pongs_rx_udp=0),
        'connect': dict(ok=2, fail=0, dropped_after_welcome=0),
        'udp': dict(bound=0, bind_failed=0),
        'matches_started': 1, 'window_s': 3,
        'input_latency_cum_ms': make_hist(cum), 'input_latency_ms': make_hist(exact),
        'input_outside_ms': make_hist([v - 20 for v in exact]),
        'input_wait_ms': make_hist([20.0] * len(exact)),
        'input_align_ms': make_hist([15.0] * len(exact)),
        'input_queue_ms': make_hist([5.0] * len(exact)),
        'state_interval_ms': make_hist([33.3] * 95 + [133.3] * 5),
        'rtt_ms': make_hist([40.0] * 3), 'tick_late_ms': make_hist([0.1, tick_late_max]),
        'input_send_lag_ms': small, 'input_send_lag_all_ms': small,
        'input_feedback': dict(samples=4, intervals=2, queue_depth_mean=1.0, queue_depth_max=2,
                               queue_depth_window_mean=1.0, queue_depth_window_max=2,
                               applied_total=27, repeated_total=3, extra_total=0,
                               late_dropped_total=2, overflow_dropped_total=1, stopped_total=0),
        'paddle_error': dict(ticks=1000, states=1000, nonzero_states=10, sum_px=policy * 12,
                             max_px=12, stale_ack_states=0),
        'inputs_late_tick_all': 0, 'tool': {'cpu_util': 0.01},
    }


def write_run(root, scenario, name, lg, **meta):
    """회차 폴더 하나를 만든다. 서버 줄은 측정 구간 [1000, 4000] 안의 1초 줄 3개(접속 2)."""
    ticks_dropped = meta.pop('_dropped', 0)
    d = os.path.join(root, scenario, name)
    os.makedirs(d)
    base = dict(scenario=scenario, run=name, rep=1, mode='tcp', bots=2, delay_ms=20, jitter_ms=0,
                loss_pct=1, input_policy=0, status='ok')
    base.update(meta)
    with open(os.path.join(d, 'meta.json'), 'w') as f:
        json.dump(base, f)
    if lg is not None:
        with open(os.path.join(d, 'loadgen.json'), 'w') as f:
            json.dump(lg, f)
    with open(os.path.join(d, 'server_stats.jsonl'), 'w') as f:
        f.write('listening\n')
        for ts in (2000, 3000, 4000):
            f.write(json.dumps(dict(
                ts_ms=ts, interval_ms=1000, conns=2, ticks=30, ticks_dropped=ticks_dropped,
                tick_samples=30, tick_us_p99=20, tick_us_max=30, loop_samples=30, loop_us_p99=50,
                rss_kb=1500, cpu_user_ms=1, cpu_sys_ms=1, tcp_rx_bytes=600, tcp_tx_bytes=1440,
                tcp_rx_frames=60, tcp_tx_frames=60, udp_rx_bytes=0, udp_tx_bytes=0,
                udp_rx_datagrams=0, udp_tx_datagrams=0)) + '\n')
    return d


class SummaryTests(unittest.TestCase):
    def test_old_metadata_defaults_to_historical_catchup(self):
        with tempfile.TemporaryDirectory() as root:
            with open(os.path.join(root, 'meta.json'), 'w') as f:
                json.dump({'scenario': 'S3', 'jitter_ms': 10}, f)
            row = summarize.run_row(root)
            self.assertEqual(row['input_policy'], 1)
            self.assertEqual(row['jitter_ms'], 10)

    def test_historical_loadgen_keeps_skips_and_marks_missing_samples_na(self):
        empty = dict(count=0, p50=0, p95=0, p99=0, max=0, mean=0)
        historical = {
            'config': {'mode': 'udp'},
            'window': dict(inputs_sent=30, states_rx=0, tick_skip_ratio=0,
                           states_reordered=0, inputs_unreflected=7, latency_untracked=2),
            'connect': dict(ok=2, fail=0, dropped_after_welcome=0),
            'udp': dict(bound=2, fallback_tcp=0),
            'matches_started': 1, 'window_s': 1,
            'input_latency_ms': empty, 'state_interval_ms': empty, 'rtt_ms': empty,
            'input_send_lag_ms': empty, 'input_send_lag_all_ms': empty,
            'inputs_late_tick_all': 0, 'tool': {'cpu_util': 0.01},
        }
        with tempfile.TemporaryDirectory() as root:
            with open(os.path.join(root, 'meta.json'), 'w') as f:
                json.dump({'scenario': 'S3', 'jitter_ms': 5}, f)
            with open(os.path.join(root, 'loadgen.json'), 'w') as f:
                json.dump(historical, f)
            row = summarize.run_row(root)
        self.assertEqual(row['input_policy'], 1)
        self.assertEqual(row['ack_sequence_skips'], 7)
        self.assertEqual(row['ack_observations'], 2)
        self.assertEqual(row['jitter_ms'], 5)
        self.assertEqual(row['lat_n'], 0)
        self.assertEqual(row['udp_bind_failed'], 0)
        self.assertEqual(row['ack_coverage'], 0.0)  # 보낸 입력은 옛 회차에도 있다: 표본 0 / 30
        for key in ('lat_p50', 'lat_p99', 'int_p99', 'rtt_p50', 'send_lag_p99',
                    'send_lag_all_max', 'feedback_samples', 'feedback_intervals',
                    'queue_depth_mean', 'applied_total', 'overflow_dropped_total',
                    'queue_depth_window_mean', 'queue_depth_window_max', 'wait_n', 'wait_p50',
                    'wait_p99', 'tick_late_n', 'tick_late_p99', 'pongs_rx_udp',
                    'align_p50', 'align_mean', 'queue_wait_mean', 'queue_wait_p99',
                    'stopped_total', 'paddle_err_pk'):
            self.assertEqual(row[key], '', key)
            self.assertEqual(summarize.cell([row], key), '없음', key)

    def test_delay_decomposition_columns(self):
        hist = dict(count=4, p50=21.5, p95=30.1, p99=33.0, max=34.2, mean=22.0)
        late = dict(count=9, p50=0.1, p95=0.3, p99=0.4, max=1.2, mean=0.2)
        empty = dict(count=0, p50=None, p95=None, p99=None, max=None, mean=None)
        current = {
            'config': {'mode': 'udp', 'input_policy': 0},
            'window': dict(inputs_sent=30, states_rx=9, tick_skip_ratio=0, states_reordered=0,
                           ack_sequence_skips=0, ack_observations=4, pongs_rx_udp=3),
            'connect': dict(ok=2, fail=0, dropped_after_welcome=0),
            'udp': dict(bound=2, bind_failed=0),
            'matches_started': 1, 'window_s': 1,
            'input_latency_ms': hist, 'state_interval_ms': hist, 'rtt_ms': hist,
            'input_send_lag_ms': hist, 'input_send_lag_all_ms': hist,
            'input_wait_ms': hist, 'tick_late_ms': late,
            'input_align_ms': dict(count=4, p50=12.1, p95=30.0, p99=33.2, max=33.3, mean=14.5),
            'input_queue_ms': dict(count=4, p50=0.0, p95=33.4, p99=33.4, max=33.3, mean=8.3),
            'input_feedback': dict(samples=2, intervals=1, queue_depth_mean=1.0, queue_depth_max=2,
                                   queue_depth_window_mean=1.25, queue_depth_window_max=3,
                                   stopped_total=7),
            'paddle_error': dict(ticks=2000, states=1900, nonzero_states=19, sum_px=240, max_px=24,
                                 stale_ack_states=0),
            'inputs_late_tick_all': 0, 'tool': {'cpu_util': 0.01},
        }
        with tempfile.TemporaryDirectory() as root:
            with open(os.path.join(root, 'meta.json'), 'w') as f:
                json.dump({'scenario': 'selfcheck', 'input_policy': 0}, f)
            with open(os.path.join(root, 'loadgen.json'), 'w') as f:
                json.dump(current, f)
            row = summarize.run_row(root)
            self.assertEqual((row['wait_n'], row['wait_p50'], row['wait_p99']), (4, 21.5, 33.0))
            self.assertEqual((row['tick_late_n'], row['tick_late_p99']), (9, 0.4))
            self.assertEqual(row['queue_depth_window_mean'], 1.25)
            self.assertEqual(row['queue_depth_window_max'], 3)
            self.assertEqual(row['pongs_rx_udp'], 3)
            self.assertEqual((row['align_p50'], row['align_mean']), (12.1, 14.5))
            self.assertEqual((row['queue_wait_mean'], row['queue_wait_p99']), (8.3, 33.4))
            self.assertEqual(row['stopped_total'], 7)
            self.assertEqual(row['ack_coverage'], 0.1333)  # 표본 4 / 보낸 입력 30
            # 진행 1000번당 px = 240 / 2000 x 1000, 오차 있는 STATE 19 / 1900
            self.assertEqual((row['paddle_err_pk'], row['paddle_err_nonzero_pct'], row['paddle_err_max']),
                             (120.0, 1.0, 24))
            current['input_wait_ms'] = empty  # 표본 0이면 0이 아니라 없음
            with open(os.path.join(root, 'loadgen.json'), 'w') as f:
                json.dump(current, f)
            row = summarize.run_row(root)
            self.assertEqual(row['wait_n'], 0)
            self.assertEqual(row['wait_p50'], '')
        for col in ('wait_p50', 'tick_late_p99', 'queue_depth_window_mean', 'pongs_rx_udp',
                    'align_p50', 'align_mean', 'queue_wait_mean', 'queue_wait_p99',
                    'stopped_total', 'ack_coverage'):
            self.assertIn(col, summarize.RUN_COLS)
        for col in ('align_p50', 'queue_wait_mean', 'queue_wait_p99', 'stopped_total', 'ack_coverage'):
            self.assertIn(col, summarize.AGG_COLS)

    def test_policy_separates_groups_and_is_visible_in_every_table(self):
        self.assertIn('input_policy', summarize.GROUP)
        groups = {}
        for scenario in ['S1', 'S2', 'S3', 'selfcheck']:
            for policy in [0, 4]:
                row = dict(scenario=scenario, mode='tcp', bots=2, delay_ms=20,
                           loss_pct=0, jitter_ms=10, input_policy=policy, input_redundancy=4, status='ok')
                groups[tuple(row[k] for k in summarize.GROUP)] = [row]
        with tempfile.TemporaryDirectory() as root:
            summarize.write_tables(root, groups)
            with open(os.path.join(root, 'tables.md'), encoding='utf-8') as f:
                text = f.read()
            lines = text.splitlines()
            heads = [lines[i] for i in range(len(lines) - 1) if lines[i + 1].startswith('|---|')]
            # 조건 표는 모두 정책 열로 시작한다. 시도 수 표만 시나리오로 시작한다
            self.assertEqual([h for h in heads if not h.startswith('| 정책 |')],
                             ['| 시나리오 | 시도 | 정상 | 무효 (stalled) | 실패 |'])
            for title in ('## S1 규모', '## S2 전송 비교', '## S3 지연 흔들림', '## 응답 분해',
                          '## 정책 짝 비교', '## 입력 큐 동작', '## 전송 상태', '## 대역',
                          '## 측정 건강', '## 자체 검증', '## 무효 · 실패 시도', '## 빌드 · 실행 기록'):
                self.assertIn(title, text)
            self.assertIn('| 0 FIFO |', text)
            self.assertIn('| 4 Adaptive |', text)
            self.assertIn('ACK 관측 건너뜀', text)
            # 비율 · 분위수 열은 분모와 구하는 법을 머리글에 적는다
            for head in ('누적 확인 표본 비율 %', '정확한 번호 표본 비율 %',
                         '패들 위치 오차 px / 1000 플레이어 진행', '서버 진행 처리 µs (초별 p99의 중앙값)',
                         '버린 입력 % (분모: 처리를 끝낸 입력)',
                         '건너뛴 진행 % (분모: 받아들인 STATE + 건너뛴 진행)',
                         'STATE 간격 100ms 초과 % (보간 끊김 추정)'):
                self.assertIn(f'| {head} |', text)
            self.assertNotIn('반영 안 된 입력', text)
            self.assertIn('실행/폐기 수가 아니다', text)
            self.assertIn('회차별 기록 없음', text)
            self.assertNotIn('~', text)

    def test_pooled_quantile_uses_hist_rule_not_mean_of_run_quantiles(self):
        # 회차 a: 100개 모두 칸 99(9.9-10.0ms). 회차 b: 90개는 칸 99, 10개는 칸 999(99.9-100.0ms)
        a = dict(count=100, max=9.97, mean=9.95, overflow=0, bin_ms=0.1, bins=[[99, 100]])
        b = dict(count=100, max=99.97, mean=18.95, overflow=0, bin_ms=0.1, bins=[[99, 90], [999, 10]])
        # hist.c 규칙: 순위 올림, 칸 위쪽 끝, max로 자름
        self.assertEqual(summarize.hist_quantile(a, 0.99), 9.97)   # 위쪽 끝 10.0 > max 9.97
        self.assertEqual(summarize.hist_quantile(b, 0.5), 10.0)    # 순위 50, 칸 99의 위쪽 끝
        self.assertEqual(summarize.hist_quantile(b, 0.9), 10.0)    # 순위 90 = 칸 99의 마지막 표본
        self.assertEqual(summarize.hist_quantile(b, 0.91), 99.97)  # 순위 91은 칸 999, max로 자름
        self.assertEqual(summarize.hist_quantile(b, 0.0), 10.0)    # 순위 0은 1로
        self.assertIsNone(summarize.hist_quantile(dict(count=0, bins=[]), 0.5))
        rows = [dict(status='ok', inputs_sent=100, _hists={'lat_cum': a}),
                dict(status='ok', inputs_sent=100, _hists={'lat_cum': b})]
        # 합친 200개: p95 순위 190 = 칸 99의 마지막 표본 → 10.0. 회차별 p95는 9.97과 99.97(평균 54.97)
        value, per_run = summarize.pooled_quantile(rows, 'lat_cum', 0.95)
        self.assertEqual((value, per_run), (10.0, [9.97, 99.97]))
        self.assertNotAlmostEqual(value, sum(per_run) / 2, places=1)
        self.assertEqual(summarize.pooled_quantile(rows, 'lat_cum', 0.99)[0], 99.97)  # 순위 198
        self.assertEqual(summarize.qcell(rows, 'lat_cum', 0.95, 2), '10.00 (9.97-99.97)')
        pooled = summarize.pool_hists([a, b])
        self.assertEqual((pooled['count'], pooled['bins'], pooled['max']),
                         (200, [(99, 190), (999, 10)], 99.97))
        self.assertAlmostEqual(pooled['mean'], 14.45)
        # 무효 회차의 칸은 합치지 않는다
        rows[1]['status'] = 'stalled'
        self.assertEqual(summarize.pooled_quantile(rows, 'lat_cum', 0.99), (9.97, [9.97]))

    def test_quantile_is_undetermined_when_coverage_is_below_q(self):
        h = dict(count=100, max=9.97, mean=9.95, overflow=0, bin_ms=0.1, bins=[[99, 100]])
        rows = [dict(status='ok', inputs_sent=105, _hists={'lat_cum': h, 'lat': h, 'rtt': h})
                for _ in range(2)]
        # 표본 200 / 보낸 입력 210 = 0.952: p50 · p95는 정해지고 p99는 정해지지 않는다
        self.assertEqual(summarize.qcell(rows, 'lat_cum', 0.5), '10.0')
        self.assertEqual(summarize.qcell(rows, 'lat_cum', 0.95), '10.0')
        self.assertEqual(summarize.qcell(rows, 'lat_cum', 0.99), '판정 불가')
        self.assertEqual(summarize.qcell(rows, 'lat', 0.99), '판정 불가')
        # 보낸 입력이 분모가 아닌 히스토그램(RTT)은 표본 비율을 따지지 않는다
        self.assertEqual(summarize.qcell(rows, 'rtt', 0.99), '10.0')
        # 표본이 하나도 없는 정상 회차도 분모에는 들어간다
        rows.append(dict(status='ok', inputs_sent=200, _hists={'lat_cum': dict(count=0, bins=[])}))
        self.assertEqual(summarize.qcell(rows, 'lat_cum', 0.5), '판정 불가')
        self.assertEqual(summarize.qcell([dict(status='ok', inputs_sent=5)], 'lat_cum', 0.5), '없음')

    def test_invalid_runs_are_marked_and_excluded(self):
        rows = [dict(status='ok', rep=1, lat_cum_mean=50.0),
                dict(status='stalled', rep=1, lat_cum_mean=500.0),
                dict(status='loadgen_rc1', rep=2, lat_cum_mean=900.0)]
        self.assertEqual(summarize.cell(rows, 'lat_cum_mean'), '50.0')
        self.assertEqual(summarize.reps_cell(rows), '1/3')
        with tempfile.TemporaryDirectory() as root:
            ok = write_run(root, 'S2', 'ok', make_lg([50.0] * 10, [50.0] * 10, 10))
            late = write_run(root, 'S2', 'late', make_lg([50.0] * 10, [50.0] * 10, 10, tick_late_max=40.0))
            lag = make_lg([50.0] * 10, [50.0] * 10, 10)
            lag['input_send_lag_all_ms'] = make_hist([0.1, 33.4])
            lag['udp']['bind_failed'] = 2
            lagged = write_run(root, 'S2', 'lag', lag)
            dropped = write_run(root, 'S3', 'dropped', make_lg([50.0] * 10, [50.0] * 10, 10), _dropped=4)
            scale = write_run(root, 'S1', 'scale', make_lg([50.0] * 10, [50.0] * 10, 10, tick_late_max=40.0),
                              _dropped=4)
            failed = write_run(root, 'S2', 'failed', None, status='loadgen_rc1')
            self.assertEqual((summarize.run_row(ok)['status'], summarize.run_row(ok)['invalid_reasons']),
                             ('ok', ''))
            row = summarize.run_row(late)
            self.assertEqual((row['status'], row['invalid_reasons']), ('stalled', 'tick_late_max_ms=40.0'))
            row = summarize.run_row(lagged)
            self.assertEqual((row['status'], row['invalid_reasons']),
                             ('stalled', 'send_lag_all_max_ms=33.4;udp_bind_failed=2'))
            row = summarize.run_row(dropped)  # 서버 줄 3개에 4씩
            self.assertEqual((row['status'], row['invalid_reasons']), ('stalled', 'ticks_dropped=12'))
            # S1(규모)은 버린 진행 · 멈춤이 결과라 무효로 보지 않는다
            self.assertEqual(summarize.run_row(scale)['status'], 'ok')
            row = summarize.run_row(failed)
            self.assertEqual((row['status'], row['invalid_reasons']), ('loadgen_rc1', 'status=loadgen_rc1'))
            # bench.sh가 부르는 길: meta.json에 적고 status를 돌려준다. 다시 불러도 같다
            for _ in range(2):
                self.assertEqual(summarize.validate_run(late), 'stalled')
                with open(os.path.join(late, 'meta.json')) as f:
                    meta = json.load(f)
                self.assertEqual((meta['status'], meta['invalid_reasons']),
                                 ('stalled', ['tick_late_max_ms=40.0']))
            self.assertEqual(summarize.validate_run(ok), 'ok')
            self.assertEqual(summarize.validate_run(failed), 'loadgen_rc1')

    def test_paired_difference_and_confidence_interval(self):
        base = [dict(status='ok', rep=r, m=v) for r, v in ((1, 100.0), (2, 110.0), (3, 120.0), (4, 130.0))]
        other = [dict(status='ok', rep=r, m=v) for r, v in ((1, 90.0), (2, 95.0), (3, 115.0), (4, 118.0))]
        other.append(dict(status='ok', rep=5, m=1.0))  # 짝이 없는 회차는 쓰지 않는다
        # d = -10, -15, -5, -12: 평균 -10.5, 편차 제곱합 53, 표준편차 sqrt(53 / 3)
        n, mean, half = summarize.paired_diff(other, base, 'm')
        self.assertEqual(n, 4)
        self.assertAlmostEqual(mean, -10.5)
        self.assertAlmostEqual(half, 3.182 * math.sqrt(53 / 3) / 2)
        self.assertAlmostEqual(half, 6.687, places=3)
        self.assertEqual(summarize.paired_cells(other, base, 'm'), ('-10.5 ± 6.7 (n=4)', '예'))
        # 한쪽이 무효인 회차는 짝에서 빠진다: d = -10, -15, -5, 평균 -10, 표준편차 5, t(0.975, 2) = 4.303
        base[3]['status'] = 'stalled'
        n, mean, half = summarize.paired_diff(other, base, 'm')
        self.assertEqual(n, 3)
        self.assertAlmostEqual(mean, -10.0)
        self.assertAlmostEqual(half, 4.303 * 5 / math.sqrt(3))
        self.assertEqual(summarize.paired_cells(other, base, 'm'), ('-10.0 ± 12.4 (n=3)', '아니오'))
        self.assertEqual(summarize.paired_cells(other[:1], base, 'm'), ('-10.0 (n=1, 구간 없음)', '판정 불가'))
        self.assertEqual(summarize.paired_cells([], base, 'm'), ('없음', '판정 불가'))
        self.assertEqual(summarize.T975[1], 12.706)
        self.assertEqual(summarize.T975[9], 2.262)

    def test_summarize_folder_with_new_invalid_and_old_runs(self):
        historical = {
            'config': {'mode': 'udp'},
            'window': dict(inputs_sent=30, states_rx=0, tick_skip_ratio=0,
                           states_reordered=0, inputs_unreflected=7, latency_untracked=2),
            'connect': dict(ok=2, fail=0, dropped_after_welcome=0),
            'udp': dict(bound=2, fallback_tcp=0),
            'matches_started': 1, 'window_s': 1,
            'input_latency_ms': make_hist([30.0] * 30), 'state_interval_ms': make_hist([33.3] * 30),
            'rtt_ms': make_hist([0.2] * 3), 'input_send_lag_ms': make_hist([0.1] * 30),
            'input_send_lag_all_ms': make_hist([0.1] * 30),
            'inputs_late_tick_all': 0, 'tool': {'cpu_util': 0.01},
        }
        with tempfile.TemporaryDirectory() as root:
            # 값은 칸의 위쪽 끝 바로 아래에 둔다(분위수가 칸 위쪽 끝이라 0.1ms 올라가지 않게)
            fifo = {1: 99.99, 2: 109.99, 3: 119.99}
            catchup = {1: 89.99, 2: 94.99, 3: 114.99}
            for rep in (1, 2, 3):
                write_run(root, 'S2', f'tcp_p0_r{rep}', make_lg([fifo[rep]] * 100, [fifo[rep]] * 100, 100),
                          rep=rep, server_bin_sha256='aa', git_commit='c1', start_utc=f'2026-01-01T00:0{rep}:00Z',
                          netem_seed=rep, phase_spread=1, run_index=rep)
                # 정책 1은 정확한 번호 표본이 90%뿐이다: 그 p95 · p99는 판정 불가
                write_run(root, 'S2', f'tcp_p1_r{rep}',
                          make_lg([catchup[rep]] * 100, [catchup[rep]] * 90, 100, policy=1),
                          rep=rep, input_policy=1, server_bin_sha256='aa', git_commit='c1',
                          start_utc=f'2026-01-01T00:1{rep}:00Z', netem_seed=rep, phase_spread=1)
            # 무효로 다시 잰 시도: 폴더 이름만 다르고 meta의 run은 원래 이름이다
            write_run(root, 'S2', 'tcp_p1_r1_invalid1',
                      make_lg([900.0] * 100, [900.0] * 90, 100, tick_late_max=50.0, policy=1),
                      run='tcp_p1_r1', rep=1, input_policy=1, status='stalled')
            write_run(root, 'selfcheck', 'old', historical, mode='udp', delay_ms=0, loss_pct=0)
            os.remove(os.path.join(root, 'selfcheck', 'old', 'server_stats.jsonl'))
            argv = sys.argv
            sys.argv = ['summarize.py', root]
            try:
                summarize.main()
            finally:
                sys.argv = argv
            with open(os.path.join(root, 'tables.md'), encoding='utf-8') as f:
                text = f.read()
            with open(os.path.join(root, 'summary.csv'), encoding='utf-8') as f:
                runs = {r['run']: r for r in csv.DictReader(f)}
            with open(os.path.join(root, 'summary_agg.csv'), encoding='utf-8') as f:
                agg = {(r['scenario'], r['input_policy']): r for r in csv.DictReader(f)}
        self.assertEqual(len(runs), 8)
        self.assertEqual((runs['tcp_p1_r1_invalid1']['status'], runs['tcp_p1_r1']['status']),
                         ('stalled', 'ok'))
        self.assertEqual(runs['tcp_p1_r1_invalid1']['invalid_reasons'], 'tick_late_max_ms=50.0')
        run = runs['tcp_p0_r1']
        for col, want in (('lat_cum_mean', 99.99), ('lat_mean', 99.99), ('wait_mean', 20.0),
                          ('rtt_mean', 40.0), ('outside_mean', 79.99), ('other_mean', 39.99)):
            self.assertAlmostEqual(float(run[col]), want, places=6, msg=col)
        self.assertEqual((float(run['cum_coverage']), float(runs['tcp_p1_r1']['ack_coverage'])), (1.0, 0.9))
        # 버린 입력 % = (2 + 1) / (27 + 2 + 1), 반복은 피드백 진행 30번(구간 2 x 15) 중 3번
        self.assertEqual((float(run['dropped_input_pct']), float(run['repeated_pk'])), (10.0, 100.0))
        self.assertEqual(float(run['state_gap_over_100ms_pct']), 5.0)
        # 대역: 3초 x 접속 2 = 6 플레이어-초. 올림 1800 B / 6, 180 프레임 / 6, 프레임 평균 10 B
        self.assertEqual((float(run['bw_tcp_up_bps']), float(run['bw_tcp_up_fps']), float(run['bw_tcp_up_size']),
                          float(run['bw_tcp_down_bps']), run['bw_udp_up_size']),
                         (300.0, 30.0, 10.0, 720.0, ''))
        old = runs['old']
        self.assertEqual((old['lat_cum_mean'], old['cum_coverage'], old['wait_mean'], old['dropped_input_pct'],
                          old['srv_tick_us_p99_med'], old['bw_up_bps']), ('', '', '', '', '', ''))
        self.assertEqual((agg[('S2', '1')]['reps'], agg[('S2', '1')]['reps_ok'],
                          agg[('S2', '1')]['reps_invalid']), ('4', '3', '1'))
        # 무효 시도(900ms)는 평균에 들어가지 않는다. 합친 p99는 정상 회차 300개의 순위 297
        self.assertAlmostEqual(float(agg[('S2', '1')]['lat_cum_mean_mean']), 99.99, places=3)
        self.assertEqual(float(agg[('S2', '1')]['lat_cum_p99_pooled']), 114.99)
        self.assertEqual((agg[('S2', '1')]['lat_p50_pooled'], agg[('S2', '1')]['lat_p99_pooled']), ('95.0', ''))
        self.assertIn('| 1 CatchUp | 1 | tcp | 3/4 | 100.0 (90.0-115.0) | 95.0 (90.0-115.0) '
                      '| 115.0 (90.0-115.0) | 115.0 (90.0-115.0) | 100.00 | 100.0 (90.0-115.0) '
                      '| 95.0 (90.0-115.0) | 판정 불가 | 판정 불가 | 90.00 |', text)
        # 짝 비교: d = -10, -15, -5 → -10.0 ± 4.303 x 5 / sqrt(3). 패들 오차는 세 회차 모두 +12
        self.assertIn('| 1 CatchUp | 손실 1% | tcp | -10.0 ± 12.4 (n=3) | 아니오 | +12.0 ± 0.0 (n=3) | 예 |',
                      text)
        self.assertIn('| S2 | 7 | 6 | 1 | 0 |', text)
        self.assertIn('- S2/tcp_p1_r1_invalid1: stalled (tick_late_max_ms=50.0)', text)
        self.assertIn('| 0 FIFO | 손실 1% | 300.0 | 30.0 | 10.0 | 720.0 | 30.0 | 24.0 |', text)
        self.assertIn('- 서버 바이너리 sha256: 1가지 (aa)', text)
        self.assertIn('- netem 시드를 준 시도: 6/6', text)
        self.assertIn('| 0 FIFO | selfcheck | udp | 0 | 1/1 | 1 | 없음 | 없음 | 30.0 | 30.0 |', text)


if __name__ == '__main__':
    unittest.main()
