from __future__ import annotations

import argparse
import csv
import hashlib
import json
import sqlite3
from collections import Counter
from collections.abc import Callable, Iterable
from contextlib import closing
from dataclasses import dataclass
from datetime import UTC, datetime
from io import BytesIO
from pathlib import Path
from typing import Any

import numpy as np
from PIL import Image

from master import builder as master_builder
from tools.vision_poc import master_match

CATALOG_IDENTITY = "ddrgp-local-jacket-reference-catalog"
CATALOG_SCHEMA_VERSION = 1
FEATURE_EXTRACTOR_VERSION = "m5-jacket-v2"
JACKET_FRAME_FEATURE_VERSION = "m5c-jacket-rgb-grid-v1"
TITLE_LINE_FEATURE_VERSION = "m5c-information-title-line-binary-sha256-v1"
LEGACY_COMPOSITE_IDENTITY_VERSION = "m5c-jacket-title-composite-identity-v1"
COMPOSITE_IDENTITY_VERSION = "m5c-jacket-title-composite-identity-v2"
BASE_SIZE = (1280, 720)
SONG_SELECT_JACKET_ROI_VERSION = "m5c-song-select-jacket-roi-v2"
SONG_SELECT_JACKET_ROI = (809, 27, 149, 149)
REVIEW_STATUSES = (
    "auto_confirmed",
    "manual_confirmed",
    "needs_review",
    "unresolved",
    "rejected",
)
INITIAL_REVIEW_STATUSES = ("auto_confirmed", "needs_review", "unresolved")
REVIEW_ACTIONS = ("manual_confirm", "reassign", "reject", "reopen")
AUTO_CONFIRMATION_SOURCES = (
    "jacket_gate",
    "jacket_top3_title_ocr",
    "ocr_title_artist_pair",
)
AUTO_CONFIRMATION_EVIDENCE_SCHEMA_VERSION = "jacket-catalog-auto-confirmation-evidence-v1"
COVERAGE_FIELDNAMES = (
    "song_id",
    "title",
    "artist",
    "master_version",
    "coverage_status",
    "reference_count",
    "reason",
)
CATALOG_TABLE_COLUMNS = {
    "catalog_metadata": {"key", "value"},
    "result_text_features": {
        "feature_id",
        "song_id",
        "field_name",
        "feature_version",
        "roi_version",
        "feature_hash",
        "payload_json",
        "source_label",
        "master_version",
        "canonical_title_snapshot",
        "canonical_artist_snapshot",
        "created_at",
    },
    "jacket_references": {
        "reference_id",
        "source_capture_id",
        "source_image_hash",
        "master_version",
        "song_id",
        "canonical_title_snapshot",
        "canonical_artist_snapshot",
        "review_status",
        "resolution_reason",
        "resolution_basis",
        "feature_extractor_version",
        "image_kind",
        "thumbnail_rgb_json",
        "histogram_json",
        "dhash_bits_json",
        "dhash_hex",
        "observed_title",
        "observed_artist",
        "observation_status",
        "expected_song_id",
        "review_revision",
        "manual_action_id",
        "manual_note",
        "jacket_feature_version",
        "jacket_feature_hash",
        "title_line_feature_version",
        "title_line_hash",
        "composite_identity_version",
        "composite_identity_hash",
        "created_at",
        "updated_at",
    },
    "reference_candidates": {"reference_id", "song_id", "candidate_reason"},
    "reference_review_history": {
        "history_id",
        "action_id",
        "reference_id",
        "action",
        "before_status",
        "after_status",
        "before_song_id",
        "after_song_id",
        "reason",
        "note",
        "action_at",
        "before_revision",
        "after_revision",
        "request_payload_json",
        "receipt_json",
    },
}
MASTER_TABLE_COLUMNS = {
    "songs": {
        "song_id",
        "title",
        "artist",
        "version",
        "source_version",
        "bpm",
        "category",
        "movie_stage",
        "availability",
        "free_play_available",
        "grand_prix_play_available",
        "official_availability_match",
        "notes",
        "created_at",
        "updated_at",
    },
    "charts": {
        "chart_id",
        "song_id",
        "play_style",
        "difficulty",
        "level",
        "raw_level",
        "shock_arrow",
        "is_removed",
        "is_limited",
        "notes",
    },
    "song_aliases": {
        "alias_id",
        "song_id",
        "alias_title",
        "alias_artist",
        "alias_type",
        "source",
    },
    "master_metadata": {"key", "value"},
    "source_snapshots": {
        "snapshot_id",
        "source_url",
        "fetched_at",
        "content_hash",
        "parser_version",
        "html_content",
    },
}
MASTER_REQUIRED_METADATA = {
    "master_version",
    "source_url",
    "generated_at",
    "generator_version",
    "source_hash",
    "song_count",
    "chart_count",
}
RESULT_TEXT_FEATURES_SCHEMA_SQL = """CREATE TABLE result_text_features (
  feature_id TEXT PRIMARY KEY,
  song_id TEXT NOT NULL,
  field_name TEXT NOT NULL CHECK (field_name IN ('title', 'artist')),
  feature_version TEXT NOT NULL,
  roi_version TEXT NOT NULL,
  feature_hash TEXT NOT NULL,
  payload_json TEXT NOT NULL,
  source_label TEXT NOT NULL,
  master_version TEXT NOT NULL,
  canonical_title_snapshot TEXT NOT NULL,
  canonical_artist_snapshot TEXT NOT NULL,
  created_at TEXT NOT NULL,
  UNIQUE (song_id, field_name, feature_version, feature_hash)
);
CREATE INDEX idx_result_text_features_song_field
ON result_text_features(song_id, field_name, master_version);
"""
RESULT_TEXT_FEATURE_COLUMNS = (
    "feature_id",
    "song_id",
    "field_name",
    "feature_version",
    "roi_version",
    "feature_hash",
    "payload_json",
    "source_label",
    "master_version",
    "canonical_title_snapshot",
    "canonical_artist_snapshot",
    "created_at",
)
CATALOG_SCHEMA_SQL = f"""
PRAGMA user_version = {CATALOG_SCHEMA_VERSION};
CREATE TABLE catalog_metadata (
  key TEXT PRIMARY KEY,
  value TEXT NOT NULL
);
{RESULT_TEXT_FEATURES_SCHEMA_SQL}
CREATE TABLE jacket_references (
  reference_id TEXT PRIMARY KEY,
  source_capture_id TEXT,
  source_image_hash TEXT NOT NULL,
  master_version TEXT NOT NULL,
  song_id TEXT,
  canonical_title_snapshot TEXT NOT NULL,
  canonical_artist_snapshot TEXT NOT NULL,
  review_status TEXT NOT NULL CHECK (
    review_status IN (
      'auto_confirmed', 'manual_confirmed', 'needs_review', 'unresolved', 'rejected'
    )
  ),
  resolution_reason TEXT NOT NULL,
  resolution_basis TEXT NOT NULL,
  feature_extractor_version TEXT NOT NULL,
  image_kind TEXT NOT NULL CHECK (image_kind IN ('full_frame', 'jacket_crop')),
  thumbnail_rgb_json TEXT,
  histogram_json TEXT,
  dhash_bits_json TEXT,
  dhash_hex TEXT NOT NULL,
  observed_title TEXT NOT NULL,
  observed_artist TEXT NOT NULL,
  observation_status TEXT NOT NULL,
  expected_song_id TEXT NOT NULL,
  review_revision INTEGER NOT NULL CHECK (review_revision >= 0),
  manual_action_id TEXT,
  manual_note TEXT NOT NULL,
  jacket_feature_version TEXT,
  jacket_feature_hash TEXT,
  title_line_feature_version TEXT,
  title_line_hash TEXT,
  composite_identity_version TEXT,
  composite_identity_hash TEXT,
  created_at TEXT NOT NULL,
  updated_at TEXT NOT NULL,
  CHECK (
    (jacket_feature_version IS NULL AND jacket_feature_hash IS NULL
      AND title_line_feature_version IS NULL AND title_line_hash IS NULL
      AND composite_identity_version IS NULL AND composite_identity_hash IS NULL)
    OR
    (jacket_feature_version IS NOT NULL AND jacket_feature_hash IS NOT NULL
      AND title_line_feature_version IS NOT NULL AND title_line_hash IS NOT NULL
      AND composite_identity_version IS NOT NULL AND composite_identity_hash IS NOT NULL)
  )
);
CREATE INDEX idx_jacket_references_hash
ON jacket_references(source_image_hash, feature_extractor_version);
CREATE UNIQUE INDEX idx_jacket_references_hash_song
ON jacket_references(source_image_hash, feature_extractor_version, song_id)
WHERE song_id IS NOT NULL;
CREATE UNIQUE INDEX idx_jacket_references_capture
ON jacket_references(source_capture_id, feature_extractor_version)
WHERE source_capture_id IS NOT NULL;
CREATE INDEX idx_jacket_references_song ON jacket_references(song_id);
CREATE UNIQUE INDEX idx_jacket_references_composite_identity
ON jacket_references(composite_identity_version, composite_identity_hash)
WHERE composite_identity_version IS NOT NULL AND composite_identity_hash IS NOT NULL;
CREATE TABLE reference_candidates (
  reference_id TEXT NOT NULL REFERENCES jacket_references(reference_id),
  song_id TEXT NOT NULL,
  candidate_reason TEXT NOT NULL,
  PRIMARY KEY (reference_id, song_id)
);
CREATE TABLE reference_review_history (
  history_id INTEGER PRIMARY KEY AUTOINCREMENT,
  action_id TEXT NOT NULL UNIQUE,
  reference_id TEXT NOT NULL REFERENCES jacket_references(reference_id),
  action TEXT NOT NULL CHECK (action IN ('manual_confirm', 'reassign', 'reject', 'reopen')),
  before_status TEXT NOT NULL,
  after_status TEXT NOT NULL,
  before_song_id TEXT,
  after_song_id TEXT,
  reason TEXT NOT NULL,
  note TEXT NOT NULL,
  action_at TEXT NOT NULL,
  before_revision INTEGER NOT NULL,
  after_revision INTEGER NOT NULL,
  request_payload_json TEXT NOT NULL,
  receipt_json TEXT NOT NULL
);
CREATE INDEX idx_reference_review_history_reference
ON reference_review_history(reference_id, history_id);
"""
LEGACY_CATALOG_SCHEMA_SQL = CATALOG_SCHEMA_SQL.replace(
    RESULT_TEXT_FEATURES_SCHEMA_SQL,
    "",
)
LEGACY_CATALOG_TABLE_COLUMNS = {
    table: columns
    for table, columns in CATALOG_TABLE_COLUMNS.items()
    if table != "result_text_features"
}


@dataclass(frozen=True)
class MasterIdentity:
    version: str
    songs: tuple[master_match.MasterSong, ...]
    aliases: tuple[tuple[str, str, str], ...]
    source_hash: str = ""


@dataclass(frozen=True)
class Resolution:
    status: str
    song: master_match.MasterSong | None
    reason: str
    basis: str
    candidate_song_ids: tuple[str, ...]


@dataclass(frozen=True)
class IngestResult:
    reference_id: str
    disposition: str
    review_status: str
    reason: str


@dataclass(frozen=True)
class ReferenceDeletionResult:
    reference_id: str
    deleted: bool
    song_id: str
    review_status: str
    revision: int


@dataclass(frozen=True)
class ReviewMutationRequest:
    action_id: str
    reference_id: str
    action: str
    expected_revision: int
    expected_status: str
    expected_song_id: str | None
    song_id: str | None = None
    reason: str = ""
    note: str = ""
    expected_note: str | None = None
    action_at: str | None = None


@dataclass(frozen=True)
class ReviewMutationReceipt:
    action_id: str
    reference_id: str
    action: str
    status: str
    song_id: str | None
    revision: int
    idempotent: bool


@dataclass(frozen=True)
class ReviewMutationBatchReceipt:
    requested_count: int
    applied_count: int
    no_op_count: int
    receipts: tuple[ReviewMutationReceipt, ...]


@dataclass(frozen=True)
class AutoConfirmationRequest:
    observation_id: str
    song_id: str
    confirmation_source: str
    evidence_json: str
    expected_state_sha256: str
    applied_at: str


@dataclass(frozen=True)
class AutoConfirmationBatchReceipt:
    requested_count: int
    applied_count: int
    no_op_count: int
    observation_ids: tuple[str, ...]


def utc_now() -> str:
    return datetime.now(UTC).isoformat(timespec="seconds")


def _resolved(path: Path) -> Path:
    return path.resolve(strict=False)


def ensure_data_path(path: Path, *, argument_name: str, directory: bool = False) -> None:
    root = _resolved(Path.cwd() / "data")
    candidate = _resolved(path)
    try:
        relative = candidate.relative_to(root)
    except ValueError as exc:
        raise ValueError(f"{argument_name} must be under data/: {path}") from exc
    if not relative.parts:
        raise ValueError(f"{argument_name} must not be the data/ directory itself")
    if not directory and candidate.suffix.lower() not in {".sqlite", ".sqlite3", ".db"}:
        raise ValueError(f"{argument_name} must be a SQLite file under data/: {path}")


def ensure_catalog_path(path: Path, *, argument_name: str) -> None:
    root = _resolved(Path.cwd() / "databases")
    candidate = _resolved(path)
    try:
        relative = candidate.relative_to(root)
    except ValueError as exc:
        raise ValueError(f"{argument_name} must be under databases/: {path}") from exc
    if len(relative.parts) != 1:
        raise ValueError(
            f"{argument_name} must be a file directly under databases/: {path}"
        )
    if candidate.suffix.lower() not in {".sqlite", ".sqlite3", ".db"}:
        raise ValueError(f"{argument_name} must be a SQLite file under databases/: {path}")


def ensure_release_catalog_output_path(path: Path, *, argument_name: str) -> None:
    root = _resolved(Path.cwd() / "data" / "release-build")
    candidate = _resolved(path)
    try:
        relative = candidate.relative_to(root)
    except ValueError as exc:
        raise ValueError(
            f"{argument_name} must be under data/release-build/: {path}"
        ) from exc
    if len(relative.parts) != 4 or relative.parts[1:] != (
        "publish",
        "ReferenceData",
        "jacket-catalog.sqlite",
    ):
        raise ValueError(
            f"{argument_name} must be a versioned Release reference catalog: {path}"
        )


def ensure_data_file_path(path: Path, *, argument_name: str) -> None:
    root = _resolved(Path.cwd() / "data")
    candidate = _resolved(path)
    try:
        relative = candidate.relative_to(root)
    except ValueError as exc:
        raise ValueError(f"{argument_name} must be under data/: {path}") from exc
    if not relative.parts:
        raise ValueError(f"{argument_name} must not be the data/ directory itself")


def _connect_read_only(path: Path) -> sqlite3.Connection:
    if not path.is_file():
        raise ValueError(f"catalog is not a file: {path}")
    return sqlite3.connect(f"file:{path.resolve().as_posix()}?mode=ro", uri=True)


def _connect_read_write(path: Path) -> sqlite3.Connection:
    if not path.is_file():
        raise ValueError(f"catalog is not a file: {path}")
    return sqlite3.connect(f"file:{path.resolve().as_posix()}?mode=rw", uri=True)


def _table_columns(connection: sqlite3.Connection, table: str) -> set[str]:
    return {str(row[1]) for row in connection.execute(f"PRAGMA table_info({table})")}


def _user_tables(connection: sqlite3.Connection) -> set[str]:
    return {
        str(row[0])
        for row in connection.execute(
            "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%'"
        )
    }


def _unique_index_columns(connection: sqlite3.Connection, table: str) -> set[tuple[str, ...]]:
    result: set[tuple[str, ...]] = set()
    for row in connection.execute(f"PRAGMA index_list({table})"):
        if not bool(row[2]):
            continue
        index_name = str(row[1]).replace("'", "''")
        columns = tuple(
            str(info[2]) for info in connection.execute(f"PRAGMA index_info('{index_name}')")
        )
        result.add(columns)
    return result


def _schema_signature(connection: sqlite3.Connection) -> tuple[tuple[str, str, str, str], ...]:
    return tuple(
        (
            str(row[0]),
            str(row[1]),
            str(row[2]),
            " ".join(str(row[3]).split()),
        )
        for row in connection.execute(
            """
            SELECT type, name, tbl_name, sql
            FROM sqlite_master
            WHERE type IN ('table', 'index')
              AND name NOT LIKE 'sqlite_%'
              AND sql IS NOT NULL
            ORDER BY type, name
            """
        )
    )


def _json_object(raw: str, *, field_name: str, expected_keys: set[str]) -> dict[str, Any]:
    try:
        value = json.loads(raw)
    except json.JSONDecodeError as exc:
        raise ValueError(f"jacket reference catalog has invalid {field_name}") from exc
    if not isinstance(value, dict) or set(value) != expected_keys:
        raise ValueError(f"jacket reference catalog has invalid {field_name} fields")
    return value


AUTO_CONFIRMATION_STATE_FIELDS = (
    "master_version",
    "song_id",
    "canonical_title_snapshot",
    "canonical_artist_snapshot",
    "review_status",
    "resolution_reason",
    "resolution_basis",
    "review_revision",
    "manual_action_id",
    "manual_note",
    "updated_at",
)


def auto_confirmation_state_sha256(row: sqlite3.Row | dict[str, Any]) -> str:
    value = {field: row[field] for field in AUTO_CONFIRMATION_STATE_FIELDS}
    payload = json.dumps(
        value,
        ensure_ascii=False,
        sort_keys=True,
        separators=(",", ":"),
    ).encode("utf-8")
    return hashlib.sha256(payload).hexdigest()


def _is_sha256(value: object) -> bool:
    return isinstance(value, str) and len(value) == 64 and all(
        character in "0123456789abcdef" for character in value
    )


def composite_identity_hash(
    jacket_feature_version: str,
    jacket_feature_hash: str,
    title_line_feature_version: str,
    title_line_hash: str,
    *,
    identity_version: str = COMPOSITE_IDENTITY_VERSION,
) -> str:
    if (
        identity_version
        not in {LEGACY_COMPOSITE_IDENTITY_VERSION, COMPOSITE_IDENTITY_VERSION}
        or jacket_feature_version != JACKET_FRAME_FEATURE_VERSION
        or title_line_feature_version != TITLE_LINE_FEATURE_VERSION
        or not _is_sha256(jacket_feature_hash)
        or not _is_sha256(title_line_hash)
    ):
        raise ValueError("composite identity feature fields are invalid")
    canonical = "\0".join(
        (
            identity_version,
            jacket_feature_version,
            jacket_feature_hash,
            title_line_feature_version,
            title_line_hash,
        )
    ).encode("utf-8")
    return hashlib.sha256(canonical).hexdigest()


def _validate_catalog_identities(connection: sqlite3.Connection) -> None:
    seen: set[tuple[str, str]] = set()
    for row in connection.execute(
        "SELECT reference_id, jacket_feature_version, jacket_feature_hash, "
        "title_line_feature_version, title_line_hash, composite_identity_version, "
        "composite_identity_hash FROM jacket_references"
    ):
        values = tuple(row[index] for index in range(1, 7))
        if all(value is None for value in values):
            continue
        if any(value is None for value in values):
            raise ValueError("jacket reference catalog has partial composite identity")
        (
            jacket_version,
            jacket_hash,
            title_version,
            title_hash,
            identity_version,
            identity_hash,
        ) = (str(value) for value in values)
        if (
            identity_version
            not in {LEGACY_COMPOSITE_IDENTITY_VERSION, COMPOSITE_IDENTITY_VERSION}
            or not _is_sha256(identity_hash)
            or composite_identity_hash(
                jacket_version,
                jacket_hash,
                title_version,
                title_hash,
                identity_version=identity_version,
            )
            != identity_hash
        ):
            raise ValueError("jacket reference catalog has invalid composite identity")
        key = (identity_version, identity_hash)
        if key in seen:
            raise ValueError("jacket reference catalog has duplicate composite identity")
        seen.add(key)


def _validate_catalog_content(connection: sqlite3.Connection) -> None:
    references = {
        str(row["reference_id"]): row
        for row in connection.execute(
            "SELECT reference_id, song_id, review_status, review_revision, manual_action_id, "
            "manual_note "
            "FROM jacket_references"
        )
    }
    histories: dict[str, list[sqlite3.Row]] = {}
    for row in connection.execute(
        "SELECT * FROM reference_review_history ORDER BY reference_id, history_id"
    ):
        histories.setdefault(str(row["reference_id"]), []).append(row)
    orphan_history_ids = sorted(set(histories) - set(references))
    if orphan_history_ids:
        raise ValueError("jacket reference catalog review history has orphan references")
    request_keys = {
        "action_id",
        "reference_id",
        "action",
        "expected_revision",
        "expected_status",
        "expected_song_id",
        "song_id",
        "reason",
        "note",
    }
    receipt_keys = {
        "action_id",
        "reference_id",
        "action",
        "status",
        "song_id",
        "revision",
    }
    for reference_id, reference in references.items():
        history_rows = histories.get(reference_id, [])
        expected_revision = 0
        previous_status: object | None = None
        previous_song_id: object | None = None
        for history in history_rows:
            if (
                str(history["action"]) not in REVIEW_ACTIONS
                or str(history["before_status"]) not in REVIEW_STATUSES
                or str(history["after_status"]) not in REVIEW_STATUSES
                or int(history["before_revision"]) != expected_revision
                or int(history["after_revision"]) != expected_revision + 1
            ):
                raise ValueError("jacket reference catalog review history chain mismatch")
            if expected_revision > 0 and (
                history["before_status"] != previous_status
                or history["before_song_id"] != previous_song_id
            ):
                raise ValueError("jacket reference catalog review history state discontinuity")
            request = _json_object(
                str(history["request_payload_json"]),
                field_name="review request payload",
                expected_keys=request_keys,
            )
            receipt = _json_object(
                str(history["receipt_json"]),
                field_name="review receipt",
                expected_keys=receipt_keys,
            )
            if (
                request["action_id"] != history["action_id"]
                or request["reference_id"] != reference_id
                or request["action"] != history["action"]
                or request["expected_revision"] != history["before_revision"]
                or request["expected_status"] != history["before_status"]
                or request["expected_song_id"] != history["before_song_id"]
                or request["reason"] != history["reason"]
                or request["note"] != history["note"]
                or receipt["action_id"] != history["action_id"]
                or receipt["reference_id"] != reference_id
                or receipt["action"] != history["action"]
                or receipt["status"] != history["after_status"]
                or receipt["song_id"] != history["after_song_id"]
                or receipt["revision"] != history["after_revision"]
            ):
                raise ValueError("jacket reference catalog review audit payload mismatch")
            action = str(history["action"])
            if (
                action in {"manual_confirm", "reassign"}
                and (
                    request["song_id"] is None
                    or request["song_id"] != history["after_song_id"]
                    or history["after_status"] != "manual_confirmed"
                )
            ) or (
                action == "reject"
                and (
                    request["song_id"] is not None
                    or history["after_song_id"] != history["before_song_id"]
                    or history["after_status"] != "rejected"
                )
            ) or (
                action == "reopen"
                and (
                    request["song_id"] is not None
                    or history["after_song_id"] is not None
                    or history["after_status"] != "needs_review"
                )
            ):
                raise ValueError("jacket reference catalog review action semantics mismatch")
            if (
                action == "manual_confirm"
                and history["before_status"] not in {"needs_review", "unresolved", "rejected"}
            ) or (
                action == "reassign"
                and history["before_status"]
                not in {"auto_confirmed", "manual_confirmed"}
            ) or (
                action == "reopen" and history["before_status"] != "rejected"
            ):
                raise ValueError("jacket reference catalog review action source mismatch")
            previous_status = history["after_status"]
            previous_song_id = history["after_song_id"]
            expected_revision += 1
        if int(reference["review_revision"]) != expected_revision:
            raise ValueError("jacket reference catalog current revision mismatch")
        if history_rows:
            last = history_rows[-1]
            if (
                reference["manual_action_id"] != last["action_id"]
                or reference["review_status"] != last["after_status"]
                or reference["song_id"] != last["after_song_id"]
                or reference["manual_note"] != last["note"]
            ):
                raise ValueError("jacket reference catalog current review state mismatch")
        elif (
            reference["manual_action_id"] is not None
            or reference["review_status"] not in INITIAL_REVIEW_STATUSES
            or reference["manual_note"] != ""
        ):
            raise ValueError("jacket reference catalog has manual state without history")


def _result_text_feature_id(
    *,
    master_version: str,
    song_id: str,
    field_name: str,
    feature_version: str,
    roi_version: str,
    feature_hash: str,
) -> str:
    material = "\0".join(
        (
            master_match.RESULT_TEXT_FEATURE_SCHEMA_VERSION,
            master_version,
            song_id,
            field_name,
            feature_version,
            roi_version,
            feature_hash,
        )
    ).encode("utf-8")
    return hashlib.sha256(material).hexdigest()


def _validate_result_text_features(connection: sqlite3.Connection) -> None:
    for row in connection.execute(
        """
        SELECT feature_id, song_id, field_name, feature_version, roi_version,
               feature_hash, payload_json, source_label, master_version,
               canonical_title_snapshot, canonical_artist_snapshot, created_at
        FROM result_text_features
        ORDER BY feature_id
        """
    ):
        (
            feature_id,
            song_id,
            field_name,
            feature_version,
            roi_version,
            feature_hash,
            payload_json,
            source_label,
            master_version,
            canonical_title,
            canonical_artist,
            created_at,
        ) = (str(value or "") for value in row)
        if (
            not _is_sha256(feature_id)
            or not song_id
            or field_name not in {"title", "artist"}
            or feature_version != master_match.RESULT_TEXT_IMAGE_FEATURE_VERSION
            or roi_version != master_match.RESULT_TEXT_ROI_VERSION
            or not _is_sha256(feature_hash)
            or not payload_json
            or not source_label
            or not master_version
            or not canonical_title
            or not created_at
        ):
            raise ValueError("jacket reference catalog has invalid result text feature identity")
        try:
            payload = json.loads(payload_json)
        except json.JSONDecodeError as exc:
            raise ValueError(
                "jacket reference catalog has invalid result text feature payload"
            ) from exc
        record = {
            "feature_version": feature_version,
            "roi_version": roi_version,
            "feature_hash": feature_hash,
            "payload": payload,
        }
        try:
            master_match.result_text_feature_from_record(record)
        except ValueError as exc:
            raise ValueError("jacket reference catalog has invalid result text feature") from exc
        if _result_text_feature_id(
            master_version=master_version,
            song_id=song_id,
            field_name=field_name,
            feature_version=feature_version,
            roi_version=roi_version,
            feature_hash=feature_hash,
        ) != feature_id:
            raise ValueError("jacket reference catalog has invalid result text feature id")


def _catalog_schema_version(connection: sqlite3.Connection) -> int:
    if "catalog_metadata" not in _user_tables(connection):
        raise ValueError("not a jacket reference catalog: metadata table missing")
    metadata = dict(connection.execute("SELECT key, value FROM catalog_metadata"))
    try:
        return int(metadata.get("schema_version", ""))
    except ValueError as exc:
        raise ValueError("unsupported jacket reference catalog schema version") from exc


def _validate_catalog(
    connection: sqlite3.Connection, *, allow_unbound_master: bool = False
) -> int:
    version = _catalog_schema_version(connection)
    if version != CATALOG_SCHEMA_VERSION:
        raise ValueError("unsupported jacket reference catalog schema version")
    with closing(sqlite3.connect(":memory:")) as expected:
        expected.executescript(CATALOG_SCHEMA_SQL)
        if _schema_signature(connection) != _schema_signature(expected):
            raise ValueError("not a jacket reference catalog: exact schema mismatch")
    tables = _user_tables(connection)
    if tables != set(CATALOG_TABLE_COLUMNS):
        raise ValueError("not a jacket reference catalog: table identity mismatch")
    for table, expected_columns in CATALOG_TABLE_COLUMNS.items():
        if _table_columns(connection, table) != expected_columns:
            raise ValueError(f"jacket reference catalog {table} columns mismatch")
    metadata = dict(connection.execute("SELECT key, value FROM catalog_metadata"))
    expected_metadata = {
        "catalog_identity",
        "schema_version",
        "created_at",
        "master_version",
    }
    if allow_unbound_master:
        valid_metadata_keys = (expected_metadata, expected_metadata - {"master_version"})
    else:
        valid_metadata_keys = (expected_metadata,)
    if set(metadata) not in valid_metadata_keys:
        raise ValueError("jacket reference catalog metadata keys mismatch")
    if metadata.get("catalog_identity") != CATALOG_IDENTITY:
        raise ValueError("not a jacket reference catalog: identity mismatch")
    if "master_version" in metadata and not metadata["master_version"].strip():
        raise ValueError("jacket reference catalog master version is empty")
    if connection.execute("PRAGMA user_version").fetchone()[0] != version:
        raise ValueError("jacket reference catalog user_version mismatch")
    reference_unique = _unique_index_columns(connection, "jacket_references")
    expected_reference_unique = {
        ("reference_id",),
        ("source_image_hash", "feature_extractor_version", "song_id"),
        ("source_capture_id", "feature_extractor_version"),
        ("composite_identity_version", "composite_identity_hash"),
    }
    if not expected_reference_unique <= reference_unique:
        raise ValueError("jacket reference catalog reference uniqueness mismatch")
    result_text_unique = _unique_index_columns(connection, "result_text_features")
    expected_result_text_unique = {
        ("feature_id",),
        ("song_id", "field_name", "feature_version", "feature_hash"),
    }
    if not expected_result_text_unique <= result_text_unique:
        raise ValueError("jacket reference catalog result text feature uniqueness mismatch")
    if ("reference_id", "song_id") not in _unique_index_columns(connection, "reference_candidates"):
        raise ValueError("jacket reference catalog candidate uniqueness mismatch")
    foreign_keys = list(connection.execute("PRAGMA foreign_key_list(reference_candidates)"))
    if len(foreign_keys) != 1 or str(foreign_keys[0][2]) != "jacket_references":
        raise ValueError("jacket reference catalog candidate foreign key mismatch")
    history_unique = _unique_index_columns(connection, "reference_review_history")
    if ("action_id",) not in history_unique:
        raise ValueError("jacket reference catalog review history uniqueness mismatch")
    history_foreign_keys = list(
        connection.execute("PRAGMA foreign_key_list(reference_review_history)")
    )
    if len(history_foreign_keys) != 1 or str(history_foreign_keys[0][2]) != "jacket_references":
        raise ValueError("jacket reference catalog review history foreign key mismatch")
    connection.row_factory = sqlite3.Row
    _validate_catalog_content(connection)
    _validate_catalog_identities(connection)
    _validate_result_text_features(connection)
    return version


def _validate_legacy_catalog(connection: sqlite3.Connection) -> int:
    version = _catalog_schema_version(connection)
    if version != CATALOG_SCHEMA_VERSION:
        raise ValueError("unsupported legacy jacket reference catalog schema version")
    with closing(sqlite3.connect(":memory:")) as expected:
        expected.executescript(LEGACY_CATALOG_SCHEMA_SQL)
        if _schema_signature(connection) != _schema_signature(expected):
            raise ValueError("legacy jacket reference catalog exact schema mismatch")
    if _user_tables(connection) != set(LEGACY_CATALOG_TABLE_COLUMNS):
        raise ValueError("legacy jacket reference catalog table identity mismatch")
    for table, expected_columns in LEGACY_CATALOG_TABLE_COLUMNS.items():
        if _table_columns(connection, table) != expected_columns:
            raise ValueError(f"legacy jacket reference catalog {table} columns mismatch")
    metadata = dict(connection.execute("SELECT key, value FROM catalog_metadata"))
    if set(metadata) != {"catalog_identity", "schema_version", "created_at"}:
        raise ValueError("legacy jacket reference catalog metadata keys mismatch")
    if metadata.get("catalog_identity") != CATALOG_IDENTITY:
        raise ValueError("legacy jacket reference catalog identity mismatch")
    if connection.execute("PRAGMA user_version").fetchone()[0] != version:
        raise ValueError("legacy jacket reference catalog user_version mismatch")
    reference_unique = _unique_index_columns(connection, "jacket_references")
    expected_reference_unique = {
        ("reference_id",),
        ("source_image_hash", "feature_extractor_version", "song_id"),
        ("source_capture_id", "feature_extractor_version"),
        ("composite_identity_version", "composite_identity_hash"),
    }
    if not expected_reference_unique <= reference_unique:
        raise ValueError("legacy jacket reference catalog reference uniqueness mismatch")
    if ("reference_id", "song_id") not in _unique_index_columns(
        connection,
        "reference_candidates",
    ):
        raise ValueError("legacy jacket reference catalog candidate uniqueness mismatch")
    foreign_keys = list(connection.execute("PRAGMA foreign_key_list(reference_candidates)"))
    if len(foreign_keys) != 1 or str(foreign_keys[0][2]) != "jacket_references":
        raise ValueError("legacy jacket reference catalog candidate foreign key mismatch")
    history_unique = _unique_index_columns(connection, "reference_review_history")
    if ("action_id",) not in history_unique:
        raise ValueError("legacy jacket reference catalog review history uniqueness mismatch")
    history_foreign_keys = list(
        connection.execute("PRAGMA foreign_key_list(reference_review_history)")
    )
    if len(history_foreign_keys) != 1 or str(history_foreign_keys[0][2]) != "jacket_references":
        raise ValueError("legacy jacket reference catalog review history foreign key mismatch")
    connection.row_factory = sqlite3.Row
    _validate_catalog_content(connection)
    _validate_catalog_identities(connection)
    return version


def create_catalog(path: Path, master_db: Path) -> None:
    ensure_catalog_path(path, argument_name="--catalog")
    if path.exists():
        raise ValueError(f"catalog already exists: {path}")
    master = load_master_identity(master_db)
    path.parent.mkdir(parents=True, exist_ok=True)
    try:
        with closing(sqlite3.connect(path)) as connection, connection:
            connection.executescript(CATALOG_SCHEMA_SQL)
            now = utc_now()
            connection.executemany(
                "INSERT INTO catalog_metadata (key, value) VALUES (?, ?)",
                (
                    ("catalog_identity", CATALOG_IDENTITY),
                    ("schema_version", str(CATALOG_SCHEMA_VERSION)),
                    ("created_at", now),
                    ("master_version", master.version),
                ),
            )
    except Exception:
        path.unlink(missing_ok=True)
        raise


def validate_catalog(path: Path, *, allow_unbound_master: bool = False) -> None:
    try:
        with closing(_connect_read_only(path)) as connection:
            _validate_catalog(connection, allow_unbound_master=allow_unbound_master)
    except sqlite3.DatabaseError as exc:
        raise ValueError(f"invalid jacket reference catalog: {path}") from exc


def catalog_schema_version(path: Path, *, allow_unbound_master: bool = False) -> int:
    try:
        with closing(_connect_read_only(path)) as connection:
            return _validate_catalog(
                connection,
                allow_unbound_master=allow_unbound_master,
            )
    except sqlite3.DatabaseError as exc:
        raise ValueError(f"invalid jacket reference catalog: {path}") from exc


def migrate_catalog_v1(
    source_path: Path, output_path: Path, master_db: Path
) -> dict[str, Any]:
    """Copy the legacy v1 catalog into the current v1 schema without changing source."""
    ensure_catalog_path(source_path, argument_name="--source-catalog")
    ensure_catalog_path(output_path, argument_name="--output-catalog")
    source_resolved = source_path.resolve()
    output_resolved = output_path.resolve()
    if source_resolved == output_resolved:
        raise ValueError("source and output catalog paths must differ")
    if output_path.exists():
        raise ValueError(f"output catalog already exists: {output_path}")

    table_order = (
        "catalog_metadata",
        "jacket_references",
        "reference_candidates",
        "reference_review_history",
    )
    source_counts: dict[str, int] = {}
    output_created = False
    try:
        with closing(_connect_read_only(source_path)) as source_connection:
            source_connection.row_factory = sqlite3.Row
            _validate_legacy_catalog(source_connection)
            source_metadata = list(
                source_connection.execute(
                    "SELECT key, value FROM catalog_metadata ORDER BY key"
                )
            )
            source_rows = {
                table: list(source_connection.execute(f"SELECT * FROM {table}"))
                for table in table_order
            }
            source_counts = {table: len(rows) for table, rows in source_rows.items()}

        master = load_master_identity(master_db)
        create_catalog(output_path, master_db)
        output_created = True
        with closing(sqlite3.connect(output_path)) as output_connection:
            output_connection.execute("PRAGMA foreign_keys = ON")
            output_connection.execute("BEGIN IMMEDIATE")
            try:
                output_connection.execute("DELETE FROM catalog_metadata")
                output_connection.executemany(
                    "INSERT INTO catalog_metadata (key, value) VALUES (?, ?)",
                    [tuple(row) for row in source_metadata if row[0] != "master_version"]
                    + [("master_version", master.version)],
                )
                for table in table_order[1:]:
                    columns = [
                        str(row[1])
                        for row in output_connection.execute(f"PRAGMA table_info({table})")
                    ]
                    column_sql = ", ".join(columns)
                    placeholders = ", ".join("?" for _ in columns)
                    output_connection.executemany(
                        f"INSERT INTO {table} ({column_sql}) VALUES ({placeholders})",
                        [tuple(row) for row in source_rows[table]],
                    )
                output_connection.commit()
            except Exception:
                output_connection.rollback()
                raise

        validate_catalog(output_path)
        with closing(sqlite3.connect(output_path)) as output_connection:
            output_counts = {
                table: int(output_connection.execute(f"SELECT COUNT(*) FROM {table}").fetchone()[0])
                for table in table_order
            }
            result_text_feature_count = int(
                output_connection.execute(
                    "SELECT COUNT(*) FROM result_text_features"
                ).fetchone()[0]
            )
        if output_counts["catalog_metadata"] != source_counts["catalog_metadata"] + 1 or any(
            output_counts[table] != source_counts[table]
            for table in table_order[1:]
        ):
            raise ValueError("catalog migration row counts do not match")
        if result_text_feature_count != 0:
            raise ValueError("catalog migration unexpectedly copied result text features")
    except Exception:
        if output_created:
            output_path.unlink(missing_ok=True)
        raise
    return {
        "status": "migrated",
        "source_catalog": str(source_path),
        "output_catalog": str(output_path),
        "source_schema_version": CATALOG_SCHEMA_VERSION,
        "output_schema_version": CATALOG_SCHEMA_VERSION,
        "preserved_row_counts": source_counts,
        "result_text_feature_count": 0,
    }


def bind_catalog_to_master(
    source_path: Path,
    output_path: Path,
    master_db: Path,
    *,
    release_output: bool = False,
) -> dict[str, str | int]:
    """Copy one pre-release catalog and bind the copy to a validated master version."""
    if release_output:
        ensure_release_catalog_output_path(
            output_path,
            argument_name="--output-catalog",
        )
    else:
        ensure_catalog_path(source_path, argument_name="--source-catalog")
        ensure_catalog_path(output_path, argument_name="--output-catalog")
    if source_path.resolve() == output_path.resolve():
        raise ValueError("source and output catalog paths must differ")
    if output_path.exists():
        raise ValueError(f"output catalog already exists: {output_path}")
    master = load_master_identity(master_db, for_release=True)
    output_created = False
    preserved_result_text_feature_count = 0
    try:
        with closing(_connect_read_only(source_path)) as source_connection:
            _validate_catalog(source_connection, allow_unbound_master=True)
            preserved_result_text_feature_count = int(
                source_connection.execute(
                    "SELECT COUNT(*) FROM result_text_features"
                ).fetchone()[0]
            )
            with closing(sqlite3.connect(output_path)) as output_connection:
                output_created = True
                source_connection.backup(output_connection)
                output_connection.execute(
                    "INSERT INTO catalog_metadata (key, value) VALUES "
                    "('master_version', ?) ON CONFLICT(key) DO UPDATE SET value=excluded.value",
                    (master.version,),
                )
                _validate_catalog(output_connection)
                copied_result_text_feature_count = int(
                    output_connection.execute(
                        "SELECT COUNT(*) FROM result_text_features"
                    ).fetchone()[0]
                )
                if copied_result_text_feature_count != preserved_result_text_feature_count:
                    raise ValueError("catalog bind dropped result text features")
                output_connection.commit()
        validate_release_reference_pair(output_path, master_db)
        load_m5_feature_entries(output_path, master_db)
        load_m7_result_text_feature_entries(
            output_path, master_db, field_name="title"
        )
        load_m7_result_text_feature_entries(
            output_path, master_db, field_name="artist"
        )
    except Exception:
        if output_created:
            output_path.unlink(missing_ok=True)
        raise
    return {
        "source_catalog": str(source_path.resolve()),
        "output_catalog": str(output_path.resolve()),
        "catalog_schema_version": CATALOG_SCHEMA_VERSION,
        "master_version": master.version,
        "preserved_result_text_feature_count": preserved_result_text_feature_count,
    }


def validate_catalog_bind_inputs(
    source_path: Path, master_db: Path
) -> dict[str, str | int]:
    """Read-only validate inputs that will produce one bound runtime catalog."""
    master = load_master_identity(master_db, for_release=True)
    with closing(_connect_read_only(source_path)) as source_connection:
        schema_version = _validate_catalog(
            source_connection,
            allow_unbound_master=True,
        )
        metadata = dict(
            source_connection.execute("SELECT key, value FROM catalog_metadata")
        )
    return {
        "source_catalog": str(source_path.resolve()),
        "catalog_schema_version": schema_version,
        "source_master_version": metadata.get("master_version", ""),
        "target_master_version": master.version,
    }


def import_result_text_features(
    source_path: Path, target_path: Path
) -> dict[str, str | int]:
    """Import historical M7 result-text features into a collector source catalog."""
    ensure_catalog_path(source_path, argument_name="--source-catalog")
    ensure_catalog_path(target_path, argument_name="--target-catalog")
    if source_path.resolve() == target_path.resolve():
        raise ValueError("source and target catalog paths must differ")

    select_columns = ", ".join(RESULT_TEXT_FEATURE_COLUMNS)
    with closing(_connect_read_only(source_path)) as source_connection:
        _validate_catalog(source_connection)
        source_rows = source_connection.execute(
            f"SELECT {select_columns} FROM result_text_features ORDER BY feature_id"
        ).fetchall()

    with closing(_connect_read_write(target_path)) as target_connection:
        target_connection.row_factory = sqlite3.Row
        target_connection.execute("BEGIN IMMEDIATE")
        try:
            _validate_catalog(target_connection, allow_unbound_master=True)
            before_count = int(
                target_connection.execute(
                    "SELECT COUNT(*) FROM result_text_features"
                ).fetchone()[0]
            )
            inserted_count = 0
            existing_count = 0
            placeholders = ", ".join("?" for _ in RESULT_TEXT_FEATURE_COLUMNS)
            for source_row in source_rows:
                values = tuple(source_row)
                existing = target_connection.execute(
                    "SELECT roi_version, payload_json, canonical_title_snapshot, "
                    "canonical_artist_snapshot FROM result_text_features "
                    "WHERE feature_id = ? OR "
                    "(song_id = ? AND field_name = ? AND feature_version = ? "
                    "AND feature_hash = ?)",
                    (
                        values[0],
                        values[1],
                        values[2],
                        values[3],
                        values[5],
                    ),
                ).fetchone()
                if existing is not None:
                    if tuple(existing) != (values[4], values[6], values[9], values[10]):
                        raise ValueError(
                            "result text feature import found conflicting existing feature"
                        )
                    existing_count += 1
                    continue
                target_connection.execute(
                    f"INSERT INTO result_text_features ({select_columns}) "
                    f"VALUES ({placeholders})",
                    values,
                )
                inserted_count += 1
            _validate_catalog(target_connection, allow_unbound_master=True)
            after_count = int(
                target_connection.execute(
                    "SELECT COUNT(*) FROM result_text_features"
                ).fetchone()[0]
            )
            target_connection.commit()
        except Exception:
            target_connection.rollback()
            raise

    return {
        "source_catalog": str(source_path.resolve()),
        "target_catalog": str(target_path.resolve()),
        "source_feature_count": len(source_rows),
        "target_feature_count_before": before_count,
        "inserted_feature_count": inserted_count,
        "existing_feature_count": existing_count,
        "target_feature_count_after": after_count,
    }


def sync_empty_master_artist_snapshots(
    catalog_path: Path, master_db: Path
) -> dict[str, Any]:
    """Synchronize confirmed current-feature references to an empty master artist."""
    ensure_catalog_path(catalog_path, argument_name="--catalog")
    master = load_master_identity(master_db)
    songs_by_id = {song.song_id: song for song in master.songs}
    updated_reference_ids: list[str] = []
    updated_song_ids: list[str] = []
    updated_titles: list[str] = []

    with closing(_connect_read_write(catalog_path)) as connection:
        connection.row_factory = sqlite3.Row
        connection.execute("PRAGMA foreign_keys = ON")
        connection.execute("BEGIN IMMEDIATE")
        try:
            _validate_catalog(connection, allow_unbound_master=True)
            rows = list(
                connection.execute(
                    """
                    SELECT reference_id, song_id, canonical_title_snapshot,
                           canonical_artist_snapshot
                    FROM jacket_references
                    WHERE song_id IS NOT NULL
                      AND review_status IN ('auto_confirmed', 'manual_confirmed')
                      AND feature_extractor_version = ?
                      AND jacket_feature_version = ?
                      AND title_line_feature_version = ?
                      AND composite_identity_version = ?
                    ORDER BY reference_id
                    """,
                    (
                        FEATURE_EXTRACTOR_VERSION,
                        JACKET_FRAME_FEATURE_VERSION,
                        TITLE_LINE_FEATURE_VERSION,
                        COMPOSITE_IDENTITY_VERSION,
                    ),
                )
            )
            timestamp = utc_now()
            for row in rows:
                song_id = str(row["song_id"])
                song = songs_by_id.get(song_id)
                if (
                    song is None
                    or not song.grand_prix_play_available
                    or song.artist != ""
                    or str(row["canonical_title_snapshot"]) != song.title
                    or str(row["canonical_artist_snapshot"]) == ""
                ):
                    continue
                connection.execute(
                    """
                    UPDATE jacket_references
                    SET master_version = ?, canonical_artist_snapshot = '', updated_at = ?
                    WHERE reference_id = ?
                    """,
                    (master.version, timestamp, row["reference_id"]),
                )
                updated_reference_ids.append(str(row["reference_id"]))
                updated_song_ids.append(song_id)
                updated_titles.append(song.title)
            _validate_catalog(connection, allow_unbound_master=True)
            connection.commit()
        except Exception:
            connection.rollback()
            raise

    return {
        "status": "synchronized" if updated_reference_ids else "no_change",
        "catalog": str(catalog_path.resolve()),
        "master_version": master.version,
        "updated_reference_count": len(updated_reference_ids),
        "updated_reference_ids": updated_reference_ids,
        "updated_song_ids": updated_song_ids,
        "updated_titles": updated_titles,
    }


def validate_release_reference_pair(
    catalog_path: Path, master_db: Path
) -> dict[str, str | int]:
    """Validate release chart coverage and both databases' metadata."""
    master = load_master_identity(master_db, for_release=True)
    with closing(_connect_read_only(catalog_path)) as connection:
        schema_version = _validate_catalog(connection)
        metadata = dict(connection.execute("SELECT key, value FROM catalog_metadata"))
    catalog_master_version = metadata["master_version"]
    if catalog_master_version != master.version:
        raise ValueError(
            "jacket reference catalog master version does not match the master DB"
        )
    return {
        "catalog_identity": CATALOG_IDENTITY,
        "catalog_schema_version": schema_version,
        "catalog_master_version": catalog_master_version,
        "master_version": master.version,
    }


def load_composite_identities(path: Path) -> frozenset[tuple[str, str]]:
    """Return the complete current identity set, including rejected references."""
    try:
        with closing(_connect_read_only(path)) as connection:
            _validate_catalog(connection)
            return frozenset(
                (str(version), str(identity_hash))
                for version, identity_hash in connection.execute(
                    "SELECT composite_identity_version, composite_identity_hash "
                    "FROM jacket_references WHERE composite_identity_version IS NOT NULL "
                    "ORDER BY composite_identity_version, composite_identity_hash"
                )
            )
    except sqlite3.DatabaseError as exc:
        raise ValueError(f"invalid jacket reference catalog: {path}") from exc


def load_observation_composite_identity_set(
    catalog_path: Path,
    *,
    expected_catalog_identity: str,
    expected_catalog_schema_version: int,
    expected_catalog_created_at: str,
) -> dict[str, object]:
    """Load the current catalog identity set under the observation session identity."""
    try:
        with closing(_connect_read_only(catalog_path)) as connection:
            schema_version = _validate_catalog(
                connection,
                allow_unbound_master=True,
            )
            metadata = dict(connection.execute("SELECT key, value FROM catalog_metadata"))
            if expected_catalog_identity != CATALOG_IDENTITY:
                raise ValueError("catalog identity drift detected for identity set")
            if schema_version != expected_catalog_schema_version:
                raise ValueError("catalog schema drift detected for identity set")
            if metadata["created_at"] != expected_catalog_created_at:
                raise ValueError("catalog file identity drift detected for identity set")
            identities = [
                {
                    "identity_version": str(version),
                    "identity_hash": str(identity_hash),
                }
                for version, identity_hash in connection.execute(
                    "SELECT composite_identity_version, composite_identity_hash "
                    "FROM jacket_references WHERE composite_identity_version IS NOT NULL "
                    "ORDER BY composite_identity_version, composite_identity_hash"
                )
            ]
    except sqlite3.DatabaseError as exc:
        raise ValueError(f"invalid jacket reference catalog: {catalog_path}") from exc
    return {
        "identity_set_schema_version": "m5c-catalog-composite-identity-set-v1",
        "catalog_identity": CATALOG_IDENTITY,
        "catalog_schema_version": schema_version,
        "catalog_created_at": metadata["created_at"],
        "identities": identities,
    }


def _mutation_payload(request: ReviewMutationRequest) -> str:
    return json.dumps(
        {
            "action_id": request.action_id,
            "reference_id": request.reference_id,
            "action": request.action,
            "expected_revision": request.expected_revision,
            "expected_status": request.expected_status,
            "expected_song_id": request.expected_song_id,
            "song_id": request.song_id,
            "reason": request.reason,
            "note": request.note,
        },
        ensure_ascii=False,
        sort_keys=True,
        separators=(",", ":"),
    )


def _receipt_from_json(raw: str, *, idempotent: bool) -> ReviewMutationReceipt:
    value = json.loads(raw)
    return ReviewMutationReceipt(
        action_id=str(value["action_id"]),
        reference_id=str(value["reference_id"]),
        action=str(value["action"]),
        status=str(value["status"]),
        song_id=value["song_id"],
        revision=int(value["revision"]),
        idempotent=idempotent,
    )


def _validated_action_timestamp(action_at: str | None, *, default: str) -> str:
    timestamp = action_at or default
    try:
        parsed_timestamp = datetime.fromisoformat(timestamp.replace("Z", "+00:00"))
    except ValueError as exc:
        raise ValueError("action_at must be an ISO-8601 timestamp") from exc
    if parsed_timestamp.tzinfo is None or parsed_timestamp.utcoffset() is None:
        raise ValueError("action_at must include a UTC offset")
    return timestamp


def _validate_review_request(
    request: ReviewMutationRequest,
    songs_by_id: dict[str, master_match.MasterSong],
) -> master_match.MasterSong | None:
    if not request.action_id.strip() or not request.reference_id.strip():
        raise ValueError("action_id and reference_id must be non-empty")
    if request.action not in REVIEW_ACTIONS:
        raise ValueError(f"unsupported review action: {request.action}")
    if request.expected_status not in REVIEW_STATUSES or request.expected_revision < 0:
        raise ValueError("invalid expected review state")
    if request.expected_note is not None and not isinstance(request.expected_note, str):
        raise ValueError("expected_note must be a string when provided")
    if request.action in {"manual_confirm", "reassign"}:
        if not request.song_id:
            raise ValueError(f"{request.action} requires an explicit song_id")
        selected_song = songs_by_id.get(request.song_id)
        if selected_song is None or not selected_song.grand_prix_play_available:
            raise ValueError("manual song must exist in the current master and be GP-available")
        return selected_song
    if request.song_id is not None:
        raise ValueError(f"{request.action} does not accept song_id")
    return None


def _review_transition(
    row: sqlite3.Row,
    request: ReviewMutationRequest,
    selected_song: master_match.MasterSong | None,
) -> tuple[str, str | None]:
    after_status = {
        "manual_confirm": "manual_confirmed",
        "reassign": "manual_confirmed",
        "reject": "rejected",
        "reopen": "needs_review",
    }[request.action]
    before_song_id = row["song_id"]
    after_song_id = (
        selected_song.song_id
        if selected_song is not None
        else (None if request.action == "reopen" else before_song_id)
    )
    return after_status, after_song_id


def _existing_review_receipt(
    connection: sqlite3.Connection, *, action_id: str, payload: str
) -> ReviewMutationReceipt | None:
    prior = connection.execute(
        "SELECT request_payload_json, receipt_json FROM reference_review_history "
        "WHERE action_id = ?",
        (action_id,),
    ).fetchone()
    if prior is None:
        return None
    if str(prior["request_payload_json"]) != payload:
        raise ValueError("action_id was already used with a different payload")
    return _receipt_from_json(str(prior["receipt_json"]), idempotent=True)


def _apply_review_request_in_transaction(
    connection: sqlite3.Connection,
    request: ReviewMutationRequest,
    selected_song: master_match.MasterSong | None,
    *,
    master_version: str,
    timestamp: str,
    fail_after_current_update: bool = False,
) -> tuple[ReviewMutationReceipt, bool]:
    row = connection.execute(
        "SELECT * FROM jacket_references WHERE reference_id = ?",
        (request.reference_id,),
    ).fetchone()
    if row is None:
        raise ValueError("review reference does not exist")
    before_status = str(row["review_status"])
    before_song_id = row["song_id"]
    before_note = str(row["manual_note"])
    before_revision = int(row["review_revision"])
    if (
        before_revision != request.expected_revision
        or before_status != request.expected_status
        or before_song_id != request.expected_song_id
        or (request.expected_note is not None and before_note != request.expected_note)
    ):
        raise ValueError("stale review state")

    after_status, after_song_id = _review_transition(row, request, selected_song)
    if (
        before_status == after_status
        and before_song_id == after_song_id
        and before_note == request.note
    ):
        return (
            ReviewMutationReceipt(
                action_id=request.action_id,
                reference_id=request.reference_id,
                action=request.action,
                status=before_status,
                song_id=before_song_id,
                revision=before_revision,
                idempotent=True,
            ),
            False,
        )

    if request.action == "manual_confirm" and before_status not in {
        "needs_review",
        "unresolved",
        "rejected",
    }:
        raise ValueError("manual_confirm requires an unconfirmed or rejected reference")
    if request.action == "reassign" and before_status not in {
        "auto_confirmed",
        "manual_confirmed",
    }:
        raise ValueError("reassign requires a confirmed reference")
    if request.action == "reopen" and before_status != "rejected":
        raise ValueError("reopen requires a rejected reference")
    if request.action in {"manual_confirm", "reassign"}:
        if str(row["feature_extractor_version"]) != FEATURE_EXTRACTOR_VERSION:
            raise ValueError("manual review requires the current feature extractor")
        try:
            _decode_persisted_feature(row)
        except ValueError as exc:
            raise ValueError("manual review requires complete persisted jacket features") from exc

    after_revision = before_revision + 1
    next_master_version = str(row["master_version"])
    title = str(row["canonical_title_snapshot"])
    artist = str(row["canonical_artist_snapshot"])
    if selected_song is not None:
        title = selected_song.title
        artist = selected_song.artist
        next_master_version = master_version
    connection.execute(
        """
        UPDATE jacket_references
        SET master_version = ?, song_id = ?, canonical_title_snapshot = ?,
            canonical_artist_snapshot = ?, review_status = ?, resolution_reason = ?,
            resolution_basis = ?, review_revision = ?, manual_action_id = ?,
            manual_note = ?, updated_at = ?
        WHERE reference_id = ?
        """,
        (
            next_master_version,
            after_song_id,
            title,
            artist,
            after_status,
            request.reason,
            "manual_review",
            after_revision,
            request.action_id,
            request.note,
            timestamp,
            request.reference_id,
        ),
    )
    if fail_after_current_update:
        raise RuntimeError("injected mutation failure")
    receipt_value = {
        "action_id": request.action_id,
        "reference_id": request.reference_id,
        "action": request.action,
        "status": after_status,
        "song_id": after_song_id,
        "revision": after_revision,
    }
    receipt_json = json.dumps(
        receipt_value, ensure_ascii=False, sort_keys=True, separators=(",", ":")
    )
    connection.execute(
        """
        INSERT INTO reference_review_history (
          action_id, reference_id, action, before_status, after_status,
          before_song_id, after_song_id, reason, note, action_at,
          before_revision, after_revision, request_payload_json, receipt_json
        ) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
        """,
        (
            request.action_id,
            request.reference_id,
            request.action,
            before_status,
            after_status,
            before_song_id,
            after_song_id,
            request.reason,
            request.note,
            timestamp,
            before_revision,
            after_revision,
            _mutation_payload(request),
            receipt_json,
        ),
    )
    return _receipt_from_json(receipt_json, idempotent=False), True


def apply_review_mutation(
    catalog_path: Path,
    master_db: Path,
    request: ReviewMutationRequest,
    *,
    allow_unbound_master: bool = False,
    fail_after_current_update: bool = False,
) -> ReviewMutationReceipt:
    if catalog_schema_version(
        catalog_path,
        allow_unbound_master=allow_unbound_master,
    ) != CATALOG_SCHEMA_VERSION:
        raise ValueError("manual review requires the current catalog schema")
    payload = _mutation_payload(request)

    with closing(_connect_read_only(catalog_path)) as connection:
        connection.row_factory = sqlite3.Row
        receipt = _existing_review_receipt(
            connection, action_id=request.action_id, payload=payload
        )
        if receipt is not None:
            return receipt

    master = load_master_identity(master_db)
    songs_by_id = {song.song_id: song for song in master.songs}
    selected_song = _validate_review_request(request, songs_by_id)
    timestamp = _validated_action_timestamp(request.action_at, default=utc_now())

    with closing(_connect_read_write(catalog_path)) as connection:
        connection.row_factory = sqlite3.Row
        connection.execute("PRAGMA foreign_keys = ON")
        connection.execute("BEGIN IMMEDIATE")
        try:
            _validate_catalog(
                connection,
                allow_unbound_master=allow_unbound_master,
            )
            receipt = _existing_review_receipt(
                connection, action_id=request.action_id, payload=payload
            )
            if receipt is not None:
                connection.rollback()
                return receipt
            receipt, _mutated = _apply_review_request_in_transaction(
                connection,
                request,
                selected_song,
                master_version=master.version,
                timestamp=timestamp,
                fail_after_current_update=fail_after_current_update,
            )
            connection.commit()
            return receipt
        except Exception:
            connection.rollback()
            raise


def apply_review_mutation_batch(
    catalog_path: Path,
    master_db: Path,
    requests: list[ReviewMutationRequest],
    *,
    allow_unbound_master: bool = False,
    fail_after_updates: int | None = None,
) -> ReviewMutationBatchReceipt:
    """Apply reviewed manual changes in one catalog transaction."""
    if catalog_schema_version(
        catalog_path,
        allow_unbound_master=allow_unbound_master,
    ) != CATALOG_SCHEMA_VERSION:
        raise ValueError("manual review requires the current catalog schema")
    if not requests:
        return ReviewMutationBatchReceipt(0, 0, 0, ())
    reference_ids = [request.reference_id for request in requests]
    if len(reference_ids) != len(set(reference_ids)):
        raise ValueError("review batch contains duplicate references")
    action_ids = [request.action_id for request in requests]
    if len(action_ids) != len(set(action_ids)):
        raise ValueError("review batch contains duplicate action IDs")

    master = load_master_identity(master_db)
    songs_by_id = {song.song_id: song for song in master.songs}
    selected_songs = [
        _validate_review_request(request, songs_by_id) for request in requests
    ]
    batch_timestamp = utc_now()
    timestamps = [
        _validated_action_timestamp(request.action_at, default=batch_timestamp)
        for request in requests
    ]

    applied_count = 0
    no_op_count = 0
    receipts: list[ReviewMutationReceipt] = []
    with closing(_connect_read_write(catalog_path)) as connection:
        connection.row_factory = sqlite3.Row
        connection.execute("PRAGMA foreign_keys = ON")
        connection.execute("BEGIN IMMEDIATE")
        try:
            _validate_catalog(
                connection,
                allow_unbound_master=allow_unbound_master,
            )
            for request, selected_song, timestamp in zip(
                requests, selected_songs, timestamps, strict=True
            ):
                receipt = _existing_review_receipt(
                    connection,
                    action_id=request.action_id,
                    payload=_mutation_payload(request),
                )
                if receipt is None:
                    try:
                        receipt, mutated = _apply_review_request_in_transaction(
                            connection,
                            request,
                            selected_song,
                            master_version=master.version,
                            timestamp=timestamp,
                        )
                    except Exception as exc:
                        raise ValueError(
                            f"review batch failed for reference_id={request.reference_id}: {exc}"
                        ) from exc
                    if mutated:
                        applied_count += 1
                        if (
                            fail_after_updates is not None
                            and applied_count >= fail_after_updates
                        ):
                            raise RuntimeError("injected review batch failure")
                    else:
                        no_op_count += 1
                else:
                    no_op_count += 1
                receipts.append(receipt)
            connection.commit()
        except Exception:
            connection.rollback()
            raise
    return ReviewMutationBatchReceipt(
        requested_count=len(requests),
        applied_count=applied_count,
        no_op_count=no_op_count,
        receipts=tuple(receipts),
    )


def apply_auto_confirmation_batch(
    catalog_path: Path,
    master_db: Path,
    requests: list[AutoConfirmationRequest],
    *,
    allow_unbound_master: bool = False,
    transaction_guard: Callable[[sqlite3.Connection], None] | None = None,
    before_commit: Callable[[], None] | None = None,
    fail_after_updates: int | None = None,
) -> AutoConfirmationBatchReceipt:
    """Atomically auto-confirm a preflighted set of current catalog observations."""
    if not requests:
        if before_commit is not None:
            before_commit()
        return AutoConfirmationBatchReceipt(0, 0, 0, ())
    observation_ids = [request.observation_id for request in requests]
    if len(observation_ids) != len(set(observation_ids)):
        raise ValueError("auto confirmation batch contains duplicate observations")
    for request in requests:
        if not request.observation_id or request.observation_id != request.observation_id.strip():
            raise ValueError("auto confirmation observation id must be non-empty")
        if not request.song_id or request.song_id != request.song_id.strip():
            raise ValueError("auto confirmation song id must be non-empty")
        if request.confirmation_source not in AUTO_CONFIRMATION_SOURCES:
            raise ValueError("unsupported auto confirmation source")
        if not _is_sha256(request.expected_state_sha256):
            raise ValueError("auto confirmation expected state hash is invalid")
        try:
            evidence = json.loads(request.evidence_json)
        except json.JSONDecodeError as exc:
            raise ValueError("auto confirmation evidence must be valid JSON") from exc
        if not isinstance(evidence, dict):
            raise ValueError("auto confirmation evidence must be a JSON object")
        if (
            evidence.get("observation_id") != request.observation_id
            or evidence.get("matched_song_id") != request.song_id
            or evidence.get("confirmation_source") != request.confirmation_source
        ):
            raise ValueError("auto confirmation evidence identity mismatch")
        timestamp = request.applied_at
        try:
            parsed_timestamp = datetime.fromisoformat(timestamp.replace("Z", "+00:00"))
        except ValueError as exc:
            raise ValueError("auto confirmation applied_at must be ISO-8601") from exc
        if parsed_timestamp.tzinfo is None or parsed_timestamp.utcoffset() is None:
            raise ValueError("auto confirmation applied_at must include a UTC offset")
    if fail_after_updates is not None and fail_after_updates < 1:
        raise ValueError("fail_after_updates must be positive")
    if catalog_schema_version(
        catalog_path,
        allow_unbound_master=allow_unbound_master,
    ) != CATALOG_SCHEMA_VERSION:
        raise ValueError("auto confirmation requires the current catalog schema")
    master = load_master_identity(master_db)
    songs_by_id = {song.song_id: song for song in master.songs}
    selected_songs: dict[str, master_match.MasterSong] = {}
    for request in requests:
        song = songs_by_id.get(request.song_id)
        if song is None or not song.grand_prix_play_available:
            raise ValueError("auto confirmation song must exist in the current GP master")
        selected_songs[request.song_id] = song

    applied_count = 0
    no_op_count = 0
    with closing(_connect_read_write(catalog_path)) as connection:
        connection.row_factory = sqlite3.Row
        connection.execute("PRAGMA foreign_keys = ON")
        connection.execute("BEGIN IMMEDIATE")
        try:
            _validate_catalog(
                connection,
                allow_unbound_master=allow_unbound_master,
            )
            if transaction_guard is not None:
                transaction_guard(connection)
            for request in sorted(requests, key=lambda item: item.observation_id):
                row = connection.execute(
                    "SELECT * FROM jacket_references WHERE source_capture_id = ?",
                    (request.observation_id,),
                ).fetchone()
                if row is None:
                    raise ValueError("auto confirmation observation does not exist")
                song = selected_songs[request.song_id]
                desired_matches = (
                    str(row["master_version"]) == master.version
                    and row["song_id"] == request.song_id
                    and str(row["canonical_title_snapshot"]) == song.title
                    and str(row["canonical_artist_snapshot"]) == song.artist
                    and str(row["review_status"]) == "auto_confirmed"
                    and str(row["resolution_reason"]) == request.evidence_json
                    and str(row["resolution_basis"]) == request.confirmation_source
                    and int(row["review_revision"]) == 0
                    and row["manual_action_id"] is None
                    and str(row["manual_note"]) == ""
                )
                if desired_matches:
                    no_op_count += 1
                    continue
                if auto_confirmation_state_sha256(row) != request.expected_state_sha256:
                    raise ValueError("stale or conflicting auto confirmation state")
                if (
                    str(row["review_status"]) not in {"unresolved", "needs_review"}
                    or row["song_id"] is not None
                    or int(row["review_revision"]) != 0
                    or row["manual_action_id"] is not None
                    or str(row["manual_note"]) != ""
                ):
                    raise ValueError("auto confirmation would overwrite existing confirmed state")
                connection.execute(
                    """
                    UPDATE jacket_references
                    SET master_version = ?, song_id = ?, canonical_title_snapshot = ?,
                        canonical_artist_snapshot = ?, review_status = 'auto_confirmed',
                        resolution_reason = ?, resolution_basis = ?, updated_at = ?
                    WHERE reference_id = ?
                    """,
                    (
                        master.version,
                        request.song_id,
                        song.title,
                        song.artist,
                        request.evidence_json,
                        request.confirmation_source,
                        request.applied_at,
                        row["reference_id"],
                    ),
                )
                applied_count += 1
                if fail_after_updates == applied_count:
                    raise RuntimeError("injected auto confirmation batch failure")
            if before_commit is not None:
                before_commit()
            connection.commit()
        except Exception:
            connection.rollback()
            raise
    return AutoConfirmationBatchReceipt(
        requested_count=len(requests),
        applied_count=applied_count,
        no_op_count=no_op_count,
        observation_ids=tuple(sorted(observation_ids)),
    )


def _validate_master_tables(connection: sqlite3.Connection) -> None:
    with closing(sqlite3.connect(":memory:")) as expected:
        master_builder.create_schema(expected)
        signature = _schema_signature(connection)
        current_signature = _schema_signature(expected)
        expected.execute("DROP TABLE song_ac_history")
        if signature not in (current_signature, _schema_signature(expected)):
            raise ValueError("not a compatible M4 master database: exact schema mismatch")
    tables = _user_tables(connection)
    if tables not in (set(MASTER_TABLE_COLUMNS), set(MASTER_TABLE_COLUMNS) | {"song_ac_history"}):
        raise ValueError("not a compatible M4 master database: table identity mismatch")
    if "song_ac_history" in tables and _table_columns(connection, "song_ac_history") != {
        "song_id", "status", "ac_version", "flare_category", "source_url", "checked_on", "reason"
    }:
        raise ValueError("not a compatible M4 master database: AC history columns mismatch")
    for table, expected_columns in MASTER_TABLE_COLUMNS.items():
        if _table_columns(connection, table) != expected_columns:
            raise ValueError(f"not a compatible M4 master database: {table} columns mismatch")


def _validate_master_content(connection: sqlite3.Connection) -> dict[str, str]:
    metadata = dict(connection.execute("SELECT key, value FROM master_metadata"))
    missing = sorted(MASTER_REQUIRED_METADATA - metadata.keys())
    empty = sorted(key for key in MASTER_REQUIRED_METADATA if not metadata.get(key))
    if missing or empty:
        raise ValueError("M4 master metadata is missing required non-empty values")
    song_count = int(connection.execute("SELECT COUNT(*) FROM songs").fetchone()[0])
    chart_count = int(connection.execute("SELECT COUNT(*) FROM charts").fetchone()[0])
    if song_count <= 0 or chart_count <= 0:
        raise ValueError("M4 master database must contain songs and charts")
    if metadata["song_count"] != str(song_count) or metadata["chart_count"] != str(chart_count):
        raise ValueError("M4 master metadata count mismatch")
    snapshots = list(connection.execute("SELECT source_url, content_hash FROM source_snapshots"))
    if len(snapshots) not in {1, 2, 3, 4}:
        raise ValueError("M4 master database must contain one to four source snapshots")
    snapshots_by_url = {str(row[0]): str(row[1]) for row in snapshots}
    if snapshots_by_url.get(metadata["source_url"]) != metadata["source_hash"]:
        raise ValueError("M4 master source metadata mismatch")
    official_url = metadata.get("official_source_url", "")
    official_hash = metadata.get("official_source_hash", "")
    if bool(official_url) != bool(official_hash):
        raise ValueError("M4 master official source metadata must be a complete pair")
    if official_url and snapshots_by_url.get(official_url) != official_hash:
        raise ValueError("M4 master official source metadata mismatch")
    new_song_url = metadata.get("new_song_source_url", "")
    new_song_hash = metadata.get("new_song_source_hash", "")
    if bool(new_song_url) != bool(new_song_hash):
        raise ValueError("M4 master new-song source metadata must be a complete pair")
    if new_song_url and snapshots_by_url.get(new_song_url) != new_song_hash:
        raise ValueError("M4 master new-song source metadata mismatch")
    ddrworld_url = metadata.get("ddrworld_source_url", "")
    ddrworld_hash = metadata.get("ddrworld_source_hash", "")
    if bool(ddrworld_url) != bool(ddrworld_hash):
        raise ValueError("M4 master DDR WORLD source metadata must be a complete pair")
    if ddrworld_url and snapshots_by_url.get(ddrworld_url) != ddrworld_hash:
        raise ValueError("M4 master DDR WORLD source metadata mismatch")
    expected_snapshot_count = (
        1
        + int(bool(official_url))
        + int(bool(new_song_url))
        + int(bool(ddrworld_url))
    )
    if len(snapshots) != expected_snapshot_count:
        raise ValueError("M4 master source snapshot count does not match source metadata")
    return metadata


def _validate_release_chart_coverage(connection: sqlite3.Connection) -> None:
    missing_charts = connection.execute(
        """
        SELECT s.song_id, s.title, s.artist
        FROM songs s
        WHERE s.grand_prix_play_available = 1
          AND NOT EXISTS (SELECT 1 FROM charts c WHERE c.song_id = s.song_id)
        ORDER BY s.song_id
        """
    ).fetchall()
    if missing_charts:
        songs = "; ".join(
            f"{song_id} {title!r}" + (f" / {artist!r}" if artist else "")
            for song_id, title, artist in missing_charts
        )
        raise ValueError(
            f"M4 master DB contains {len(missing_charts)} GP-playable song(s) with zero charts: "
            f"{songs}"
        )


def load_master_identity(path: Path, *, for_release: bool = False) -> MasterIdentity:
    if not path.is_file():
        raise ValueError(f"master DB is not a file: {path}")
    try:
        read_only = sqlite3.connect(f"file:{path.resolve().as_posix()}?mode=ro", uri=True)
        with closing(read_only) as connection:
            _validate_master_tables(connection)
            if for_release:
                _validate_release_chart_coverage(connection)
            metadata = _validate_master_content(connection)
            version = metadata["master_version"]
            songs = tuple(
                master_match.MasterSong(
                    song_id=str(row[0]),
                    title=str(row[1]),
                    artist=str(row[2]),
                    grand_prix_play_available=bool(row[3]),
                    official_availability_match=str(row[4] or ""),
                )
                for row in connection.execute(
                    """
                    SELECT song_id, title, artist, grand_prix_play_available,
                           official_availability_match
                    FROM songs ORDER BY song_id
                    """
                )
            )
            aliases = tuple(
                (str(row[0]), str(row[1]), str(row[2]))
                for row in connection.execute(
                    "SELECT song_id, alias_title, alias_artist FROM song_aliases ORDER BY alias_id"
                )
            )
    except sqlite3.DatabaseError as exc:
        raise ValueError(f"invalid M4 master database: {path}") from exc
    return MasterIdentity(
        version=version,
        songs=songs,
        aliases=aliases,
        source_hash=metadata["source_hash"],
    )


def _normalized_pair(title: str, artist: str) -> tuple[str, str]:
    return (
        master_match.normalize_song_title(title),
        master_match.normalize_song_title(artist),
    )


def resolve_observation(
    master: MasterIdentity,
    observed_title: str,
    observed_artist: str,
    *,
    observation_status: str = "ok",
    feature_available: bool = True,
) -> Resolution:
    title_key, artist_key = _normalized_pair(observed_title, observed_artist)
    if observation_status != "ok":
        return Resolution("unresolved", None, f"observation_{observation_status}", "", ())
    if not title_key or not artist_key:
        return Resolution("unresolved", None, "missing_title_or_artist", "", ())

    canonical = [
        song
        for song in master.songs
        if _normalized_pair(song.title, song.artist) == (title_key, artist_key)
    ]
    canonical_ids = {song.song_id for song in canonical}
    if len(canonical_ids) == 1:
        song = canonical[0]
        if not feature_available:
            return Resolution(
                "unresolved", song, "feature_extraction_failed", "canonical_exact", (song.song_id,)
            )
        if not song.grand_prix_play_available:
            return Resolution(
                "needs_review",
                song,
                "song_not_grand_prix_available",
                "canonical_exact",
                (song.song_id,),
            )
        return Resolution(
            "auto_confirmed",
            song,
            "canonical_title_artist_exact",
            "canonical_exact",
            (song.song_id,),
        )
    if len(canonical_ids) > 1:
        return Resolution(
            "needs_review",
            None,
            "ambiguous_canonical_title_artist",
            "",
            tuple(sorted(canonical_ids)),
        )

    alias_song_ids = {
        song_id
        for song_id, alias_title, alias_artist in master.aliases
        if _normalized_pair(alias_title, alias_artist) == (title_key, artist_key)
    }
    songs_by_id = {song.song_id: song for song in master.songs}
    if len(alias_song_ids) == 1:
        song = songs_by_id[next(iter(alias_song_ids))]
        if not feature_available:
            return Resolution(
                "unresolved", song, "feature_extraction_failed", "unique_alias", (song.song_id,)
            )
        if not song.grand_prix_play_available:
            return Resolution(
                "needs_review",
                song,
                "song_not_grand_prix_available",
                "unique_alias",
                (song.song_id,),
            )
        return Resolution(
            "auto_confirmed",
            song,
            "unique_alias_title_artist_exact",
            "unique_alias",
            (song.song_id,),
        )
    if len(alias_song_ids) > 1:
        return Resolution(
            "needs_review", None, "ambiguous_alias_title_artist", "", tuple(sorted(alias_song_ids))
        )

    title_candidates = {
        song.song_id
        for song in master.songs
        if master_match.normalize_song_title(song.title) == title_key
    }
    title_candidates.update(
        song_id
        for song_id, alias_title, _ in master.aliases
        if master_match.normalize_song_title(alias_title) == title_key
    )
    if title_candidates:
        return Resolution(
            "needs_review", None, "title_match_artist_mismatch", "", tuple(sorted(title_candidates))
        )
    return Resolution("unresolved", None, "identity_not_found", "", ())


def _scaled_box(image: Image.Image) -> tuple[int, int, int, int]:
    x, y, width, height = SONG_SELECT_JACKET_ROI
    sx = image.width / BASE_SIZE[0]
    sy = image.height / BASE_SIZE[1]
    return (round(x * sx), round(y * sy), round((x + width) * sx), round((y + height) * sy))


def _extract_feature_from_bytes(
    image_bytes: bytes, image_kind: str
) -> master_match.JacketFeature:
    with Image.open(BytesIO(image_bytes)) as image:
        rgb = image.convert("RGB")
        if image_kind == "full_frame":
            rgb = rgb.crop(_scaled_box(rgb))
        elif image_kind != "jacket_crop":
            raise ValueError(f"unsupported image_kind: {image_kind}")
        return master_match.extract_jacket_feature(rgb)


def _extract_feature(path: Path, image_kind: str) -> master_match.JacketFeature:
    return _extract_feature_from_bytes(path.read_bytes(), image_kind)


def _feature_json(values: np.ndarray) -> str:
    return json.dumps([float(value) for value in values], separators=(",", ":"))


def _reference_id(
    source_hash: str,
    *,
    capture_id: str | None,
    song_id: str | None,
    observed_title: str,
    observed_artist: str,
) -> str:
    if capture_id is not None:
        identity = f"capture:{capture_id}"
    elif song_id is not None:
        identity = f"song:{song_id}"
    else:
        identity = f"observation:{observed_title}\0{observed_artist}"
    material = f"{FEATURE_EXTRACTOR_VERSION}:{source_hash}:{identity}"
    return hashlib.sha256(material.encode()).hexdigest()


def delete_reference(
    catalog_path: Path,
    *,
    reference_id: str,
    expected_revision: int,
    expected_status: str,
    expected_song_id: str | None = None,
) -> ReferenceDeletionResult:
    """Delete one registered jacket row and its catalog-owned audit children.

    Source images, observation artifacts, and checkpoints are deliberately not
    touched.  The catalog row, candidates, and review history are removed in
    one transaction after the current state preconditions are checked.
    """
    if not reference_id or reference_id != reference_id.strip():
        raise ValueError("reference_id must be non-empty")
    if expected_revision < 0 or expected_status not in REVIEW_STATUSES:
        raise ValueError("invalid expected reference state")
    if expected_song_id is not None and not expected_song_id.strip():
        raise ValueError("expected_song_id must be non-empty when provided")
    if catalog_schema_version(catalog_path) != CATALOG_SCHEMA_VERSION:
        raise ValueError("reference deletion requires the current catalog schema")

    with closing(_connect_read_write(catalog_path)) as connection:
        connection.row_factory = sqlite3.Row
        connection.execute("PRAGMA foreign_keys = ON")
        connection.execute("BEGIN IMMEDIATE")
        try:
            _validate_catalog(connection)
            row = connection.execute(
                "SELECT reference_id, song_id, review_status, review_revision "
                "FROM jacket_references WHERE reference_id = ?",
                (reference_id,),
            ).fetchone()
            if row is None:
                raise ValueError("reference does not exist")
            song_id = str(row["song_id"] or "")
            status = str(row["review_status"])
            revision = int(row["review_revision"])
            if not song_id:
                raise ValueError("reference is not a registered jacket")
            if (
                revision != expected_revision
                or status != expected_status
                or (
                    expected_song_id is not None
                    and song_id != expected_song_id
                )
            ):
                raise ValueError("stale reference state")

            connection.execute(
                "DELETE FROM reference_candidates WHERE reference_id = ?",
                (reference_id,),
            )
            connection.execute(
                "DELETE FROM reference_review_history WHERE reference_id = ?",
                (reference_id,),
            )
            connection.execute(
                "DELETE FROM jacket_references WHERE reference_id = ?",
                (reference_id,),
            )
            connection.commit()
            return ReferenceDeletionResult(
                reference_id=reference_id,
                deleted=True,
                song_id=song_id,
                review_status=status,
                revision=revision,
            )
        except Exception:
            connection.rollback()
            raise


def ingest_observation(
    catalog_path: Path,
    master_db: Path,
    *,
    source_image_path: Path,
    observation_id: str,
    observed_title: str = "",
    observed_artist: str = "",
    observation_status: str = "unresolved",
    expected_song_id: str = "",
    image_kind: str = "jacket_crop",
    expected_image_hash: str | None = None,
    now: str | None = None,
    expected_master_version: str | None = None,
    expected_master_source_hash: str | None = None,
    expected_feature_extractor_version: str | None = None,
    expected_catalog_identity: str | None = None,
    expected_catalog_schema_version: int | None = None,
    expected_catalog_created_at: str | None = None,
    jacket_feature_version: str | None = None,
    jacket_feature_hash: str | None = None,
    title_line_feature_version: str | None = None,
    title_line_hash: str | None = None,
    composite_identity_version: str | None = None,
    expected_composite_identity_hash: str | None = None,
) -> IngestResult:
    """Ingest one unresolved collector observation into the current catalog."""
    if not observation_id or observation_id != observation_id.strip():
        raise ValueError("observation id must be non-empty")
    if observed_title != "" or observed_artist != "":
        raise ValueError("observation ingest requires empty observed title and artist")
    if observation_status != "unresolved":
        raise ValueError("observation ingest requires observation_status=unresolved")
    if expected_song_id is None:
        raise ValueError("expected song id must not be null")
    if image_kind not in {"full_frame", "jacket_crop"}:
        raise ValueError(f"unsupported image_kind: {image_kind}")
    if expected_feature_extractor_version is not None and (
        expected_feature_extractor_version != FEATURE_EXTRACTOR_VERSION
    ):
        raise ValueError("feature extractor version drift detected during observation ingest")
    schema_version = catalog_schema_version(
        catalog_path,
        allow_unbound_master=True,
    )
    if schema_version != CATALOG_SCHEMA_VERSION:
        raise ValueError("observation ingest requires the current catalog schema")
    if expected_catalog_schema_version is not None and (
        expected_catalog_schema_version != schema_version
    ):
        raise ValueError("catalog schema drift detected during observation ingest")
    identity_values = (
        jacket_feature_version,
        jacket_feature_hash,
        title_line_feature_version,
        title_line_hash,
        composite_identity_version,
        expected_composite_identity_hash,
    )
    if any(value is None for value in identity_values):
        raise ValueError("current catalog observation ingest requires composite identity")
    assert all(value is not None for value in identity_values)
    if (
        composite_identity_version != COMPOSITE_IDENTITY_VERSION
        or composite_identity_hash(
            jacket_feature_version,
            jacket_feature_hash,
            title_line_feature_version,
            title_line_hash,
        )
        != expected_composite_identity_hash
    ):
        raise ValueError("observation composite identity is invalid")
    if not source_image_path.is_file():
        raise ValueError(f"source image does not exist: {source_image_path}")
    image_bytes = source_image_path.read_bytes()
    if not image_bytes:
        raise ValueError("observation artifact image is empty")
    source_hash = hashlib.sha256(image_bytes).hexdigest()
    if expected_image_hash is not None and source_hash != expected_image_hash:
        raise ValueError("observation artifact image hash does not match its checkpoint")
    try:
        feature = _extract_feature_from_bytes(image_bytes, image_kind)
    except (OSError, ValueError) as exc:
        raise ValueError("observation artifact image is invalid") from exc

    master = load_master_identity(master_db)
    if expected_master_version is not None and master.version != expected_master_version:
        raise ValueError("master version drift detected during observation ingest")
    if expected_master_source_hash is not None and (
        master.source_hash != expected_master_source_hash
    ):
        raise ValueError("master source hash drift detected during observation ingest")
    reference_id = _reference_id(
        source_hash,
        capture_id=observation_id,
        song_id=None,
        observed_title="",
        observed_artist="",
    )
    timestamp = now or utc_now()
    with closing(_connect_read_write(catalog_path)) as connection, connection:
        connection.execute("BEGIN IMMEDIATE")
        connection.row_factory = sqlite3.Row
        connection.execute("PRAGMA foreign_keys = ON")
        write_schema_version = _validate_catalog(
            connection,
            allow_unbound_master=True,
        )
        if write_schema_version != schema_version:
            raise ValueError("catalog schema drift detected during observation ingest")
        write_metadata = dict(connection.execute("SELECT key, value FROM catalog_metadata"))
        if expected_catalog_identity is not None and (
            write_metadata["catalog_identity"] != expected_catalog_identity
        ):
            raise ValueError("catalog identity drift detected during observation ingest")
        if expected_catalog_created_at is not None and (
            write_metadata["created_at"] != expected_catalog_created_at
        ):
            raise ValueError("catalog file identity drift detected during observation ingest")
        current_master = load_master_identity(master_db)
        if (
            current_master.version != master.version
            or current_master.source_hash != master.source_hash
        ):
            raise ValueError("master drift detected during observation ingest transaction")

        row = connection.execute(
            "SELECT * FROM jacket_references WHERE source_capture_id = ?",
            (observation_id,),
        ).fetchone()
        if row is not None:
            same_payload = (
                str(row["source_image_hash"]) == source_hash
                and str(row["master_version"]) == master.version
                and str(row["feature_extractor_version"]) == FEATURE_EXTRACTOR_VERSION
                and str(row["image_kind"]) == image_kind
                and str(row["observed_title"]) == ""
                and str(row["observed_artist"]) == ""
                and str(row["observation_status"]) == "unresolved"
                and str(row["expected_song_id"]) == expected_song_id
            )
            same_payload = same_payload and tuple(
                row[column]
                for column in (
                    "jacket_feature_version",
                    "jacket_feature_hash",
                    "title_line_feature_version",
                    "title_line_hash",
                    "composite_identity_version",
                    "composite_identity_hash",
                )
            ) == identity_values
            if not same_payload:
                raise ValueError(
                    "observation id was already used with different canonical payload"
                )
            candidate_count = connection.execute(
                "SELECT COUNT(*) FROM reference_candidates WHERE reference_id = ?",
                (str(row["reference_id"]),),
            ).fetchone()[0]
            history_count = connection.execute(
                "SELECT COUNT(*) FROM reference_review_history WHERE reference_id = ?",
                (str(row["reference_id"]),),
            ).fetchone()[0]
            if (
                str(row["review_status"]) != "unresolved"
                or row["song_id"] is not None
                or int(row["review_revision"]) != 0
                or row["manual_action_id"] is not None
                or str(row["manual_note"]) != ""
                or str(row["resolution_reason"]) != "observation_unresolved"
                or candidate_count != 0
                or history_count != 0
            ):
                raise ValueError(
                    "observation id collides with an existing reviewed catalog reference"
                )
            return IngestResult(
                str(row["reference_id"]),
                "existing",
                "unresolved",
                "observation_unresolved",
            )

        existing_identity = connection.execute(
            "SELECT reference_id, review_status FROM jacket_references "
            "WHERE composite_identity_version = ? AND composite_identity_hash = ?",
            (composite_identity_version, expected_composite_identity_hash),
        ).fetchone()
        if existing_identity is not None:
            return IngestResult(
                str(existing_identity["reference_id"]),
                "existing",
                str(existing_identity["review_status"]),
                "composite_identity_already_cataloged",
            )

        connection.execute(
            """
            INSERT INTO jacket_references (
              reference_id, source_capture_id, source_image_hash, master_version, song_id,
              canonical_title_snapshot, canonical_artist_snapshot, review_status,
              resolution_reason, resolution_basis, feature_extractor_version,
              image_kind, thumbnail_rgb_json, histogram_json, dhash_bits_json, dhash_hex,
              observed_title, observed_artist, observation_status, expected_song_id,
              created_at, updated_at, review_revision, manual_action_id, manual_note,
              jacket_feature_version, jacket_feature_hash, title_line_feature_version,
              title_line_hash, composite_identity_version, composite_identity_hash
            ) VALUES (?, ?, ?, ?, NULL, '', '', 'unresolved', 'observation_unresolved', '',
                      ?, ?, ?, ?, ?, ?, '', '', 'unresolved', ?, ?, ?, 0, NULL, '',
                      ?, ?, ?, ?, ?, ?)
            """,
            (
                reference_id,
                observation_id,
                source_hash,
                master.version,
                FEATURE_EXTRACTOR_VERSION,
                image_kind,
                _feature_json(feature.thumbnail),
                _feature_json(feature.histogram),
                _feature_json(feature.dhash_bits),
                feature.dhash_hex,
                expected_song_id,
                timestamp,
                timestamp,
                *identity_values,
            ),
        )
    return IngestResult(reference_id, "created", "unresolved", "observation_unresolved")


def _decode_vector(raw: str | None, *, length: int, field_name: str) -> np.ndarray:
    if raw is None:
        raise ValueError(f"catalog reference is missing {field_name}")
    try:
        values = json.loads(raw)
    except (json.JSONDecodeError, TypeError, UnicodeDecodeError) as exc:
        raise ValueError(f"catalog reference has invalid {field_name}") from exc
    if not isinstance(values, list) or len(values) != length:
        raise ValueError(f"catalog reference has invalid {field_name} length")
    if any(isinstance(value, bool) or not isinstance(value, (int, float)) for value in values):
        raise ValueError(f"catalog reference has invalid {field_name} values")
    try:
        vector = np.asarray(values, dtype=np.float32)
    except (TypeError, ValueError, OverflowError) as exc:
        raise ValueError(f"catalog reference has invalid {field_name} values") from exc
    if not np.isfinite(vector).all() or ((vector < 0) | (vector > 1)).any():
        raise ValueError(f"catalog reference has out-of-range {field_name} values")
    return vector


def _decode_persisted_feature(row: sqlite3.Row) -> master_match.JacketFeature:
    dhash_hex = str(row["dhash_hex"])
    try:
        if len(dhash_hex) != 16:
            raise ValueError
        int(dhash_hex, 16)
    except ValueError as exc:
        raise ValueError("catalog reference has invalid dhash_hex") from exc
    return master_match.JacketFeature(
        thumbnail=_decode_vector(
            row["thumbnail_rgb_json"], length=768, field_name="thumbnail_rgb"
        ),
        histogram=_decode_vector(row["histogram_json"], length=24, field_name="histogram"),
        dhash_bits=_decode_vector(
            row["dhash_bits_json"], length=64, field_name="dhash_bits"
        ),
        dhash_hex=dhash_hex,
    )


def decode_persisted_feature(row: sqlite3.Row) -> master_match.JacketFeature:
    """Decode one persisted current-catalog jacket feature for read-only matching."""
    return _decode_persisted_feature(row)


def validate_observation_session(
    catalog_path: Path,
    master_db: Path,
    *,
    expected_catalog_identity: str,
    expected_catalog_schema_version: int,
    expected_catalog_created_at: str,
    expected_master_version: str,
    expected_master_source_hash: str,
    expected_feature_extractor_version: str,
) -> dict[str, str | int]:
    with closing(_connect_read_only(catalog_path)) as connection:
        schema_version = _validate_catalog(
            connection,
            allow_unbound_master=True,
        )
        catalog_created_at = str(
            connection.execute(
                "SELECT value FROM catalog_metadata WHERE key = 'created_at'"
            ).fetchone()[0]
        )
    if expected_catalog_identity != CATALOG_IDENTITY:
        raise ValueError("catalog identity drift detected for observation session")
    if schema_version != expected_catalog_schema_version:
        raise ValueError("catalog schema drift detected for observation session")
    if catalog_created_at != expected_catalog_created_at:
        raise ValueError("catalog file identity drift detected for observation session")
    master = load_master_identity(master_db)
    if master.version != expected_master_version:
        raise ValueError("master version drift detected for observation session")
    if master.source_hash != expected_master_source_hash:
        raise ValueError("master source hash drift detected for observation session")
    if expected_feature_extractor_version != FEATURE_EXTRACTOR_VERSION:
        raise ValueError("feature extractor version drift detected for observation session")
    return {
        "catalog_identity": CATALOG_IDENTITY,
        "catalog_schema_version": schema_version,
        "catalog_created_at": catalog_created_at,
        "master_version": master.version,
        "master_source_hash": master.source_hash,
        "feature_extractor_version": FEATURE_EXTRACTOR_VERSION,
    }


def validate_observation_receipt(
    catalog_path: Path,
    *,
    observation_id: str,
    catalog_status: str,
    catalog_reference_id: str | None,
    jacket_crop_hash: str,
    expected_feature_extractor_version: str,
    expected_catalog_schema_version: int,
    expected_catalog_created_at: str,
    composite_identity_version: str | None = None,
    composite_identity_hash_value: str | None = None,
) -> dict[str, str | int]:
    with closing(_connect_read_only(catalog_path)) as connection:
        connection.row_factory = sqlite3.Row
        schema_version = _validate_catalog(
            connection,
            allow_unbound_master=True,
        )
        created_at = str(
            connection.execute(
                "SELECT value FROM catalog_metadata WHERE key = 'created_at'"
            ).fetchone()[0]
        )
        if (
            schema_version != expected_catalog_schema_version
            or created_at != expected_catalog_created_at
        ):
            raise ValueError("catalog receipt identity drift detected")
        if expected_feature_extractor_version != FEATURE_EXTRACTOR_VERSION:
            raise ValueError("catalog receipt extractor drift detected")
        if catalog_status == "pending":
            if catalog_reference_id is not None:
                raise ValueError("pending catalog receipt must not have a reference id")
        elif catalog_status == "deferred":
            raise ValueError("deferred catalog receipt is incompatible")
        elif catalog_status == "ingested":
            if schema_version != CATALOG_SCHEMA_VERSION or not catalog_reference_id:
                raise ValueError("ingested catalog receipt is incompatible")
            row = connection.execute(
                "SELECT * FROM jacket_references WHERE reference_id = ?",
                (catalog_reference_id,),
            ).fetchone()
            if row is None or str(row["feature_extractor_version"]) != (
                expected_feature_extractor_version
            ):
                raise ValueError("ingested catalog receipt does not match its observation")
            if (
                composite_identity_version != COMPOSITE_IDENTITY_VERSION
                or not _is_sha256(composite_identity_hash_value)
                or row["composite_identity_version"] != composite_identity_version
                or row["composite_identity_hash"] != composite_identity_hash_value
            ):
                raise ValueError("ingested catalog receipt composite identity mismatch")
        else:
            raise ValueError("unsupported catalog receipt status")
    return {
        "catalog_status": catalog_status,
        "catalog_schema_version": schema_version,
        "catalog_created_at": created_at,
    }


def _reference_state(
    row: sqlite3.Row,
    master: MasterIdentity,
    *,
    keep_confirmed_status: bool = False,
) -> tuple[str, str]:
    song_id = str(row["song_id"] or "")
    if not song_id:
        return str(row["review_status"]), str(row["resolution_reason"])
    songs_by_id = {song.song_id: song for song in master.songs}
    song = songs_by_id.get(song_id)
    if song is None:
        return "orphaned", "master_song_missing"
    if not song.grand_prix_play_available:
        return "orphaned", "song_not_grand_prix_available"
    review_status = str(row["review_status"])
    if keep_confirmed_status and review_status in {"auto_confirmed", "manual_confirmed"}:
        # A confirmed catalog row remains collected when a later master or
        # extractor update makes its capture stale.  The stored confirmation
        # is still the catalog state. Matching continues to use the strict
        # current-identity path below when this flag is not enabled.
        return review_status, str(row["resolution_reason"])
    if str(row["feature_extractor_version"]) != FEATURE_EXTRACTOR_VERSION:
        return "needs_review", "feature_extractor_version_changed"
    if review_status != "auto_confirmed":
        return review_status, str(row["resolution_reason"])
    if (song.title, song.artist) != (
        str(row["canonical_title_snapshot"]),
        str(row["canonical_artist_snapshot"]),
    ):
        return "needs_review", "master_identity_changed"
    if str(row["master_version"]) != master.version:
        return "needs_review", "master_version_changed"
    return review_status, str(row["resolution_reason"])


def _is_current_master_compatible_reference(
    row: sqlite3.Row,
    master: MasterIdentity,
) -> bool:
    """Return whether a persisted confirmed jacket feature is reusable.

    ``master_version`` records the identity used when a reference was
    collected; it is historical provenance, not a deletion marker.  A later
    master can therefore reuse an older reference when the song still exists
    as a GP song and its canonical title/artist are unchanged.  The runtime
    loader deliberately does not rewrite the catalog row.
    """
    review_status = str(row["review_status"])
    if review_status not in {"auto_confirmed", "manual_confirmed"}:
        return False
    if str(row["feature_extractor_version"]) != FEATURE_EXTRACTOR_VERSION:
        return False
    song_id = str(row["song_id"] or "")
    song = next((candidate for candidate in master.songs if candidate.song_id == song_id), None)
    if song is None or not song.grand_prix_play_available:
        return False
    return (song.title, song.artist) == (
        str(row["canonical_title_snapshot"]),
        str(row["canonical_artist_snapshot"]),
    )


def load_m5_feature_entries(
    catalog_path: Path,
    master_db: Path,
) -> list[master_match.JacketFeatureMasterEntry]:
    validate_catalog(catalog_path)
    master = load_master_identity(master_db)
    songs_by_id = {song.song_id: song for song in master.songs}
    entries: list[master_match.JacketFeatureMasterEntry] = []
    with closing(_connect_read_only(catalog_path)) as connection:
        connection.row_factory = sqlite3.Row
        _validate_catalog(connection)
        for row in connection.execute(
            """
            SELECT *
            FROM jacket_references
            WHERE feature_extractor_version = ?
            ORDER BY reference_id
            """,
            (FEATURE_EXTRACTOR_VERSION,),
        ):
            if not _is_current_master_compatible_reference(row, master):
                continue
            song = songs_by_id[str(row["song_id"])]
            try:
                feature = _decode_persisted_feature(row)
            except ValueError:
                if str(row["review_status"]) == "manual_confirmed":
                    continue
                raise
            entries.append(
                master_match.JacketFeatureMasterEntry(
                    organized_file=f"catalog:{row['reference_id']}",
                    source_song_title=str(row["observed_title"]),
                    song_id=song.song_id,
                    title=song.title,
                    artist=song.artist,
                    feature=feature,
                )
            )
    return entries


def store_m7_result_text_feature_rows(
    catalog_path: Path,
    master_db: Path,
    rows: Iterable[dict[str, Any]],
    *,
    allow_unbound_master: bool = False,
    expected_master_identity: tuple[str, str] | None = None,
) -> dict[str, Any]:
    """Persist accepted M7 result title/artist image features in the M5b catalog."""
    validate_catalog(catalog_path, allow_unbound_master=allow_unbound_master)
    master = load_master_identity(master_db)
    row_list = list(rows)
    songs_by_id = {song.song_id: song for song in master.songs}
    accepted_row_count = 0
    inserted_feature_count = 0
    duplicate_feature_count = 0
    title_feature_count = 0
    artist_feature_count = 0
    timestamp = utc_now()
    with closing(_connect_read_write(catalog_path)) as connection:
        connection.row_factory = sqlite3.Row
        connection.execute("PRAGMA foreign_keys = ON")
        connection.execute("BEGIN IMMEDIATE")
        try:
            _validate_catalog(connection, allow_unbound_master=allow_unbound_master)
            current_master = load_master_identity(master_db)
            identity = (current_master.version, current_master.source_hash)
            if (
                identity != (master.version, master.source_hash)
                or (expected_master_identity is not None and identity != expected_master_identity)
            ):
                raise ValueError("master drift detected during result text feature catalog write")
            if expected_master_identity is not None:
                songs_by_id = {song.song_id: song for song in current_master.songs}
            for row in row_list:
                if row.get("feature_status") != "accepted":
                    continue
                accepted_row_count += 1
                song_id = str(row.get("song_id", ""))
                song = songs_by_id.get(song_id)
                if song is None or (
                    expected_master_identity is not None and not song.grand_prix_play_available
                ):
                    raise ValueError("accepted result text feature row has unknown song_id")
                if (str(row.get("title", "")), str(row.get("artist", ""))) != (
                    song.title,
                    song.artist,
                ):
                    raise ValueError(
                        "accepted result text feature row has canonical snapshot drift"
                    )
                source_label = str(row.get("organized_file", ""))
                if not source_label:
                    raise ValueError("accepted result text feature row has empty source label")
                for field_name in ("title", "artist"):
                    record = row.get(f"{field_name}_feature")
                    if not isinstance(record, dict):
                        raise ValueError(
                            f"accepted result text feature row has missing {field_name} feature"
                        )
                    master_match.result_text_feature_from_record(record)
                    feature_version = str(record["feature_version"])
                    roi_version = str(record["roi_version"])
                    feature_hash = str(record["feature_hash"])
                    feature_id = _result_text_feature_id(
                        master_version=master.version,
                        song_id=song_id,
                        field_name=field_name,
                        feature_version=feature_version,
                        roi_version=roi_version,
                        feature_hash=feature_hash,
                    )
                    cursor = connection.execute(
                        """
                        INSERT OR IGNORE INTO result_text_features (
                          feature_id, song_id, field_name, feature_version, roi_version,
                          feature_hash, payload_json, source_label, master_version,
                          canonical_title_snapshot, canonical_artist_snapshot, created_at
                        ) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
                        """,
                        (
                            feature_id,
                            song_id,
                            field_name,
                            feature_version,
                            roi_version,
                            feature_hash,
                            json.dumps(
                                record["payload"],
                                ensure_ascii=False,
                                sort_keys=True,
                                separators=(",", ":"),
                            ),
                            source_label,
                            master.version,
                            song.title,
                            song.artist,
                            timestamp,
                        ),
                    )
                    if cursor.rowcount == 1:
                        inserted_feature_count += 1
                    else:
                        if expected_master_identity is not None:
                            existing = connection.execute(
                                """
                                SELECT song_id, field_name, feature_version, feature_hash,
                                       roi_version, canonical_title_snapshot,
                                       canonical_artist_snapshot, payload_json
                                FROM result_text_features
                                WHERE feature_id = ? OR (
                                  song_id = ? AND field_name = ?
                                  AND feature_version = ? AND feature_hash = ?
                                )
                                """,
                                (feature_id, song_id, field_name, feature_version, feature_hash),
                            ).fetchall()
                            expected = (
                                song_id, field_name, feature_version, feature_hash, roi_version,
                                song.title, song.artist,
                            )
                            if not existing or any(
                                tuple(item)[:-1] != expected
                                or json.loads(item["payload_json"]) != record["payload"]
                                for item in existing
                            ):
                                raise ValueError(
                                    "result text feature collision: payload or identity differs"
                                )
                        duplicate_feature_count += 1
                    if field_name == "title":
                        title_feature_count += 1
                    else:
                        artist_feature_count += 1
            stored_feature_count = int(
                connection.execute(
                    "SELECT COUNT(*) FROM result_text_features WHERE master_version = ?",
                    (master.version,),
                ).fetchone()[0]
            )
            if (
                expected_master_identity is not None
                and load_master_identity(master_db) != current_master
            ):
                raise ValueError("master drift detected during result text feature catalog write")
            connection.commit()
        except Exception:
            connection.rollback()
            raise
    return {
        "catalog": str(catalog_path),
        "catalog_schema_version": CATALOG_SCHEMA_VERSION,
        "master_version": master.version,
        "input_row_count": len(row_list),
        "accepted_row_count": accepted_row_count,
        "inserted_feature_count": inserted_feature_count,
        "duplicate_feature_count": duplicate_feature_count,
        "stored_feature_count": stored_feature_count,
        "title_feature_count": title_feature_count,
        "artist_feature_count": artist_feature_count,
    }


def load_m7_result_text_feature_entries(
    catalog_path: Path,
    master_db: Path,
    *,
    field_name: str,
    allow_unbound_master: bool = False,
) -> list[master_match.TitleFeatureMasterEntry]:
    """Load current-master-compatible M7 result title or artist features.

    Result-text rows retain the master version that produced them.  Older
    rows remain reusable when their song ID and canonical title/artist still
    match the current master; only rows with identity drift are excluded (or
    current-version corruption is rejected).  This keeps a master refresh
    from silently making previously collected title/artist evidence
    unavailable.
    """
    if field_name not in {"title", "artist"}:
        raise ValueError("result text feature field_name must be title or artist")
    validate_catalog(catalog_path, allow_unbound_master=allow_unbound_master)
    master = load_master_identity(master_db)
    songs_by_id = {song.song_id: song for song in master.songs}
    entries: list[master_match.TitleFeatureMasterEntry] = []
    with closing(_connect_read_only(catalog_path)) as connection:
        connection.row_factory = sqlite3.Row
        _validate_catalog(connection, allow_unbound_master=allow_unbound_master)
        rows = connection.execute(
            """
            SELECT feature_id, song_id, feature_version, roi_version, feature_hash,
                   payload_json, source_label, canonical_title_snapshot,
                   canonical_artist_snapshot, master_version
            FROM result_text_features
            WHERE field_name = ?
            ORDER BY song_id, master_version, source_label, feature_hash
            """,
            (field_name,),
        ).fetchall()
    for row in rows:
        song_id = str(row["song_id"])
        song = songs_by_id.get(song_id)
        canonical_title = str(row["canonical_title_snapshot"])
        canonical_artist = str(row["canonical_artist_snapshot"])
        row_master_version = str(row["master_version"])
        if (
            song is None
            or (allow_unbound_master and not song.grand_prix_play_available)
            or (song.title, song.artist) != (canonical_title, canonical_artist)
        ):
            if row_master_version != master.version:
                continue
            raise ValueError("result text feature canonical snapshot drift detected")
        try:
            payload = json.loads(str(row["payload_json"]))
        except json.JSONDecodeError as exc:
            raise ValueError("result text feature payload JSON is invalid") from exc
        record = {
            "feature_version": str(row["feature_version"]),
            "roi_version": str(row["roi_version"]),
            "feature_hash": str(row["feature_hash"]),
            "payload": payload,
        }
        feature_id = _result_text_feature_id(
            master_version=row_master_version,
            song_id=song_id,
            field_name=field_name,
            feature_version=str(row["feature_version"]),
            roi_version=str(row["roi_version"]),
            feature_hash=str(row["feature_hash"]),
        )
        if feature_id != str(row["feature_id"]):
            raise ValueError("result text feature id mismatch")
        entries.append(
            master_match.TitleFeatureMasterEntry(
                organized_file=str(row["source_label"]),
                source_song_title=canonical_title,
                song_id=song_id,
                title=song.title,
                artist=song.artist,
                feature=master_match.result_text_feature_from_record(record),
            )
        )
    return entries


def build_coverage(
    catalog_path: Path, master_db: Path
) -> tuple[list[dict[str, str]], dict[str, Any]]:
    schema_version = catalog_schema_version(catalog_path, allow_unbound_master=True)
    master = load_master_identity(master_db)
    gp_songs = [song for song in master.songs if song.grand_prix_play_available]
    gp_song_ids = {song.song_id for song in gp_songs}
    references_by_song: dict[str, list[tuple[str, str]]] = {}
    orphan_reasons: Counter[str] = Counter()
    failure_reasons: Counter[str] = Counter()
    current_state_reasons: Counter[str] = Counter()
    auto_confirmed = 0
    current_auto_confirmed = 0
    audited_auto_confirmed = 0
    known_false = 0
    unresolved_observations = 0
    total_observations = 0
    with closing(_connect_read_only(catalog_path)) as connection:
        connection.row_factory = sqlite3.Row
        rows = list(connection.execute("SELECT * FROM jacket_references ORDER BY reference_id"))
        candidate_song_ids_by_reference: dict[str, set[str]] = {}
        for candidate in connection.execute(
            "SELECT reference_id, song_id FROM reference_candidates"
        ):
            candidate_song_ids_by_reference.setdefault(
                str(candidate["reference_id"]), set()
            ).add(str(candidate["song_id"]))
        total_observations = len(rows)
        for row in rows:
            state, reason = _reference_state(
                row,
                master,
                keep_confirmed_status=True,
            )
            original_status = str(row["review_status"])
            song_id = str(row["song_id"] or "")
            if original_status == "auto_confirmed":
                auto_confirmed += 1
                expected = str(row["expected_song_id"])
                if expected:
                    audited_auto_confirmed += 1
                    if expected != song_id:
                        known_false += 1
            else:
                failure_reasons[str(row["resolution_reason"])] += 1
            if state == "orphaned":
                orphan_reasons[reason] += 1
                continue
            if song_id:
                references_by_song.setdefault(song_id, []).append((state, reason))
            else:
                candidate_song_ids = candidate_song_ids_by_reference.get(
                    str(row["reference_id"]), set()
                ) & gp_song_ids
                if candidate_song_ids:
                    for candidate_song_id in candidate_song_ids:
                        references_by_song.setdefault(candidate_song_id, []).append(
                            (state, reason)
                        )
                else:
                    unresolved_observations += 1
            if state == "auto_confirmed":
                current_auto_confirmed += 1
            else:
                current_state_reasons[reason] += 1

    coverage_rows: list[dict[str, str]] = []
    status_counts: Counter[str] = Counter()
    for song in gp_songs:
        states = references_by_song.get(song.song_id, [])
        if any(state in {"auto_confirmed", "manual_confirmed"} for state, _ in states):
            status, reason = "referenced", ""
        elif any(state == "needs_review" for state, _ in states):
            status = "needs_review"
            reason = next(reason for state, reason in states if state == "needs_review")
        elif any(state == "unresolved" for state, _ in states):
            status = "unresolved"
            reason = next(reason for state, reason in states if state == "unresolved")
        else:
            status, reason = "uncollected", ""
        status_counts[status] += 1
        coverage_rows.append(
            {
                "song_id": song.song_id,
                "title": song.title,
                "artist": song.artist,
                "master_version": master.version,
                "coverage_status": status,
                "reference_count": str(len(states)),
                "reason": reason,
            }
        )
    ingest_auto_rate = 0.0 if total_observations == 0 else auto_confirmed / total_observations
    current_auto_rate = (
        0.0 if total_observations == 0 else current_auto_confirmed / total_observations
    )
    improvement_by_reason = {
        "feature_extraction_failed": "recapture or verify the jacket crop/image format",
        "missing_title_or_artist": "add the missing title/artist observation",
        "identity_not_found": "review the observation and current master identity",
        "title_match_artist_mismatch": "review artist text without relaxing exact identity",
        "ambiguous_canonical_title_artist": "manually review the duplicate canonical identity",
        "ambiguous_alias_title_artist": "manually review the ambiguous alias evidence",
        "master_version_changed": "review the reference against the current master version",
        "master_identity_changed": "review the changed canonical identity",
        "song_not_grand_prix_available": "keep as orphan unless GP availability is restored",
        "master_song_missing": "keep as orphan and inspect the master update",
        "feature_extractor_version_changed": (
            "re-extract the reference with the current feature extractor"
        ),
        "persisted_feature_invalid": (
            "recapture or re-extract the manually confirmed reference"
        ),
    }
    improvement_reasons = sorted(
        set(failure_reasons) | set(current_state_reasons) | set(orphan_reasons)
    )
    if audited_auto_confirmed == 0:
        audit_status = "no_expected_values"
    elif audited_auto_confirmed < auto_confirmed:
        audit_status = "partially_evaluated"
    else:
        audit_status = "evaluated"
    summary: dict[str, Any] = {
        "catalog_identity": CATALOG_IDENTITY,
        "schema_version": schema_version,
        "master_version": master.version,
        "grand_prix_song_count": len(gp_songs),
        "coverage_status_counts": dict(sorted(status_counts.items())),
        "orphaned_reference_count": sum(orphan_reasons.values()),
        "orphan_reason_counts": dict(sorted(orphan_reasons.items())),
        "captured_observation_count": total_observations,
        "auto_confirmed_observation_count": current_auto_confirmed,
        "auto_confirm_rate": current_auto_rate,
        "auto_confirm_target_met": current_auto_rate >= 0.90,
        "auto_confirm_stretch_target_met": current_auto_rate >= 0.95,
        "ingest_auto_confirmed_observation_count": auto_confirmed,
        "ingest_auto_confirm_rate": ingest_auto_rate,
        "non_auto_confirm_reason_counts": dict(sorted(failure_reasons.items())),
        "current_reference_state_reason_counts": dict(sorted(current_state_reasons.items())),
        "improvement_candidates": [
            {
                "reason": reason,
                "suggestion": improvement_by_reason.get(
                    reason, "review the observation and resolution evidence"
                ),
            }
            for reason in improvement_reasons
        ],
        "unassigned_unresolved_observation_count": unresolved_observations,
        "audited_auto_confirm_count": audited_auto_confirmed,
        "unaudited_auto_confirm_count": auto_confirmed - audited_auto_confirmed,
        "known_false_auto_confirm_count": known_false,
        "known_false_auto_confirm_audit_status": audit_status,
        "known_false_auto_confirm_audit_passed": audit_status == "evaluated" and known_false == 0,
        "notes": [
            "All GP-available songs are counted once in the four coverage statuses.",
            "Unassigned unresolved observations cannot be attributed to a song "
            "and are reported separately.",
            "Expected song IDs are audit-only and never participate in identity resolution.",
        ],
    }
    return coverage_rows, summary


def write_coverage_outputs(
    output_dir: Path, rows: list[dict[str, str]], summary: dict[str, Any]
) -> None:
    ensure_data_path(output_dir, argument_name="--coverage-output", directory=True)
    output_dir.mkdir(parents=True, exist_ok=True)
    with (output_dir / "jacket_catalog_song_coverage.csv").open(
        "w", encoding="utf-8", newline=""
    ) as file:
        writer = csv.DictWriter(file, fieldnames=COVERAGE_FIELDNAMES)
        writer.writeheader()
        writer.writerows(rows)
    (output_dir / "jacket_catalog_coverage_summary.json").write_text(
        json.dumps(summary, ensure_ascii=False, indent=2) + "\n",
        encoding="utf-8",
        newline="\n",
    )
    lines = [
        "# Jacket catalog coverage",
        "",
        f"- master version: `{summary['master_version']}`",
        f"- GP songs: `{summary['grand_prix_song_count']}`",
        f"- coverage: `{json.dumps(summary['coverage_status_counts'], sort_keys=True)}`",
        f"- orphaned references: `{summary['orphaned_reference_count']}`",
        f"- captured observations: `{summary['captured_observation_count']}`",
        f"- current auto-confirm rate: `{summary['auto_confirm_rate']:.2%}`",
        f"- ingest-time auto-confirm rate: `{summary['ingest_auto_confirm_rate']:.2%}`",
        f"- known false auto-confirms: `{summary['known_false_auto_confirm_count']}`",
        f"- known false audit: `{summary['known_false_auto_confirm_audit_status']}`",
        "",
        "## Non-auto-confirm reasons",
        "",
    ]
    for reason, count in summary["non_auto_confirm_reason_counts"].items():
        lines.append(f"- `{reason}`: `{count}`")
    if not summary["non_auto_confirm_reason_counts"]:
        lines.append("- none")
    lines.extend(["", "## Improvement candidates", ""])
    for candidate in summary["improvement_candidates"]:
        lines.append(f"- `{candidate['reason']}`: {candidate['suggestion']}")
    if not summary["improvement_candidates"]:
        lines.append("- none")
    lines.extend(
        [
            "",
            "Unassigned unresolved observations are reported separately because they "
            "cannot be safely attributed to a GP song.",
            "Expected song IDs are used only by the known-false audit.",
            "",
        ]
    )
    (output_dir / "jacket_catalog_coverage.md").write_text(
        "\n".join(lines), encoding="utf-8", newline="\n"
    )


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description="Inspect the current local jacket catalog.")
    subparsers = parser.add_subparsers(dest="command", required=True)
    create = subparsers.add_parser("create", help="Create a new current jacket catalog.")
    create.add_argument("--catalog", type=Path, required=True)
    create.add_argument("--master-db", type=Path, required=True)
    migrate = subparsers.add_parser(
        "migrate-v1",
        help="Copy a legacy v1 catalog into the current v1 schema without changing the source.",
    )
    migrate.add_argument("--source-catalog", type=Path, required=True)
    migrate.add_argument("--output-catalog", type=Path, required=True)
    migrate.add_argument("--master-db", type=Path, required=True)
    bind_master = subparsers.add_parser(
        "bind-master",
        help="Copy a pre-release catalog and bind it to one validated master DB.",
    )
    bind_master.add_argument("--source-catalog", type=Path, required=True)
    bind_master.add_argument("--output-catalog", type=Path, required=True)
    bind_master.add_argument("--master-db", type=Path, required=True)
    bind_release_catalog = subparsers.add_parser(
        "bind-release-catalog",
        help="Bind a catalog into one versioned Release build directory.",
    )
    bind_release_catalog.add_argument("--source-catalog", type=Path, required=True)
    bind_release_catalog.add_argument("--output-catalog", type=Path, required=True)
    bind_release_catalog.add_argument("--master-db", type=Path, required=True)
    validate_bind_inputs = subparsers.add_parser(
        "validate-bind-inputs",
        help="Read-only validate a catalog source and target master before binding.",
    )
    validate_bind_inputs.add_argument("--source-catalog", type=Path, required=True)
    validate_bind_inputs.add_argument("--master-db", type=Path, required=True)
    import_features = subparsers.add_parser(
        "import-result-text-features",
        help="Import M7 result-text features into a collector source catalog.",
    )
    import_features.add_argument("--source-catalog", type=Path, required=True)
    import_features.add_argument("--target-catalog", type=Path, required=True)
    sync_empty_artists = subparsers.add_parser(
        "sync-empty-master-artists",
        help="Synchronize confirmed reference snapshots when the master artist is empty.",
    )
    sync_empty_artists.add_argument("--catalog", type=Path, required=True)
    sync_empty_artists.add_argument("--master-db", type=Path, required=True)
    release_pair = subparsers.add_parser(
        "release-pair",
        help="Read-only validate catalog/master metadata for release packaging.",
    )
    release_pair.add_argument("--catalog", type=Path, required=True)
    release_pair.add_argument("--master-db", type=Path, required=True)
    coverage = subparsers.add_parser("coverage", help="Generate read-only master coverage.")
    coverage.add_argument("--catalog", type=Path, required=True)
    coverage.add_argument("--master-db", type=Path, required=True)
    coverage.add_argument("--output", type=Path, required=True)
    review = subparsers.add_parser("review", help="Apply one explicit manual review action.")
    review.add_argument("--catalog", type=Path, required=True)
    review.add_argument("--master-db", type=Path, required=True)
    review.add_argument("--action-id", required=True)
    review.add_argument("--reference-id", required=True)
    review.add_argument("--action", choices=REVIEW_ACTIONS, required=True)
    review.add_argument("--expected-revision", type=int, required=True)
    review.add_argument("--expected-status", choices=REVIEW_STATUSES, required=True)
    review.add_argument("--expected-song-id", default="")
    review.add_argument("--song-id", default="")
    review.add_argument("--reason", default="")
    review.add_argument("--note", default="")
    review_batch = subparsers.add_parser(
        "review-batch", help="Apply explicit manual review changes in one transaction."
    )
    review_batch.add_argument("--catalog", type=Path, required=True)
    review_batch.add_argument("--master-db", type=Path, required=True)
    review_batch.add_argument("--request-file", type=Path, required=True)
    delete_reference_parser = subparsers.add_parser(
        "delete-reference",
        help="Delete one registered jacket reference after state checks.",
    )
    delete_reference_parser.add_argument("--catalog", type=Path, required=True)
    delete_reference_parser.add_argument("--reference-id", required=True)
    delete_reference_parser.add_argument("--expected-revision", type=int, required=True)
    delete_reference_parser.add_argument(
        "--expected-status", choices=REVIEW_STATUSES, required=True
    )
    delete_reference_parser.add_argument("--expected-song-id")
    ingest = subparsers.add_parser(
        "ingest", help="Ingest one unresolved observation into the current catalog."
    )
    ingest.add_argument("--catalog", type=Path, required=True)
    ingest.add_argument("--master-db", type=Path, required=True)
    ingest.add_argument("--source-image", type=Path, required=True)
    ingest.add_argument("--observation-id", required=True)
    ingest.add_argument("--observed-title", default="")
    ingest.add_argument("--observed-artist", default="")
    ingest.add_argument("--observation-status", default="unresolved")
    ingest.add_argument("--expected-song-id", default="")
    ingest.add_argument(
        "--image-kind", choices=("full_frame", "jacket_crop"), default="jacket_crop"
    )
    ingest.add_argument("--expected-image-hash", required=True)
    ingest.add_argument("--expected-master-version", required=True)
    ingest.add_argument("--expected-master-source-hash", required=True)
    ingest.add_argument("--expected-feature-extractor-version", required=True)
    ingest.add_argument("--expected-catalog-identity", required=True)
    ingest.add_argument("--expected-catalog-schema-version", type=int, required=True)
    ingest.add_argument("--expected-catalog-created-at", required=True)
    ingest.add_argument("--jacket-feature-version", required=True)
    ingest.add_argument("--jacket-feature-hash", required=True)
    ingest.add_argument("--title-line-feature-version", required=True)
    ingest.add_argument("--title-line-hash", required=True)
    ingest.add_argument("--composite-identity-version", required=True)
    ingest.add_argument("--composite-identity-hash", required=True)
    validate_session = subparsers.add_parser(
        "validate-session", help="Strictly validate a developer observation session identity."
    )
    validate_session.add_argument("--catalog", type=Path, required=True)
    validate_session.add_argument("--master-db", type=Path, required=True)
    validate_session.add_argument("--expected-catalog-identity", required=True)
    validate_session.add_argument("--expected-catalog-schema-version", type=int, required=True)
    validate_session.add_argument("--expected-catalog-created-at", required=True)
    validate_session.add_argument("--expected-master-version", required=True)
    validate_session.add_argument("--expected-master-source-hash", required=True)
    validate_session.add_argument("--expected-feature-extractor-version", required=True)
    validate_receipt = subparsers.add_parser(
        "validate-receipt", help="Validate one persisted observation catalog receipt."
    )
    validate_receipt.add_argument("--catalog", type=Path, required=True)
    validate_receipt.add_argument("--observation-id", required=True)
    validate_receipt.add_argument(
        "--catalog-status", choices=("pending", "ingested", "deferred"), required=True
    )
    validate_receipt.add_argument("--catalog-reference-id")
    validate_receipt.add_argument("--jacket-crop-hash", required=True)
    validate_receipt.add_argument("--expected-feature-extractor-version", required=True)
    validate_receipt.add_argument("--expected-catalog-schema-version", type=int, required=True)
    validate_receipt.add_argument("--expected-catalog-created-at", required=True)
    validate_receipt.add_argument("--composite-identity-version")
    validate_receipt.add_argument("--composite-identity-hash")
    identity_set = subparsers.add_parser(
        "identity-set", help="Read the current composite identity set for save preflight."
    )
    identity_set.add_argument("--catalog", type=Path, required=True)
    identity_set.add_argument("--expected-catalog-identity", required=True)
    identity_set.add_argument("--expected-catalog-schema-version", type=int, required=True)
    identity_set.add_argument("--expected-catalog-created-at", required=True)
    return parser


def main(argv: list[str] | None = None) -> int:
    args = build_parser().parse_args(argv)
    if args.command == "create":
        create_catalog(args.catalog, args.master_db)
        master = load_master_identity(args.master_db)
        print(
            json.dumps(
                {
                    "status": "created",
                    "catalog": str(args.catalog.resolve()),
                    "schema_version": CATALOG_SCHEMA_VERSION,
                    "master_version": master.version,
                },
                ensure_ascii=False,
                separators=(",", ":"),
            )
        )
        return 0
    if args.command == "migrate-v1":
        result = migrate_catalog_v1(
            args.source_catalog, args.output_catalog, args.master_db
        )
        print(json.dumps(result, ensure_ascii=False, separators=(",", ":")))
        return 0
    if args.command == "bind-master":
        result = bind_catalog_to_master(
            args.source_catalog, args.output_catalog, args.master_db
        )
        print(json.dumps(result, ensure_ascii=False, separators=(",", ":")))
        return 0
    if args.command == "bind-release-catalog":
        result = bind_catalog_to_master(
            args.source_catalog,
            args.output_catalog,
            args.master_db,
            release_output=True,
        )
        print(json.dumps(result, ensure_ascii=False, separators=(",", ":")))
        return 0
    if args.command == "validate-bind-inputs":
        result = validate_catalog_bind_inputs(args.source_catalog, args.master_db)
        print(json.dumps(result, ensure_ascii=False, separators=(",", ":")))
        return 0
    if args.command == "import-result-text-features":
        result = import_result_text_features(args.source_catalog, args.target_catalog)
        print(json.dumps(result, ensure_ascii=False, separators=(",", ":")))
        return 0
    if args.command == "sync-empty-master-artists":
        result = sync_empty_master_artist_snapshots(args.catalog, args.master_db)
        print(json.dumps(result, ensure_ascii=False, separators=(",", ":")))
        return 0
    if args.command == "release-pair":
        result = validate_release_reference_pair(args.catalog, args.master_db)
        print(json.dumps(result, ensure_ascii=False, separators=(",", ":")))
        return 0
    if args.command == "review":
        ensure_catalog_path(args.catalog, argument_name="--catalog")
        receipt = apply_review_mutation(
            args.catalog,
            args.master_db,
            ReviewMutationRequest(
                action_id=args.action_id,
                reference_id=args.reference_id,
                action=args.action,
                expected_revision=args.expected_revision,
                expected_status=args.expected_status,
                expected_song_id=args.expected_song_id or None,
                song_id=args.song_id or None,
                reason=args.reason,
                note=args.note,
            ),
            allow_unbound_master=True,
        )
        print(json.dumps(receipt.__dict__, ensure_ascii=False, separators=(",", ":")))
        return 0
    if args.command == "review-batch":
        ensure_catalog_path(args.catalog, argument_name="--catalog")
        try:
            document = json.loads(args.request_file.read_text(encoding="utf-8"))
        except (OSError, UnicodeError, json.JSONDecodeError) as exc:
            raise ValueError("review batch request file is invalid") from exc
        if not isinstance(document, dict) or set(document) != {"requests"}:
            raise ValueError("review batch request file must contain only requests")
        raw_requests = document["requests"]
        if not isinstance(raw_requests, list):
            raise ValueError("review batch requests must be an array")
        requests: list[ReviewMutationRequest] = []
        request_keys = {
            "action_id",
            "reference_id",
            "action",
            "expected_revision",
            "expected_status",
            "expected_song_id",
            "expected_note",
            "song_id",
            "reason",
            "note",
        }
        for index, value in enumerate(raw_requests):
            if not isinstance(value, dict) or set(value) != request_keys:
                raise ValueError(f"review batch request {index} has invalid fields")
            if not all(isinstance(value[key], str) for key in (
                "action_id",
                "reference_id",
                "action",
                "expected_status",
                "reason",
                "note",
            )):
                raise ValueError(f"review batch request {index} has invalid text fields")
            if not isinstance(value["expected_revision"], int) or isinstance(
                value["expected_revision"], bool
            ):
                raise ValueError(f"review batch request {index} has invalid revision")
            if any(
                value[key] is not None and not isinstance(value[key], str)
                for key in ("expected_song_id", "expected_note", "song_id")
            ):
                raise ValueError(f"review batch request {index} has invalid nullable fields")
            requests.append(
                ReviewMutationRequest(
                    action_id=value["action_id"],
                    reference_id=value["reference_id"],
                    action=value["action"],
                    expected_revision=value["expected_revision"],
                    expected_status=value["expected_status"],
                    expected_song_id=value["expected_song_id"],
                    song_id=value["song_id"],
                    reason=value["reason"],
                    note=value["note"],
                    expected_note=value["expected_note"],
                )
            )
        receipt = apply_review_mutation_batch(
            args.catalog,
            args.master_db,
            requests,
            allow_unbound_master=True,
        )
        print(
            json.dumps(
                {
                    "requested_count": receipt.requested_count,
                    "applied_count": receipt.applied_count,
                    "no_op_count": receipt.no_op_count,
                    "receipts": [
                        item.__dict__ for item in receipt.receipts
                    ],
                },
                ensure_ascii=False,
                separators=(",", ":"),
            )
        )
        return 0
    if args.command == "delete-reference":
        ensure_catalog_path(args.catalog, argument_name="--catalog")
        result = delete_reference(
            args.catalog,
            reference_id=args.reference_id,
            expected_revision=args.expected_revision,
            expected_status=args.expected_status,
            expected_song_id=args.expected_song_id,
        )
        print(json.dumps(result.__dict__, ensure_ascii=False, separators=(",", ":")))
        return 0
    if args.command == "ingest":
        ensure_catalog_path(args.catalog, argument_name="--catalog")
        ensure_data_file_path(args.source_image, argument_name="--source-image")
        result = ingest_observation(
            args.catalog,
            args.master_db,
            source_image_path=args.source_image,
            observation_id=args.observation_id,
            observed_title=args.observed_title,
            observed_artist=args.observed_artist,
            observation_status=args.observation_status,
            expected_song_id=args.expected_song_id,
            image_kind=args.image_kind,
            expected_image_hash=args.expected_image_hash,
            expected_master_version=args.expected_master_version,
            expected_master_source_hash=args.expected_master_source_hash,
            expected_feature_extractor_version=args.expected_feature_extractor_version,
            expected_catalog_identity=args.expected_catalog_identity,
            expected_catalog_schema_version=args.expected_catalog_schema_version,
            expected_catalog_created_at=args.expected_catalog_created_at,
            jacket_feature_version=args.jacket_feature_version,
            jacket_feature_hash=args.jacket_feature_hash,
            title_line_feature_version=args.title_line_feature_version,
            title_line_hash=args.title_line_hash,
            composite_identity_version=args.composite_identity_version,
            expected_composite_identity_hash=args.composite_identity_hash,
        )
        print(json.dumps(result.__dict__, ensure_ascii=False, separators=(",", ":")))
        return 0
    if args.command == "validate-session":
        ensure_catalog_path(args.catalog, argument_name="--catalog")
        result = validate_observation_session(
            args.catalog,
            args.master_db,
            expected_catalog_identity=args.expected_catalog_identity,
            expected_catalog_schema_version=args.expected_catalog_schema_version,
            expected_catalog_created_at=args.expected_catalog_created_at,
            expected_master_version=args.expected_master_version,
            expected_master_source_hash=args.expected_master_source_hash,
            expected_feature_extractor_version=args.expected_feature_extractor_version,
        )
        print(json.dumps(result, ensure_ascii=False, separators=(",", ":")))
        return 0
    if args.command == "validate-receipt":
        ensure_catalog_path(args.catalog, argument_name="--catalog")
        result = validate_observation_receipt(
            args.catalog,
            observation_id=args.observation_id,
            catalog_status=args.catalog_status,
            catalog_reference_id=args.catalog_reference_id,
            jacket_crop_hash=args.jacket_crop_hash,
            expected_feature_extractor_version=args.expected_feature_extractor_version,
            expected_catalog_schema_version=args.expected_catalog_schema_version,
            expected_catalog_created_at=args.expected_catalog_created_at,
            composite_identity_version=args.composite_identity_version,
            composite_identity_hash_value=args.composite_identity_hash,
        )
        print(json.dumps(result, ensure_ascii=False, separators=(",", ":")))
        return 0
    if args.command == "identity-set":
        ensure_catalog_path(args.catalog, argument_name="--catalog")
        result = load_observation_composite_identity_set(
            args.catalog,
            expected_catalog_identity=args.expected_catalog_identity,
            expected_catalog_schema_version=args.expected_catalog_schema_version,
            expected_catalog_created_at=args.expected_catalog_created_at,
        )
        print(json.dumps(result, ensure_ascii=False, separators=(",", ":")))
        return 0
    ensure_catalog_path(args.catalog, argument_name="--catalog")
    ensure_data_path(args.output, argument_name="--output", directory=True)
    rows, summary = build_coverage(args.catalog, args.master_db)
    write_coverage_outputs(args.output, rows, summary)
    print(f"Jacket catalog coverage: {args.output} ({len(rows)} GP songs)")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
