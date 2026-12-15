import unittest

from consensus import compare_runs


def leaf(label='yellowing', x=10, y=10, width=20, height=20, visibility='clear'):
    return dict(label=label, x=x, y=y, width=width, height=height,
                visibility=visibility, evidence='Synthetic test only')


def proposal(*findings):
    return dict(findings=list(findings), review_notes='Synthetic test only')


class ConsensusTests(unittest.TestCase):
    def test_three_matching_passes_are_consistent(self):
        result = compare_runs({r: proposal(leaf(x=10+r/10)) for r in (1, 2, 3)})
        self.assertEqual(len(result['groups']), 1)
        self.assertEqual(result['groups'][0]['status'], 'consistent')
        self.assertEqual(result['groups'][0]['agreeing_runs'], 3)

    def test_dissenting_label_remains_visible(self):
        result = compare_runs({1: proposal(leaf()), 2: proposal(leaf()), 3: proposal(leaf('leaf_curl'))})
        group = result['groups'][0]
        self.assertEqual(group['status'], 'label_conflict')
        self.assertEqual(group['label_votes'], {'yellowing': 2, 'leaf_curl': 1})
        self.assertEqual(len(group['members']), 3)

    def test_minority_finding_is_not_discarded(self):
        result = compare_runs({1: proposal(leaf()), 2: proposal(), 3: proposal()})
        self.assertEqual(result['groups'][0]['status'], 'single_or_minority')
        self.assertFalse(result['all_runs_empty'])

    def test_majority_does_not_hide_missing_detection(self):
        result = compare_runs({1: proposal(leaf()), 2: proposal(leaf()), 3: proposal()})
        self.assertEqual(result['groups'][0]['status'], 'majority')
        self.assertEqual(result['groups'][0]['agreeing_runs'], 2)

    def test_same_run_duplicates_cannot_inflate_votes(self):
        result = compare_runs({1: proposal(leaf(), leaf(), leaf()), 2: proposal(), 3: proposal()})
        self.assertEqual(len(result['groups']), 3)
        self.assertTrue(all(g['agreeing_runs'] == 1 for g in result['groups']))

    def test_missing_pass_is_not_empty_pass(self):
        result = compare_runs({1: proposal(), 2: proposal()})
        self.assertFalse(result['all_runs_empty'])
        self.assertFalse(result['complete'])
        result = compare_runs({1: proposal(leaf()), 2: proposal(leaf())})
        self.assertIn('incomplete_runs', result['groups'][0]['flags'])
        self.assertEqual(result['groups'][0]['expected_runs'], 3)

    def test_three_empty_passes_are_only_negative_candidates(self):
        result = compare_runs({r: proposal() for r in (1, 2, 3)})
        self.assertTrue(result['all_runs_empty'])
        self.assertNotIn('approved_negative', str(result))

    def test_large_containing_box_does_not_match_small_leaf(self):
        result = compare_runs({1: proposal(leaf(x=0, y=0, width=90, height=90)),
                               2: proposal(leaf()), 3: proposal(leaf())})
        self.assertEqual(len(result['groups']), 2)
        self.assertEqual(sum(len(g['members']) for g in result['groups']), 3)

    def test_transitive_overlap_cannot_form_false_three_vote_group(self):
        # Adjacent boxes overlap sufficiently; the two end boxes do not.
        result = compare_runs({1: proposal(leaf(x=0)), 2: proposal(leaf(x=5)), 3: proposal(leaf(x=10))})
        self.assertEqual(len(result['groups']), 2)
        self.assertFalse(any(g['agreeing_runs'] == 3 for g in result['groups']))

    def test_box_variation_and_uncertainty_are_visible(self):
        result = compare_runs({1: proposal(leaf(x=10)), 2: proposal(leaf(x=13)), 3: proposal(leaf(x=15, visibility='uncertain'))})
        group = result['groups'][0]
        self.assertEqual(group['status'], 'all_runs_with_flags')
        self.assertIn('box_variation', group['flags'])
        self.assertIn('model_uncertain', group['flags'])

    def test_separate_leaves_are_not_combined_by_class(self):
        result = compare_runs({1: proposal(leaf(x=0)), 2: proposal(leaf(x=40)), 3: proposal(leaf(x=75))})
        self.assertEqual(len(result['groups']), 3)

    def test_representative_is_an_actual_box(self):
        leaves = [leaf(x=10), leaf(x=11), leaf(x=12)]
        result = compare_runs({r: proposal(f) for r, f in enumerate(leaves, 1)})
        box = result['groups'][0]['box']
        self.assertIn(box, [{k: f[k] for k in box} for f in leaves])


if __name__ == '__main__':
    unittest.main()
