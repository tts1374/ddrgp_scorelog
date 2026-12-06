from __future__ import annotations

import base64
import csv
import hashlib
import io
import json
import random
import sqlite3
from contextlib import closing
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import Mock
from zipfile import ZipFile

import pytest
from PIL import Image, ImageDraw
from test_title_artist_evaluation import alpha_extractor, fixture_paths, write_artifact
from test_unresolved_candidate_evaluation import _ingest_artifact

from tools.decisions_poc import __main__ as cli
from tools.decisions_poc import evaluation, inputs
from tools.vision_poc import jacket_reference_catalog, master_match, title_artist_evaluation

NONE = evaluation.NONE_OF_THE_ABOVE
TRUTH = "song-alpha"


@pytest.fixture
def collector(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> tuple[Path, Path, Path]:
    master, catalog, root = fixture_paths(tmp_path, monkeypatch)
    monkeypatch.setattr(cli, "REPO_ROOT", tmp_path)
    for index in range(3):
        relative = write_artifact(
            root, catalog, index=index, source_color=(10 * (index + 1), 30, 40), composite=True
        )
        path = root / relative
        manifest = json.loads(path.read_bytes())
        source_path = path.with_name("source.png")
        with Image.open(source_path) as image:
            canvas = image.copy()
        draw = ImageDraw.Draw(canvas)
        draw.rectangle((306, 58, 775, 91), fill="red")
        draw.rectangle((309, 97, 775, 119), fill="green")
        canvas.save(source_path)
        manifest["source_image_hash"] = hashlib.sha256(source_path.read_bytes()).hexdigest()
        path.write_text(json.dumps(manifest), encoding="utf-8")
        _, reference = _ingest_artifact(master, catalog, root, relative)
        if index < 2:
            jacket_reference_catalog.apply_review_mutation(
                catalog,
                master,
                jacket_reference_catalog.ReviewMutationRequest(
                    action_id=f"confirm-{index}",
                    reference_id=reference,
                    action="manual_confirm",
                    expected_revision=0,
                    expected_status="unresolved",
                    expected_song_id=None,
                    song_id=TRUTH,
                    note="fixture",
                ),
            )
    return master, catalog, root / "session-1"


def test_build_pool_at_limit():
    songs = {
        str(i): master_match.MasterSong(str(i), f"Title {i}", f"Artist {i}", True)
        for i in range(255)
    }
    positive = evaluation.build_pool(songs, "12", 254, False, random.Random(42))
    negative = evaluation.build_pool(songs, "12", 254, True, random.Random(42))
    assert len(positive) == len(negative) == 255
    assert NONE in positive and NONE in negative
    assert positive["12"] == "Title: Title 12\nArtist: Artist 12"
    assert "12" not in negative
    with pytest.raises(ValueError, match="between 1 and 254"):
        evaluation.build_pool(songs, "12", 255, False, random.Random(42))
    with pytest.raises(ValueError, match="too few GP songs"):
        evaluation.build_pool({"12": songs["12"]}, "12", 1, True, random.Random(42))


@pytest.mark.parametrize("prefix", ["", "session-1/"])
def test_zip_and_directory_read_identical_rois(collector, prefix):
    _, catalog, directory = collector
    archive = directory.with_suffix(".zip")
    with ZipFile(archive, "w") as writer:
        for path in directory.rglob("*"):
            if path.is_file():
                writer.write(path, prefix + path.relative_to(directory).as_posix())
    truth = inputs.load_truth(catalog)
    before = archive.read_bytes(), archive.stat().st_mtime_ns
    from_files, skipped = inputs.load_observations([directory], truth, {TRUTH}, 10)
    from_zip, zip_skipped = inputs.load_observations([archive], truth, {TRUTH}, 10)
    assert from_files == from_zip
    assert len(from_zip) == 2
    assert skipped == zip_skipped == {"no_current_gp_manual_label": 1}
    assert (archive.read_bytes(), archive.stat().st_mtime_ns) == before
    assert inputs.session_paths([directory.parent]) == [directory, archive]
    pictures = from_zip[0].image_parts
    for payload, dimensions, pixel in zip(
        pictures,
        ((470, 34), (467, 23), (149, 149)),
        ((255, 0, 0), (0, 128, 0), None),
        strict=True,
    ):
        with Image.open(io.BytesIO(payload)) as image:
            assert image.size == dimensions
            if pixel is not None:
                assert (
                    image.getpixel((0, 0))
                    == image.getpixel((dimensions[0] - 1, dimensions[1] - 1))
                    == pixel
                )


def _evaluate_client(*, api_failure=None):
    def create(*, model, input, questions, timeout):
        assert model == evaluation.MODEL and timeout == 30
        assert [block["text"] for block in input[::2]] == ["Song title", "Artist", "Jacket"]
        for block in input[1::2]:
            assert block["type"] == "image" and block["mime_type"] == "image/png"
            assert base64.b64decode(block["data"]).startswith(b"\x89PNG")
        question = questions["song"]
        if api_failure and question["type"] == api_failure[0]:
            raise api_failure[1]
        if question["type"] == "choice":
            criteria = question["criteria"]
            assert len(criteria) == 3 and NONE in criteria
            winner = TRUTH if TRUTH in criteria else NONE
            assert sum("Title: " in text for text in criteria.values()) == 2
            answer = SimpleNamespace(
                type="choice",
                choice=winner,
                confidence=0.92,
                probabilities={key: 0.92 if key == winner else 0.04 for key in criteria},
            )
            tokens = 100
        else:
            assert "Title: Alpha\nArtist: Artist A" in question["instructions"]
            answer = SimpleNamespace(type="noul", noul=0.95, confidence=0.95)
            tokens = 90
        return SimpleNamespace(
            answers={"song": answer}, usage=SimpleNamespace(total_input_tokens=tokens)
        )

    client = Mock()
    client.decisions.create.side_effect = create
    return client


def _args(collector, output):
    master, catalog, session = collector
    return [
        "--master-db",
        str(master),
        "--catalog-db",
        str(catalog),
        "--session",
        str(session),
        "--output",
        str(output),
        "--limit",
        "2",
        "--negative-count",
        "1",
        "--pool-size",
        "2",
    ]


def _snapshot(collector):
    master, catalog, session = collector
    paths = [*master.parent.iterdir(), *catalog.parent.iterdir(), *session.rglob("*")]
    return {path: (path.read_bytes(), path.stat().st_mtime_ns) for path in paths if path.is_file()}


@pytest.mark.parametrize("ocr_available", [True, False])
def test_cli_runs_both_questions_without_sdk_or_input_changes(
    collector, monkeypatch, ocr_available
):
    def extract(image, field, method):
        if ocr_available:
            return alpha_extractor(image, field, method)
        return title_artist_evaluation.FieldExtraction("", "", None, "engine_unavailable", "")

    before = _snapshot(collector)
    monkeypatch.setenv("GEMINI_API_KEY", "synthetic-key")
    client = _evaluate_client()
    monkeypatch.setattr(cli, "_client", Mock(return_value=client))
    monkeypatch.setattr(title_artist_evaluation, "extract_field", extract)
    output = Path("data/decisions-poc")
    assert cli.main(_args(collector, output)) == 0
    client.close.assert_called_once()
    assert client.decisions.create.call_count == 3
    with (output / "predictions.csv").open(newline="", encoding="utf-8") as file:
        rows = {row["outcome"]: row for row in csv.DictReader(file)}
    assert rows.keys() == {"correct", "negative_correct"}
    assert rows["correct"]["expected_song_id"] == rows["correct"]["predicted_song_id"] == TRUTH
    assert float(rows["correct"]["margin"]) == pytest.approx(0.88)
    assert float(rows["correct"]["noul_no_probability"]) == pytest.approx(0.05)
    assert rows["correct"]["choice_confidence"] == "0.92"
    assert rows["correct"]["input_tokens"] == "190"
    assert rows["negative_correct"]["top1_choice"] == NONE
    assert rows["negative_correct"]["noul_yes_probability"] == ""
    summary = json.loads((output / "summary.json").read_bytes())
    assert summary["complete"]
    assert summary["positive_top1_accuracy"] == 1
    assert summary["negative_misidentification_rate"] == 0
    assert summary["usage"]["average_input_tokens_per_observation"] == 145
    assert summary["usage"]["estimated_cost_usd"] == pytest.approx(0.000029)
    assert summary["usage"]["monthly_credit_used_percent"] == pytest.approx(0.00029)
    assert summary["best_zero_misidentification"]["coverage"] == 0.5
    if ocr_available:
        assert summary["ocr"]["paired_positive_ocr_accuracy"] == 1
    else:
        assert summary["ocr"]["outcomes"] == {"engine_unavailable": 2}
        assert summary["ocr"]["paired_positive_ocr_accuracy"] is None
    report = (output / "report.md").read_text(encoding="utf-8")
    assert "Highest tested coverage with zero misidentifications **50.00%**" in report
    assert "synthetic-key" not in report
    assert _snapshot(collector) == before


def test_thresholds_gate_choice_margin_and_noul_including_negative_errors():
    def row(outcome, p, margin, yes, negative=False):
        return evaluation.Prediction(
            "session",
            outcome,
            TRUTH,
            negative,
            outcome=outcome,
            top1_choice=NONE if outcome in {"held", "negative_correct"} else TRUTH,
            top1_probability=p,
            margin=margin,
            noul_yes_probability=yes,
        )

    rows = [
        row("correct", 0.95, 0.88, 0.95),
        row("misidentified", 0.85, 0.78, 0.95),
        row("misidentified", 0.90, 0.79, 0.95),
        row("misidentified", 0.95, 0.88, 0.85, True),
        row("negative_correct", 0.92, 0.81, None, True),
        row("held", 0.92, 0.81, None),
    ]
    strict = evaluation.threshold_result(rows, evaluation.Threshold(0.90, 0.80, 0.90))
    assert (strict["correct"], strict["misidentified"], strict["held"]) == (1, 0, 5)
    loose = evaluation.threshold_result(rows, evaluation.Threshold(0.80, 0.75, 0.80))
    assert loose["coverage"] == 4 / 6
    assert (loose["misidentified"], loose["negative_misidentified"]) == (3, 1)
    assert evaluation.summarize(rows, len(rows))["negative_misidentification_rate"] == 0.5


def test_missing_key_fails_before_client_or_output(monkeypatch, tmp_path, capsys):
    monkeypatch.delenv("GEMINI_API_KEY", raising=False)
    monkeypatch.setenv("GOOGLE_API_KEY", "ignored")
    client = Mock()
    monkeypatch.setattr(cli, "_client", client)
    output = tmp_path / "not-created"
    assert cli.main(["--output", str(output)]) == 1
    assert "GEMINI_API_KEY must be set" in capsys.readouterr().err
    client.assert_not_called()
    assert not output.exists()


@pytest.mark.parametrize(
    ("failure", "reason"),
    [
        (("choice", RuntimeError("private-api-payload")), "choice request failed"),
        (("noul", TimeoutError("private-api-payload")), "noul request timed out"),
    ],
)
def test_api_failure_stops_and_writes_redacted_partial_report(
    collector, monkeypatch, capsys, failure, reason
):
    before = _snapshot(collector)
    monkeypatch.setenv("GEMINI_API_KEY", "synthetic-key")
    monkeypatch.setattr(cli, "_client", lambda _: _evaluate_client(api_failure=failure))
    monkeypatch.setattr(title_artist_evaluation, "extract_field", alpha_extractor)
    output = Path("data/decisions-poc")
    assert cli.main(_args(collector, output)) == 1
    stderr = capsys.readouterr().err
    assert reason in stderr
    summary = json.loads((output / "summary.json").read_bytes())
    assert not summary["complete"]
    assert summary["outcomes"]["api_error"] == 1
    assert summary["best_zero_misidentification"] is None
    assert summary["api_errors"] == {reason: 1}
    if failure[0] == "noul":
        assert summary["usage"]["input_tokens"] >= 100
    for text in [stderr] + [path.read_text(encoding="utf-8") for path in output.iterdir()]:
        assert "synthetic-key" not in text and "private-api-payload" not in text
    assert _snapshot(collector) == before


def test_database_connections_reject_writes_and_output_path_is_confined(
    collector, monkeypatch, capsys
):
    master, catalog, directory = collector
    before = _snapshot(collector)
    for path in (master, catalog):
        with (
            closing(inputs.open_read_only(path)) as connection,
            pytest.raises(sqlite3.OperationalError, match="readonly"),
        ):
            connection.execute("CREATE TABLE unexpected (id INTEGER)")
    monkeypatch.setenv("GEMINI_API_KEY", "synthetic-key")
    client = Mock()
    monkeypatch.setattr(cli, "_client", client)
    for output in (Path("outside"), Path("data"), directory.parent / "new-output"):
        assert cli.main(_args(collector, output)) == 1
        assert "--output" in capsys.readouterr().err
    client.assert_not_called()
    assert _snapshot(collector) == before
