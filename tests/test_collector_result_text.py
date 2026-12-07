from __future__ import annotations

import hashlib
import io
import json
import os
import sqlite3
import subprocess
import sys
from contextlib import closing
from pathlib import Path

import pytest
from PIL import Image, ImageDraw, ImageFont
from test_jacket_reference_catalog import (
    auto_confirmation_request,
    ingest,
    write_master,
)

from tools.vision_poc import collector_result_text, near_jacket_inventory
from tools.vision_poc import jacket_catalog_review_projection as projection
from tools.vision_poc import jacket_reference_catalog as catalog

ROOT = Path(__file__).resolve().parents[1]


def result_png(
    *, second_player: bool = False, title: str = "Alpha", artist: str = "Artist A",
) -> bytes:
    image = Image.new("RGB", (1280, 720), "#192334")
    draw = ImageDraw.Draw(image)
    for y in range(1, 58, 4):
        for x in range(480 + y % 8, 800, 8):
            draw.rectangle((x, y, x + 3, y + 1), fill="white")
    detail_x = 164 if second_player else 662
    draw.rectangle((detail_x, 330, detail_x + 461, 617), fill="#727b85",
                   outline="#42e3fc", width=10)
    for y in range(350, 607, 13):
        draw.line((detail_x + 16, y, detail_x + 444, y), fill="#172432", width=4)
    draw.rounded_rectangle((532, 61, 747, 264), radius=8, fill="#524b98", outline="#a7a1ef")
    draw.text((640, 153), "RESULT", fill="white", anchor="mm", font=ImageFont.load_default(size=36))
    draw.text((640, 289), title, fill="white", anchor="mm", font=ImageFont.load_default(size=25))
    draw.text(
        (640, 317), artist, fill="white", anchor="mm", font=ImageFont.load_default(size=17)
    )
    out = io.BytesIO()
    image.save(out, format="PNG")
    return out.getvalue()


def encode_image(image: Image.Image, format: str, **kwargs: object) -> bytes:
    out = io.BytesIO()
    image.save(out, format=format, **kwargs)
    return out.getvalue()


@pytest.mark.parametrize("second_player", [False, True])
def test_png_validates_both_pixel_layouts(second_player: bool) -> None:
    assert collector_result_text.validated_result(result_png(second_player=second_player)).size == (
        1280, 720
    )


@pytest.mark.parametrize(
    "kind", ["jpeg", "size", "apng", "truncated", "trailing", "invalid_end", "non_result"]
)
def test_preview_rejects_bad_png_and_non_result(kind: str) -> None:
    png = result_png()
    image = Image.new("RGB", (1280, 720))
    cases = {
        "jpeg": encode_image(image, "JPEG"),
        "size": encode_image(Image.new("RGB", (640, 360)), "PNG"),
        "apng": encode_image(image, "PNG", save_all=True,
                             append_images=[Image.new("RGB", image.size, "white")]),
        "truncated": png[:-30],
        "trailing": png + png,
        "invalid_end": png[:-1] + b"\x00",
        "non_result": encode_image(image, "PNG"),
    }
    with pytest.raises(ValueError, match="PNG|could not be confirmed"):
        collector_result_text.validated_result(cases[kind])


@pytest.fixture
def source(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> tuple[Path, Path]:
    monkeypatch.chdir(tmp_path)
    (tmp_path / "databases").mkdir()
    (tmp_path / "data").mkdir()
    master, database = (
        tmp_path / "databases/ddrgp-master.sqlite", tmp_path / "databases/jacket-catalog.sqlite"
    )
    write_master(master, [
        ("song-1", "Alpha", "Artist A"), ("song-2", "Beta", "Artist B"),
        ("song-3", "Gamma", ""), ("song-4", "Delta", "Artist D"),
    ])
    with closing(sqlite3.connect(master)) as connection, connection:
        connection.execute("UPDATE charts SET level=2 WHERE song_id='song-4'")
    catalog.create_catalog(database, master)
    with closing(sqlite3.connect(database)) as connection, connection:
        connection.execute("DELETE FROM catalog_metadata WHERE key='master_version'")
    return master, database


def run_register(
    source: tuple[Path, Path], png: bytes, *, kind: str = "local",
    version: str = "master-v1", source_hash: str = "fixture-source-hash",
) -> subprocess.CompletedProcess[bytes]:
    master, database = source
    return subprocess.run(
        [
            sys.executable, "-X", "utf8", "-m", "tools.vision_poc.collector_result_text",
            "register", "--master-db", str(master), "--catalog", str(database),
            "--song-id", "song-1", "--master-version", version,
            "--source-hash", source_hash, "--input-kind", kind,
        ],
        input=png, env={**os.environ, "PYTHONPATH": str(ROOT)},
        capture_output=True, check=False, timeout=20,
    )


def test_binary_registration_updates_and_reuses_historical_coverage(
    source: tuple[Path, Path],
) -> None:
    master, database = source
    png = result_png()
    first = run_register(source, png)
    assert first.returncode == 0, first.stderr
    assert first.stderr == b""
    assert json.loads(first.stdout)["inserted_feature_count"] == 2
    with closing(sqlite3.connect(master)) as connection, connection:
        connection.execute(
            "UPDATE master_metadata SET value='master-v2' WHERE key='master_version'"
        )
    second = run_register(source, png, version="master-v2", kind="live")
    assert second.returncode == 0, second.stderr
    assert json.loads(second.stdout)["duplicate_feature_count"] == 2
    with closing(sqlite3.connect(database)) as connection:
        assert connection.execute(
            "SELECT DISTINCT master_version, source_label FROM result_text_features"
        ).fetchall() == [("master-v1", f"local/{hashlib.sha256(png).hexdigest()}.png")]
    result = projection.build_review_projection(database, master)
    features = result["result_text_features"]["songs"]
    assert [item["song_id"] for item in features] == ["song-1", "song-2", "song-3", "song-4"]
    assert features[0] == {
        "song_id": "song-1", "title_count": 1, "artist_count": 1, "status": "complete",
    }
    assert result["near_jacket_inventory"] == {
        "status": "available", "reason": None, "threshold": 0.12,
        "pair_count": 0, "song_count": 0, "incomplete_song_count": 0, "pairs": [],
    }
    with closing(sqlite3.connect(master)) as connection, connection:
        connection.execute("UPDATE songs SET artist='New Artist' WHERE song_id='song-1'")
    result = projection.build_review_projection(database, master)
    assert result["result_text_features"]["songs"][0]["status"] == "missing title/artist"
    with pytest.raises(ValueError, match="metadata keys mismatch"):
        near_jacket_inventory.build_inventory(database, master)


def test_registration_drift_rejection_and_collision_roll_back(source: tuple[Path, Path]) -> None:
    master, database = source
    png = result_png()
    invalid = run_register(source, b"not a PNG")
    assert invalid.returncode == 2 and b"PNG signature" in invalid.stderr and not invalid.stdout
    drift = run_register(source, png, source_hash="old")
    assert drift.returncode == 2 and b"drift" in drift.stderr and not drift.stdout
    assert run_register(source, png).returncode == 0
    with closing(sqlite3.connect(database)) as connection, connection:
        song_id, field_name, feature_version, roi_version, feature_hash = connection.execute(
            "SELECT song_id, field_name, feature_version, roi_version, feature_hash "
            "FROM result_text_features WHERE field_name='artist'"
        ).fetchone()
        connection.execute("UPDATE result_text_features SET canonical_artist_snapshot='Old Artist'")
    with pytest.raises(ValueError, match="canonical snapshot drift"):
        projection.build_review_projection(database, master)
    historical_id = catalog._result_text_feature_id(
        master_version="older", song_id=song_id, field_name=field_name,
        feature_version=feature_version, roi_version=roi_version, feature_hash=feature_hash,
    )
    with closing(sqlite3.connect(database)) as connection, connection:
        connection.execute(
            "UPDATE result_text_features SET feature_id=?, master_version='older' "
            "WHERE field_name='artist'",
            (historical_id,),
        )
        connection.execute("DELETE FROM result_text_features WHERE field_name='title'")
    unchanged = database.read_bytes()
    collision = run_register(source, result_png(title="Alpha with alternate pixels"))
    assert collision.returncode == 2 and b"collision" in collision.stderr and not collision.stdout
    assert database.read_bytes() == unchanged


def test_near_inventory_projects_unique_songs_and_reports_only_confirmed_feature_failures(
    source: tuple[Path, Path],
) -> None:
    master, database = source
    image = Path.cwd() / "data/jacket.png"
    Image.new("RGB", (64, 64), "#426785").save(image)
    references = {}
    for index in range(1, 5):
        song_id = f"song-{index}"
        observation_id = f"capture-{index}"
        row = ingest(database, master, image, observation_id=observation_id, seed=song_id)
        references[song_id] = row.reference_id
        catalog.apply_auto_confirmation_batch(
            database, master, [auto_confirmation_request(
                database, observation_id=observation_id, song_id=song_id,
            )], allow_unbound_master=True,
        )
    assert run_register(source, result_png()).returncode == 0
    result = projection.build_review_projection(database, master)
    inventory = result["near_jacket_inventory"]
    assert inventory["pair_count"] == 3
    assert inventory["song_count"] == 3
    assert inventory["incomplete_song_count"] == 2
    pair = inventory["pairs"][0]
    assert (pair["reference_id_a"], pair["reference_id_b"]) == (
        references["song-1"], references["song-2"]
    )
    assert pair["common_chart_signatures"] == [
        {"play_style": "SINGLE", "difficulty": "BASIC", "level": 1}
    ]
    assert result["release_readiness"]["near_m7_missing"] == {"count": 2, "status": "blocked"}
    for column, value, reason in [
        ("feature_extractor_version", "other", "unsupported_confirmed_extractor"),
        ("thumbnail_rgb_json", "[]", "invalid_confirmed_feature"),
    ]:
        with closing(sqlite3.connect(database)) as connection, connection:
            connection.execute(
                "UPDATE jacket_references SET feature_extractor_version=?",
                (catalog.FEATURE_EXTRACTOR_VERSION,),
            )
            connection.execute(f"UPDATE jacket_references SET {column}=?", (value,))
        result = projection.build_review_projection(database, master)
        assert result["near_jacket_inventory"] == {
            "status": "unavailable", "reason": reason, "threshold": 0.12,
            "pair_count": None, "song_count": None, "incomplete_song_count": None, "pairs": [],
        }
        assert result["release_readiness"]["near_m7_missing"] == {
            "count": None, "status": "unavailable",
        }
