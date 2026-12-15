"""Data-integrity tests. All fixtures are artificial; no disease claims or API calls."""
import argparse
import copy
import hashlib
import json
import tempfile
import unittest
from pathlib import Path

from PIL import Image

from dataset import CLASSES, export, rectangle, reviewed_annotation, starts, write_csv
from predict_tiled import merge_boxes
from propose_labels import parse_response, prepare_outputs, run_path, save_json

ROOT = Path(__file__).resolve().parent


def annotation(negative=False):
    result = [{"from_name": "review", "type": "choices", "value": {"choices": ["approved_negative" if negative else "approved_positive"]}}]
    if not negative:
        result += [{"from_name": "symptom", "type": "rectanglelabels", "value": {
            "x": 5 + i * 30, "y": 20, "width": 20, "height": 30, "rotation": 0,
            "rectanglelabels": [label]}} for i, label in enumerate(CLASSES)]
    return {"was_cancelled": False, "result": result}


class PipelineTests(unittest.TestCase):
    def setUp(self):
        (ROOT / "runs").mkdir(exist_ok=True)
        self.temp = tempfile.TemporaryDirectory(dir=ROOT / "runs")
        self.root = Path(self.temp.name)
        self.project = self.root / "project"
        (self.project / "images").mkdir(parents=True)
        self.frames, self.tiles, self.tasks = [], [], []
        for i, split in enumerate(("train", "val", "train")):
            name = f"tile{i}"
            image_path = self.project / "images" / f"{name}.jpg"
            Image.new("RGB", (100, 100), (60 + i * 50, 100, 40)).save(image_path)
            sha = hashlib.sha256(image_path.read_bytes()).hexdigest()
            self.frames.append(dict(image_id=f"frame{i}", filename=f"source{i}.jpg", split=split,
                                    group_id=f"plant{i}", quality_status="unreviewed", latitude="", longitude=""))
            self.tiles.append(dict(tile_id=name, image_id=f"frame{i}", image=f"images/{name}.jpg",
                                   x=0, y=0, width=100, height=100, source_sha256=f"source_sha_{i}", tile_sha256=sha))
            self.tasks.append({"data": {"tile_id": name}, "annotations": [annotation(negative=i == 2)]})
        self.args = argparse.Namespace(project=self.project, annotations=self.root / "annotations.json", out=self.root / "dataset", classes="")
        self.save()

    def tearDown(self):
        self.temp.cleanup()

    def save(self):
        write_csv(self.project / "frames.csv", self.frames)
        (self.project / "tiles.json").write_text(json.dumps(dict(classes=CLASSES, tile_size=1024, overlap=0.2, tiles=self.tiles)))
        self.args.annotations.write_text(json.dumps(self.tasks))

    def test_reviewed_export_and_explicit_negative(self):
        export(self.args)
        self.assertEqual((self.args.out / "labels/train/tile2.txt").read_text(), "")
        self.assertEqual(len((self.args.out / "labels/train/tile0.txt").read_text().splitlines()), 3)
        self.assertTrue(self.args.out.with_suffix(".zip").exists())
        self.assertIn("names: [\"yellowing\", \"leaf_curl\", \"mosaic_like\"]", (self.args.out / "data.yaml").read_text())
        with self.assertRaisesRegex(ValueError, "already exists"):
            export(self.args)

    def test_predictions_are_not_ground_truth(self):
        for task in self.tasks:
            task["predictions"] = task.pop("annotations")
        self.save()
        with self.assertRaisesRegex(ValueError, "independent train AND val"):
            export(self.args)
        self.assertFalse(self.args.out.exists())

    def test_same_group_cannot_cross_splits(self):
        self.frames[1]["group_id"] = self.frames[0]["group_id"]
        self.save()
        with self.assertRaisesRegex(ValueError, "Data leakage: group"):
            export(self.args)

    def test_same_source_cannot_cross_splits(self):
        self.tiles[1]["source_sha256"] = self.tiles[0]["source_sha256"]
        self.save()
        with self.assertRaisesRegex(ValueError, "Data leakage: source"):
            export(self.args)

    def test_group_must_be_assigned(self):
        self.frames[0]["group_id"] = ""
        self.save()
        with self.assertRaisesRegex(ValueError, "Assign a real group_id"):
            export(self.args)

    def test_positive_without_boxes_is_rejected(self):
        task = {"annotations": [annotation(negative=True)]}
        task["annotations"][0]["result"][0]["value"]["choices"] = ["approved_positive"]
        with self.assertRaisesRegex(ValueError, "Positive requires boxes"):
            reviewed_annotation(task, CLASSES)

    def test_missing_review_is_rejected(self):
        task = {"annotations": [annotation()]}
        task["annotations"][0]["result"] = task["annotations"][0]["result"][1:]
        with self.assertRaisesRegex(ValueError, "explicit review choice"):
            reviewed_annotation(task, CLASSES)

    def test_out_of_bounds_nan_and_rotation_are_rejected(self):
        original = annotation()["result"][1]["value"]
        for changes in ({"x": 99}, {"width": float("nan")}, {"rotation": 30}, {"width": 0}):
            with self.subTest(changes=changes), self.assertRaises(ValueError):
                rectangle({**original, **changes}, CLASSES)

    def test_exact_multi_class_box_is_rejected(self):
        task = {"annotations": [annotation()]}
        extra = copy.deepcopy(task["annotations"][0]["result"][1])
        extra["value"]["rectanglelabels"] = ["leaf_curl"]
        task["annotations"][0]["result"].append(extra)
        with self.assertRaisesRegex(ValueError, "multiple class boxes"):
            reviewed_annotation(task, CLASSES)

    def test_disabled_class_never_becomes_background(self):
        self.args.classes = "leaf_curl"
        with self.assertRaisesRegex(ValueError, "one enabled symptom"):
            export(self.args)

    def test_modified_pixels_invalidate_labels(self):
        Image.new("RGB", (100, 100), "red").save(self.project / "images/tile0.jpg")
        with self.assertRaisesRegex(ValueError, "Tile changed"):
            export(self.args)

    def test_tiles_cover_edges_without_gaps(self):
        for length in (100, 1024, 1025, 2748, 3664):
            values = starts(length, 1024, 0.2)
            self.assertEqual(values[0], 0)
            self.assertEqual(values[-1] + min(length, 1024), length)
            self.assertEqual(len(values), len(set(values)))
            self.assertTrue(all(b - a <= 1024 for a, b in zip(values, values[1:])))

    def test_nms_merges_overlap_but_retains_other_leaves_and_classes(self):
        boxes = [[100, 100, 200, 200, .9, 0], [102, 100, 202, 200, .8, 0],
                 [300, 300, 400, 400, .7, 0], [100, 100, 200, 200, .6, 1]]
        self.assertEqual(len(merge_boxes(boxes)), 3)

    def test_incomplete_or_refused_api_is_not_negative(self):
        for raw in ({"status": "incomplete"}, {"status": "completed", "output": [{"type": "message", "content": [{"type": "refusal"}]}]}):
            with self.assertRaises(ValueError):
                parse_response(raw)
        good = {"status": "completed", "output": [{"type": "message", "content": [{"type": "output_text", "text": '{"findings": [], "review_notes": "needs review"}'}]}]}
        self.assertEqual(parse_response(good)["findings"], [])

    def test_saved_passes_assemble_as_predictions_not_annotations(self):
        output = self.project / 'proposals' / 'test'
        output.mkdir(parents=True)
        for run in (1, 2, 3):
            save_json(run_path(output, 'tile0', run), dict(model='test-model', prompt_version='test',
                      tile_sha256=self.tiles[0]['tile_sha256'], run=run,
                      proposal=dict(findings=[], review_notes='Synthetic empty'),
                      raw_response=dict(id=f'response_{run}', usage=dict(input_tokens=10, output_tokens=5, total_tokens=15))))
        tasks = [{'data': {'tile_id': t['tile_id']}} for t in self.tiles]
        result = prepare_outputs(self.project, tasks, {t['tile_id']: t for t in self.tiles}, output, 'test-model', 'test', 3)
        self.assertEqual(result['completed_calls'], 3)
        self.assertEqual(result['expected_calls'], 9)
        self.assertEqual(result['all_runs_empty_tiles'], 1)
        self.assertEqual(result['usage']['total_tokens'], 45)
        self.assertTrue(all('annotations' not in t for t in tasks))
        self.assertTrue(all(reviewed_annotation(t, CLASSES) is None for t in tasks))

    def test_reused_response_id_does_not_count_as_repeated_analyses(self):
        output = self.project / 'proposals' / 'test'
        output.mkdir(parents=True)
        for run in (1, 2):
            save_json(run_path(output, 'tile0', run), dict(model='test-model', prompt_version='test',
                      tile_sha256=self.tiles[0]['tile_sha256'], run=run,
                      proposal=dict(findings=[], review_notes='Synthetic empty'), raw_response=dict(id='same_id')))
        with self.assertRaisesRegex(ValueError, 'Duplicate response IDs'):
            prepare_outputs(self.project, [{'data': {'tile_id': 'tile0'}}], {t['tile_id']: t for t in self.tiles}, output, 'test-model', 'test', 3)


if __name__ == "__main__":
    unittest.main()
