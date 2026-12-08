from __future__ import annotations

import hashlib
import io
import json
import sqlite3
from collections import Counter
from collections.abc import Callable, Iterator
from contextlib import closing
from dataclasses import dataclass
from pathlib import Path, PurePosixPath
from zipfile import BadZipFile, ZipFile

from PIL import Image

from tools.vision_poc import jacket_reference_catalog, master_match, title_artist_evaluation

MANIFEST_VERSIONS = {"m5c-observation-manifest-v1", "m5c-observation-manifest-v2"}
MAX_ZIP_MEMBER_BYTES = 32 * 1024 * 1024


@dataclass(frozen=True)
class Observation:
    session_id: str
    observation_id: str
    expected_song_id: str
    source_png: bytes
    image_parts: tuple[bytes, bytes, bytes]


def open_read_only(path: Path) -> sqlite3.Connection:
    path = path.resolve(strict=True)
    # Read a closed DB snapshot without SQLite creating or updating WAL/SHM sidecars.
    for suffix in ("-wal", "-journal"):
        sidecar = path.with_name(path.name + suffix)
        if sidecar.exists() and sidecar.stat().st_size:
            raise ValueError("close the SQLite writers and use databases without pending journals")
    return sqlite3.connect(f"{path.as_uri()}?mode=ro&immutable=1", uri=True)


def load_master(path: Path) -> jacket_reference_catalog.MasterIdentity:
    with closing(open_read_only(path)) as connection:
        version = connection.execute(
            "SELECT value FROM master_metadata WHERE key = 'master_version'"
        ).fetchone()
        if version is None:
            raise ValueError("M4 master DB metadata is missing")
        songs = tuple(
            master_match.MasterSong(song_id, title, artist, bool(gp))
            for song_id, title, artist, gp in connection.execute(
                "SELECT song_id, title, artist, grand_prix_play_available "
                "FROM songs ORDER BY song_id"
            )
        )
        aliases = tuple(
            connection.execute("SELECT song_id, alias_title, alias_artist FROM song_aliases")
        )
    return jacket_reference_catalog.MasterIdentity(version[0], songs, aliases)


def load_truth(path: Path) -> dict[tuple[str, str, str], str]:
    truth: dict[tuple[str, str, str], str] = {}
    with closing(open_read_only(path)) as connection:
        for capture_id, crop_hash, extractor, song_id in connection.execute(
            """
            SELECT source_capture_id, source_image_hash, feature_extractor_version, song_id
            FROM jacket_references
            WHERE review_status = 'manual_confirmed'
              AND observation_status = 'unresolved' AND image_kind = 'jacket_crop'
              AND source_capture_id IS NOT NULL AND song_id IS NOT NULL
            """
        ):
            key = (capture_id, crop_hash, extractor)
            if key in truth and truth[key] != song_id:
                raise ValueError("M5b jacket reference catalog has conflicting observation labels")
            truth[key] = song_id
    return truth


def session_paths(inputs: list[Path]) -> list[Path]:
    paths = []
    for path in inputs:
        if path.is_file() and path.suffix.lower() == ".zip":
            paths.append(path)
        elif (path / "observations").is_dir():
            paths.append(path)
        elif path.is_dir():
            paths.extend(
                child
                for child in sorted(path.iterdir())
                if (child / "observations").is_dir()
                or (child.is_file() and child.suffix.lower() == ".zip")
            )
        else:
            raise ValueError("--session requires a collector session directory or ZIP archive")
    if not paths:
        raise ValueError("no collector sessions found at --session")
    # Preserve explicit input order. A directory used as a collection is sorted by name.
    return list(dict.fromkeys(path.resolve() for path in paths))


def _manifest_paths(
    session: Path,
) -> Iterator[tuple[str, PurePosixPath, Callable[[PurePosixPath], bytes]]]:
    if session.is_dir():

        def read_file(path: PurePosixPath) -> bytes:
            local_path = session.joinpath(*path.parts).resolve()
            if not local_path.is_relative_to(session):
                raise ValueError("collector artifact resolves outside its session")
            return local_path.read_bytes()

        for path in sorted(session.glob("observations/*/observation.json")):
            yield session.name, PurePosixPath(path.relative_to(session).as_posix()), read_file
        return

    with ZipFile(session) as archive:
        names = Counter(archive.namelist())

        def read_member(path: PurePosixPath) -> bytes:
            member_name = path.as_posix()
            if names[member_name] != 1:
                raise ValueError("collector ZIP member is missing or duplicated")
            info = archive.getinfo(member_name)
            if info.file_size > MAX_ZIP_MEMBER_BYTES:
                raise ValueError("collector ZIP member exceeds maximum uncompressed size")
            with archive.open(info) as stream:
                payload = stream.read(MAX_ZIP_MEMBER_BYTES + 1)
            if len(payload) > MAX_ZIP_MEMBER_BYTES:
                raise ValueError("collector ZIP member exceeds maximum uncompressed size")
            return payload

        for prefix in ((), (session.stem,)):
            for name in sorted(names):
                path = PurePosixPath(name)
                if (
                    name == path.as_posix()
                    and len(path.parts) == len(prefix) + 3
                    and path.parts[:-3] == prefix
                    and path.parts[-3] == "observations"
                    and path.parts[-2] != ".."
                    and path.name == "observation.json"
                ):
                    yield session.stem, path, read_member


def _png(image: Image.Image) -> bytes:
    with io.BytesIO() as buffer:
        image.save(buffer, format="PNG")
        return buffer.getvalue()


def _load_image(payload: bytes) -> Image.Image:
    with Image.open(io.BytesIO(payload), formats=("PNG",)) as image:
        return image.convert("RGB")


def load_observations(
    sessions: list[Path],
    truth: dict[tuple[str, str, str], str],
    gp_song_ids: set[str],
    limit: int,
) -> tuple[list[Observation], Counter[str]]:
    observations: list[Observation] = []
    skipped: Counter[str] = Counter()
    seen = set()
    for session in sessions:
        for session_id, path, read in _manifest_paths(session):
            observation_id = path.parent.name
            if observation_id in seen:
                skipped["duplicate"] += 1
                continue
            try:
                manifest = json.loads(read(path))
                if not isinstance(manifest, dict):
                    raise ValueError("collector manifest is not an object")
                if (
                    manifest.get("manifest_version") not in MANIFEST_VERSIONS
                    or manifest.get("session_id") != session_id
                    or manifest.get("observation_id") != observation_id
                    or manifest.get("source_image") != "source.png"
                    or manifest.get("jacket_crop") != "jacket-crop.png"
                    or manifest.get("roi_version")
                    != jacket_reference_catalog.SONG_SELECT_JACKET_ROI_VERSION
                ):
                    raise ValueError("collector manifest identity or files are invalid")
                key = (
                    observation_id,
                    manifest["jacket_crop_hash"],
                    manifest["feature_extractor_version"],
                )
                song_id = truth.get(key)
                if song_id not in gp_song_ids:
                    skipped["no_current_gp_manual_label"] += 1
                    continue
                source_bytes = read(path.with_name(manifest["source_image"]))
                crop_bytes = read(path.with_name(manifest["jacket_crop"]))
                if (
                    hashlib.sha256(source_bytes).hexdigest() != manifest["source_image_hash"]
                    or hashlib.sha256(crop_bytes).hexdigest() != manifest["jacket_crop_hash"]
                ):
                    raise ValueError("collector image hash mismatch")
                source = _load_image(source_bytes)
                jacket = _load_image(crop_bytes)
                if source.size != (manifest["source_width"], manifest["source_height"]):
                    raise ValueError("collector source image dimensions do not match manifest")
                title = source.crop(title_artist_evaluation._scaled_roi(source, "title"))
                artist = source.crop(title_artist_evaluation._scaled_roi(source, "artist"))
                if min(*title.size, *artist.size) <= 0:
                    raise ValueError("collector image is too small for the title/artist ROIs")
                parts = _png(title), _png(artist), _png(jacket)
            except (
                BadZipFile,
                Image.DecompressionBombError,
                OSError,
                KeyError,
                TypeError,
                ValueError,
            ):
                skipped["invalid_artifact"] += 1
                continue
            observations.append(
                Observation(session_id, observation_id, song_id, source_bytes, parts)
            )
            seen.add(observation_id)
            if len(observations) == limit:
                return observations, skipped
    return observations, skipped
