from __future__ import annotations

import argparse
import base64
import json
from types import SimpleNamespace
from unittest.mock import Mock

import pytest
from test_title_artist_evaluation import alpha_extractor, fixture_paths, write_artifact
from test_unresolved_candidate_evaluation import _ingest_artifact, _write_checkpoint

from tools.decisions_poc.evaluation import NONE_OF_THE_ABOVE as NONE
from tools.decisions_poc.inputs import Observation
from tools.jacket_catalog_collector import ai_review_suggestions as ai


def _row(*primary: str, stored: tuple[str, ...] = ()) -> dict:
    return {
        "reference_id": "reference-1",
        "revision": 0,
        "candidate_evaluation": {
            "observation_id": "observation-1",
            "candidates": [{"song_id": song} for song in primary],
        },
        "candidates": [{"song_id": song} for song in stored],
    }


def _client(
    *, top: float = 0.98, second: float = 0.02, noul: float = 0.80,
    winner: str = "song-alpha", option_ids: list[str] | None = None,
) -> Mock:
    if option_ids is None:
        option_ids = ["song-alpha", NONE]

    def create(*, model, input, questions, timeout):
        assert model == "gemini-decision-1" and timeout == 30
        assert [item["text"] for item in input[::2]] == ["Song title", "Artist", "Jacket"]
        assert all(base64.b64decode(block["data"]) != b"full screen" for block in input[1::2])
        question = questions["song"]
        if question["type"] == "choice":
            assert list(question["criteria"]) == option_ids
            loser = "song-alpha" if winner == NONE else NONE
            answer = SimpleNamespace(
                type="choice", choice=winner, confidence=1,
                probabilities=dict.fromkeys(option_ids, 0.0) | {winner: top, loser: second},
            )
        else:
            answer = SimpleNamespace(type="noul", confidence=1, noul=noul)
        return SimpleNamespace(
            answers={"song": answer}, usage=SimpleNamespace(total_input_tokens=1)
        )

    client = Mock()
    client.decisions.create.side_effect = create
    return client


SONG = {"song-alpha": {"title": "Alpha", "artist": "Artist A"}}
OBSERVATION = Observation("session", "observation-1", "", b"full screen", (b"a", b"b", b"c"))


def test_pool_prioritizes_v6_sources_and_caps_after_gp_filter():
    songs = {str(n): {"title": f"Title {n}", "artist": "Artist"} for n in range(10, 240)}
    stored = tuple(reversed(songs))
    songs["fallback-only"] = {
        "title": "Fallback", "artist": "Artist", "coverage_status": "uncollected",
    }
    rows = _row("239", "238", "missing", "239", stored=stored)
    pool = ai.candidate_pool(rows, songs)
    expected = ["238", "239"] + sorted(set(stored) - {"238", "239"})[:98] + [NONE]
    assert list(pool) == expected
    assert pool["238"] == "Title: Title 238\nArtist: Artist"
    assert list(ai.candidate_pool(_row(stored=("238",)), songs)) == ["238", NONE]


@pytest.mark.parametrize("song_count", [2, 105])
def test_uncollected_fallback_sends_first_100_ordinal_ids_to_api(song_count):
    ids = [f"fallback-{index:03}" for index in range(song_count)]
    uncollected = {"title": "Uncollected", "artist": "Artist", "coverage_status": "uncollected"}
    songs = dict.fromkeys([*reversed(ids), "song-alpha", "!\ue000", "!\U00010000"], uncollected)
    songs.update(dict.fromkeys(["", " \u2003", "\x1c", NONE], uncollected))
    songs["!collected"] = uncollected | {"coverage_status": "needs_review"}
    expected = ["!\U00010000", "!\ue000", *ids, "song-alpha"][:100] + [NONE]
    row = _row()
    pool = ai.candidate_pool(row, songs)
    assert list(pool) == expected

    winner = expected[-2]
    assert pool[winner] == "Title: Uncollected\nArtist: Artist"
    client = _client(winner=winner, option_ids=expected)
    result = ai.evaluate_row(row, pool, OBSERVATION, client)
    assert result["status"] == "gate_passed"
    assert result["choice"][0]["option_id"] == winner
    assert client.decisions.create.call_count == 2


def test_empty_pool_and_unverified_input_never_call_api():
    client = Mock()
    row = _row()
    songs = {"song-alpha": SONG["song-alpha"] | {"coverage_status": "needs_review"}}
    pool = ai.candidate_pool(row, songs)
    assert not pool
    result = ai.evaluate_row(row, pool, OBSERVATION, client)
    assert (result["status"], result["reason"]) == ("unavailable", "no_candidates")
    row = _row("song-alpha")
    result = ai.evaluate_row(row, ai.candidate_pool(row, SONG), None, client)
    assert result["reason"] == "input_unverified"
    client.decisions.create.assert_not_called()


@pytest.mark.parametrize(("top", "second", "noul", "winner", "status", "reason"), [
    (0.95, 0.1, 0.80, "song-alpha", "gate_passed", None),
    (1.0, 0.20, 0.80, "song-alpha", "gate_passed", None),
    (0.94999, 0.1, 0.80, "song-alpha", "hold", "threshold_not_met"),
    (1.0, 0.20001, 0.80, "song-alpha", "hold", "threshold_not_met"),
    (0.96, 0.1, 0.79999, "song-alpha", "hold", "threshold_not_met"),
    (0.98, 0.02, 0.80, NONE, "hold", "none_of_the_above"),
    (0.50, 0.50, 0.80, "song-alpha", "hold", "none_of_the_above"),
])
def test_thresholds_and_none(top, second, noul, winner, status, reason):
    row = _row("song-alpha")
    client = _client(top=top, second=second, noul=noul, winner=winner)
    result = ai.evaluate_row(row, ai.candidate_pool(row, SONG), OBSERVATION, client)
    assert ai._valid_row(result)
    assert (result["status"], result["reason"]) == (status, reason)
    assert result["margin"] == top - second
    assert client.decisions.create.call_count == (1 if reason == "none_of_the_above" else 2)


@pytest.mark.parametrize(("attributes", "diagnostic"), [
    ({"code": 429}, "choice request failed (HTTP 429)"),
    ({"status_code": "private-key"}, "choice request failed"),
])
def test_only_validated_http_status_reaches_diagnostics(attributes, diagnostic, capsys):
    exception = RuntimeError("private-key full screen")
    vars(exception).update(attributes)
    client = Mock()
    client.decisions.create.side_effect = exception
    row = _row("song-alpha")
    result = ai.evaluate_row(row, ai.candidate_pool(row, SONG), OBSERVATION, client)
    assert result["reason"] == "api_error" and result["choice"] == []
    assert capsys.readouterr().err.strip() == diagnostic
    assert "private-key" not in json.dumps(result)


@pytest.mark.parametrize(("stage", "choices"), [("choice", 0), ("noul", 2)])
def test_invalid_response_cannot_pass(stage, choices, capsys):
    client = _client()
    valid_response = client.decisions.create.side_effect

    def invalid_response(**arguments):
        if arguments["questions"]["song"]["type"] == stage:
            return SimpleNamespace(private_payload="private-key")
        return valid_response(**arguments)

    client.decisions.create.side_effect = invalid_response
    row = _row("song-alpha")
    result = ai.evaluate_row(row, ai.candidate_pool(row, SONG), OBSERVATION, client)
    assert result["reason"] == "invalid_response" and len(result["choice"]) == choices
    assert result["noul"] is None
    assert capsys.readouterr().err.strip() == f"{stage} response missing or invalid"


def test_publish_replaces_atomically_and_retains_unprocessed_same_generation(tmp_path, monkeypatch):
    output = tmp_path / ai.FILENAME
    identity = dict.fromkeys(ai.IDENTITY_FIELDS, "generation")
    result = ai.evaluate_row(_row(), {}, None, Mock())
    old_row = result | {"observation_id": "older"}
    ai.publish(output, identity, [old_row, result])
    old_bytes = output.read_bytes()
    replacement = result | {"reason": "input_unverified"}
    real_replace = ai.os.replace

    def fail(source, target):
        assert source.parent == target.parent == tmp_path
        assert json.loads(source.read_text(encoding="utf-8"))["rows"] == [replacement, old_row]
        assert target.read_bytes() == old_bytes
        raise OSError("interrupted replacement")

    monkeypatch.setattr(ai.os, "replace", fail)
    with pytest.raises(OSError):
        ai.publish(output, identity, [replacement])
    assert output.read_bytes() == old_bytes
    assert list(tmp_path.iterdir()) == [output]
    monkeypatch.setattr(ai.os, "replace", real_replace)
    assert json.loads(ai.publish(output, identity, [replacement]))["rows"] == [replacement, old_row]
    next_identity = identity | {"master_source_hash": "next"}
    assert json.loads(ai.publish(output, next_identity, [result]))["rows"] == [result]


def test_cli_with_verified_artifact_and_offline_client(tmp_path, monkeypatch):
    monkeypatch.delenv("GEMINI_API_KEY", raising=False)
    master, catalog, artifact_root = fixture_paths(tmp_path, monkeypatch)
    relative = write_artifact(artifact_root, catalog, index=1, composite=True)
    manifest, reference_id = _ingest_artifact(master, catalog, artifact_root, relative)
    _write_checkpoint(artifact_root, manifest, reference_id)
    manual = artifact_root / "manual-review-drafts.v1.json"
    manual.write_bytes(b"preserve these bytes")
    originals = {path: path.read_bytes() for path in (master, catalog, manual)}
    build_projection = ai.projection.build_review_projection

    def offline_projection(*args, **kwargs):
        return build_projection(*args, **kwargs, extractor=alpha_extractor)

    monkeypatch.setattr(ai.projection, "build_review_projection", offline_projection)
    client = _client()
    monkeypatch.setattr(ai, "_client", lambda key: client)
    current = offline_projection(catalog, master, artifact_root=artifact_root)
    arguments = argparse.Namespace(
        catalog=catalog, master_db=master, artifact_root=artifact_root, **ai.identity(current),
    )

    receipt = json.loads(ai.run(arguments, "test-only"))
    assert receipt["rows"][0]["status"] == "gate_passed"
    assert receipt["rows"][0]["reference_id"] == reference_id
    assert json.loads((artifact_root / ai.FILENAME).read_text(encoding="utf-8")) == receipt
    assert client.decisions.create.call_count == 2
    for call in client.decisions.create.call_args_list:
        images = call.kwargs["input"][1::2]
        assert all(base64.b64decode(block["data"]).startswith(b"\x89PNG") for block in images)
        source = (artifact_root / relative).with_name("source.png").read_bytes()
        assert all(base64.b64decode(block["data"]) != source for block in images)
    assert {path: path.read_bytes() for path in originals} == originals

    # Invalidated input must not be sent on the next evaluation.
    client.reset_mock()
    (artifact_root / relative).with_name("jacket-crop.png").write_bytes(b"changed")
    assert json.loads(ai.run(arguments, "test-only"))["rows"][0]["status"] == "unavailable"
    client.decisions.create.assert_not_called()


def test_cli_preflight_failures_preserve_previous_file(tmp_path, monkeypatch, capsys):
    output = tmp_path / ai.FILENAME
    output.write_bytes(b"previous")
    args = [
        "--catalog", str(tmp_path / "missing.sqlite"),
        "--master-db", str(tmp_path / "master.sqlite"),
        "--artifact-root", str(tmp_path),
        *[value for field in ai.IDENTITY_FIELDS for value in ("--" + field.replace("_", "-"), "a")],
    ]
    monkeypatch.setenv("GEMINI_API_KEY", "  ")
    assert ai.main(args) == 2
    monkeypatch.setenv("GEMINI_API_KEY", "private-key")
    assert ai.main(args) == 1
    stdout, stderr = capsys.readouterr()
    assert not stdout and "private-key" not in stderr
    assert output.read_bytes() == b"previous"
