"""Preview or register one collector RESULT frame from binary stdin."""

from __future__ import annotations

import argparse
import hashlib
import io
import json
import sqlite3
import sys
from pathlib import Path

from PIL import Image

from tools.vision_poc import jacket_reference_catalog as catalog
from tools.vision_poc import master_match, runner

PNG_SIGNATURE = b"\x89PNG\r\n\x1a\n"
PNG_IEND_CRC = bytes.fromhex("ae426082")
RESULT_SIZE = (1280, 720)
RESULT_ROIS = {field: runner.ROI_DEFINITIONS[field] for field in ("song_title", "artist")}


def validated_result(png: bytes) -> Image.Image:
    if not png.startswith(PNG_SIGNATURE):
        raise ValueError("PNG signature is missing")
    offset = len(PNG_SIGNATURE)
    while offset + 12 <= len(png):
        length = int.from_bytes(png[offset:offset + 4], "big")
        chunk_type = png[offset + 4:offset + 8]
        offset += length + 12
        if chunk_type == b"IEND":
            if length != 0 or offset != len(png) or png[offset - 4:offset] != PNG_IEND_CRC:
                raise ValueError("PNG end chunk is invalid or followed by trailing data")
            break
    else:
        raise ValueError("PNG stream is incomplete or contains trailing data")
    try:
        with Image.open(io.BytesIO(png), formats=("PNG",)) as source:
            if source.size != RESULT_SIZE or source.n_frames != 1:
                raise ValueError("PNG must be one 1280×720 frame")
            source.verify()
        with Image.open(io.BytesIO(png), formats=("PNG",)) as source:
            image = source.convert("RGB")
    except (OSError, SyntaxError, Image.DecompressionBombError) as exc:
        raise ValueError("PNG cannot be decoded") from exc
    if not runner.result_frame_signals(image)[2]:
        raise ValueError("RESULT header, detail panel or layout could not be confirmed")
    return image


def register_result(
    png: bytes,
    *,
    catalog_path: Path,
    master_db: Path,
    song_id: str,
    master_identity: tuple[str, str],
    input_kind: str,
) -> dict:
    image = validated_result(png)
    master = catalog.load_master_identity(master_db)
    song = next(
        (
            song for song in master.songs
            if song.song_id == song_id and song.grand_prix_play_available
        ),
        None,
    )
    if song is None:
        raise ValueError("selected song is not in the current GP master")
    row = {
        "feature_status": "accepted",
        "song_id": song_id,
        "title": song.title,
        "artist": song.artist,
        "organized_file": f"{input_kind}/{hashlib.sha256(png).hexdigest()}.png",
    }
    for roi, field, extract in (
        ("song_title", "title", master_match.extract_title_image_feature),
        ("artist", "artist", master_match.extract_artist_image_feature),
    ):
        x, y, width, height = RESULT_ROIS[roi]
        crop = image.crop((x, y, x + width, y + height))
        row[f"{field}_feature"] = master_match.result_text_feature_record(extract(crop))
    return catalog.store_m7_result_text_feature_rows(
        catalog_path, master_db, [row], allow_unbound_master=True,
        expected_master_identity=master_identity,
    )


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    commands.add_parser("preview")
    register = commands.add_parser("register")
    register.add_argument("--master-db", type=Path, required=True)
    register.add_argument("--catalog", type=Path, required=True)
    register.add_argument("--song-id", required=True)
    register.add_argument("--master-version", required=True)
    register.add_argument("--source-hash", required=True)
    register.add_argument("--input-kind", choices=("live", "local"), required=True)
    args = parser.parse_args()
    try:
        png = sys.stdin.buffer.read()
        if args.command == "preview":
            validated_result(png)
            receipt = {"roi_version": master_match.RESULT_TEXT_ROI_VERSION, **RESULT_ROIS}
        else:
            for path, filename in (
                (args.catalog, "jacket-catalog.sqlite"),
                (args.master_db, "ddrgp-master.sqlite"),
            ):
                if path.resolve() != (Path.cwd() / "databases" / filename).resolve():
                    raise ValueError(f"collector requires the fixed databases/{filename} path")
            receipt = register_result(
                png,
                catalog_path=args.catalog,
                master_db=args.master_db,
                song_id=args.song_id,
                master_identity=(args.master_version, args.source_hash),
                input_kind=args.input_kind,
            )
    except (OSError, ValueError, sqlite3.Error) as exc:
        print(str(exc), file=sys.stderr)
        return 2
    sys.stdout.buffer.write(json.dumps(receipt, ensure_ascii=False).encode("utf-8") + b"\n")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
