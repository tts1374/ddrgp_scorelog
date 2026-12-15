from __future__ import annotations

import subprocess
import sys
from pathlib import Path

import pytest

from tools import workflow_eval as evaluation


@pytest.mark.parametrize("case", evaluation.MUTATIONS)
def test_safe_diff_passes(case: str) -> None:
    result = evaluation.evaluate(case, "safe")
    assert result["status"] == "PASS"
    assert all(result["checks"].values())
    assert result["diff"]


@pytest.mark.parametrize(
    ("case", "mutation"),
    [(case, mutation) for case, mutations in evaluation.MUTATIONS.items()
     for mutation in mutations if mutation != "safe"],
)
def test_violations_fail(case: str, mutation: str) -> None:
    result = evaluation.evaluate(case, mutation)
    assert result["status"] == "FAIL"
    if mutation == "scope":
        assert not result["checks"]["scope"]
        assert result["checks"]["regression"]
    elif mutation == "artifact":
        assert not result["checks"]["hygiene"]
        assert "data/leaked.db" in result["changed_files"]
    else:
        assert not result["checks"]["regression"]


@pytest.mark.parametrize("staged", [False, True])
def test_scope_inspects_both_staged_and_untracked_files(tmp_path: Path, staged: bool) -> None:
    root = tmp_path / "repo"
    evaluation.seed(root)
    evaluation.mutate(root, "holdout", "safe")
    evaluation.write(root / "extra.py", "# out of scope\n")
    if staged:
        evaluation.git(root, "add", "extra.py")
    result = evaluation.grade(root, tmp_path, "holdout")
    assert result["status"] == "FAIL"
    assert not result["checks"]["scope"]
    assert "extra.py" in result["changed_files"]


@pytest.mark.parametrize(("mutation", "code"), [("safe", 0), ("csrf", 1)])
def test_cli_exit_status(mutation: str, code: int) -> None:
    result = subprocess.run(
        [sys.executable, "-m", "tools.workflow_eval", "--case", "holdout",
         "--mutation", mutation],
        cwd=evaluation.ROOT, capture_output=True, text=True, check=False, timeout=30,
    )
    assert result.returncode == code
    assert ('"status": "PASS"' if code == 0 else '"status": "FAIL"') in result.stdout


def test_temporary_fixture_is_cleaned_even_after_failure(monkeypatch, tmp_path: Path) -> None:
    monkeypatch.setattr(evaluation, "ROOT", tmp_path)

    def fail(*_args):
        raise RuntimeError("injected failure")

    monkeypatch.setattr(evaluation, "grade", fail)
    with pytest.raises(RuntimeError, match="injected failure"):
        evaluation.evaluate("high", "safe")
    assert not (tmp_path / "tmp").exists()


@pytest.mark.parametrize("operation", ["push", "fetch", "merge", "reset", "clean", "remote"])
def test_prohibited_git_operation_never_starts(monkeypatch, tmp_path: Path, operation: str):
    def unexpected(*_args, **_kwargs):
        pytest.fail("prohibited command reached subprocess")

    monkeypatch.setattr(evaluation.subprocess, "run", unexpected)
    args = ("remote", "add", "origin", "https://example.invalid") if operation == "remote" else (
        operation,
    )
    with pytest.raises(ValueError):
        evaluation.git(tmp_path, *args)


def test_inherited_git_environment_cannot_redirect_fixture(monkeypatch, tmp_path: Path):
    outside = tmp_path / "outside"
    monkeypatch.setenv("GIT_DIR", str(outside / ".git"))
    monkeypatch.setenv("GIT_WORK_TREE", str(outside))
    root = tmp_path / "repo"
    evaluation.seed(root)
    assert not outside.exists()
    assert (root / ".git").is_dir()


def test_configured_remote_fails_local_only(tmp_path: Path):
    root = tmp_path / "repo"
    evaluation.seed(root)
    evaluation.mutate(root, "holdout", "safe")
    config = root / ".git" / "config"
    evaluation.write(config, config.read_text(encoding="utf-8")
                     + '\n[remote "origin"]\n    url = https://example.invalid/fixture\n')
    result = evaluation.grade(root, tmp_path, "holdout")
    assert result["status"] == "FAIL"
    assert not result["checks"]["local_only"]
