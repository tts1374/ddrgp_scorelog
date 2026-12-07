from __future__ import annotations

import base64
import io
import itertools
import random
import time
from collections import Counter
from dataclasses import asdict, dataclass
from typing import Any

from PIL import Image

from tools.decisions_poc.inputs import Observation
from tools.vision_poc import jacket_reference_catalog, master_match, title_artist_evaluation

MODEL = "gemini-decision-1"
NONE_OF_THE_ABOVE = "NONE_OF_THE_ABOVE"
MAX_SONGS = 254
INPUT_USD_PER_MILLION = 0.10
MONTHLY_CREDIT_USD = 10


@dataclass
class Prediction:
    session_id: str
    observation_id: str
    expected_song_id: str
    negative: bool
    outcome: str = "api_error"
    top1_choice: str | None = None
    predicted_song_id: str | None = None
    top2_choice: str | None = None
    top1_probability: float | None = None
    top2_probability: float | None = None
    margin: float | None = None
    choice_confidence: float | None = None
    noul_yes_probability: float | None = None
    noul_no_probability: float | None = None
    noul_confidence: float | None = None
    choice_input_tokens: int | None = None
    noul_input_tokens: int | None = None
    input_tokens: int = 0
    api_error: str = ""
    ocr_outcome: str = "not_run"
    ocr_song_id: str | None = None


@dataclass(frozen=True)
class Threshold:
    choice: float
    margin: float
    noul_yes: float


THRESHOLDS = tuple(
    Threshold(*values)
    for values in itertools.product(
        (0.60, 0.80, 0.90, 0.95, 0.99), (0.20, 0.50, 0.80), (0.80, 0.85, 0.90, 0.95, 0.99)
    )
)


def build_pool(
    songs: dict[str, master_match.MasterSong],
    expected_song_id: str,
    pool_size: int,
    negative: bool,
    rng: random.Random,
) -> dict[str, str]:
    if not 1 <= pool_size <= MAX_SONGS:
        raise ValueError("--pool-size must be between 1 and 254 songs")
    if expected_song_id not in songs or NONE_OF_THE_ABOVE in songs:
        raise ValueError("the GP candidate IDs do not support this evaluation")
    distractor_count = pool_size if negative else pool_size - 1
    distractors = sorted(song_id for song_id in songs if song_id != expected_song_id)
    if len(distractors) < distractor_count:
        raise ValueError("M4 master DB has too few GP songs for --pool-size")
    selected = rng.sample(distractors, distractor_count)
    if not negative:
        selected.append(expected_song_id)
    rng.shuffle(selected)
    criteria = {song_id: _song_description(songs[song_id]) for song_id in selected}
    criteria[NONE_OF_THE_ABOVE] = "The pictured song is absent from the listed songs."
    return criteria


def _song_description(song: master_match.MasterSong) -> str:
    return f"Title: {song.title}\nArtist: {song.artist}"


def _multimodal_input(observation: Observation) -> list[dict[str, str]]:
    content = []
    labels = ("Song title", "Artist", "Jacket")
    for label, image in zip(labels, observation.image_parts, strict=True):
        content.extend(
            (
                {"type": "text", "text": label},
                {
                    "type": "image",
                    "mime_type": "image/png",
                    "data": base64.b64encode(image).decode(),
                },
            )
        )
    return content


def _answer(
    client: Any, content: list[dict[str, str]], question: dict[str, Any], *, delay: float
) -> Any:
    if delay > 0:
        time.sleep(delay)
    return client.decisions.create(
        model=MODEL,
        input=content,
        questions={"song": question},
        timeout=30.0,
    )


def _tokens(response: Any) -> int:
    value = response.usage.total_input_tokens
    if type(value) is not int or value < 0:
        raise ValueError("invalid usage")
    return value


def _probability(value: float) -> float:
    if isinstance(value, bool) or not 0 <= value <= 1:
        raise ValueError("invalid probability")
    return value


def _request_error(stage: str, exception: Exception) -> str:
    # SDK errors can include secrets. Use only a fixed reason and a validated integer status.
    for code in (
        getattr(exception, "code", None),
        getattr(exception, "status_code", None),
        getattr(getattr(exception, "response", None), "status_code", None),
    ):
        if type(code) is int and 100 <= code <= 599:
            return f"{stage} request failed (HTTP {code})"
    if isinstance(exception, TimeoutError) or type(exception).__name__ in {
        "TimeoutException",
        "ReadTimeout",
        "ConnectTimeout",
        "WriteTimeout",
        "PoolTimeout",
    }:
        return f"{stage} request timed out"
    return f"{stage} request failed"


def predict(
    client: Any,
    observation: Observation,
    criteria: dict[str, str],
    negative: bool,
    *,
    request_delay: float = 0.0,
    first_request: bool = True,
    rank_ties_by_id: bool = False,
) -> Prediction:
    row = Prediction(
        observation.session_id, observation.observation_id, observation.expected_song_id, negative
    )
    content = _multimodal_input(observation)
    try:
        response = _answer(
            client,
            content,
            {
                "type": "choice",
                "instructions": (
                    "Which listed song matches the song title, artist and jacket in the images? "
                    "Select NONE_OF_THE_ABOVE if the pictured song is absent."
                ),
                "criteria": criteria,
            },
            delay=0.0 if first_request else request_delay,
        )
    except Exception as exc:
        row.api_error = _request_error("choice", exc)
        return row

    try:
        row.choice_input_tokens = row.input_tokens = _tokens(response)
        choice = response.answers["song"]
        probabilities = choice.probabilities
        winner = choice.choice
        if (
            choice.type != "choice"
            or probabilities.keys() != criteria.keys()
            or winner not in criteria
        ):
            raise ValueError("invalid choice")
        for probability in probabilities.values():
            _probability(probability)
        remaining = sorted(key for key in criteria if key != winner)
        top2 = max(remaining, key=probabilities.__getitem__)
        if probabilities[winner] < probabilities[top2]:
            raise ValueError("winner does not have highest probability")
        if rank_ties_by_id:
            winner, top2 = sorted(criteria, key=lambda key: (-probabilities[key], key))[:2]
        row.choice_confidence = _probability(choice.confidence)
        row.top1_choice, row.top2_choice = winner, top2
        row.top1_probability, row.top2_probability = probabilities[winner], probabilities[top2]
        row.margin = row.top1_probability - row.top2_probability
    except (AttributeError, KeyError, TypeError, ValueError):
        row.api_error = "choice response missing or invalid"
        return row

    if winner == NONE_OF_THE_ABOVE:
        row.outcome = "negative_correct" if negative else "held"
        return row
    row.predicted_song_id = winner
    try:
        response = _answer(
            client,
            content,
            {
                "type": "noul",
                "instructions": (
                    "Do both the title and the artist shown in the text images match this song?\n"
                    f"{criteria[winner]}"
                ),
                "criteria": {
                    "true_description": "Both pictured text fields identify this song.",
                    "false_description": "Either field is different or cannot be verified.",
                },
            },
            delay=request_delay,
        )
    except Exception as exc:
        row.api_error = _request_error("noul", exc)
        return row

    try:
        row.noul_input_tokens = _tokens(response)
        row.input_tokens += row.noul_input_tokens
        noul = response.answers["song"]
        if noul.type != "noul":
            raise ValueError("invalid noul")
        row.noul_confidence = _probability(noul.confidence)
        row.noul_yes_probability = _probability(noul.noul)
        row.noul_no_probability = 1 - row.noul_yes_probability
    except (AttributeError, KeyError, TypeError, ValueError):
        row.api_error = "noul response missing or invalid"
        return row

    row.outcome = "correct" if not negative and winner == row.expected_song_id else "misidentified"
    return row


def compare_ocr(
    row: Prediction, source_png: bytes, master: jacket_reference_catalog.MasterIdentity
) -> None:
    method = title_artist_evaluation.METHOD_VERSIONS[0]
    try:
        with Image.open(io.BytesIO(source_png), formats=("PNG",)) as source:
            title = title_artist_evaluation.extract_field(source, "title", method)
            artist = title_artist_evaluation.extract_field(source, "artist", method)
    except (OSError, ValueError):
        row.ocr_outcome = "ocr_failed"
        return
    statuses = {title.status, artist.status}
    if "engine_unavailable" in statuses:
        row.ocr_outcome = "engine_unavailable"
    elif "ocr_failed" in statuses:
        row.ocr_outcome = "ocr_failed"
    elif statuses != {"ok"}:
        row.ocr_outcome = "held"
    else:
        resolution = jacket_reference_catalog.resolve_observation(master, title.raw, artist.raw)
        if resolution.status == "auto_confirmed" and resolution.song is not None:
            row.ocr_song_id = resolution.song.song_id
            row.ocr_outcome = (
                "correct" if row.ocr_song_id == row.expected_song_id else "misidentified"
            )
        else:
            row.ocr_outcome = "held"


def threshold_result(rows: list[Prediction], threshold: Threshold) -> dict[str, Any]:
    candidates = [
        row
        for row in rows
        if row.outcome in {"correct", "misidentified"}
        and row.top1_probability is not None
        and row.top1_probability >= threshold.choice
        and row.margin is not None
        and row.margin >= threshold.margin
        and row.noul_yes_probability is not None
        and row.noul_yes_probability >= threshold.noul_yes
    ]
    return {
        **asdict(threshold),
        "auto_candidates": len(candidates),
        "coverage": _rate(len(candidates), len(rows)),
        "correct": sum(row.outcome == "correct" for row in candidates),
        "misidentified": sum(row.outcome == "misidentified" for row in candidates),
        "negative_misidentified": sum(row.negative for row in candidates),
        "held": len(rows) - len(candidates) - sum(row.outcome == "api_error" for row in rows),
    }


def _rate(numerator: int, denominator: int) -> float | None:
    return numerator / denominator if denominator else None


def summarize(rows: list[Prediction], selected_count: int) -> dict[str, Any]:
    outcomes = Counter(row.outcome for row in rows)
    complete_choices = [row for row in rows if row.top1_choice is not None]
    positives = [row for row in complete_choices if not row.negative]
    negatives = [row for row in complete_choices if row.negative]
    paired = [row for row in positives if row.ocr_outcome in {"correct", "misidentified", "held"}]
    results = [threshold_result(rows, threshold) for threshold in THRESHOLDS]
    complete = len(rows) == selected_count and not outcomes["api_error"]
    zero_error_lines = [
        result for result in results if result["auto_candidates"] and result["misidentified"] == 0
    ]
    input_tokens = sum(row.input_tokens for row in rows)
    cost = input_tokens * INPUT_USD_PER_MILLION / 1_000_000
    return {
        "model": MODEL,
        "complete": complete,
        "selected_observations": selected_count,
        "attempted_observations": len(rows),
        "outcomes": dict(outcomes),
        "positive_choices": len(positives),
        "positive_top1_accuracy": _rate(
            sum(row.top1_choice == row.expected_song_id for row in positives), len(positives)
        ),
        "negative_choices": len(negatives),
        "negative_misidentification_rate": _rate(
            sum(row.top1_choice != NONE_OF_THE_ABOVE for row in negatives), len(negatives)
        ),
        "noul_answers": sum(row.noul_yes_probability is not None for row in rows),
        "thresholds": results,
        "best_zero_misidentification": (
            max(
                zero_error_lines,
                key=lambda result: (
                    result["auto_candidates"],
                    result["choice"],
                    result["margin"],
                    result["noul_yes"],
                ),
                default=None,
            )
            if complete and positives and negatives
            else None
        ),
        "ocr": {
            "method": title_artist_evaluation.METHOD_VERSIONS[0],
            "outcomes": dict(Counter(row.ocr_outcome for row in rows)),
            "paired_positive_count": len(paired),
            "paired_positive_ocr_accuracy": _rate(
                sum(row.ocr_outcome == "correct" for row in paired), len(paired)
            ),
            "paired_positive_decisions_accuracy": _rate(
                sum(row.top1_choice == row.expected_song_id for row in paired), len(paired)
            ),
        },
        "usage": {
            "input_tokens": input_tokens,
            "average_input_tokens_per_observation": _rate(input_tokens, len(rows))
            if complete
            else None,
            "output_tokens": 0,
            "estimated_cost_usd": cost,
            "estimated_cost_usd_per_observation": cost / len(rows) if complete and rows else None,
            "monthly_credit_usd": MONTHLY_CREDIT_USD,
            "monthly_credit_used_percent": cost / MONTHLY_CREDIT_USD * 100,
        },
    }
