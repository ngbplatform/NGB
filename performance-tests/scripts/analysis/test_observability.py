import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from observability import analyze_pairs, change


class ObservabilityTests(unittest.TestCase):
    def test_zero_baselines_do_not_produce_a_percentage(self):
        self.assertIsNone(change(0, 1, 1))
        self.assertIsNone(change(None, 1, 1))
        self.assertIsNone(change(1, float('nan'), -1))

    def test_only_comparable_pairs_contribute_to_medians(self):
        with TemporaryDirectory() as directory:
            def summary(name, rate, p95, dataset):
                path = Path(directory, name + '.json')
                path.write_text(json.dumps({
                    'runConfiguration': {'profile': 'test'},
                    'metrics': {
                        'http_reqs': {'values': {'rate': rate}},
                        'http_req_duration': {'values': {'p(95)': p95}},
                        'http_req_failed': {'values': {'passes': 0}},
                        'ngb_business_operation_failed': {'values': {'passes': 0}},
                        'checks': {'values': {'fails': 0}, 'thresholds': {'rate==1': {'ok': True}}},
                        'dropped_iterations': {'values': {'count': 0}},
                    }
                }))
                path.with_suffix('.manifest.json').write_text(json.dumps({
                    'settings': {'writes': True}, 'datasetId': dataset,
                }))
                return path

            pairs = [(summary('base' + str(i), 100, 200, 'snapshot'),
                      summary('candidate' + str(i), 99, 204, 'snapshot' if i < 3 else 'unknown'))
                     for i in range(4)]
            result = analyze_pairs('B-C', pairs)
            self.assertEqual(result['comparablePairs'], 3)
            self.assertAlmostEqual(result['throughputLossPercent']['median'], 1)
            self.assertAlmostEqual(result['p95GrowthPercent']['maximum'], 2)
            self.assertFalse(result['requiresMorePairs'])
            self.assertTrue(result['observations'][-1]['issues'])
            self.assertIsNone(analyze_pairs('E-F', pairs)['budgetPercent'])
            with self.assertRaises(ValueError):
                analyze_pairs('B-C', pairs * 2)
