from __future__ import annotations

import hashlib
import json
import sqlite3
import subprocess
import sys
from contextlib import closing
from pathlib import Path

import pytest
from PIL import Image

from master import builder as master_builder
from tools.vision_poc import jacket_reference_catalog as catalog
from tools.vision_poc import master_match


def write_master(
    path: Path, songs: list[tuple[str, str, str]] | None = None
) -> None:
    if songs is None:
        songs = [("song-1", "Alpha", "Artist A"), ("song-2", "Beta", "Artist B")]
    with closing(sqlite3.connect(path)) as connection, connection:
        master_builder.create_schema(connection)
        connection.executemany(
            "INSERT INTO songs VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)",
            [
                (
                    song_id,
                    title,
                    artist,
                    "fixture",
                    "fixture",
                    "120",
                    "fixture",
                    "",
                    "",
                    0,
                    1,
                    "title_artist",
                    "",
                    "2026-07-16T00:00:00+00:00",
                    "2026-07-16T00:00:00+00:00",
                )
                for song_id, title, artist in songs
            ],
        )
        connection.executemany(
            "INSERT INTO charts VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?)",
            [
                (f"chart-{song_id}", song_id, "SINGLE", "BASIC", 1, "1", 0, 0, 0, "")
                for song_id, _title, _artist in songs
            ],
        )
        source_url = "https://example.test/master"
        source_hash = "fixture-source-hash"
        connection.executemany(
            "INSERT INTO master_metadata VALUES (?, ?)",
            (
                ("master_version", "master-v1"),
                ("source_url", source_url),
                ("generated_at", "2026-07-16T00:00:00+00:00"),
                ("generator_version", "fixture-v1"),
                ("source_hash", source_hash),
                ("song_count", str(len(songs))),
                ("chart_count", str(len(songs))),
            ),
        )
        connection.execute(
            "INSERT INTO source_snapshots VALUES (?, ?, ?, ?, ?, ?)",
            (
                "snapshot-1",
                source_url,
                "2026-07-16T00:00:00+00:00",
                source_hash,
                "fixture-v1",
                "<html></html>",
            ),
        )


def test_master_identity_accepts_current_and_previous_schema_only(tmp_path: Path) -> None:
    database = tmp_path / "master.sqlite"
    write_master(database)
    current = catalog.load_master_identity(database)
    with sqlite3.connect(database) as connection:
        connection.execute("DROP TABLE song_ac_history")
    assert catalog.load_master_identity(database) == current
    with sqlite3.connect(database) as connection:
        connection.execute("CREATE TABLE unexpected(name TEXT)")
    with pytest.raises(ValueError, match="schema mismatch"):
        catalog.load_master_identity(database)


@pytest.mark.parametrize(
    ("gp_songs_without_charts", "non_gp_without_charts"), [(2, False), (0, True), (0, False)]
)
def test_release_cli_requires_charts_for_every_gp_song(
    tmp_path: Path,
    monkeypatch: pytest.MonkeyPatch,
    gp_songs_without_charts: int,
    non_gp_without_charts: bool,
) -> None:
    monkeypatch.chdir(tmp_path)
    master_db = tmp_path / "master.sqlite"
    catalog_db = tmp_path / "databases" / "catalog.sqlite"
    write_master(
        master_db,
        [
            ("song-1", "Alpha", "Artist A"),
            ("song-2", "ベータ", ""),
            ("song-3", "Gamma", "Artist C"),
        ],
    )
    with closing(sqlite3.connect(master_db)) as connection, connection:
        if non_gp_without_charts:
            connection.execute(
                "UPDATE songs SET grand_prix_play_available=0 WHERE song_id='song-2'"
            )
            connection.execute("DELETE FROM charts WHERE song_id='song-2'")
        if gp_songs_without_charts:
            connection.execute("DELETE FROM charts WHERE song_id IN ('song-2', 'song-3')")
        connection.execute(
            "UPDATE master_metadata SET value=(SELECT COUNT(*) FROM charts) WHERE key='chart_count'"
        )
    catalog.create_catalog(catalog_db, master_db)
    commands = (("validate-bind-inputs", "--source-catalog"), ("release-pair", "--catalog"))
    for command, option in commands:
        result = subprocess.run(
            [sys.executable, "-X", "utf8", "-m", catalog.__name__, command,
             "--master-db", str(master_db), option, str(catalog_db)],
            cwd=Path(__file__).resolve().parents[1],
            capture_output=True, encoding="utf-8", check=False,
        )
        if gp_songs_without_charts:
            assert result.returncode != 0
            assert not result.stdout
            assert "2 GP-playable song(s) with zero charts" in result.stderr
            assert "song-2 'ベータ'" in result.stderr
            assert "song-3 'Gamma' / 'Artist C'" in result.stderr
        else:
            assert result.returncode == 0, result.stderr
            version_key = (
                "target_master_version" if command == "validate-bind-inputs" else "master_version"
            )
            assert json.loads(result.stdout)[version_key] == "master-v1"

    if gp_songs_without_charts:
        missing_source = catalog_db.with_name("missing.sqlite")
        candidate = catalog_db.with_name("candidate.sqlite")
        with pytest.raises(ValueError, match="2 GP-playable song"):
            catalog.bind_catalog_to_master(missing_source, candidate, master_db)
        assert not candidate.exists()


def add_ddrworld_source_metadata(path: Path, *, content_hash: str = "ddrworld-hash") -> None:
    sources = (
        ("official", "https://example.test/official", "official-hash"),
        ("new_song", "https://example.test/new-songs", "new-song-hash"),
        ("ddrworld", "https://example.test/ddrworld", content_hash),
    )
    with closing(sqlite3.connect(path)) as connection, connection:
        for source_name, source_url, source_hash in sources:
            connection.executemany(
                "INSERT INTO master_metadata VALUES (?, ?)",
                (
                    (f"{source_name}_source_url", source_url),
                    (f"{source_name}_source_hash", source_hash),
                ),
            )
            connection.execute(
                "INSERT INTO source_snapshots VALUES (?, ?, ?, ?, ?, ?)",
                (
                    f"snapshot-{source_name}",
                    source_url,
                    "2026-08-31T00:00:00+00:00",
                    source_hash,
                    "fixture-v2",
                    "<html></html>",
                ),
            )


def test_load_master_identity_accepts_four_source_snapshots(tmp_path: Path) -> None:
    master_db = tmp_path / "master.sqlite"
    write_master(master_db)
    add_ddrworld_source_metadata(master_db)

    master = catalog.load_master_identity(master_db)

    assert master.version == "master-v1"
    assert len(master.songs) == 2


def test_load_master_identity_rejects_ddrworld_source_hash_mismatch(
    tmp_path: Path,
) -> None:
    master_db = tmp_path / "master.sqlite"
    write_master(master_db)
    add_ddrworld_source_metadata(master_db, content_hash="metadata-hash")
    with closing(sqlite3.connect(master_db)) as connection, connection:
        connection.execute(
            "UPDATE source_snapshots SET content_hash = 'snapshot-hash' "
            "WHERE source_url = 'https://example.test/ddrworld'"
        )

    with pytest.raises(ValueError, match="DDR WORLD source metadata mismatch"):
        catalog.load_master_identity(master_db)


def setup_paths(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> tuple[Path, Path, Path]:
    monkeypatch.chdir(tmp_path)
    (tmp_path / "data").mkdir()
    (tmp_path / "databases").mkdir()
    master_db = tmp_path / "master.sqlite"
    write_master(master_db)
    catalog_path = tmp_path / "databases/catalog.sqlite"
    catalog.create_catalog(catalog_path, master_db)
    image_path = tmp_path / "data/jacket.png"
    Image.new("RGB", (64, 64), (10, 20, 30)).save(image_path)
    return master_db, catalog_path, image_path


def identity(seed: str) -> dict[str, str]:
    jacket_hash = hashlib.sha256(f"jacket:{seed}".encode()).hexdigest()
    title_hash = hashlib.sha256(f"title:{seed}".encode()).hexdigest()
    return {
        "jacket_feature_version": catalog.JACKET_FRAME_FEATURE_VERSION,
        "jacket_feature_hash": jacket_hash,
        "title_line_feature_version": catalog.TITLE_LINE_FEATURE_VERSION,
        "title_line_hash": title_hash,
        "composite_identity_version": catalog.COMPOSITE_IDENTITY_VERSION,
        "expected_composite_identity_hash": catalog.composite_identity_hash(
            catalog.JACKET_FRAME_FEATURE_VERSION,
            jacket_hash,
            catalog.TITLE_LINE_FEATURE_VERSION,
            title_hash,
        ),
    }


def created_at(path: Path) -> str:
    with sqlite3.connect(path) as connection:
        return str(
            connection.execute(
                "SELECT value FROM catalog_metadata WHERE key = 'created_at'"
            ).fetchone()[0]
        )


def ingest(
    catalog_path: Path,
    master_db: Path,
    image_path: Path,
    *,
    observation_id: str,
    seed: str,
) -> catalog.IngestResult:
    return catalog.ingest_observation(
        catalog_path,
        master_db,
        source_image_path=image_path,
        observation_id=observation_id,
        expected_image_hash=hashlib.sha256(image_path.read_bytes()).hexdigest(),
        expected_master_version="master-v1",
        expected_master_source_hash="fixture-source-hash",
        expected_feature_extractor_version=catalog.FEATURE_EXTRACTOR_VERSION,
        expected_catalog_identity=catalog.CATALOG_IDENTITY,
        expected_catalog_schema_version=1,
        expected_catalog_created_at=created_at(catalog_path),
        **identity(seed),
    )


def auto_confirmation_request(
    catalog_path: Path,
    *,
    observation_id: str,
    song_id: str = "song-1",
    source: str = "jacket_gate",
) -> catalog.AutoConfirmationRequest:
    with sqlite3.connect(catalog_path) as connection:
        connection.row_factory = sqlite3.Row
        row = connection.execute(
            "SELECT * FROM jacket_references WHERE source_capture_id = ?",
            (observation_id,),
        ).fetchone()
    assert row is not None
    evidence = json.dumps(
        {
            "observation_id": observation_id,
            "matched_song_id": song_id,
            "confirmation_source": source,
        },
        sort_keys=True,
        separators=(",", ":"),
    )
    return catalog.AutoConfirmationRequest(
        observation_id=observation_id,
        song_id=song_id,
        confirmation_source=source,
        evidence_json=evidence,
        expected_state_sha256=catalog.auto_confirmation_state_sha256(row),
        applied_at="2026-07-19T00:00:00+00:00",
    )


def test_current_create_has_exact_composite_schema(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    _master, catalog_path, _image = setup_paths(tmp_path, monkeypatch)

    catalog.validate_catalog(catalog_path)

    with sqlite3.connect(catalog_path) as connection:
        metadata = dict(connection.execute("SELECT key, value FROM catalog_metadata"))
        columns = {
            row[1] for row in connection.execute("PRAGMA table_info(jacket_references)")
        }
        indexes = {
            row[1] for row in connection.execute("PRAGMA index_list(jacket_references)")
        }
        result_text_columns = {
            row[1] for row in connection.execute("PRAGMA table_info(result_text_features)")
        }
        result_text_indexes = {
            row[1]
            for row in connection.execute("PRAGMA index_list(result_text_features)")
        }
        assert connection.execute("PRAGMA user_version").fetchone()[0] == 1
    assert metadata["schema_version"] == "1"
    assert {
        "jacket_feature_version",
        "jacket_feature_hash",
        "title_line_feature_version",
        "title_line_hash",
        "composite_identity_version",
        "composite_identity_hash",
    } <= columns
    assert "idx_jacket_references_composite_identity" in indexes
    assert {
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
    } == result_text_columns
    assert "idx_result_text_features_song_field" in result_text_indexes
    assert catalog.load_composite_identities(catalog_path) == frozenset()
    identity_set = catalog.load_observation_composite_identity_set(
        catalog_path,
        expected_catalog_identity=catalog.CATALOG_IDENTITY,
        expected_catalog_schema_version=1,
        expected_catalog_created_at=metadata["created_at"],
    )
    assert identity_set == {
        "identity_set_schema_version": "m5c-catalog-composite-identity-set-v1",
        "catalog_identity": catalog.CATALOG_IDENTITY,
        "catalog_schema_version": 1,
        "catalog_created_at": metadata["created_at"],
        "identities": [],
    }


def test_unbound_collector_catalog_supports_observation_lifecycle(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    master_db, catalog_path, image_path = setup_paths(tmp_path, monkeypatch)
    catalog_created_at = created_at(catalog_path)
    with sqlite3.connect(catalog_path) as connection, connection:
        connection.execute(
            "DELETE FROM catalog_metadata WHERE key = 'master_version'"
        )

    with pytest.raises(ValueError, match="metadata keys mismatch"):
        catalog.validate_catalog(catalog_path)

    session = catalog.validate_observation_session(
        catalog_path,
        master_db,
        expected_catalog_identity=catalog.CATALOG_IDENTITY,
        expected_catalog_schema_version=1,
        expected_catalog_created_at=catalog_created_at,
        expected_master_version="master-v1",
        expected_master_source_hash="fixture-source-hash",
        expected_feature_extractor_version=catalog.FEATURE_EXTRACTOR_VERSION,
    )
    identity_set = catalog.load_observation_composite_identity_set(
        catalog_path,
        expected_catalog_identity=catalog.CATALOG_IDENTITY,
        expected_catalog_schema_version=1,
        expected_catalog_created_at=catalog_created_at,
    )
    result = ingest(
        catalog_path,
        master_db,
        image_path,
        observation_id="unbound-observation",
        seed="unbound",
    )
    identity_values = identity("unbound")
    receipt = catalog.validate_observation_receipt(
        catalog_path,
        observation_id="unbound-observation",
        catalog_status="ingested",
        catalog_reference_id=result.reference_id,
        jacket_crop_hash=hashlib.sha256(image_path.read_bytes()).hexdigest(),
        expected_feature_extractor_version=catalog.FEATURE_EXTRACTOR_VERSION,
        expected_catalog_schema_version=1,
        expected_catalog_created_at=catalog_created_at,
        composite_identity_version=catalog.COMPOSITE_IDENTITY_VERSION,
        composite_identity_hash_value=identity_values[
            "expected_composite_identity_hash"
        ],
    )
    review = catalog.apply_review_mutation_batch(
        catalog_path,
        master_db,
        [
            catalog.ReviewMutationRequest(
                action_id="confirm-unbound-observation",
                reference_id=result.reference_id,
                action="manual_confirm",
                expected_revision=0,
                expected_status="unresolved",
                expected_song_id=None,
                song_id="song-1",
                reason="unbound collector review",
                note="",
            )
        ],
        allow_unbound_master=True,
    )

    assert session["catalog_schema_version"] == 1
    assert identity_set["identities"] == []
    assert receipt["catalog_schema_version"] == 1
    assert (review.applied_count, review.no_op_count) == (1, 0)
    with sqlite3.connect(catalog_path) as connection:
        assert connection.execute(
            "SELECT COUNT(*) FROM catalog_metadata WHERE key = 'master_version'"
        ).fetchone()[0] == 0
        assert connection.execute(
            "SELECT review_status FROM jacket_references WHERE reference_id = ?",
            (result.reference_id,),
        ).fetchone()[0] == "manual_confirmed"


def test_m7_result_text_features_round_trip_in_current_catalog(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    master_db, catalog_path, _image = setup_paths(tmp_path, monkeypatch)
    title = master_match.extract_title_image_feature(
        Image.new("RGB", (160, 40), (220,) * 3)
    )
    artist = master_match.extract_artist_image_feature(
        Image.new("RGB", (160, 40), (80,) * 3)
    )
    rows = [
        {
            "organized_file": "organized/result/result_fixture.png",
            "song_id": "song-1",
            "title": "Alpha",
            "artist": "Artist A",
            "feature_status": "accepted",
            "title_feature": master_match.result_text_feature_record(title),
            "artist_feature": master_match.result_text_feature_record(artist),
        }
    ]

    first = catalog.store_m7_result_text_feature_rows(catalog_path, master_db, rows)
    second = catalog.store_m7_result_text_feature_rows(catalog_path, master_db, rows)

    assert first["catalog_schema_version"] == 1
    assert first["inserted_feature_count"] == 2
    assert second["inserted_feature_count"] == 0
    assert second["duplicate_feature_count"] == 2
    title_entries = catalog.load_m7_result_text_feature_entries(
        catalog_path,
        master_db,
        field_name="title",
    )
    artist_entries = catalog.load_m7_result_text_feature_entries(
        catalog_path,
        master_db,
        field_name="artist",
    )
    assert [(entry.song_id, entry.title, entry.artist) for entry in title_entries] == [
        ("song-1", "Alpha", "Artist A")
    ]
    assert [(entry.song_id, entry.title, entry.artist) for entry in artist_entries] == [
        ("song-1", "Alpha", "Artist A")
    ]
    with sqlite3.connect(catalog_path) as connection:
        assert connection.execute(
            "SELECT COUNT(*) FROM result_text_features"
        ).fetchone()[0] == 2


def test_import_result_text_features_preserves_release_rows_in_unbound_source(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    master_db, release_path, _image = setup_paths(tmp_path, monkeypatch)
    title = master_match.extract_title_image_feature(Image.new("RGB", (160, 40), (220,) * 3))
    artist = master_match.extract_artist_image_feature(Image.new("RGB", (160, 40), (80,) * 3))
    catalog.store_m7_result_text_feature_rows(
        release_path,
        master_db,
        [
            {
                "organized_file": "organized/result/import-source.png",
                "song_id": "song-1",
                "title": "Alpha",
                "artist": "Artist A",
                "feature_status": "accepted",
                "title_feature": master_match.result_text_feature_record(title),
                "artist_feature": master_match.result_text_feature_record(artist),
            }
        ],
    )
    source_path = tmp_path / "databases/collector-source.sqlite"
    catalog.create_catalog(source_path, master_db)
    with sqlite3.connect(source_path) as connection:
        connection.execute("DELETE FROM catalog_metadata WHERE key = 'master_version'")
        connection.commit()

    first = catalog.import_result_text_features(release_path, source_path)
    second = catalog.import_result_text_features(release_path, source_path)

    assert first == {
        "source_catalog": str(release_path.resolve()),
        "target_catalog": str(source_path.resolve()),
        "source_feature_count": 2,
        "target_feature_count_before": 0,
        "inserted_feature_count": 2,
        "existing_feature_count": 0,
        "target_feature_count_after": 2,
    }
    assert second["inserted_feature_count"] == 0
    assert second["existing_feature_count"] == 2
    with sqlite3.connect(release_path) as release, sqlite3.connect(source_path) as source:
        release_rows = release.execute(
            "SELECT * FROM result_text_features ORDER BY feature_id"
        ).fetchall()
        source_rows = source.execute(
            "SELECT * FROM result_text_features ORDER BY feature_id"
        ).fetchall()
        assert source_rows == release_rows
        assert source.execute(
            "SELECT COUNT(*) FROM catalog_metadata WHERE key = 'master_version'"
        ).fetchone()[0] == 0


def test_import_result_text_features_accepts_bound_target(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    master_db, release_path, _image = setup_paths(tmp_path, monkeypatch)
    title = master_match.extract_title_image_feature(
        Image.new("RGB", (160, 40), (220,) * 3)
    )
    artist = master_match.extract_artist_image_feature(
        Image.new("RGB", (160, 40), (80,) * 3)
    )
    catalog.store_m7_result_text_feature_rows(
        release_path,
        master_db,
        [
            {
                "organized_file": "organized/result/bound-target.png",
                "song_id": "song-1",
                "title": "Alpha",
                "artist": "Artist A",
                "feature_status": "accepted",
                "title_feature": master_match.result_text_feature_record(title),
                "artist_feature": master_match.result_text_feature_record(artist),
            }
        ],
    )
    target_path = tmp_path / "databases/bound-target.sqlite"
    catalog.create_catalog(target_path, master_db)

    result = catalog.import_result_text_features(release_path, target_path)

    assert result["source_feature_count"] == 2
    assert result["inserted_feature_count"] == 2
    assert result["target_feature_count_after"] == 2
    with sqlite3.connect(target_path) as connection:
        assert connection.execute(
            "SELECT value FROM catalog_metadata WHERE key = 'master_version'"
        ).fetchone()[0] == "master-v1"


def test_bind_master_preserves_historical_jacket_and_result_text_features(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    master_db, catalog_path, image_path = setup_paths(tmp_path, monkeypatch)
    ingested = ingest(
        catalog_path,
        master_db,
        image_path,
        observation_id="historical-feature-observation",
        seed="historical-feature",
    )
    catalog.apply_review_mutation(
        catalog_path,
        master_db,
        catalog.ReviewMutationRequest(
            action_id="historical-feature-confirm",
            reference_id=ingested.reference_id,
            action="manual_confirm",
            expected_revision=0,
            expected_status="unresolved",
            expected_song_id=None,
            song_id="song-1",
            reason="historical feature fixture",
            note="preserve old master",
        ),
    )
    title = master_match.extract_title_image_feature(Image.new("RGB", (160, 40), (220,) * 3))
    artist = master_match.extract_artist_image_feature(Image.new("RGB", (160, 40), (80,) * 3))
    catalog.store_m7_result_text_feature_rows(
        catalog_path,
        master_db,
        [
            {
                "organized_file": "organized/result/historical-feature.png",
                "song_id": "song-1",
                "title": "Alpha",
                "artist": "Artist A",
                "feature_status": "accepted",
                "title_feature": master_match.result_text_feature_record(title),
                "artist_feature": master_match.result_text_feature_record(artist),
            }
        ],
    )

    unbound_path = tmp_path / "databases/unbound-historical.sqlite"
    with sqlite3.connect(catalog_path) as source, sqlite3.connect(unbound_path) as output:
        source.backup(output)
        output.execute("DELETE FROM catalog_metadata WHERE key = 'master_version'")
        output.execute(
            "UPDATE jacket_references SET master_version = 'older-master'"
        )
        output.row_factory = sqlite3.Row
        for row in output.execute(
            "SELECT feature_id, song_id, field_name, feature_version, roi_version, "
            "feature_hash FROM result_text_features"
        ).fetchall():
            output.execute(
                "UPDATE result_text_features SET feature_id = ?, master_version = ? "
                "WHERE feature_id = ?",
                (
                    catalog._result_text_feature_id(
                        master_version="older-master",
                        song_id=str(row["song_id"]),
                        field_name=str(row["field_name"]),
                        feature_version=str(row["feature_version"]),
                        roi_version=str(row["roi_version"]),
                        feature_hash=str(row["feature_hash"]),
                    ),
                    "older-master",
                    str(row["feature_id"]),
                ),
            )
        output.commit()

    bound_path = tmp_path / "databases/bound-historical.sqlite"
    result = catalog.bind_catalog_to_master(unbound_path, bound_path, master_db)

    assert result["preserved_result_text_feature_count"] == 2
    with sqlite3.connect(bound_path) as connection:
        assert connection.execute(
            "SELECT COUNT(*) FROM jacket_references"
        ).fetchone()[0] == 1
        assert connection.execute(
            "SELECT COUNT(*) FROM result_text_features"
        ).fetchone()[0] == 2
        assert connection.execute(
            "SELECT COUNT(*) FROM result_text_features WHERE master_version = 'older-master'"
        ).fetchone()[0] == 2
    assert len(catalog.load_m5_feature_entries(bound_path, master_db)) == 1
    assert len(
        catalog.load_m7_result_text_feature_entries(
            bound_path,
            master_db,
            field_name="title",
        )
    ) == 1
    assert len(
        catalog.load_m7_result_text_feature_entries(
            bound_path,
            master_db,
            field_name="artist",
        )
    ) == 1


def test_historical_features_with_canonical_drift_are_not_reused(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    master_db, catalog_path, image_path = setup_paths(tmp_path, monkeypatch)
    ingested = ingest(
        catalog_path,
        master_db,
        image_path,
        observation_id="stale-feature-observation",
        seed="stale-feature",
    )
    catalog.apply_review_mutation(
        catalog_path,
        master_db,
        catalog.ReviewMutationRequest(
            action_id="stale-feature-confirm",
            reference_id=ingested.reference_id,
            action="manual_confirm",
            expected_revision=0,
            expected_status="unresolved",
            expected_song_id=None,
            song_id="song-1",
            reason="stale feature fixture",
            note="exclude drifted identity",
        ),
    )
    title = master_match.extract_title_image_feature(Image.new("RGB", (160, 40), (220,) * 3))
    artist = master_match.extract_artist_image_feature(Image.new("RGB", (160, 40), (80,) * 3))
    catalog.store_m7_result_text_feature_rows(
        catalog_path,
        master_db,
        [
            {
                "organized_file": "organized/result/stale-feature.png",
                "song_id": "song-1",
                "title": "Alpha",
                "artist": "Artist A",
                "feature_status": "accepted",
                "title_feature": master_match.result_text_feature_record(title),
                "artist_feature": master_match.result_text_feature_record(artist),
            }
        ],
    )
    unbound_path = tmp_path / "databases/unbound-stale.sqlite"
    with sqlite3.connect(catalog_path) as source, sqlite3.connect(unbound_path) as output:
        source.backup(output)
        output.execute("DELETE FROM catalog_metadata WHERE key = 'master_version'")
        output.execute(
            "UPDATE jacket_references SET master_version = 'older-master', "
            "canonical_title_snapshot = 'Stale title', "
            "canonical_artist_snapshot = 'Stale artist'"
        )
        output.execute(
            "UPDATE result_text_features SET master_version = 'older-master', "
            "canonical_title_snapshot = 'Stale title', "
            "canonical_artist_snapshot = 'Stale artist'"
        )
        output.row_factory = sqlite3.Row
        for row in output.execute(
            "SELECT feature_id, song_id, field_name, feature_version, roi_version, "
            "feature_hash FROM result_text_features"
        ).fetchall():
            output.execute(
                "UPDATE result_text_features SET feature_id = ? WHERE feature_id = ?",
                (
                    catalog._result_text_feature_id(
                        master_version="older-master",
                        song_id=str(row["song_id"]),
                        field_name=str(row["field_name"]),
                        feature_version=str(row["feature_version"]),
                        roi_version=str(row["roi_version"]),
                        feature_hash=str(row["feature_hash"]),
                    ),
                    str(row["feature_id"]),
                ),
            )
        output.commit()

    bound_path = tmp_path / "databases/bound-stale.sqlite"
    catalog.bind_catalog_to_master(unbound_path, bound_path, master_db)

    assert catalog.load_m5_feature_entries(bound_path, master_db) == []
    assert catalog.load_m7_result_text_feature_entries(
        bound_path,
        master_db,
        field_name="title",
    ) == []
    assert catalog.load_m7_result_text_feature_entries(
        bound_path,
        master_db,
        field_name="artist",
    ) == []


def test_migrate_legacy_v1_catalog_preserves_references_and_history(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    master_db, catalog_path, image_path = setup_paths(tmp_path, monkeypatch)
    ingested = ingest(
        catalog_path,
        master_db,
        image_path,
        observation_id="migration-observation",
        seed="migration",
    )
    catalog.apply_review_mutation(
        catalog_path,
        master_db,
        catalog.ReviewMutationRequest(
            action_id="migration-confirm",
            reference_id=ingested.reference_id,
            action="manual_confirm",
            expected_revision=0,
            expected_status="unresolved",
            expected_song_id=None,
            song_id="song-1",
            reason="migration fixture",
            note="preserve history",
        ),
    )
    source_bytes = catalog_path.read_bytes()
    legacy_path = tmp_path / "databases/legacy-v1.sqlite"
    with sqlite3.connect(catalog_path) as source, sqlite3.connect(legacy_path) as legacy:
        legacy.executescript(catalog.LEGACY_CATALOG_SCHEMA_SQL)
        for table in (
            "catalog_metadata",
            "jacket_references",
            "reference_candidates",
            "reference_review_history",
        ):
            columns = [
                row[1]
                for row in legacy.execute(f"PRAGMA table_info({table})")
            ]
            rows = source.execute(
                f"SELECT * FROM {table}"
                + (" WHERE key != 'master_version'" if table == "catalog_metadata" else "")
            ).fetchall()
            placeholders = ", ".join("?" for _ in columns)
            column_sql = ", ".join(columns)
            legacy.executemany(
                f"INSERT INTO {table} ({column_sql}) VALUES ({placeholders})",
                rows,
            )
    migrated_path = tmp_path / "databases/migrated-v1.sqlite"

    result = catalog.migrate_catalog_v1(legacy_path, migrated_path, master_db)

    assert catalog_path.read_bytes() == source_bytes
    assert result["source_schema_version"] == 1
    assert result["output_schema_version"] == 1
    assert result["preserved_row_counts"]["jacket_references"] == 1
    assert result["preserved_row_counts"]["reference_review_history"] == 1
    catalog.validate_catalog(migrated_path)
    assert len(catalog.load_m5_feature_entries(migrated_path, master_db)) == 1
    with sqlite3.connect(migrated_path) as connection:
        assert connection.execute(
            "SELECT COUNT(*) FROM result_text_features"
        ).fetchone()[0] == 0
        assert connection.execute(
            "SELECT value FROM catalog_metadata WHERE key = 'created_at'"
        ).fetchone()[0] == created_at(catalog_path)


def test_release_pair_uses_catalog_metadata_and_bind_copies_unbound_catalog(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    master_db, catalog_path, _image_path = setup_paths(tmp_path, monkeypatch)
    valid = catalog.validate_release_reference_pair(catalog_path, master_db)
    assert valid["catalog_master_version"] == "master-v1"

    with sqlite3.connect(catalog_path) as connection, connection:
        connection.execute(
            "UPDATE catalog_metadata SET value = 'older-master' "
            "WHERE key = 'master_version'"
        )
    with pytest.raises(ValueError, match="does not match"):
        catalog.validate_release_reference_pair(catalog_path, master_db)

    unbound_path = tmp_path / "databases/unbound.sqlite"
    with sqlite3.connect(catalog_path) as source, sqlite3.connect(unbound_path) as output:
        source.backup(output)
        output.execute("DELETE FROM catalog_metadata WHERE key = 'master_version'")
    bound_path = tmp_path / "databases/bound.sqlite"
    result = catalog.bind_catalog_to_master(unbound_path, bound_path, master_db)

    assert result["master_version"] == "master-v1"
    assert catalog.validate_release_reference_pair(bound_path, master_db) == valid
    with sqlite3.connect(unbound_path) as connection:
        assert connection.execute(
            "SELECT COUNT(*) FROM catalog_metadata WHERE key = 'master_version'"
        ).fetchone()[0] == 0


ISSUE_152_EMPTY_ARTIST_TITLES = (
    "BRIGHT STREAM",
    "HOT LIMIT",
    "Lemon",
    "POP STAR",
    "Trickster",
    "only my railgun",
    "おどるポンポコリン",
    "さくらんぼ",
    "オリオンをなぞる",
    "コネクト",
    "ジョジョ～その血の運命～",
    "ドライフラワー",
    "マジLOVE1000％",
    "ミックスナッツ",
    "ルカルカ★ナイトフィーバー",
    "一途",
    "勿忘",
    "夏祭り",
    "夜に駆ける",
    "廻廻奇譚",
    "怪物",
    "恋愛レボリューション21",
    "愛のために。",
    "秒針を噛む",
    "紅蓮華",
)


def test_sync_empty_master_artists_repairs_exact_issue_152_set_idempotently(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    monkeypatch.chdir(tmp_path)
    (tmp_path / "data").mkdir()
    (tmp_path / "databases").mkdir()
    target_songs = [
        (f"issue-152-{index:02d}", title, "")
        for index, title in enumerate(ISSUE_152_EMPTY_ARTIST_TITLES, start=1)
    ]
    control_song = ("control-song", "Control", "Control Artist")
    master_db = tmp_path / "master.sqlite"
    write_master(master_db, [*target_songs, control_song])
    catalog_path = tmp_path / "databases/catalog.sqlite"
    catalog.create_catalog(catalog_path, master_db)
    image_path = tmp_path / "data/jacket.png"
    Image.new("RGB", (64, 64), (10, 20, 30)).save(image_path)

    references: list[tuple[str, str, str]] = []
    for index, (song_id, title, _artist) in enumerate(
        [*target_songs, control_song], start=1
    ):
        result = ingest(
            catalog_path,
            master_db,
            image_path,
            observation_id=f"sync-empty-artist-{index:02d}",
            seed=f"sync-empty-artist-{index:02d}",
        )
        references.append((result.reference_id, song_id, title))
    requests = [
        catalog.ReviewMutationRequest(
            action_id=f"confirm-{index:02d}",
            reference_id=reference_id,
            action="manual_confirm",
            expected_revision=0,
            expected_status="unresolved",
            expected_song_id=None,
            song_id=song_id,
            reason="fixture",
            note=f"preserved-note-{index:02d}",
            expected_note="",
            action_at="2026-07-20T00:00:00+00:00",
        )
        for index, (reference_id, song_id, _title) in enumerate(references, start=1)
    ]
    receipt = catalog.apply_review_mutation_batch(catalog_path, master_db, requests)
    assert receipt.applied_count == 26

    target_reference_ids = [reference_id for reference_id, _song_id, _title in references[:-1]]
    control_reference_id = references[-1][0]
    with sqlite3.connect(catalog_path) as connection, connection:
        placeholders = ", ".join("?" for _ in target_reference_ids)
        connection.execute(
            f"""
            UPDATE jacket_references
            SET master_version = 'older-master',
                canonical_artist_snapshot = 'stale artist'
            WHERE reference_id IN ({placeholders})
            """,
            target_reference_ids,
        )
        connection.execute(
            "DELETE FROM catalog_metadata WHERE key = 'master_version'"
        )
        connection.row_factory = sqlite3.Row
        before_rows = {
            str(row["reference_id"]): dict(row)
            for row in connection.execute("SELECT * FROM jacket_references")
        }
        before_history = [
            tuple(row)
            for row in connection.execute(
                "SELECT * FROM reference_review_history ORDER BY history_id"
            )
        ]

    result = catalog.sync_empty_master_artist_snapshots(catalog_path, master_db)

    assert result["status"] == "synchronized"
    assert result["updated_reference_count"] == 25
    assert set(result["updated_reference_ids"]) == set(target_reference_ids)
    assert set(result["updated_titles"]) == set(ISSUE_152_EMPTY_ARTIST_TITLES)
    with sqlite3.connect(catalog_path) as connection:
        connection.row_factory = sqlite3.Row
        after_rows = {
            str(row["reference_id"]): dict(row)
            for row in connection.execute("SELECT * FROM jacket_references")
        }
        after_history = [
            tuple(row)
            for row in connection.execute(
                "SELECT * FROM reference_review_history ORDER BY history_id"
            )
        ]
    mutable_columns = {"master_version", "canonical_artist_snapshot", "updated_at"}
    for reference_id in target_reference_ids:
        assert after_rows[reference_id]["master_version"] == "master-v1"
        assert after_rows[reference_id]["canonical_artist_snapshot"] == ""
        assert {
            key: value
            for key, value in after_rows[reference_id].items()
            if key not in mutable_columns
        } == {
            key: value
            for key, value in before_rows[reference_id].items()
            if key not in mutable_columns
        }
    assert after_rows[control_reference_id] == before_rows[control_reference_id]
    assert after_history == before_history
    second_result = catalog.sync_empty_master_artist_snapshots(catalog_path, master_db)
    assert second_result["status"] == "no_change"
    assert second_result["updated_reference_count"] == 0
    with sqlite3.connect(catalog_path) as connection:
        connection.row_factory = sqlite3.Row
        rerun_rows = {
            str(row["reference_id"]): dict(row)
            for row in connection.execute("SELECT * FROM jacket_references")
        }
        rerun_history = [
            tuple(row)
            for row in connection.execute(
                "SELECT * FROM reference_review_history ORDER BY history_id"
            )
        ]
    assert rerun_rows == after_rows
    assert rerun_history == after_history

    release_path = tmp_path / "databases/release.sqlite"
    catalog.bind_catalog_to_master(catalog_path, release_path, master_db)
    catalog.validate_release_reference_pair(release_path, master_db)
    target_song_ids = {song_id for song_id, _title, _artist in target_songs}
    assert target_song_ids <= {
        entry.song_id
        for entry in catalog.load_m5_feature_entries(release_path, master_db)
    }


def test_catalog_path_uses_fixed_databases_directory_and_keeps_data_artifact_guard(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    monkeypatch.chdir(tmp_path)
    databases = tmp_path / "databases"
    data = tmp_path / "data"
    databases.mkdir()
    data.mkdir()
    master_db = tmp_path / "master.sqlite"
    write_master(master_db)

    catalog_path = databases / "jacket-catalog.sqlite"
    catalog.ensure_catalog_path(catalog_path, argument_name="--catalog")
    catalog.create_catalog(catalog_path, master_db)

    with pytest.raises(ValueError, match="under databases"):
        catalog.ensure_catalog_path(data / "catalog.sqlite", argument_name="--catalog")
    with pytest.raises(ValueError, match="under data"):
        catalog.ensure_data_path(databases / "report", argument_name="--output", directory=True)


def test_catalog_create_removes_partial_database_on_failure(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    monkeypatch.chdir(tmp_path)
    (tmp_path / "databases").mkdir()
    master_db = tmp_path / "master.sqlite"
    write_master(master_db)
    catalog_path = tmp_path / "databases/catalog.sqlite"
    monkeypatch.setattr(catalog, "CATALOG_SCHEMA_SQL", "CREATE TABLE partial (value TEXT);")

    with pytest.raises(sqlite3.OperationalError):
        catalog.create_catalog(catalog_path, master_db)

    assert not catalog_path.exists()


def test_auto_confirmation_batch_is_atomic_and_idempotent(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    master_db, catalog_path, image_path = setup_paths(tmp_path, monkeypatch)
    ingest(catalog_path, master_db, image_path, observation_id="obs-1", seed="one")
    ingest(catalog_path, master_db, image_path, observation_id="obs-2", seed="two")
    requests = [
        auto_confirmation_request(catalog_path, observation_id="obs-1"),
        auto_confirmation_request(
            catalog_path,
            observation_id="obs-2",
            song_id="song-2",
            source="ocr_title_artist_pair",
        ),
    ]

    receipt = catalog.apply_auto_confirmation_batch(catalog_path, master_db, requests)
    repeated = catalog.apply_auto_confirmation_batch(catalog_path, master_db, requests)

    assert (receipt.applied_count, receipt.no_op_count) == (2, 0)
    assert (repeated.applied_count, repeated.no_op_count) == (0, 2)
    with sqlite3.connect(catalog_path) as connection:
        rows = connection.execute(
            "SELECT source_capture_id, song_id, canonical_title_snapshot, review_status, "
            "resolution_basis, resolution_reason, review_revision "
            "FROM jacket_references ORDER BY source_capture_id"
        ).fetchall()
        history_count = connection.execute(
            "SELECT COUNT(*) FROM reference_review_history"
        ).fetchone()[0]
    assert rows[0][:6] == (
        "obs-1",
        "song-1",
        "Alpha",
        "auto_confirmed",
        "jacket_gate",
        requests[0].evidence_json,
    )
    assert rows[1][:6] == (
        "obs-2",
        "song-2",
        "Beta",
        "auto_confirmed",
        "ocr_title_artist_pair",
        requests[1].evidence_json,
    )
    assert rows[0][6] == rows[1][6] == 0
    assert history_count == 0
    catalog.validate_catalog(catalog_path)


def test_auto_confirmation_batch_rolls_back_every_row_on_failure(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    master_db, catalog_path, image_path = setup_paths(tmp_path, monkeypatch)
    ingest(catalog_path, master_db, image_path, observation_id="obs-1", seed="one")
    ingest(catalog_path, master_db, image_path, observation_id="obs-2", seed="two")
    requests = [
        auto_confirmation_request(catalog_path, observation_id="obs-1"),
        auto_confirmation_request(catalog_path, observation_id="obs-2"),
    ]
    before = hashlib.sha256(catalog_path.read_bytes()).hexdigest()

    with pytest.raises(RuntimeError, match="injected auto confirmation batch failure"):
        catalog.apply_auto_confirmation_batch(
            catalog_path, master_db, requests, fail_after_updates=1
        )

    assert hashlib.sha256(catalog_path.read_bytes()).hexdigest() == before
    with sqlite3.connect(catalog_path) as connection:
        assert connection.execute(
            "SELECT review_status, COUNT(*) FROM jacket_references GROUP BY review_status"
        ).fetchall() == [("unresolved", 2)]


def test_auto_confirmation_batch_rejects_stale_invalid_duplicate_and_conflicting_inputs(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    master_db, catalog_path, image_path = setup_paths(tmp_path, monkeypatch)
    ingest(catalog_path, master_db, image_path, observation_id="obs-1", seed="one")
    request = auto_confirmation_request(catalog_path, observation_id="obs-1")
    stale = catalog.AutoConfirmationRequest(
        **{**request.__dict__, "expected_state_sha256": "0" * 64}
    )
    invalid_song = catalog.AutoConfirmationRequest(
        **{**request.__dict__, "song_id": "missing-song"}
    )
    invalid_song = catalog.AutoConfirmationRequest(
        **{
            **invalid_song.__dict__,
            "evidence_json": json.dumps(
                {
                    "observation_id": "obs-1",
                    "matched_song_id": "missing-song",
                    "confirmation_source": "jacket_gate",
                },
                sort_keys=True,
                separators=(",", ":"),
            ),
        }
    )

    with pytest.raises(ValueError, match="stale or conflicting"):
        catalog.apply_auto_confirmation_batch(catalog_path, master_db, [stale])
    with pytest.raises(ValueError, match="current GP master"):
        catalog.apply_auto_confirmation_batch(catalog_path, master_db, [invalid_song])
    with pytest.raises(ValueError, match="duplicate observations"):
        catalog.apply_auto_confirmation_batch(catalog_path, master_db, [request, request])

    with sqlite3.connect(catalog_path) as connection, connection:
        connection.execute(
            "UPDATE jacket_references SET master_version = 'master-v1', song_id = 'song-2', "
            "canonical_title_snapshot = 'Beta', canonical_artist_snapshot = 'Artist B', "
            "review_status = 'auto_confirmed', resolution_reason = 'other evidence', "
            "resolution_basis = 'jacket_gate' WHERE source_capture_id = 'obs-1'"
        )
    conflicting = auto_confirmation_request(catalog_path, observation_id="obs-1")
    with pytest.raises(ValueError, match="overwrite existing confirmed state"):
        catalog.apply_auto_confirmation_batch(catalog_path, master_db, [conflicting])


def test_auto_confirmation_batch_commit_guard_failure_rolls_back(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    master_db, catalog_path, image_path = setup_paths(tmp_path, monkeypatch)
    ingest(catalog_path, master_db, image_path, observation_id="obs-1", seed="one")
    request = auto_confirmation_request(catalog_path, observation_id="obs-1")

    def reject_commit() -> None:
        raise ValueError("external revision changed")

    with pytest.raises(ValueError, match="external revision changed"):
        catalog.apply_auto_confirmation_batch(
            catalog_path, master_db, [request], before_commit=reject_commit
        )
    with sqlite3.connect(catalog_path) as connection:
        assert connection.execute(
            "SELECT review_status FROM jacket_references"
        ).fetchone()[0] == "unresolved"


def test_old_catalog_version_is_read_only_rejected(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    master_db, catalog_path, image_path = setup_paths(tmp_path, monkeypatch)
    with sqlite3.connect(catalog_path) as connection:
        connection.execute("PRAGMA user_version = 3")
        connection.execute(
            "UPDATE catalog_metadata SET value = '3' WHERE key = 'schema_version'"
        )
    before = catalog_path.read_bytes()

    with pytest.raises(ValueError, match="unsupported"):
        catalog.validate_catalog(catalog_path)
    with pytest.raises(ValueError, match="unsupported"):
        catalog.load_observation_composite_identity_set(
            catalog_path,
            expected_catalog_identity=catalog.CATALOG_IDENTITY,
            expected_catalog_schema_version=1,
            expected_catalog_created_at=created_at(catalog_path),
        )
    with pytest.raises(ValueError, match="unsupported"):
        catalog.ingest_observation(
            catalog_path,
            master_db,
            source_image_path=image_path,
            observation_id="old-schema",
            expected_image_hash=hashlib.sha256(image_path.read_bytes()).hexdigest(),
            **identity("old-schema"),
        )
    assert catalog_path.read_bytes() == before


def test_ingest_rejects_incomplete_or_noncanonical_identity_before_write(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    master_db, catalog_path, image_path = setup_paths(tmp_path, monkeypatch)
    base = identity("strict")
    before = catalog_path.read_bytes()

    for field in base:
        invalid = dict(base)
        invalid[field] = None  # type: ignore[assignment]
        with pytest.raises(ValueError, match="requires composite identity"):
            catalog.ingest_observation(
                catalog_path,
                master_db,
                source_image_path=image_path,
                observation_id=f"missing-{field}",
                **invalid,
            )
        assert catalog_path.read_bytes() == before

    for field, value, message in (
        ("jacket_feature_hash", "A" * 64, "feature fields are invalid"),
        ("title_line_feature_version", "unknown", "feature fields are invalid"),
        ("expected_composite_identity_hash", "0" * 64, "composite identity is invalid"),
    ):
        invalid = dict(base)
        invalid[field] = value
        with pytest.raises(ValueError, match=message):
            catalog.ingest_observation(
                catalog_path,
                master_db,
                source_image_path=image_path,
                observation_id=f"invalid-{field}",
                **invalid,
            )
        assert catalog_path.read_bytes() == before


def apply_status(
    catalog_path: Path, master_db: Path, reference_id: str, target: str
) -> None:
    if target == "unresolved":
        return
    if target == "auto_confirmed":
        with sqlite3.connect(catalog_path) as connection:
            connection.execute(
                "UPDATE jacket_references SET review_status = 'auto_confirmed', "
                "song_id = 'song-1', canonical_title_snapshot = 'Alpha', "
                "canonical_artist_snapshot = 'Artist A' WHERE reference_id = ?",
                (reference_id,),
            )
        return
    catalog.apply_review_mutation(
        catalog_path,
        master_db,
        catalog.ReviewMutationRequest(
            action_id=f"confirm-{target}",
            reference_id=reference_id,
            action="manual_confirm",
            expected_revision=0,
            expected_status="unresolved",
            expected_song_id=None,
            song_id="song-1",
        ),
    )
    if target == "manual_confirmed":
        return
    catalog.apply_review_mutation(
        catalog_path,
        master_db,
        catalog.ReviewMutationRequest(
            action_id=f"reject-{target}",
            reference_id=reference_id,
            action="reject",
            expected_revision=1,
            expected_status="manual_confirmed",
            expected_song_id="song-1",
        ),
    )
    if target == "rejected":
        return
    catalog.apply_review_mutation(
        catalog_path,
        master_db,
        catalog.ReviewMutationRequest(
            action_id="reopen-needs-review",
            reference_id=reference_id,
            action="reopen",
            expected_revision=2,
            expected_status="rejected",
            expected_song_id="song-1",
        ),
    )


@pytest.mark.parametrize(
    "status",
    ["unresolved", "auto_confirmed", "manual_confirmed", "needs_review", "rejected"],
)
def test_duplicate_identity_converges_for_all_review_statuses(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch, status: str
) -> None:
    master_db, catalog_path, image_path = setup_paths(tmp_path, monkeypatch)
    first = ingest(
        catalog_path,
        master_db,
        image_path,
        observation_id="first-observation",
        seed="shared",
    )
    apply_status(catalog_path, master_db, first.reference_id, status)

    duplicate = ingest(
        catalog_path,
        master_db,
        image_path,
        observation_id="second-observation",
        seed="shared",
    )

    assert duplicate.reference_id == first.reference_id
    assert duplicate.disposition == "existing"
    assert duplicate.review_status == status
    with sqlite3.connect(catalog_path) as connection:
        assert connection.execute("SELECT COUNT(*) FROM jacket_references").fetchone()[0] == 1
    identity_set = catalog.load_observation_composite_identity_set(
        catalog_path,
        expected_catalog_identity=catalog.CATALOG_IDENTITY,
        expected_catalog_schema_version=1,
        expected_catalog_created_at=created_at(catalog_path),
    )
    assert identity_set["identities"] == [
        {
            "identity_version": catalog.COMPOSITE_IDENTITY_VERSION,
            "identity_hash": identity("shared")["expected_composite_identity_hash"],
        }
    ]


def test_delete_registered_reference_removes_catalog_children_but_keeps_source_artifact(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    master_db, catalog_path, image_path = setup_paths(tmp_path, monkeypatch)
    result = ingest(
        catalog_path,
        master_db,
        image_path,
        observation_id="delete-observation",
        seed="delete",
    )
    apply_status(catalog_path, master_db, result.reference_id, "manual_confirmed")
    before_image = image_path.read_bytes()
    before_catalog = catalog_path.read_bytes()

    with sqlite3.connect(catalog_path) as connection:
        connection.row_factory = sqlite3.Row
        row = connection.execute(
            "SELECT review_status, review_revision, song_id FROM jacket_references "
            "WHERE reference_id = ?",
            (result.reference_id,),
        ).fetchone()
    assert row is not None
    assert (row["review_status"], row["review_revision"], row["song_id"]) == (
        "manual_confirmed",
        1,
        "song-1",
    )

    with pytest.raises(ValueError, match="stale reference state"):
        catalog.delete_reference(
            catalog_path,
            reference_id=result.reference_id,
            expected_revision=0,
            expected_status="unresolved",
            expected_song_id="song-1",
        )
    assert catalog_path.read_bytes() == before_catalog

    deleted = catalog.delete_reference(
        catalog_path,
        reference_id=result.reference_id,
        expected_revision=1,
        expected_status="manual_confirmed",
        expected_song_id="song-1",
    )
    assert deleted == catalog.ReferenceDeletionResult(
        reference_id=result.reference_id,
        deleted=True,
        song_id="song-1",
        review_status="manual_confirmed",
        revision=1,
    )
    with sqlite3.connect(catalog_path) as connection:
        assert connection.execute(
            "SELECT COUNT(*) FROM jacket_references WHERE reference_id = ?",
            (result.reference_id,),
        ).fetchone()[0] == 0
        assert connection.execute(
            "SELECT COUNT(*) FROM reference_candidates WHERE reference_id = ?",
            (result.reference_id,),
        ).fetchone()[0] == 0
        assert connection.execute(
            "SELECT COUNT(*) FROM reference_review_history WHERE reference_id = ?",
            (result.reference_id,),
        ).fetchone()[0] == 0
    catalog.validate_catalog(catalog_path)
    assert image_path.read_bytes() == before_image


def test_replay_conflict_and_review_failure_leave_catalog_bytes_unchanged(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    master_db, catalog_path, image_path = setup_paths(tmp_path, monkeypatch)
    result = ingest(
        catalog_path,
        master_db,
        image_path,
        observation_id="same-observation",
        seed="same",
    )
    replay = ingest(
        catalog_path,
        master_db,
        image_path,
        observation_id="same-observation",
        seed="same",
    )
    assert replay.disposition == "existing"
    before_conflict = catalog_path.read_bytes()
    with pytest.raises(ValueError, match="different canonical payload"):
        ingest(
            catalog_path,
            master_db,
            image_path,
            observation_id="same-observation",
            seed="different",
        )
    assert catalog_path.read_bytes() == before_conflict

    request = catalog.ReviewMutationRequest(
        action_id="manual-confirm",
        reference_id=result.reference_id,
        action="manual_confirm",
        expected_revision=0,
        expected_status="unresolved",
        expected_song_id=None,
        song_id="song-2",
        note="日本語 note",
    )
    receipt = catalog.apply_review_mutation(catalog_path, master_db, request)
    assert receipt.status == "manual_confirmed"
    assert catalog.apply_review_mutation(catalog_path, master_db, request).idempotent
    before_failure = catalog_path.read_bytes()
    with pytest.raises(RuntimeError, match="injected"):
        catalog.apply_review_mutation(
            catalog_path,
            master_db,
            catalog.ReviewMutationRequest(
                action_id="reassign-rollback",
                reference_id=result.reference_id,
                action="reassign",
                expected_revision=1,
                expected_status="manual_confirmed",
                expected_song_id="song-2",
                song_id="song-1",
            ),
            fail_after_current_update=True,
        )
    assert catalog_path.read_bytes() == before_failure
    entries = catalog.load_m5_feature_entries(catalog_path, master_db)
    assert [entry.song_id for entry in entries] == ["song-2"]


def test_review_batch_applies_mixed_changes_atomically_and_is_safe_to_replay(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    master_db, catalog_path, image_path = setup_paths(tmp_path, monkeypatch)
    image_paths = [image_path]
    for index, color in enumerate(((20, 30, 40), (30, 40, 50), (40, 50, 60)), start=2):
        extra_image = tmp_path / f"data/batch-{index}.png"
        Image.new("RGB", (64, 64), color).save(extra_image)
        image_paths.append(extra_image)
    first = ingest(
        catalog_path,
        master_db,
        image_paths[0],
        observation_id="batch-first",
        seed="batch-first",
    )
    second = ingest(
        catalog_path,
        master_db,
        image_paths[1],
        observation_id="batch-second",
        seed="batch-second",
    )
    third = ingest(
        catalog_path,
        master_db,
        image_paths[2],
        observation_id="batch-third",
        seed="batch-third",
    )
    fourth = ingest(
        catalog_path,
        master_db,
        image_paths[3],
        observation_id="batch-fourth",
        seed="batch-fourth",
    )

    def request(
        action_id: str,
        result: catalog.IngestResult,
        *,
        action: str,
        revision: int,
        status: str,
        expected_song_id: str | None,
        song_id: str | None,
        expected_note: str,
        note: str,
    ) -> catalog.ReviewMutationRequest:
        return catalog.ReviewMutationRequest(
            action_id=action_id,
            reference_id=result.reference_id,
            action=action,
            expected_revision=revision,
            expected_status=status,
            expected_song_id=expected_song_id,
            song_id=song_id,
            reason="batch review",
            note=note,
            expected_note=expected_note,
        )

    def state(result: catalog.IngestResult) -> tuple[object, ...]:
        with sqlite3.connect(catalog_path) as connection:
            return connection.execute(
                "SELECT review_status, song_id, manual_note, review_revision "
                "FROM jacket_references WHERE reference_id = ?",
                (result.reference_id,),
            ).fetchone()

    mixed = catalog.apply_review_mutation_batch(
        catalog_path,
        master_db,
        [
            request(
                "batch-confirm-first",
                first,
                action="manual_confirm",
                revision=0,
                status="unresolved",
                expected_song_id=None,
                song_id="song-1",
                expected_note="",
                note="first note",
            ),
            request(
                "batch-reject-second",
                second,
                action="reject",
                revision=0,
                status="unresolved",
                expected_song_id=None,
                song_id=None,
                expected_note="",
                note="second note",
            ),
        ],
    )
    assert (mixed.requested_count, mixed.applied_count, mixed.no_op_count) == (2, 2, 0)
    assert state(first) == ("manual_confirmed", "song-1", "first note", 1)
    assert state(second) == ("rejected", None, "second note", 1)

    no_op = catalog.apply_review_mutation_batch(
        catalog_path,
        master_db,
        [
            request(
                "batch-no-op",
                first,
                action="reassign",
                revision=1,
                status="manual_confirmed",
                expected_song_id="song-1",
                song_id="song-1",
                expected_note="first note",
                note="first note",
            )
        ],
    )
    assert (no_op.applied_count, no_op.no_op_count) == (0, 1)
    assert state(first)[-1] == 1

    changed_song = catalog.apply_review_mutation_batch(
        catalog_path,
        master_db,
        [
            request(
                "batch-change-song",
                first,
                action="reassign",
                revision=1,
                status="manual_confirmed",
                expected_song_id="song-1",
                song_id="song-2",
                expected_note="first note",
                note="changed song",
            )
        ],
    )
    assert changed_song.applied_count == 1
    assert state(first) == ("manual_confirmed", "song-2", "changed song", 2)

    catalog.apply_review_mutation_batch(
        catalog_path,
        master_db,
        [
            request(
                "batch-confirm-rejected",
                second,
                action="manual_confirm",
                revision=1,
                status="rejected",
                expected_song_id=None,
                song_id="song-1",
                expected_note="second note",
                note="restored",
            ),
            request(
                "batch-reject-confirmed",
                first,
                action="reject",
                revision=2,
                status="manual_confirmed",
                expected_song_id="song-2",
                song_id=None,
                expected_note="changed song",
                note="rejected again",
            ),
        ],
    )
    assert state(first) == ("rejected", "song-2", "rejected again", 3)
    assert state(second) == ("manual_confirmed", "song-1", "restored", 2)

    notes_only = catalog.apply_review_mutation_batch(
        catalog_path,
        master_db,
        [
            request(
                "batch-notes-only",
                second,
                action="reassign",
                revision=2,
                status="manual_confirmed",
                expected_song_id="song-1",
                song_id="song-1",
                expected_note="restored",
                note="notes only",
            )
        ],
    )
    assert notes_only.applied_count == 1
    assert state(second) == ("manual_confirmed", "song-1", "notes only", 3)

    before_invalid = catalog_path.read_bytes()
    with pytest.raises(ValueError, match="manual song must exist"):
        catalog.apply_review_mutation_batch(
            catalog_path,
            master_db,
            [
                request(
                    "batch-invalid-song",
                    third,
                    action="manual_confirm",
                    revision=0,
                    status="unresolved",
                    expected_song_id=None,
                    song_id="missing-song",
                    expected_note="",
                    note="invalid",
                )
            ],
        )
    assert catalog_path.read_bytes() == before_invalid

    before_required = catalog_path.read_bytes()
    with pytest.raises(ValueError, match="requires an explicit song_id"):
        catalog.apply_review_mutation_batch(
            catalog_path,
            master_db,
            [
                request(
                    "batch-missing-song",
                    third,
                    action="manual_confirm",
                    revision=0,
                    status="unresolved",
                    expected_song_id=None,
                    song_id=None,
                    expected_note="",
                    note="missing",
                )
            ],
        )
    assert catalog_path.read_bytes() == before_required

    duplicate = request(
        "batch-duplicate",
        third,
        action="reject",
        revision=0,
        status="unresolved",
        expected_song_id=None,
        song_id=None,
        expected_note="",
        note="duplicate",
    )
    with pytest.raises(ValueError, match="duplicate references"):
        catalog.apply_review_mutation_batch(catalog_path, master_db, [duplicate, duplicate])

    before_conflict = catalog_path.read_bytes()
    with pytest.raises(ValueError, match="manual_confirm requires"):
        catalog.apply_review_mutation_batch(
            catalog_path,
            master_db,
            [
                request(
                    "batch-existing-confirmed-conflict",
                    second,
                    action="manual_confirm",
                    revision=3,
                    status="manual_confirmed",
                    expected_song_id="song-1",
                    song_id="song-2",
                    expected_note="notes only",
                    note="conflict",
                )
            ],
        )
    assert catalog_path.read_bytes() == before_conflict

    before_rollback = catalog_path.read_bytes()
    with pytest.raises(RuntimeError, match="injected review batch"):
        catalog.apply_review_mutation_batch(
            catalog_path,
            master_db,
            [
                request(
                    "batch-rollback-first",
                    third,
                    action="manual_confirm",
                    revision=0,
                    status="unresolved",
                    expected_song_id=None,
                    song_id="song-1",
                    expected_note="",
                    note="rollback",
                ),
                request(
                    "batch-rollback-second",
                    fourth,
                    action="reject",
                    revision=0,
                    status="unresolved",
                    expected_song_id=None,
                    song_id=None,
                    expected_note="",
                    note="rollback",
                ),
            ],
            fail_after_updates=1,
        )
    assert catalog_path.read_bytes() == before_rollback
    assert state(third)[0] == "unresolved"
    assert state(fourth)[0] == "unresolved"


def test_current_receipt_coverage_and_cli_contract(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    master_db, catalog_path, image_path = setup_paths(tmp_path, monkeypatch)
    result = ingest(
        catalog_path,
        master_db,
        image_path,
        observation_id="original-observation",
        seed="receipt",
    )
    identity_values = identity("receipt")

    receipt = catalog.validate_observation_receipt(
        catalog_path,
        observation_id="duplicate-observation",
        catalog_status="ingested",
        catalog_reference_id=result.reference_id,
        jacket_crop_hash=hashlib.sha256(image_path.read_bytes()).hexdigest(),
        expected_feature_extractor_version=catalog.FEATURE_EXTRACTOR_VERSION,
        expected_catalog_schema_version=1,
        expected_catalog_created_at=created_at(catalog_path),
        composite_identity_version=catalog.COMPOSITE_IDENTITY_VERSION,
        composite_identity_hash_value=identity_values["expected_composite_identity_hash"],
    )
    rows, summary = catalog.build_coverage(catalog_path, master_db)
    subcommands = catalog.build_parser()._subparsers._group_actions[0].choices

    assert receipt["catalog_schema_version"] == 1
    assert len(rows) == 2
    assert summary["schema_version"] == 1
    assert {
        "create",
        "migrate-v1",
        "bind-master",
        "bind-release-catalog",
        "validate-bind-inputs",
        "import-result-text-features",
        "sync-empty-master-artists",
        "release-pair",
        "coverage",
        "review",
        "review-batch",
        "delete-reference",
        "ingest",
        "validate-session",
        "validate-receipt",
        "identity-set",
    } == set(subcommands)
    assert {"migrate-v2", "migrate-v3", "ingest-v2"}.isdisjoint(subcommands)


def test_current_identity_does_not_deduplicate_to_legacy_roi_reference(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    master_db, catalog_path, image_path = setup_paths(tmp_path, monkeypatch)
    legacy = ingest(
        catalog_path,
        master_db,
        image_path,
        observation_id="legacy-observation",
        seed="same-features",
    )
    values = identity("same-features")
    legacy_hash = catalog.composite_identity_hash(
        values["jacket_feature_version"],
        values["jacket_feature_hash"],
        values["title_line_feature_version"],
        values["title_line_hash"],
        identity_version=catalog.LEGACY_COMPOSITE_IDENTITY_VERSION,
    )
    with sqlite3.connect(catalog_path) as connection, connection:
        connection.execute(
            "UPDATE jacket_references SET feature_extractor_version = ?, "
            "composite_identity_version = ?, composite_identity_hash = ? "
            "WHERE reference_id = ?",
            (
                "m5-jacket-v1",
                catalog.LEGACY_COMPOSITE_IDENTITY_VERSION,
                legacy_hash,
                legacy.reference_id,
            ),
        )

    current = ingest(
        catalog_path,
        master_db,
        image_path,
        observation_id="current-observation",
        seed="same-features",
    )

    assert current.disposition == "created"
    assert current.reference_id != legacy.reference_id
    with sqlite3.connect(catalog_path) as connection:
        identities = connection.execute(
            "SELECT feature_extractor_version, composite_identity_version, "
            "composite_identity_hash FROM jacket_references "
            "ORDER BY feature_extractor_version"
        ).fetchall()
    assert identities == [
        ("m5-jacket-v1", catalog.LEGACY_COMPOSITE_IDENTITY_VERSION, legacy_hash),
        (
            catalog.FEATURE_EXTRACTOR_VERSION,
            catalog.COMPOSITE_IDENTITY_VERSION,
            values["expected_composite_identity_hash"],
        ),
    ]
