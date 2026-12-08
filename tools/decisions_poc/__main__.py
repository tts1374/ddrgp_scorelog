from __future__ import annotations

import argparse
import csv
import json
import math
import os
import random
import sqlite3
import sys
from collections import Counter
from contextlib import closing
from dataclasses import asdict, fields
from pathlib import Path
from typing import Any
from zipfile import BadZipFile

from tools.decisions_poc import evaluation, inputs

REPO_ROOT = Path(__file__).resolve().parents[2]


def _parse_args(argv: list[str] | None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="Evaluate Gemini Decisions API song candidates.")
    parser.add_argument("--master-db", type=Path, default=Path("databases/ddrgp-master.sqlite"))
    parser.add_argument("--catalog-db", type=Path, default=Path("databases/jacket-catalog.sqlite"))
    parser.add_argument(
        "--session",
        type=Path,
        action="append",
        help="session directory, ZIP or parent of sessions (repeatable, default: collector root)",
    )
    parser.add_argument("--output", type=Path, required=True, help="new directory under data/")
    parser.add_argument("--limit", type=int, default=40, help="maximum observations (default: 40)")
    parser.add_argument("--pool-size", type=int, default=100, help="songs per question, 1–254")
    parser.add_argument("--negative-count", type=int, default=10, help="cases excluding the truth")
    parser.add_argument(
        "--request-delay", type=float, default=0.0, help="seconds between requests (default: 0.0)"
    )
    parser.add_argument("--seed", type=int, default=312, help="candidate sampling seed")
    args = parser.parse_args(argv)
    if args.limit < 1:
        parser.error("--limit must be positive")
    if not 1 <= args.pool_size <= evaluation.MAX_SONGS:
        parser.error("--pool-size must be between 1 and 254 songs")
    if not 0 <= args.negative_count <= args.limit:
        parser.error("--negative-count must be between zero and --limit")
    if not math.isfinite(args.request_delay) or args.request_delay < 0:
        parser.error("--request-delay must be a finite non-negative number of seconds")
    if not args.session:
        args.session = [Path("data/jacket_catalog_collector")]
    return args


def _output_path(output: Path, session_inputs: list[Path]) -> Path:
    data = REPO_ROOT / "data"
    output = output.resolve()
    if output == data or not output.is_relative_to(data):
        raise ValueError("--output must be a new subdirectory under the repository data/")
    protected = data / "jacket_catalog_collector"
    if (
        output.is_relative_to(protected)
        or output.is_relative_to(protected.resolve())
        or any(output.is_relative_to(path.resolve()) for path in session_inputs)
    ):
        raise ValueError("--output must be outside collector session inputs")
    if output.exists():
        raise ValueError("--output already exists; choose a new directory under data/")
    return output


def _client(api_key: str) -> Any:
    try:
        from google import genai
    except ImportError:
        raise ValueError("install the decisions extra to run the Gemini API evaluation") from None
    try:
        return genai.Client(
            api_key=api_key,
            vertexai=False,
            http_options={
                "api_version": "v1beta",
                "retry_options": {
                    "attempts": 5,
                    "initial_delay": 2.0,
                    "max_delay": 30.0,
                    "exp_base": 2.0,
                    "http_status_codes": [408, 429, 500, 502, 503, 504],
                },
            },
        )
    except Exception:
        raise ValueError("Gemini Decisions API client initialization failed") from None


def _format_rate(rate: float | None) -> str:
    return "n/a" if rate is None else f"{rate:.2%}"


def _counts(values: dict[str, int]) -> str:
    return ", ".join(f"{name}={count}" for name, count in sorted(values.items())) or "none"


def _render_report(summary: dict[str, Any]) -> str:
    state = "complete" if summary["complete"] else "incomplete"
    positives = summary["positive_choices"]
    negatives = summary["negative_choices"]
    top1 = _format_rate(summary["positive_top1_accuracy"])
    negative_rate = _format_rate(summary["negative_misidentification_rate"])
    ocr = summary["ocr"]
    ocr_accuracy = _format_rate(ocr["paired_positive_ocr_accuracy"])
    paired_accuracy = _format_rate(ocr["paired_positive_decisions_accuracy"])
    usage = summary["usage"]
    average_tokens = usage["average_input_tokens_per_observation"]
    average_cost = usage["estimated_cost_usd_per_observation"]
    best = summary["best_zero_misidentification"]
    lines = [
        "# Gemini Decisions API evaluation",
        "",
        f"- Run **{state}** with {summary['attempted_observations']} of "
        f"{summary['selected_observations']} selected observations attempted",
        f"- Pool of {summary['pool_size']} GP songs plus NONE_OF_THE_ABOVE",
        f"- Positive Top-1 accuracy **{top1}** ({positives} choice answers)",
        f"- Negative misidentification rate **{negative_rate}** ({negatives} choice answers)",
        f"- Decisions outcomes ({_counts(summary['outcomes'])})",
        f"- Noul answers {summary['noul_answers']}",
        f"- Skipped during selection ({_counts(summary['skipped_artifacts'])})",
        f"- API errors ({_counts(summary['api_errors'])})",
        "",
        "## M5c song-select title/artist OCR comparison",
        "",
        f"- OCR method `{ocr['method']}` ({_counts(ocr['outcomes'])})",
        f"- {ocr['paired_positive_count']} paired positive observations with OCR available",
        f"- Paired song ID accuracy **{ocr_accuracy}** OCR, **{paired_accuracy}** Decisions Top-1",
        "",
        "## Reported API usage",
        "",
        f"- {usage['input_tokens']} input tokens across choice and noul, 0 output tokens",
        f"- Mean input tokens per observation "
        f"{'n/a' if average_tokens is None else f'{average_tokens:.1f}'}",
        f"- Estimated total ${usage['estimated_cost_usd']:.8f}, "
        f"{usage['monthly_credit_used_percent']:.6f}% of the ${usage['monthly_credit_usd']} credit",
        "- Estimated per observation "
        + ("n/a" if average_cost is None else f"${average_cost:.8f}"),
        "",
        "## Automatic candidate thresholds",
        "",
        "Coverage is the share of attempted observations receiving a candidate. "
        "Errors are counted separately from holds. "
        "Every accepted song in a negative case counts as a misidentification.",
        "",
    ]
    if best:
        lines += [
            f"Highest tested coverage with zero misidentifications "
            f"**{_format_rate(best['coverage'])}** at choice ≥ {best['choice']:.2f}, "
            f"margin ≥ {best['margin']:.2f}, noul Yes ≥ {best['noul_yes']:.2f}.",
            "",
        ]
    else:
        lines += [
            "A zero-misidentification line with candidates requires a complete run containing "
            "both positive and negative cases, and at least one zero-error threshold.",
            "",
        ]
    lines += [
        "| Choice ≥ | Margin ≥ | Noul Yes ≥ | Coverage | Correct | Misidentified | "
        "Negative misidentified | Held |",
        "| ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |",
    ]
    lines.extend(
        f"| {item['choice']:.2f} | {item['margin']:.2f} | {item['noul_yes']:.2f} | "
        f"{_format_rate(item['coverage'])} | {item['correct']} | {item['misidentified']} | "
        f"{item['negative_misidentified']} | {item['held']} |"
        for item in summary["thresholds"]
    )
    return "\n".join(lines) + "\n"


def _write_reports(
    output: Path, predictions: list[evaluation.Prediction], summary: dict[str, Any]
) -> None:
    with (output / "predictions.csv").open("x", encoding="utf-8", newline="") as file:
        columns = [field.name for field in fields(evaluation.Prediction)]
        writer = csv.DictWriter(file, fieldnames=columns)
        writer.writeheader()
        writer.writerows(asdict(row) for row in predictions)
    with (output / "summary.json").open("x", encoding="utf-8") as file:
        file.write(json.dumps(summary, ensure_ascii=False, indent=2) + "\n")
    with (output / "report.md").open("x", encoding="utf-8") as file:
        file.write(_render_report(summary))


def main(argv: list[str] | None = None) -> int:
    args = _parse_args(argv)
    api_key = os.environ.get("GEMINI_API_KEY", "").strip()
    if not api_key:
        print("GEMINI_API_KEY must be set before running the evaluation.", file=sys.stderr)
        return 1
    try:
        sessions = inputs.session_paths(args.session)
        output = _output_path(args.output, [*args.session, *sessions])
        master = inputs.load_master(args.master_db)
        truth = inputs.load_truth(args.catalog_db)
        gp_songs = {song.song_id: song for song in master.songs if song.grand_prix_play_available}
        if len(gp_songs) < args.pool_size + bool(args.negative_count):
            raise ValueError("M4 master DB has too few GP songs for the requested candidate pool")
        if evaluation.NONE_OF_THE_ABOVE in gp_songs:
            raise ValueError("M4 master DB contains the reserved NONE_OF_THE_ABOVE option ID")
        observations, skipped = inputs.load_observations(sessions, truth, set(gp_songs), args.limit)
        if not observations:
            raise ValueError("no manual_confirmed GP observations with readable collector images")
        if args.negative_count > len(observations):
            raise ValueError("too few eligible observations for --negative-count")
        client = _client(api_key)
    except ValueError as exc:
        print(str(exc), file=sys.stderr)
        return 1
    except (OSError, BadZipFile, sqlite3.Error, RuntimeError) as exc:
        detail = f"{type(exc).__name__}: {exc}" if str(exc) else type(exc).__name__
        print(
            f"Could not open a database, collector session or output path ({detail}).",
            file=sys.stderr,
        )
        return 1

    rng = random.Random(args.seed)
    negatives = set(rng.sample(range(len(observations)), args.negative_count))
    predictions = []
    try:
        with closing(client):
            output.mkdir(parents=True, exist_ok=False)
            for index, observation in enumerate(observations):
                negative = index in negatives
                criteria = evaluation.build_pool(
                    gp_songs, observation.expected_song_id, args.pool_size, negative, rng
                )
                row = evaluation.predict(
                    client,
                    observation,
                    criteria,
                    negative,
                    request_delay=args.request_delay,
                    first_request=index == 0,
                )
                predictions.append(row)
                if row.api_error:
                    break
                evaluation.compare_ocr(row, observation.source_png, master)
        summary = evaluation.summarize(predictions, len(observations))
        summary.update(
            pool_size=args.pool_size,
            seed=args.seed,
            requested_limit=args.limit,
            requested_negative_count=args.negative_count,
            skipped_artifacts=dict(skipped),
            api_errors=dict(Counter(row.api_error for row in predictions if row.api_error)),
        )
        _write_reports(output, predictions, summary)
    except OSError:
        print("Could not create the evaluation reports at --output.", file=sys.stderr)
        return 1
    if not summary["complete"]:
        print(
            f"Evaluation stopped. {predictions[-1].api_error}. Partial reports saved.",
            file=sys.stderr,
        )
        return 1
    print(f"Evaluation complete. Reports written for {len(predictions)} observations.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
