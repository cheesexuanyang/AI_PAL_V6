"""Create a local, read-only visual report of saved blind-pass proposals."""
import argparse
import html
import json
from collections import Counter
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

COLORS = {'consistent': '#13745c', 'majority': '#b36800', 'single_or_minority': '#a23ac5',
          'label_conflict': '#d13c45', 'all_runs_with_flags': '#b36800'}
STATUS = {'consistent': 'All passes agree; stable boxes', 'majority': 'Majority only',
          'single_or_minority': 'Single/minority finding', 'label_conflict': 'Different symptom labels',
          'all_runs_with_flags': 'All labels agree; inspect flags'}


def escape(value):
    return html.escape(str(value), quote=True)


def annotate(source, groups, output):
    with Image.open(source) as raw:
        image = raw.convert('RGB')
    draw = ImageDraw.Draw(image)
    try:
        font = ImageFont.truetype('arialbd.ttf', 17)
    except OSError:
        font = ImageFont.load_default()
    for group in groups:
        box = group['box']
        x, y = box['x'] * image.width / 100, box['y'] * image.height / 100
        x2, y2 = x + box['width'] * image.width / 100, y + box['height'] * image.height / 100
        color = COLORS.get(group['status'], '#4764c8')
        draw.rectangle((x, y, x2, y2), outline=color, width=3)
        # Keep the leaf visible; the table carries the full symptom text.
        text = f"#{group['group_id']}" if group['status'] == 'raw' else f"#{group['group_id']} {group['agreeing_runs']}/{group['expected_runs']}"
        bounds = draw.textbbox((0, 0), text, font=font)
        text_width, text_height = bounds[2]-bounds[0]+8, bounds[3]-bounds[1]+8
        tx, ty = max(0, min(x, image.width-text_width)), max(0, y-text_height)
        draw.rectangle((tx, ty, tx+text_width, ty+text_height), fill=color)
        draw.text((tx+4, ty+2-bounds[1]), text, fill='white', font=font)
    image.save(output, quality=94, subsampling=0)


def build(project):
    summary = json.loads((project / 'pilot_summary.json').read_text(encoding='utf-8'))
    manifest = json.loads((project / 'tiles.json').read_text(encoding='utf-8'))
    tiles = {tile['tile_id']: tile for tile in manifest['tiles']}
    output = project / 'review_previews'
    output.mkdir(exist_ok=True)
    proposal_dir = project / 'proposals' / summary['prompt_version']
    total = sum(summary['status_counts'].values())
    stable = summary['status_counts'].get('consistent', 0)
    intro = f'''<!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>Chilli pilot: three-pass review</title><style>
*{{box-sizing:border-box}}body{{margin:0;background:#f4f6f5;color:#1e3029;font:16px/1.5 system-ui,sans-serif}}
main{{max-width:1380px;margin:auto;padding:32px}}h1{{font-size:34px;line-height:1.15;margin:8px 0 16px}}h2{{font-size:23px}}
.muted{{color:#53665d}}.notice{{background:#fff0cc;padding:18px;border-left:5px solid #b36800;border-radius:5px}}
.stats{{display:flex;flex-wrap:wrap;gap:16px;margin:24px 0}}.stat{{background:white;padding:18px;flex:1;min-width:170px;border-radius:10px}}
.stat strong{{display:block;font-size:30px}}article{{background:white;margin:28px 0;padding:24px;border-radius:12px;box-shadow:0 2px 10px #163d1710}}
.images{{display:grid;grid-template-columns:1fr 1fr;gap:20px}}figure{{margin:0}}img{{width:100%;height:auto;display:block;border-radius:6px}}
figcaption{{font-weight:650;padding:8px 0}}a{{color:#185eab}}table{{border-collapse:collapse;width:100%;font-size:14px;margin:18px 0}}
th,td{{padding:10px;border-bottom:1px solid #dce4df;text-align:left;vertical-align:top}}th{{background:#f2f5f3}}
.tag{{display:inline-block;padding:3px 8px;color:white;border-radius:4px;font-size:12px}}.scroll{{overflow:auto}}
details{{margin:18px 0;border-top:1px solid #dce4df;padding-top:12px}}summary{{cursor:pointer;font-weight:650}}
.passes{{display:grid;grid-template-columns:repeat(3,1fr);gap:14px;margin-top:16px}}pre{{white-space:pre-wrap;word-break:break-word;font:13px/1.5 system-ui}}
nav a{{display:inline-block;margin:4px 8px 4px 0}}@media(max-width:750px){{main{{padding:14px}}article{{padding:14px}}.images,.passes{{grid-template-columns:1fr}}}}
</style><main><p class="muted">CHILLI LEAF ANNOTATION PILOT · {escape(summary['model'])}</p>
<h1>Three passes. Every disagreement stays visible.</h1>
<p>12 sampled crops from six source photos. These are AI suggestions for review, not approved training labels or disease diagnoses.</p>
<div class="stats"><div class="stat"><strong>{summary['completed_calls']}/{summary['expected_calls']}</strong>completed analyses</div>
<div class="stat"><strong>{stable}</strong>groups with full agreement and stable boxes</div>
<div class="stat"><strong>{total-stable}</strong>other groups needing closer review</div>
<div class="stat"><strong>{summary['all_runs_empty_tiles']}</strong>crops with no proposals in any pass</div></div>
<p class="notice"><strong>Review, do not auto-approve.</strong> Three matching answers can still be wrong. Check missed leaves as well as boxes.
An empty crop is only a negative candidate. The report cannot save corrections: use Label Studio for final review.</p>
<p>Small box tags show the box number and label vote count; symptom names are in the table. A majority label is provisional; tied labels use a deterministic display choice.
The representative box is an actual proposal, not an averaged outline. Close boxes can still refer to different overlapping leaves.</p>
<nav>''' + ' '.join(f'<a href="#crop{i}">Crop {i}</a>' for i in range(1, len(summary['tiles'])+1)) + '</nav>'
    sections = []
    for index, row in enumerate(summary['tiles'], 1):
        tile_id, groups = row['tile_id'], row['groups']
        tile = tiles[tile_id]
        source = project / tile['image']
        preview_name = f'{tile_id}_combined.jpg'
        annotate(source, groups, output / preview_name)
        counts = ', '.join(f'pass {run}: {count}' for run, count in row['run_counts'].items()) or 'No completed passes'
        section = f'<article id="crop{index}"><h2>Crop {index} · {escape(tile["image_id"])}</h2><p class="muted">{escape(tile_id)}<br>{escape(counts)} findings · {row["completed_runs"]}/{row["expected_runs"]} passes complete</p>'
        section += f'<div class="images"><figure><figcaption>Clean image — check for missed leaves</figcaption><a href="{escape(tile["image"])}" target="_blank"><img loading="lazy" src="{escape(tile["image"])}" alt="Clean crop {index}"></a></figure>'
        section += f'<figure><figcaption>Combined proposals — click to enlarge</figcaption><a href="review_previews/{preview_name}" target="_blank"><img loading="lazy" src="review_previews/{preview_name}" alt="Combined proposals for crop {index}"></a></figure></div>'
        if row['all_runs_empty']:
            section += '<p class="notice">All three passes returned no boxes. Check the clean image before accepting a negative label.</p>'
        if not row['complete']:
            section += '<p class="notice">Some passes are missing. Do not interpret missing responses as agreement or a negative label.</p>'
        if groups:
            section += '<div class="scroll"><table><thead><tr><th>Box</th><th>Provisional label</th><th>Votes</th><th>Review status</th><th>Flags</th></tr></thead><tbody>'
            for group in groups:
                votes = '<br>'.join(f'{escape(label)}: {n}/{row["expected_runs"]}' for label, n in group['label_votes'].items())
                flags = ', '.join(group['flags']).replace('_', ' ') or 'None'
                section += f'<tr><td>{group["group_id"]}</td><td>{escape(group["label"])}</td><td>{votes}</td><td><span class="tag" style="background:{COLORS[group["status"]]}">{escape(STATUS[group["status"]])}</span></td><td>{escape(flags)}</td></tr>'
            section += '</tbody></table></div>'
        section += '<details><summary>Inspect the three original passes and their explanations</summary><div class="passes">'
        for run in range(1, row['expected_runs']+1):
            record_path = proposal_dir / f'{tile_id}.run{run}.json'
            if not record_path.exists():
                section += f'<p>Pass {run}: missing</p>'
                continue
            proposal = json.loads(record_path.read_text(encoding='utf-8'))['proposal']
            run_groups = [dict(group_id=i+1, label=f['label'], box={k: f[k] for k in ('x','y','width','height')},
                               status='raw', agreeing_runs=1, expected_runs=1) for i, f in enumerate(proposal['findings'])]
            run_name = f'{tile_id}_pass{run}.jpg'
            annotate(source, run_groups, output / run_name)
            explanations = '\n\n'.join(f"Box {i+1}: {f['label']} ({f['visibility']}) — {f['evidence']}" for i, f in enumerate(proposal['findings']))
            section += f'<figure><figcaption>Pass {run} · {len(run_groups)} proposals</figcaption><a href="review_previews/{run_name}" target="_blank"><img loading="lazy" src="review_previews/{run_name}" alt="Pass {run} crop {index}"></a><pre>{escape(proposal["review_notes"])}\n\n{escape(explanations)}</pre></figure>'
        section += '</div></details></article>'
        sections.append(section)
    tail = '<p class="muted">Matching heuristic: each pair of boxes in a group has intersection-over-union of at least 0.50; stable placement requires at least 0.75. One vote per pass. No findings are discarded for insufficient votes. Group counts are not verified unique leaf counts.</p></main></html>'
    destination = project / 'review_report.html'
    destination.write_text(intro + '\n'.join(sections) + tail, encoding='utf-8')
    print(destination)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--project', type=Path, required=True)
    build(parser.parse_args().project)
