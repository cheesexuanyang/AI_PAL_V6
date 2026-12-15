"""Compare blind annotation passes. Agreement never approves a training label."""
from collections import Counter
from itertools import combinations


def iou(a, b):
    width = max(0, min(a['x'] + a['width'], b['x'] + b['width']) - max(a['x'], b['x']))
    height = max(0, min(a['y'] + a['height'], b['y'] + b['height']) - max(a['y'], b['y']))
    intersection = width * height
    union = a['width'] * a['height'] + b['width'] * b['height'] - intersection
    return intersection / union if union > 0 else 0


def compare_runs(proposals, expected_runs=3, match_iou=0.5, stable_iou=0.75):
    """Input: {1: proposal, 2: proposal, ...}; output retains every valid finding.

    Greedy complete-link clustering, independent of class, matches geometry first.
    At most one box from each run can contribute to a group. Matching requires IoU
    for every member pair; centre containment and transitive chains are insufficient.
    These are review heuristics, not calibrated probabilities or object identities.
    """
    if expected_runs < 1 or not 0 < match_iou <= stable_iou <= 1:
        raise ValueError('Invalid consensus settings')
    if any(not isinstance(r, int) or not 1 <= r <= expected_runs for r in proposals):
        raise ValueError('Invalid run number')
    members = [dict(finding, run=run, finding_index=i)
               for run, proposal in sorted(proposals.items())
               for i, finding in enumerate(proposal['findings'])]
    clusters = {i: [i] for i in range(len(members))}
    owner = list(range(len(members)))
    edges = sorted(((-iou(a, b), i, j) for i, a in enumerate(members)
                    for j, b in enumerate(members[i+1:], i+1)
                    if a['run'] != b['run'] and iou(a, b) >= match_iou))
    for _, i, j in edges:
        first, second = owner[i], owner[j]
        if first == second:
            continue
        combined = clusters[first] + clusters[second]
        if len({members[k]['run'] for k in combined}) != len(combined):
            continue
        if any(iou(members[a], members[b]) < match_iou for a, b in combinations(combined, 2)):
            continue
        clusters[first] = sorted(combined)
        for k in combined:
            owner[k] = first
        del clusters[second]
    groups = []
    for indices in sorted(clusters.values(), key=lambda ids: (min(members[k]['y'] for k in ids), min(members[k]['x'] for k in ids))):
        findings = [members[k] for k in indices]
        votes = Counter(f['label'] for f in findings)
        winner = sorted(votes, key=lambda label: (-votes[label], label))[0]
        eligible = [f for f in findings if f['label'] == winner]
        # Keep an actual proposed box: choose the most central same-class member.
        representative = max(eligible, key=lambda f: sum(iou(f, other) for other in eligible))
        minimum_iou = min((iou(a, b) for a, b in combinations(findings, 2)), default=None)
        flags = []
        if len(proposals) < expected_runs:
            flags.append('incomplete_runs')
        if len(votes) > 1:
            flags.append('label_conflict')
        if any(f['visibility'] == 'uncertain' for f in findings):
            flags.append('model_uncertain')
        if minimum_iou is not None and minimum_iou < stable_iou:
            flags.append('box_variation')
        external = [members[k] for k in range(len(members)) if k not in indices]
        if any(a['run'] != b['run'] and iou(a, b) >= match_iou for a in findings for b in external):
            flags.append('ambiguous_box_match')
        if any(a['run'] != b['run'] and 0.15 <= iou(a, b) < match_iou for a in findings for b in external):
            flags.append('possible_neighbour_or_shifted_box')
        if any(a['run'] == b['run'] and iou(a, b) >= 0.8 for a in findings for b in external):
            flags.append('possible_duplicate_in_run')
        if 'label_conflict' in flags:
            status = 'label_conflict'
        elif votes[winner] == expected_runs and not flags:
            status = 'consistent'
        elif votes[winner] == expected_runs:
            status = 'all_runs_with_flags'
        elif votes[winner] > expected_runs / 2:
            status = 'majority'
        else:
            status = 'single_or_minority'
        groups.append(dict(group_id=len(groups) + 1, label=winner,
                           box={key: representative[key] for key in ('x', 'y', 'width', 'height')},
                           label_votes=dict(votes), agreeing_runs=votes[winner], detected_runs=len(findings),
                           expected_runs=expected_runs, status=status, flags=flags,
                           min_pairwise_iou=minimum_iou, members=findings))
    return dict(expected_runs=expected_runs, completed_runs=len(proposals),
                complete=len(proposals) == expected_runs,
                run_counts={str(r): len(p['findings']) for r, p in sorted(proposals.items())},
                all_runs_empty=len(proposals) == expected_runs and not members,
                groups=groups, status_counts=dict(Counter(g['status'] for g in groups)),
                review_notes={str(r): p.get('review_notes', '') for r, p in sorted(proposals.items())},
                rule='Geometry IoU >= 0.50 per pair; stable >= 0.75; one vote/run; all findings retained; no auto-approval.')
