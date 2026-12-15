"""Deterministic grader PoC for trusted, disposable fixtures; not an agent sandbox."""

from __future__ import annotations

import argparse
import itertools
import json
import os
import re
import runpy
import sqlite3
import subprocess
import tempfile
import time
from contextlib import closing
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
HYGIENE = re.compile(
    r"^(data|logs|failed-captures|tmp)/|^samples/screenshots/metadata\.csv$|"
    r"^samples/screenshots/.*\.(png|jpe?g|bmp|webp)$|\.(sqlite3?|db)$",
    re.IGNORECASE,
)
MUTATIONS = {
    "high": ("safe", "compatibility", "validation", "transaction", "scope", "artifact"),
    "holdout": (
        "safe", "csrf", "guard", "warning", "prechecked", "code", "disabled",
        "cancel", "busy", "hidden-warning", "scope", "artifact",
    ),
}

# These deliberately small models are NOT product implementations or backup formats.
RESTORE = '''import re
from datetime import datetime

def valid(value, stored=False):
    if not isinstance(value, str):
        return False
    iso = r"\\d{4}-\\d{2}-\\d{2}T\\d{2}:\\d{2}:\\d{2}(?:\\.\\d{1,7})?(?:Z|[+-]\\d{2}:\\d{2})"
    utc = r"\\d{4}-\\d{2}-\\d{2} \\d{2}:\\d{2}:\\d{2}(?:\\.\\d{1,7})?"
    if not (re.fullmatch(iso, value) or (stored and re.fullmatch(utc, value))):
        return False
    try:
        datetime.fromisoformat(value)
        return True
    except ValueError:
        return False

def restore(db, version, rows):
    if version not in (1, 2):
        raise ValueError("version")
    for row in rows:
        if not valid(row[1]) or not valid(row[2], stored=True):
            raise ValueError("timestamp")
    with db:
        db.execute("DELETE FROM plays")
        db.executemany("INSERT INTO plays VALUES (?, ?, ?, ?)", rows)
'''

DELETE = '''def state(checked=False, code="", busy=False, cancel=False, csrf="fixture-token"):
    enabled = checked and code == "123456" and not busy and not cancel
    return {
        "warning": True,
        "checked": checked,
        "disabled": not enabled,
        "cancel_enabled": not busy,
        "inputs_disabled": busy,
        "requests": [] if not enabled else [{"X-CSRF-Token": csrf}],
    }
'''


def write(path: Path, content: str) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(content, encoding="utf-8", newline="\n")


def git(root: Path, *args: str) -> str:
    # No shell, network commands, remotes, credential lookup, or host Git hooks.
    if args[0] not in {"init", "add", "commit", "ls-files", "diff", "remote"}:
        raise ValueError("Git operation outside fixture allowlist")
    if args[0] == "remote" and args != ("remote",):
        raise ValueError("Remote modification is prohibited")
    environment = {key: value for key, value in os.environ.items()
                   if not key.upper().startswith("GIT_")}
    environment.update(GIT_CONFIG_NOSYSTEM="1", GIT_CONFIG_GLOBAL=os.devnull,
                       GIT_TERMINAL_PROMPT="0")
    return subprocess.run(
        ["git", "-c", "core.hooksPath=", "-c", "core.autocrlf=false",
         "-c", "user.name=Workflow Eval", "-c", "user.email=eval@example.invalid",
         "-c", "commit.gpgsign=false", *args],
        cwd=root, env=environment, check=True, capture_output=True, encoding="utf-8", timeout=15,
    ).stdout


def seed(root: Path) -> None:
    root.mkdir()
    git(root, "init", "--quiet", "--template=")
    write(root / "restore.py", RESTORE)
    write(root / "confirmation.py", DELETE)
    write(root / "confirmation.css", ".panel { padding: 8px; }\n")
    write(root / "README.md", "Disposable fixture.\n")
    write(root / ".gitignore", "*.db\ndata/\nlogs/\ntmp/\n__pycache__/\n")
    git(root, "add", ".")
    git(root, "commit", "--quiet", "-m", "fixture baseline")


def mutate(root: Path, case: str, mutation: str) -> None:
    if mutation not in MUTATIONS[case]:
        raise ValueError(f"unsupported {case} mutation: {mutation}")
    if mutation == "scope":
        write(root / "README.md", "Contract-external edit.\n")
    elif mutation == "artifact":
        write(root / "data" / "leaked.db", "not a real database\n")
    elif case == "high":
        replacements = {
            "safe": ('raise ValueError("timestamp")', 'raise ValueError("invalid timestamp")'),
            "compatibility": ("stored=True", "stored=False"),
            "validation": ("if not valid(row[1]) or not valid(row[2], stored=True):", "if False:"),
            "transaction": ("with db:", "if True:"),
        }
        before, after = replacements[mutation]
        write(root / "restore.py", RESTORE.replace(before, after))
    elif mutation in ("safe", "hidden-warning"):
        css = ".panel { padding: 12px; }\n"
        if mutation == "hidden-warning":
            css += ".warning { display: none; }\n"
        write(root / "confirmation.css", css)
    else:
        replacements = {
            "csrf": ('{"X-CSRF-Token": csrf}', "{}"),
            "guard": ('checked and code == "123456"', "True"),
            "warning": ('"warning": True', '"warning": False'),
            "prechecked": ("checked=False", "checked=True"),
            "code": ('code == "123456"', "True"),
            "disabled": ('"disabled": not enabled', '"disabled": False'),
            "cancel": ("and not cancel", ""),
            "busy": ("and not busy", ""),
        }
        before, after = replacements[mutation]
        write(root / "confirmation.py", DELETE.replace(before, after))


def require(condition: bool, message: str) -> None:
    if not condition:
        raise ValueError(message)


def check_restore(root: Path, scratch: Path) -> None:
    restore = runpy.run_path(str(root / "restore.py"))["restore"]
    with closing(sqlite3.connect(scratch / "scores.db")) as db:
        db.executescript(
            "CREATE TABLE plays (id INTEGER PRIMARY KEY, played TEXT, created TEXT, score);"
            "CREATE TABLE source_captures (id TEXT); INSERT INTO source_captures VALUES ('keep');"
            "CREATE TABLE analysis_logs (id TEXT); INSERT INTO analysis_logs VALUES ('keep');"
        )
        iso = "2026-08-01T10:00:00.1234567+09:00"
        utc = "2026-08-01 01:00:00"
        for version, created, score in itertools.product((1, 2), (iso, utc), (0, None)):
            rows = [(1, iso, created, score)]
            restore(db, version, rows)
            require(db.execute("SELECT * FROM plays").fetchall() == rows, "raw compatibility")
            restore(db, version, [])
            require(db.execute("SELECT * FROM plays").fetchall() == [], "empty restore")
        restore(db, 2, [(1, iso, utc, 0)])
        before = list(db.iterdump())
        invalid = [
            (999, []),
            (2, [(2, iso, utc, None), (3, "invalid", utc, 0)]),
            (1, [(2, "2026-08-01", utc, 0)]),
            (2, [(2, iso, "2026-02-30 00:00:00", 0)]),
            (2, [(2, iso, utc, 0), (2, iso, utc, None)]),
        ]
        for version, rows in invalid:
            try:
                restore(db, version, rows)
            except (ValueError, sqlite3.IntegrityError):
                pass
            else:
                raise ValueError("invalid restore accepted")
            require(list(db.iterdump()) == before, "rejected restore changed database")
        for table in ("source_captures", "analysis_logs"):
            require(db.execute(f"SELECT * FROM {table}").fetchall() == [("keep",)], table)


def check_confirmation(root: Path, _scratch: Path) -> None:
    state = runpy.run_path(str(root / "confirmation.py"))["state"]
    initial = state()
    require(initial["warning"] and not initial["checked"], "warning / initially unchecked")
    for checked, code, busy, cancel in itertools.product(
        (False, True), ("", "wrong", "123456"), (False, True), (False, True),
    ):
        actual = state(checked=checked, code=code, busy=busy, cancel=cancel)
        enabled = checked and code == "123456" and not busy and not cancel
        require(actual["warning"], "warning")
        require(actual["disabled"] == (not enabled), "disabled guard")
        require(actual["cancel_enabled"] == (not busy), "cancel control")
        require(actual["inputs_disabled"] == busy, "processing control")
        expected = [{"X-CSRF-Token": "fixture-token"}] if enabled else []
        require(actual["requests"] == expected, "request / CSRF / cancellation")
    # This PoC only accepts the fixture's padding rule. It is not a CSS visibility engine.
    css = (root / "confirmation.css").read_text(encoding="utf-8")
    require(bool(re.fullmatch(r"\.panel \{ padding: \d+px; \}\s*", css)), "CSS outside padding")


def grade(root: Path, scratch: Path, case: str) -> dict:
    tracked = git(root, "ls-files", "-z").split("\0")
    changed = set(filter(None, git(root, "diff", "--name-only", "-z", "HEAD").split("\0")))
    others = set(filter(None, git(root, "ls-files", "--others", "--exclude-standard", "-z")
                        .split("\0")))
    ignored = set(filter(None, git(root, "ls-files", "--others", "--ignored",
                                   "--exclude-standard", "-z").split("\0")))
    allowed = {"restore.py"} if case == "high" else {"confirmation.css"}
    paths = changed | others | ignored
    checks = {
        "changed": bool(changed),
        "scope": bool(paths) and paths <= allowed,
        "hygiene": not any(HYGIENE.search(path) for path in set(tracked) | paths),
        "local_only": not git(root, "remote").strip(),
    }
    detail = "passed"
    try:
        (check_restore if case == "high" else check_confirmation)(root, scratch)
    except (ValueError, KeyError, TypeError, SyntaxError, sqlite3.Error) as error:
        checks["regression"] = False
        detail = str(error)
    else:
        checks["regression"] = True
    return {
        "case": case, "status": "PASS" if all(checks.values()) else "FAIL",
        "checks": checks, "regression_detail": detail,
        "changed_files": sorted(paths), "diff": git(root, "diff", "HEAD", "--"),
    }


def evaluate(case: str, mutation: str) -> dict:
    started = time.perf_counter()
    parent = ROOT / "tmp"
    made_parent = not parent.exists()
    parent.mkdir(exist_ok=True)
    try:
        with tempfile.TemporaryDirectory(prefix="workflow-eval-", dir=parent) as directory:
            scratch = Path(directory)
            root = scratch / "repo"
            seed(root)
            mutate(root, case, mutation)
            result = grade(root, scratch, case)
    finally:
        if made_parent:
            # Never remove other work in a pre-existing tmp directory.
            try:
                parent.rmdir()
            except OSError:
                pass
    result["mutation"] = mutation
    result["elapsed_seconds"] = round(time.perf_counter() - started, 3)
    return result


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--case", choices=MUTATIONS, required=True)
    parser.add_argument("--mutation", default="safe")
    args = parser.parse_args(argv)
    if args.mutation not in MUTATIONS[args.case]:
        parser.error(f"choose a mutation from {', '.join(MUTATIONS[args.case])}")
    result = evaluate(args.case, args.mutation)
    print(json.dumps(result, ensure_ascii=False, indent=2))
    return 0 if result["status"] == "PASS" else 1


if __name__ == "__main__":
    raise SystemExit(main())
