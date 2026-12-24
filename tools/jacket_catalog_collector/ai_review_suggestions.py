"""Evaluate current collector observations without changing the catalog or manual drafts."""

from __future__ import annotations

import argparse
import hashlib
import io
import json
import os
import sqlite3
import sys
import tempfile
from contextlib import closing
from pathlib import Path
from typing import Any

from PIL import Image

from tools.decisions_poc import evaluation as decisions
from tools.decisions_poc.__main__ import _client
from tools.decisions_poc.inputs import Observation, _load_image, _png
from tools.vision_poc import jacket_catalog_review_projection as projection
from tools.vision_poc import jacket_reference_catalog as catalog
from tools.vision_poc import title_artist_evaluation as artifacts
from tools.vision_poc import unresolved_candidate_evaluation as unresolved

SCHEMA_VERSION = 1
FILENAME = "ai-review-suggestions.v1.json"
IDENTITY_FIELDS = ("master_version", "master_source_hash", "catalog_identity", "catalog_created_at")
REASONS = {
    "gate_passed": {None},
    "hold": {"threshold_not_met", "none_of_the_above"},
    "unavailable": {"input_unverified", "no_candidates"},
    "error": {"api_error", "invalid_response"},
}
THRESHOLD = decisions.Threshold(0.95, 0.80, 0.80)


def identity(current: dict[str, Any]) -> dict[str, str]:
    return dict(zip(IDENTITY_FIELDS, (
        current["master"]["master_version"],
        current["master"]["source_hash"],
        current["catalog"]["catalog_identity"],
        current["catalog"]["created_at"],
    ), strict=True))


def candidate_pool(
    reference: dict[str, Any], songs: dict[str, dict[str, Any]]
) -> dict[str, str]:
    candidate_ids: dict[str, None] = {}
    for group in (reference["candidate_evaluation"]["candidates"], reference["candidates"]):
        for song_id in sorted({row["song_id"] for row in group}):
            if song_id in songs and song_id != decisions.NONE_OF_THE_ABOVE:
                candidate_ids.setdefault(song_id, None)
                if len(candidate_ids) == 100:
                    break
        if len(candidate_ids) == 100:
            break
    if not candidate_ids:
        # Match .NET ordinal order, which is also code-point order for registry song IDs.
        uncollected_ids = sorted(
            (
                song_id for song_id, song in songs.items()
                if song.get("coverage_status") == "uncollected"
                and _text(song_id) and song_id != decisions.NONE_OF_THE_ABOVE
            ),
            key=lambda song_id: song_id.encode("utf-16-be"),
        )
        candidate_ids = dict.fromkeys(uncollected_ids[:100])
    options = {
        song_id: f'Title: {songs[song_id]["title"]}\nArtist: {songs[song_id]["artist"]}'
        for song_id in candidate_ids
    }
    if options:
        options[decisions.NONE_OF_THE_ABOVE] = "The pictured song is absent from the listed songs."
    return options


def verified_observation(
    row: dict[str, Any],
    *,
    root: Path,
    paths: list[Path],
    master: catalog.MasterIdentity,
    catalog_identity: artifacts.CatalogIdentity,
) -> Observation | None:
    if len(paths) != 1:
        return None
    manifest_path = paths[0]
    try:
        artifact, files, fingerprints = unresolved._validated_artifact(
            row, artifact_root=root, manifest_path=manifest_path,
            master=master, catalog_identity=catalog_identity,
        )
        jacket_bytes = manifest_path.with_name("jacket-crop.png").read_bytes()
        if hashlib.sha256(jacket_bytes).hexdigest() != artifact.manifest["jacket_crop_hash"]:
            return None
        with Image.open(io.BytesIO(artifact.source_bytes), formats=("PNG",)) as source:
            parts = tuple(
                _png(source.crop(artifacts._scaled_roi(source, field)).convert("RGB"))
                for field in ("title", "artist")
            ) + (_png(_load_image(jacket_bytes)),)
        if any(unresolved._file_fingerprint(path) != fingerprints[path] for path in files):
            return None
        return Observation(
            artifact.manifest["session_id"], artifact.manifest["observation_id"], "",
            b"", parts,
        )
    except (OSError, ValueError, Image.DecompressionBombError):
        return None


def evaluate_row(
    row: dict[str, Any],
    options: dict[str, str],
    observation: Observation | None,
    client: Any,
) -> dict[str, Any]:
    result = {
        "observation_id": row["candidate_evaluation"]["observation_id"],
        "reference_id": row["reference_id"],
        "revision": row["revision"],
        "status": "unavailable",
        "reason": "no_candidates" if not options else "input_unverified",
        "choice": [],
        "margin": None,
        "noul": None,
    }
    if not options or observation is None:
        return result

    prediction = decisions.predict(
        client, observation, options, negative=False, rank_ties_by_id=True,
    )
    choice = sorted(
        (
            {"option_id": option, "probability": probability}
            for option, probability in (
                (prediction.top1_choice, prediction.top1_probability),
                (prediction.top2_choice, prediction.top2_probability),
            )
            if option is not None
        ),
        key=lambda entry: (-entry["probability"], entry["option_id"]),
    )
    if prediction.api_error:
        invalid = prediction.api_error in {
            "choice response missing or invalid", "noul response missing or invalid",
        }
        status, reason = "error", "invalid_response" if invalid else "api_error"
        print(prediction.api_error, file=sys.stderr)
    elif prediction.top1_choice == decisions.NONE_OF_THE_ABOVE:
        status, reason = "hold", "none_of_the_above"
    elif (
        prediction.top1_probability >= THRESHOLD.choice
        and prediction.margin >= THRESHOLD.margin
        and prediction.noul_yes_probability >= THRESHOLD.noul_yes
    ):
        status, reason = "gate_passed", None
    else:
        status, reason = "hold", "threshold_not_met"
    return result | {
        "status": status, "reason": reason, "choice": choice,
        "margin": prediction.margin, "noul": prediction.noul_yes_probability,
    }


def _text(value: Any) -> bool:
    return isinstance(value, str) and bool(value.strip())


def _probability(value: Any) -> bool:
    return type(value) in (int, float) and 0 <= value <= 1


def _valid_row(row: Any) -> bool:
    if not isinstance(row, dict) or row.keys() != {
        "observation_id", "reference_id", "revision", "status", "reason", "choice",
        "margin", "noul",
    }:
        return False
    status, reason, choice = row["status"], row["reason"], row["choice"]
    if (
        not all(_text(row[key]) for key in ("observation_id", "reference_id", "status"))
        or type(row["revision"]) is not int or not 0 <= row["revision"] <= 2**31 - 1
        or (reason is not None and not _text(reason))
        or reason not in REASONS.get(status, ())
        or not isinstance(choice, list) or len(choice) not in (0, 2)
        or any(row[key] is not None and not _probability(row[key]) for key in ("margin", "noul"))
    ):
        return False
    if any(
        not isinstance(option, dict) or option.keys() != {"option_id", "probability"}
        or not _text(option["option_id"]) or not _probability(option["probability"])
        for option in choice
    ):
        return False
    if not choice:
        return row["margin"] is None and row["noul"] is None and status in {"unavailable", "error"}
    first, second = choice
    passed = (
        first["option_id"] != decisions.NONE_OF_THE_ABOVE
        and first["probability"] >= THRESHOLD.choice
        and row["margin"] is not None and row["margin"] >= THRESHOLD.margin
        and row["noul"] is not None and row["noul"] >= THRESHOLD.noul_yes
    )
    ordered = (-first["probability"], first["option_id"]) < (
        -second["probability"], second["option_id"]
    )
    if (
        first["option_id"] == second["option_id"]
        or not ordered
        or row["margin"] != first["probability"] - second["probability"]
    ):
        return False
    if status == "gate_passed":
        return passed
    if reason == "none_of_the_above":
        return first["option_id"] == decisions.NONE_OF_THE_ABOVE and row["noul"] is None
    if reason == "threshold_not_met":
        return (
            first["option_id"] != decisions.NONE_OF_THE_ABOVE
            and row["noul"] is not None
            and not passed
        )
    return status == "error" and row["noul"] is None


def _previous_rows(path: Path, generation: dict[str, str]) -> dict[str, dict[str, Any]]:
    try:
        old = artifacts._read_strict_json(path)
        if (
            not isinstance(old, dict)
            or old.keys() != {"schema_version", "model", *IDENTITY_FIELDS, "rows"}
            or type(old["schema_version"]) is not int or old["schema_version"] != SCHEMA_VERSION
            or old["model"] != decisions.MODEL
            or any(old[key] != value for key, value in generation.items())
            or not isinstance(old["rows"], list)
            or not all(_valid_row(row) for row in old["rows"])
        ):
            return {}
        by_id = {row["observation_id"]: row for row in old["rows"]}
        return by_id if len(by_id) == len(old["rows"]) else {}
    except (OSError, ValueError):
        return {}


def publish(path: Path, generation: dict[str, str], updates: list[dict[str, Any]]) -> str:
    rows = _previous_rows(path, generation)
    rows.update((row["observation_id"], row) for row in updates)
    document = json.dumps({
        "schema_version": SCHEMA_VERSION,
        "model": decisions.MODEL,
        **generation,
        "rows": [rows[key] for key in sorted(rows)],
    }, ensure_ascii=False, allow_nan=False)
    if updates:
        path.parent.mkdir(parents=True, exist_ok=True)
        temporary = None
        try:
            with tempfile.NamedTemporaryFile(
                mode="w", encoding="utf-8", newline="\n", dir=path.parent, delete=False,
            ) as stream:
                temporary = Path(stream.name)
                stream.write(document + "\n")
                stream.flush()
                os.fsync(stream.fileno())
            os.replace(temporary, path)
        finally:
            if temporary is not None:
                temporary.unlink(missing_ok=True)
    return document


def run(args: argparse.Namespace, api_key: str) -> str:
    current = projection.build_review_projection(
        args.catalog, args.master_db, artifact_root=args.artifact_root,
    )
    generation = identity(current)
    if list(generation.values()) != [getattr(args, field) for field in IDENTITY_FIELDS]:
        raise ValueError("projection changed")
    master = catalog.load_master_identity(args.master_db)
    catalog_identity = artifacts.CatalogIdentity(
        generation["catalog_identity"], current["catalog"]["schema_version"],
        generation["catalog_created_at"],
    )
    if (
        master.version != generation["master_version"]
        or master.source_hash != generation["master_source_hash"]
    ):
        raise ValueError("master changed")
    with closing(catalog._connect_read_only(args.catalog)) as connection:
        connection.row_factory = sqlite3.Row
        catalog._validate_catalog(connection, allow_unbound_master=True)
        metadata = dict(connection.execute("SELECT key, value FROM catalog_metadata"))
        if (metadata["catalog_identity"], metadata["created_at"]) != (
            catalog_identity.identity, catalog_identity.created_at,
        ):
            raise ValueError("catalog changed")
        records = {
            row["reference_id"]: dict(row)
            for row in connection.execute(
                "SELECT * FROM jacket_references "
                "WHERE review_status IN ('needs_review', 'unresolved')"
            )
        }
    songs = {song["song_id"]: song for song in current["songs"]}
    index = unresolved._manifest_index(args.artifact_root)
    eligible = []
    observations = set()
    for row in current["review_references"]:
        if row["stored_status"] not in {"unresolved", "needs_review"}:
            continue
        record = records.get(row["reference_id"])
        observation_id = row["candidate_evaluation"]["observation_id"]
        if not _text(observation_id):
            continue
        if (
            record is None or record["review_revision"] != row["revision"]
            or record["review_status"] != row["stored_status"]
            or record["source_capture_id"] != observation_id
            or observation_id in observations
        ):
            raise ValueError("observation drift or duplicate")
        observations.add(observation_id)
        eligible.append((row, record, observation_id))

    updates = []
    client = None
    for row, record, observation_id in eligible:
        options = candidate_pool(row, songs)
        observation = verified_observation(
            record, root=args.artifact_root, paths=index.get(observation_id, []),
            master=master, catalog_identity=catalog_identity,
        ) if options else None
        if options and observation is not None and client is None:
            client = _client(api_key)
        updates.append(evaluate_row(row, options, observation, client))
    return publish(args.artifact_root / FILENAME, generation, updates)


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    for argument in ("catalog", "master-db", "artifact-root"):
        parser.add_argument(f"--{argument}", type=Path, required=True)
    for field in IDENTITY_FIELDS:
        parser.add_argument("--" + field.replace("_", "-"), required=True)
    args = parser.parse_args(argv)
    key = os.getenv("GEMINI_API_KEY", "").strip()
    if not key:
        print("GEMINI_API_KEY is required", file=sys.stderr)
        return 2
    try:
        print(run(args, key))
    except Exception:
        # SDK, SQLite and artifact errors may carry raw input and must not reach stdout/stderr.
        print("AI review evaluation failed before suggestions were published", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
