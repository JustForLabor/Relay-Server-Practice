import json
import os
import tempfile
import unittest
import summarize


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
            self.assertEqual(row['ack_coverage'], 0.133)  # 표본 4 / 보낸 입력 30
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
                           loss_pct=0, jitter_ms=10, input_policy=policy, status='ok')
                groups[tuple(row[k] for k in summarize.GROUP)] = [row]
        with tempfile.TemporaryDirectory() as root:
            summarize.write_tables(root, groups)
            with open(os.path.join(root, 'tables.md'), encoding='utf-8') as f:
                text = f.read()
            self.assertEqual(text.count('| 정책 |'), 4)
            self.assertIn('ACK 관측 건너뜀', text)
            self.assertEqual(text.count('| 응답 표본 비율 % |'), 4)
            self.assertNotIn('반영 안 된 입력', text)
            self.assertIn('실행/폐기 수가 아니다', text)


if __name__ == '__main__':
    unittest.main()
