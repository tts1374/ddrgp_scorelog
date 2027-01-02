from __future__ import annotations

import hashlib
import json
import sqlite3
from dataclasses import replace
from html import escape
from pathlib import Path

import pytest

from master import builder
from master import inspect as master_inspect
from master.identity_registry import SongIdentityRegistry, stable_identity_id_v1


def test_unregistered_report_collects_all_slots_and_similar_candidates() -> None:
    html = FIXTURE_HTML
    official = """<table><tr><th>タイトル</th><th>アーティスト</th><th>グランプリプレー</th></tr>
    <tr><td>MAKE IT BETTER</td><td>mitsu-O!</td><td>〇</td></tr></table>
    <div class="m_title">EXTRA STAGE専用楽曲</div>
    <table><tr><th>タイトル</th><th>アーティスト</th></tr><tr><td>Extra</td><td>A</td></tr></table>
    <div class="m_title">FINAL STAGE専用楽曲</div>
    <table><tr><th>タイトル</th><th>アーティスト</th></tr><tr><td>Final</td><td>A</td></tr></table>
    <table><tr><th>タイトル</th><th>アーティスト</th><th>アーケード ノーマルプレー</th></tr>
    <tr><td>Arcade</td><td>A</td><td>〇</td></tr></table>"""
    registry = SongIdentityRegistry({("MAKE IT BETTER!", "Other"): "song_0000000000000001"})
    report = builder.collect_unregistered_report(html, html, official, registry)
    by_title = {s["title"]: s for s in report["songs"]}
    song = by_title["MAKE IT BETTER"]
    assert song["official_slots"] == ["GP 表"]
    assert song["grand_prix_play_available"]
    assert song["similar_existing_songs"][0]["song_id"] == "song_0000000000000001"
    assert song["recommended_mode"] is None
    assert song["version"] and song["source_version"] and song["bpm"] == "119"
    assert len(report["songs"]) == len(by_title) > 1
    assert any(s["official_slots"] == ["未掲載"] for s in report["songs"])
    # Reuse a Wiki row to check non-GP tables without promoting them to official-only songs.
    for name, slot in [
        ("Extra", "EXTRA STAGE 表"),
        ("Final", "FINAL STAGE 表"),
        ("Arcade", "アーケード表"),
    ]:
        source = html.replace("MAKE IT BETTER", name).replace("mitsu-O!", "A")
        row = next(
            s
            for s in builder.collect_unregistered_report(source, source, official, registry)[
                "songs"
            ]
            if s["title"] == name
        )
        assert row["official_slots"] == [slot]
        assert not row["grand_prix_play_available"]
        assert row["recommended_mode"] == "new"


def test_unregistered_report_preserves_exact_title_similarity_reason() -> None:
    registry = SongIdentityRegistry(
        {
            ("MAKE IT BETTER", "Other Artist"): "song_0000000000000001",
            ("MAKE IT BETTER X", "Other Artist"): "song_0000000000000001",
        }
    )
    report = builder.collect_unregistered_report(
        FIXTURE_HTML, FIXTURE_HTML, OFFICIAL_FIXTURE_HTML, registry
    )
    song = next(s for s in report["songs"] if s["title"] == "MAKE IT BETTER")
    assert len(song["similar_existing_songs"]) == 1
    assert song["similar_existing_songs"][0]["song_id"] == "song_0000000000000001"
    assert song["similar_existing_songs"][0]["reason"] == "曲名一致・表記差候補"


def test_report_path_cannot_overwrite_registry_or_database(tmp_path: Path) -> None:
    path = tmp_path / "protected"
    path.write_bytes(b"original")
    for option in ("--output", "--identity-registry", "--input"):
        with pytest.raises(SystemExit):
            builder.main([option, str(path), "--unregistered-report", str(path)])
        assert path.read_bytes() == b"original"


def test_main_stops_before_ddrworld_and_preserves_output_on_unregistered(
    tmp_path, monkeypatch
) -> None:
    source = tmp_path / "source.html"
    source.write_text(FIXTURE_HTML, encoding="utf-8")
    official = tmp_path / "official.html"
    official.write_text(
        "<table><tr><th>タイトル</th><th>アーティスト</th><th>グランプリプレー</th></tr>"
        "<tr><td>Official only fixture</td><td>A</td><td>〇</td></tr></table>",
        encoding="utf-8",
    )
    registry = tmp_path / "registry.json"
    registry.write_text(
        '{"schema_version":1,"identity_contract":"stable_identity_id_v1","songs":[]}',
        encoding="utf-8",
    )

    def forbidden():
        pytest.fail("DDR WORLD must not be fetched")

    monkeypatch.setattr(builder, "fetch_ddrworld_source", forbidden)
    output, report = tmp_path / "master.sqlite", tmp_path / "report.json"
    args = [
        "--input",
        str(source),
        "--new-song-input",
        str(source),
        "--official-input",
        str(official),
        "--identity-registry",
        str(registry),
        "--output",
        str(output),
        "--unregistered-report",
        str(report),
    ]
    assert builder.main(args) != 0
    assert not output.exists()
    result = json.loads(report.read_text(encoding="utf-8"))
    assert len(result["songs"]) > 1
    assert any(s["title"] == "Official only fixture" for s in result["songs"])
    output.write_bytes(b"existing master")
    assert builder.main(args) != 0
    assert output.read_bytes() == b"existing master"


EXPECTED_CONFIRMED_CHALLENGE_LEVELS = {
    "7 Colors": (16, 16),
    "Ace out": (14, 14),
    "ALPACORE": (17, 17),
    "BE LOVIN": (15, 15),
    "BITTER CHOCOLATE STRIKER": (18, 18),
    "Bloody Tears(IIDX EDITION)": (16, 16),
    "CaptivAte～誓い～": (15, 15),
    "Come Back To Me": (16, 16),
    "CyberConnect": (17, 17),
    "DIGITALIZER": (18, 18),
    "Din Don Dan (にじさんじダンス部 ver.)": (16, 16),
    "Draw the Savage": (15, 14),
    "DROP THE BOMB": (14, 14),
    "FIRE": (16, 16),
    "GENOM SCREAMS": (15, 16),
    "Give Me": (16, 16),
    "Glitch Angel": (18, 18),
    "Going Hypersonic": (17, 17),
    "Golden Arrow": (17, 17),
    "Good Looking": (17, 18),
    "Harmonia": (16, 16),
    "In The Breeze": (14, 14),
    "La Bamba": (13, 13),
    "Lightspeed": (18, 18),
    "MUTEKI BUFFALO": (17, 17),
    "New Era": (18, 18),
    "PARANOIA EVOLUTION": (18, 18),
    "Rampage Hero": (17, 17),
    "rainbow flyer": (16, 16),
    "Run The Show": (16, 16),
    "Saturday Night Love": (12, 12),
    "Starlight in the Snow": (16, 16),
    "Step This Way": (17, 17),
    "STOMP!!": (17, 17),
    "Superior MAXXX": (19, 19),
    "Take A Step Forward": (15, 15),
    "The World Ends Now": (18, 18),
    "THE SHINING POLARIS": (12, 12),
    "Touch My Body": (14, 14),
    "True Blue": (17, 17),
    "Votum stellarum -forest #25 DDR RMX-": (17, 17),
    "Yuni's Nocturnal Days": (18, 18),
    "クリムゾンゲイト": (16, 16),
    "パ→ピ→プ→Yeah!": (15, 16),
    "和風インザ洋風": (17, 17),
    "打打打打打打打打打打 (にじさんじダンス部 ver.)": (16, 16),
    "灼熱Beach Side Bunny": (18, 18),
    "華爛漫 -Flowers-": (14, 14),
}

FIXTURE_HTML = """
<!doctype html>
<html>
<body>
<table class="style_table">
  <tr>
    <td rowspan="2">分類</td>
    <td rowspan="2">曲名</td>
    <td rowspan="2">アーティスト</td>
    <td rowspan="2">出典</td>
    <td rowspan="2">BPM</td>
    <td rowspan="2">MV/St</td>
    <td colspan="5">SINGLE</td>
    <td colspan="4">DOUBLE</td>
  </tr>
  <tr>
    <td>Be</td><td>Ba</td><td>Di</td><td>Ex</td><td>Ch</td>
    <td>Ba</td><td>Di</td><td>Ex</td><td>Ch</td>
  </tr>
  <tr><td colspan="15">DDR 1st</td></tr>
  <tr>
    <td>F 譜2</td><td>MAKE IT BETTER</td><td>mitsu-O!</td>
    <td>DDR 1st IR ver.</td><td>119</td><td>-</td>
    <td>3</td><td>7</td><td>9</td><td>11</td><td>14</td>
    <td>7</td><td>9</td><td>11</td><td>14</td>
  </tr>
  <tr>
    <td></td><td>PARANOiA</td><td>180 (169-183)</td>
    <td>DDR 1st</td><td>180</td><td>○</td>
    <td>4</td><td>8</td><td>9</td><td>11</td><td>-</td>
    <td>8</td><td>13</td><td>11</td><td>-</td>
  </tr>
</table>
<table class="style_table">
  <tr>
    <td rowspan="2">分類</td>
    <td rowspan="2">曲名</td>
    <td rowspan="2">アーティスト</td>
    <td rowspan="2">出典</td>
    <td rowspan="2">BPM</td>
    <td rowspan="2">MV/St</td>
    <td colspan="5">SINGLE</td>
    <td colspan="4">DOUBLE</td>
  </tr>
  <tr>
    <td>Be</td><td>Ba</td><td>Di</td><td>Ex</td><td>Ch</td>
    <td>Ba</td><td>Di</td><td>Ex</td><td>Ch</td>
  </tr>
  <tr><td colspan="15">DanceDanceRevolution WORLD</td></tr>
  <tr>
    <td>GP37</td><td>踊るフィーバーロボ Eu-Robot mix</td>
    <td>D&amp;E&amp;Y Rmx by kors k as disconation</td>
    <td>pop'n 17 THE MOVIE／フィーバーロボREMIX</td><td>163</td><td>-</td>
    <td>3</td><td>7</td><td>12</td><td>16</td><td>-</td>
    <td>8</td><td>12</td><td>16</td><td>-</td>
  </tr>
</table>
</body>
</html>
"""

EDGE_FIXTURE_HTML = """
<!doctype html>
<html>
<body>
<table class="style_table">
  <tr>
    <td rowspan="2">分類</td>
    <td rowspan="2">曲名</td>
    <td rowspan="2">アーティスト</td>
    <td rowspan="2">出典</td>
    <td rowspan="2">BPM</td>
    <td rowspan="2">MV/St</td>
    <td colspan="5">SINGLE</td>
    <td colspan="4">DOUBLE</td>
  </tr>
  <tr>
    <td>Be</td><td>Ba</td><td>Di</td><td>Ex</td><td>Ch</td>
    <td>Ba</td><td>Di</td><td>Ex</td><td>Ch</td>
  </tr>
  <tr><td colspan="15">DDR Edge Cases</td></tr>
  <tr>
    <td>削 GP99</td><td>LIMITED TEST</td><td>Unit A</td>
    <td>DDR GP Test Pack</td><td>150</td><td>-</td>
    <td>10(旧9)</td><td>[SA] 12</td><td>10;</td><td>-</td><td>-</td>
    <td>-</td><td>-</td><td>-</td><td>-</td>
  </tr>
  <tr>
    <td></td><td>SIDE ONLY</td><td>Same Unit</td>
    <td>DDR GP Test Pack</td><td>140</td><td>-</td>
    <td>-</td><td>-</td><td>-</td><td>-</td><td>-</td>
    <td>6</td><td>8</td><td>-</td><td>-</td>
  </tr>
  <tr>
    <td></td><td>SIDE ONLY</td><td>Same Unit</td>
    <td>DDR GP Test Pack</td><td>140</td><td>-</td>
    <td>1</td><td>4</td><td>7</td><td>10</td><td>-</td>
    <td>-</td><td>-</td><td>-</td><td>-</td>
  </tr>
  <tr>
    <td></td><td>IX<a href="#note1">*2</a></td><td>dj TAKA VS DJ TOTTO feat.藍</td>
    <td>DDR GP Test Pack</td><td>198</td><td>-</td>
    <td>5</td><td>-</td><td>-</td><td>-</td><td>-</td>
    <td>-</td><td>-</td><td>-</td><td>-</td>
  </tr>
  <tr>
    <td></td><td>neko*neko</td><td>日向美ビタースイーツ♪</td>
    <td>DDR GP Test Pack</td><td>123</td><td>-</td>
    <td>2</td><td>-</td><td>-</td><td>-</td><td>-</td>
    <td>-</td><td>-</td><td>-</td><td>-</td>
  </tr>
</table>
</body>
</html>
"""

OFFICIAL_FIXTURE_HTML = """
<!doctype html>
<html>
<body>
<table class="m_list">
  <tr>
    <th>タイトル</th><th>アーティスト</th>
    <th>フリープレー</th><th>グランプリプレー</th>
  </tr>
  <tr><td>2026年4月3日追加</td></tr>
  <tr>
    <td>MAKE IT BETTER</td><td>mitsu-O!</td><td>〇　※１</td><td>〇</td>
  </tr>
  <tr>
    <td>PARANOiA</td><td>180 (169-183)</td><td>〇　※１</td><td></td>
  </tr>
</table>
<table class="m_list">
  <tr>
    <th>タイトル</th><th>アーティスト</th>
    <th>フリープレー</th><th>グランプリプレー</th><th>備考</th>
  </tr>
  <tr><td>グランプリ楽曲パック vol.37</td></tr>
  <tr>
    <td>踊るフィーバーロボ　Eu-Robot mix</td>
    <td>D&amp;E&amp;Y Rmx by kors k as disconation</td>
    <td></td><td>〇</td><td>先行プレー対象</td>
  </tr>
</table>
</body>
</html>
"""

ALIAS_FIXTURE_HTML = """
<!doctype html>
<html>
<body>
<table class="style_table">
  <tr>
    <td rowspan="2">分類</td>
    <td rowspan="2">曲名</td>
    <td rowspan="2">アーティスト</td>
    <td rowspan="2">出典</td>
    <td rowspan="2">BPM</td>
    <td rowspan="2">MV/St</td>
    <td colspan="5">SINGLE</td>
    <td colspan="4">DOUBLE</td>
  </tr>
  <tr>
    <td>Be</td><td>Ba</td><td>Di</td><td>Ex</td><td>Ch</td>
    <td>Ba</td><td>Di</td><td>Ex</td><td>Ch</td>
  </tr>
  <tr><td colspan="15">DDR Alias Cases</td></tr>
  <tr>
    <td>GP5</td><td>RËVOLUTIФN</td><td>TËЯRA</td>
    <td>DDR GP Test Pack</td><td>202</td><td>-</td>
    <td>-</td><td>-</td><td>-</td><td>-</td><td>17</td>
    <td>-</td><td>-</td><td>-</td><td>-</td>
  </tr>
</table>
</body>
</html>
"""

OFFICIAL_ALIAS_FIXTURE_HTML = """
<!doctype html>
<html>
<body>
<table class="m_list">
  <tr>
    <th>タイトル</th><th>アーティスト</th>
    <th>フリープレー</th><th>グランプリプレー</th>
  </tr>
  <tr>
    <td>RЁVOLUTIФN</td><td>TЁЯRA</td><td></td><td>〇</td>
  </tr>
</table>
</body>
</html>
"""

NEW_SONG_FIXTURE_HTML = """
<!doctype html>
<html>
<body>
<table class="style_table">
  <tr>
    <td rowspan="2">分類</td><td rowspan="2">曲名</td><td rowspan="2">アーティスト</td>
    <td rowspan="2">出典</td><td rowspan="2">BPM</td><td rowspan="2">MV/St</td>
    <td colspan="5">SINGLE</td><td colspan="4">DOUBLE</td>
  </tr>
  <tr>
    <td>Be</td><td>Ba</td><td>Di</td><td>Ex</td><td>Ch</td>
    <td>Ba</td><td>Di</td><td>Ex</td><td>Ch</td>
  </tr>
  <tr><td colspan="15">DDR GP New Songs</td></tr>
  <tr>
    <td>GP100</td><td>NEW ONLY</td><td>New Artist</td><td>DDR GP</td><td>150</td><td>-</td>
    <td>5</td><td>9</td><td>-</td><td>13</td><td>-</td>
    <td>9</td><td>-</td><td>13</td><td>-</td>
  </tr>
  <tr>
    <td>GP101</td><td>Party Lights (Tommie Sunshine’s Brooklyn Fire Remix)</td>
    <td>Tommie Sunshine</td><td>DDR GP</td><td>128</td><td>-</td>
    <td>6</td><td>-</td><td>10</td><td>-</td><td>-</td>
    <td>7</td><td>-</td><td>11</td><td>-</td>
  </tr>
  <tr>
    <td>GP102</td><td>LICENSED EMPTY ARTIST</td><td>Copyright Artist</td>
    <td>DDR GP</td><td>128</td><td>-</td>
    <td>4</td><td>-</td><td>8</td><td>-</td><td>-</td>
    <td>5</td><td>-</td><td>9</td><td>-</td>
  </tr>
</table>
</body>
</html>
"""

OFFICIAL_CANONICAL_FIXTURE_HTML = """
<!doctype html>
<html>
<body>
<table class="m_list">
  <tr>
    <th>タイトル</th><th>アーティスト</th><th>フリープレー</th><th>グランプリプレー</th>
  </tr>
  <tr>
    <td>Party Lights (Tommie Sunshine's Brooklyn Fire Remix)</td>
    <td>Tommie Sunshine</td><td></td><td>〇</td>
  </tr>
  <tr>
    <td>LICENSED EMPTY ARTIST</td><td></td><td></td><td>〇</td>
  </tr>
</table>
</body>
</html>
"""

OFFICIAL_GP_ONLY_FIXTURE_HTML = """
<!doctype html>
<html>
<body>
<table class="m_list">
  <tr>
    <th>タイトル</th><th>アーティスト</th><th>フリープレー</th><th>グランプリプレー</th>
  </tr>
  <tr>
    <td>Din Don Dan (にじさんじダンス部 ver.)</td>
    <td>レイン・パターソン &amp; 山神カルタ &amp; 東堂コハク</td>
    <td>〇</td><td>〇</td>
  </tr>
  <tr>
    <td>打打打打打打打打打打 (にじさんじダンス部 ver.)</td>
    <td>長尾景 &amp; 倉持めると &amp; セラフ・ダズルガーデン</td>
    <td>〇</td><td>〇</td>
  </tr>
  <tr><td>創聖のアクエリオン</td><td></td><td>〇</td><td>〇</td></tr>
  <tr>
    <td>Leaving…</td><td>seiya-murai meets “eimy”</td><td></td><td>〇</td>
  </tr>
</table>
</body>
</html>
"""


def _ddrworld_row(
    title: str,
    artist: str,
    single: tuple[int | None, ...],
    double: tuple[int | None, ...],
) -> str:
    def style_row(label: str, levels: tuple[int | None, ...]) -> str:
        style = {"SP": "SINGLE", "DP": "DOUBLE"}[label]
        values = "".join(
            f'<div class="diff {difficulty}"><span>Lv. </span><div class="level">'
            f'{"-" if level is None else level}</div></div>'
            for difficulty, level in zip(
                builder.DIFFICULTIES_BY_STYLE[style], levels, strict=True
            )
        )
        return f'<div class="diff-style-container"><div class="label">{label}</div>{values}</div>'

    return (
        '<tr class="data"><td class="chart"><div class="music-container">'
        f'<div class="music-title">{escape(title)}</div><div class="artist">{escape(artist)}</div>'
        f'{style_row("SP", single)}{style_row("DP", double)}'
        "</div></td></tr>"
    )


def _ddrworld_legacy_row(
    title: str,
    artist: str,
    single: tuple[int | None, ...],
    double: tuple[int | None, ...],
) -> str:
    difficulty_codes = {
        "BEGINNER": "be",
        "BASIC": "ba",
        "DIFFICULT": "di",
        "EXPERT": "ex",
        "CHALLENGE": "ch",
    }

    def difficulty_cells(play_style: str, levels: tuple[int | None, ...]) -> str:
        return "".join(
            f'<td class="difficult {difficulty_codes[difficulty]}">'
            f'{"-" if level is None else level}</td>'
            for difficulty, level in zip(
                builder.DIFFICULTIES_BY_STYLE[play_style], levels, strict=True
            )
        )

    return (
        '<tr class="data"><td class="jk"><img src="/jacket.png"></td>'
        f'<td class="music_tit">{escape(title)}</td>'
        f'<td class="artist_nam">{escape(artist)}</td>'
        f'{difficulty_cells("SINGLE", single)}{difficulty_cells("DOUBLE", double)}'
        "</tr>"
    )


DDRWORLD_REGRESSION_HTML = (
    '<!doctype html><html><body><table class="table-ui"><tbody>'
    + _ddrworld_row(
        "Sucka Luva",
        "Harmony Machine",
        (2, 5, 8, 11, None),
        (5, 9, 11, None),
    )
    + _ddrworld_row(
        "Din Don Dan (にじさんじダンス部 ver.)",
        "レイン・パターソン & 山神カルタ & 東堂コハク",
        (1, 3, 9, 12, 16),
        (3, 9, 12, 16),
    )
    + _ddrworld_row(
        "打打打打打打打打打打 (にじさんじダンス部 ver.)",
        "長尾景 & 倉持めると & セラフ・ダズルガーデン",
        (2, 5, 10, 14, 16),
        (6, 11, 14, 16),
    )
    + _ddrworld_row("WORLD ONLY", "World Artist", (1, 3, 5, 7, None), (3, 5, 7, None))
    + "</tbody></table></body></html>"
)
DDRWORLD_LEGACY_REGRESSION_HTML = (
    '<!doctype html><html><body><table id="data_tbl"><tbody>'
    + _ddrworld_legacy_row(
        "Sucka Luva",
        "Harmony Machine",
        (2, 5, 8, 11, None),
        (5, 9, 11, None),
    )
    + _ddrworld_legacy_row(
        "Din Don Dan (にじさんじダンス部 ver.)",
        "レイン・パターソン & 山神カルタ & 東堂コハク",
        (1, 3, 9, 12, 16),
        (3, 9, 12, 16),
    )
    + _ddrworld_legacy_row(
        "打打打打打打打打打打 (にじさんじダンス部 ver.)",
        "長尾景 & 倉持めると & セラフ・ダズルガーデン",
        (2, 5, 10, 14, 16),
        (6, 11, 14, 16),
    )
    + _ddrworld_legacy_row(
        "WORLD ONLY",
        "World Artist",
        (1, 3, 5, 7, None),
        (3, 5, 7, None),
    )
    + "</tbody></table></body></html>"
)

REGRESSION_WIKI_HTML = FIXTURE_HTML.replace(
    '<tr><td colspan="15">DanceDanceRevolution WORLD</td></tr>',
    """
  <tr><td colspan="15">DanceDanceRevolution WORLD</td></tr>
  <tr>
    <td>GP</td><td>7 Colors</td><td>kors k feat.吉河順央</td><td>DDR GP</td><td>150</td><td>-</td>
    <td>2</td><td>5</td><td>11</td><td>14</td><td>16</td>
    <td>5</td><td>11</td><td>14</td><td>16</td>
  </tr>
  <tr>
    <td>GP</td><td>Sucka Luva</td><td>Harmony Machine</td><td>DDR GP</td><td>128</td><td>-</td>
    <td>1</td><td>4</td><td>7</td><td>11</td><td>-</td>
    <td>5</td><td>8</td><td>11</td><td>-</td>
  </tr>
""",
)

OFFICIAL_REGRESSION_HTML = """
<!doctype html>
<html>
<body>
<table class="m_list">
  <tr><th>タイトル</th><th>アーティスト</th><th>フリープレー</th><th>グランプリプレー</th></tr>
  <tr><td>7 Colors</td><td>kors k feat.吉河順央</td><td></td><td>〇</td></tr>
  <tr><td>Sucka Luva</td><td>Harmony Machine</td><td>〇</td><td>〇</td></tr>
  <tr>
    <td>Din Don Dan (にじさんじダンス部 ver.)</td>
    <td>レイン・パターソン &amp; 山神カルタ &amp; 東堂コハク</td>
    <td></td><td>〇</td>
  </tr>
  <tr>
    <td>打打打打打打打打打打 (にじさんじダンス部 ver.)</td>
    <td>長尾景 &amp; 倉持めると &amp; セラフ・ダズルガーデン</td>
    <td></td><td>〇</td>
  </tr>
</table>
</body>
</html>
"""


def test_parse_ddrworld_music_page_extracts_sp_and_dp_levels() -> None:
    source = builder.ddrworld_source_from_html(
        DDRWORLD_REGRESSION_HTML,
        source_url=builder.DDRWORLD_MUSIC_SOURCE_URL,
        fetched_at="2026-08-31T00:00:00+00:00",
    )

    sucka = next(song for song in source.songs if song.title == "Sucka Luva")
    assert {
        (chart.play_style, chart.difficulty, chart.level)
        for chart in sucka.charts
    } == {
        ("SINGLE", "BEGINNER", 2),
        ("SINGLE", "BASIC", 5),
        ("SINGLE", "DIFFICULT", 8),
        ("SINGLE", "EXPERT", 11),
        ("DOUBLE", "BASIC", 5),
        ("DOUBLE", "DIFFICULT", 9),
        ("DOUBLE", "EXPERT", 11),
    }
    assert source.chart_count == sum(len(song.charts) for song in source.songs)
    assert len(source.snapshot.content_hash) == 64


def test_parse_ddrworld_music_page_accepts_legacy_table_with_chart_levels() -> None:
    source = builder.ddrworld_source_from_html(DDRWORLD_LEGACY_REGRESSION_HTML)

    sucka = next(song for song in source.songs if song.title == "Sucka Luva")
    assert len(sucka.charts) == 7
    assert source.chart_count == sum(len(song.charts) for song in source.songs)


@pytest.mark.parametrize(
    ("broken_html", "message"),
    [
        (
            DDRWORLD_REGRESSION_HTML.replace(
                '<div class="diff EXPERT"><span>Lv. </span><div class="level">11</div></div>',
                "",
                1,
            ),
            "exactly one SP EXPERT cell",
        ),
        (
            DDRWORLD_REGRESSION_HTML.replace(
                '<div class="level">2</div>', '<div class="level">?</div>', 1
            ),
            "invalid SP BEGINNER level",
        ),
        (
            DDRWORLD_REGRESSION_HTML.replace(
                '<div class="level">2</div>', '<div class="level">10.5</div>', 1
            ),
            "invalid SP BEGINNER level",
        ),
        (
            DDRWORLD_REGRESSION_HTML.replace(
                '<div class="level">2</div>', '<div class="level">Lv. 12</div>', 1
            ),
            "invalid SP BEGINNER level",
        ),
        (
            DDRWORLD_REGRESSION_HTML.replace(
                '<div class="level">5</div>', '<div class="level"></div>', 1
            ),
            "empty SP BASIC level",
        ),
    ],
)
def test_parse_ddrworld_music_page_fails_closed_on_broken_chart_structure(
    broken_html: str, message: str
) -> None:
    with pytest.raises(ValueError, match=message):
        builder.ddrworld_source_from_html(broken_html)


def test_ddrworld_priority_adds_gp_charts_without_promoting_world_only_song(
    tmp_path: Path,
) -> None:
    build = builder.parse_master_html(
        REGRESSION_WIKI_HTML,
        source_url="https://example.test/wiki",
        official_html=OFFICIAL_REGRESSION_HTML,
        official_source_url="https://example.test/official",
        ddrworld_html=DDRWORLD_REGRESSION_HTML,
        ddrworld_source_url=builder.DDRWORLD_MUSIC_SOURCE_URL,
        fetched_at="2026-08-31T00:00:00+00:00",
    )

    def chart_levels(title: str) -> set[tuple[str, str, int]]:
        song = next(song for song in build.songs if song.title == title)
        return {
            (chart.play_style, chart.difficulty, chart.level)
            for chart in build.charts
            if chart.song_id == song.song_id
        }

    assert chart_levels("Sucka Luva") == {
        ("SINGLE", "BEGINNER", 2),
        ("SINGLE", "BASIC", 5),
        ("SINGLE", "DIFFICULT", 8),
        ("SINGLE", "EXPERT", 11),
        ("DOUBLE", "BASIC", 5),
        ("DOUBLE", "DIFFICULT", 9),
        ("DOUBLE", "EXPERT", 11),
    }
    for title in (
        "Din Don Dan (にじさんじダンス部 ver.)",
        "打打打打打打打打打打 (にじさんじダンス部 ver.)",
    ):
        levels = chart_levels(title)
        assert len(levels) == 9
        assert sum(difficulty == "CHALLENGE" for _, difficulty, _ in levels) == 2
        assert all(level == 16 for _, difficulty, level in levels if difficulty == "CHALLENGE")
        assert all(
            "DDR WORLD official chart;" in chart.notes
            for chart in build.charts
            if chart.song_id == next(song for song in build.songs if song.title == title).song_id
        )

    seven_colors = next(song for song in build.songs if song.title == "7 Colors")
    seven_colors_challenge = next(
        chart
        for chart in build.charts
        if chart.song_id == seven_colors.song_id
        and chart.play_style == "SINGLE"
        and chart.difficulty == "CHALLENGE"
    )
    assert seven_colors_challenge.level == 16
    assert "DDR WORLD official chart;" not in seven_colors_challenge.notes
    assert not any(song.title == "WORLD ONLY" for song in build.songs)

    counts = build.ddrworld_merge_report["counts"]
    assert counts["official_only"] == 14
    assert counts["official_override"] == 11
    assert counts["wiki_only"] == 9
    assert counts["supplement_only"] == 0
    assert counts["world_only_outside_gp"] == 7
    assert counts["unmatchable_gp_candidate"] == 0
    assert counts["ambiguous_gp_candidate"] == 0
    assert sum(counts[status] for status in builder.DDRWORLD_MERGE_STATUSES) == len(
        build.ddrworld_merge_report["rows"]
    )
    charts_by_id = {chart.chart_id: chart for chart in build.charts}
    assert all(
        charts_by_id[row["chart_id"]].level == row["official_level"]
        for row in build.ddrworld_merge_report["rows"]
        if row["status"] in {"official_only", "official_override"}
    )
    assert counts["level_changed"] == 4
    assert counts["level_unchanged"] == 7

    output_path = tmp_path / "ddrgp-master.sqlite"
    builder.write_master_database(output_path, build, master_version="fixture-world-v1")
    summary = master_inspect.inspect_master_database(output_path)
    assert summary["snapshot_count"] == 3
    assert summary["ddrworld_source_hash"] == build.ddrworld_snapshot.snapshot.content_hash
    assert summary["ddrworld_merge_counts"] == counts
    assert summary["chart_id_duplicate_count"] == 0
    assert summary["chart_identity_duplicate_count"] == 0
    assert summary["referential_integrity_error_count"] == 0


@pytest.mark.parametrize(
    ("page_html", "snapshot_id"),
    [
        (DDRWORLD_REGRESSION_HTML, "fixture-snapshot-current"),
        (DDRWORLD_LEGACY_REGRESSION_HTML, "fixture-snapshot-legacy"),
    ],
    ids=["current", "legacy"],
)
def test_ddrworld_snapshot_loader_validates_collector_contract(
    tmp_path: Path, page_html: str, snapshot_id: str
) -> None:
    page_url = (
        "https://p.eagate.573.jp/game/ddr/ddrworld/music/index.html?"
        "offset=0&filter=7&filtertype=0&playmode=2"
    )
    page_path = tmp_path / "pages" / "page-00.html"
    page_path.parent.mkdir()
    page_path.write_bytes(page_html.encode("utf-8"))
    page_hash = hashlib.sha256(page_path.read_bytes()).hexdigest()
    page_songs = builder.parse_ddrworld_music_page(
        page_html,
        page_offset=0,
        page_url=page_url,
    )
    songs_path = tmp_path / "songs.jsonl"
    songs_path.write_text(
        "".join(
            json.dumps(
                {
                    "source_page": song.source_page,
                    "page_position": song.page_position,
                    "title": song.title,
                    "artist": song.artist,
                },
                ensure_ascii=False,
            )
            + "\n"
            for song in page_songs
        ),
        encoding="utf-8",
        newline="\n",
    )
    manifest = {
        "schema_version": "ddrworld-music-snapshot-manifest-v1",
        "status": "complete",
        "snapshot_id": snapshot_id,
        "collector_version": "ddrworld-music-snapshot-v1",
        "source": {
            "origin": builder.DDRWORLD_SOURCE_ORIGIN,
            "path": builder.DDRWORLD_SOURCE_PATH,
            "filter": 7,
            "filter_type": 0,
            "play_mode": 2,
            "offsets": [0],
        },
        "started_at": "2026-08-31T00:00:00Z",
        "completed_at": "2026-08-31T00:00:02Z",
        "pages": [
            {
                "offset": 0,
                "source_url": page_url,
                "fetched_at": "2026-08-31T00:00:01Z",
                "status_code": 200,
                "content_type": "text/html",
                "byte_size": page_path.stat().st_size,
                "sha256": page_hash,
                "local_path": "pages/page-00.html",
                "error": None,
            }
        ],
        "pagination": {
            "strategy": "empty_page",
            "max_page_count": 100,
            "terminal_offset": 1,
            "terminal_validation": "normal_empty_page",
            "terminal_page": {"offset": 1, "validation": "normal_empty_page"},
        },
        "images": [],
        "failures": [],
    }
    summary = {
        "schema_version": "ddrworld-music-snapshot-summary-v1",
        "status": "complete",
        "snapshot_id": snapshot_id,
        "request_count": 2,
        "page_request_count": 1,
        "terminal_offset": 1,
        "image_request_count": 0,
        "song_count": len(page_songs),
        "unique_jacket_url_count": 0,
        "stored_jacket_count": 0,
        "failure_count": 0,
        "duplicate_image_hash_count": 0,
        "duplicate_image_hashes": [],
    }
    (tmp_path / "manifest.json").write_text(
        json.dumps(manifest, ensure_ascii=False, indent=2) + "\n",
        encoding="utf-8",
        newline="\n",
    )
    (tmp_path / "summary.json").write_text(
        json.dumps(summary, ensure_ascii=False, indent=2) + "\n",
        encoding="utf-8",
        newline="\n",
    )

    loaded = builder.load_ddrworld_snapshot(tmp_path)
    assert loaded.snapshot_id == snapshot_id
    assert loaded.page_count == 1
    assert loaded.chart_count == sum(len(song.charts) for song in loaded.songs)
    assert loaded.snapshot.source_url == builder.DDRWORLD_MUSIC_SOURCE_URL


@pytest.mark.parametrize("world_only_first", [False, True])
@pytest.mark.parametrize(
    ("master_pair", "gp_pair", "availability_pair", "world_title"),
    [
        (("PARANOiA", "180"), ("PARANOiA", "180"), ("PARANOiA", "180"), "Paranoia"),
        (
            ("RЁVOLUTIФN", "TЁЯRA"), ("RËVOLUTIФN", "TËЯRA"),
            ("RЁVOLUTIФN", "TЁЯRA"), "rëvolutiфn",
        ),
        (
            ("RЁVOLUTIФN", "TЁЯRA"), ("RËVOLUTIФN", "TËЯRA"),
            ("RËVOLUTIФN", "TËЯRA"), "rëvolutiфn",
        ),
        (
            ("RЁVOLUTIФN", "TЁЯRA"), ("RËVOLUTIФN", "TËЯRA"),
            ("RËVOLUTIФN", "TERRA Project"), "rëvolutiфn",
        ),
    ],
    ids=["canonical", "alias", "same-availability-alias", "other-availability-alias"],
)
def test_ddrworld_same_title_with_different_artist_does_not_steal_gp_match(
    master_pair: tuple[str, str],
    gp_pair: tuple[str, str],
    availability_pair: tuple[str, str],
    world_title: str,
    world_only_first: bool,
) -> None:
    master_title, master_artist = master_pair
    gp_title, gp_artist = gp_pair
    gp_song = builder.MasterSong(
        song_id=builder.stable_id("song", master_title, master_artist),
        title=master_title,
        artist=master_artist,
        version="fixture",
        source_version="fixture",
        bpm="100",
        category="fixture",
        movie_stage="",
        availability="",
        notes="",
        grand_prix_play_available=True,
    )
    aliases = tuple(
        builder.MasterSongAlias(
            alias_id=builder.stable_id("alias", gp_song.song_id, alias_title, alias_artist),
            song_id=gp_song.song_id,
            alias_title=alias_title,
            alias_artist=alias_artist,
            alias_type="wiki_source",
            source="bemaniwiki",
        )
        for alias_title, alias_artist in dict.fromkeys((gp_pair, availability_pair))
        if (alias_title, alias_artist) != master_pair
    )
    gp_row = _ddrworld_row(
        gp_title, gp_artist, (3, None, None, None, None), (4, None, None, None)
    )
    world_artist = "DiGiTAL WiNG feat. 花たん"
    world_row = _ddrworld_row(
        world_title, world_artist, (8, None, None, None, None), (9, None, None, None)
    )
    rows = world_row + gp_row if world_only_first else gp_row + world_row
    source = builder.ddrworld_source_from_html(
        f'<table class="table-ui"><tbody>{rows}</tbody></table>'
    )

    charts, report = builder.merge_ddrworld_chart_data(
        (gp_song,),
        (),
        source,
        song_aliases=aliases,
        official_availability_entries=(
            builder.OfficialSongAvailability(*availability_pair, False, True),
        ),
    )

    assert {(chart.song_id, chart.play_style, chart.level) for chart in charts} == {
        (gp_song.song_id, "SINGLE", 3),
        (gp_song.song_id, "DOUBLE", 4),
    }
    assert report["counts"]["official_only"] == 2
    assert report["counts"]["world_only_outside_gp"] == 2
    assert report["counts"]["ambiguous_gp_candidate"] == 0
    assert report["counts"]["unmatchable_gp_candidate"] == 0
    assert {(row["artist"], row["status"], row["song_id"]) for row in report["rows"]} == {
        (gp_artist, "official_only", gp_song.song_id),
        (world_artist, "world_only_outside_gp", ""),
    }


@pytest.mark.parametrize(
    ("paired_artists", "expected_status", "expected_reason"),
    [
        ((), "ambiguous_gp_candidate", "ambiguous_title"),
        (("Artist A",), "ambiguous_gp_candidate", "ambiguous_title"),
        (("Artist A", "Artist B"), "world_only_outside_gp", "song_not_confirmed_for_grand_prix"),
    ],
    ids=["unpaired", "partly-paired", "all-paired"],
)
def test_ddrworld_ambiguous_title_fallback_requires_all_candidates_to_be_paired(
    paired_artists: tuple[str, ...], expected_status: str, expected_reason: str
) -> None:
    songs = tuple(
        builder.MasterSong(
            song_id=builder.stable_id("song", "DUPLICATE TITLE", artist),
            title="DUPLICATE TITLE",
            artist=artist,
            version="fixture",
            source_version="fixture",
            bpm="100",
            category="fixture",
            movie_stage="",
            availability="",
            notes="",
            grand_prix_play_available=True,
        )
        for artist in ("Artist A", "Artist B")
    )
    paired_rows = "".join(
        _ddrworld_row("DUPLICATE TITLE", artist, (3, None, None, None, None), (4, None, None, None))
        for artist in paired_artists
    )
    world_html = (
        '<table class="table-ui"><tbody>'
        + _ddrworld_row(
            "DUPLICATE TITLE",
            "Other Artist",
            (1, None, None, None, None),
            (1, None, None, None),
        )
        + paired_rows
        + "</tbody></table>"
    )
    source = builder.ddrworld_source_from_html(world_html)

    availability = tuple(
        builder.OfficialSongAvailability(song.title, song.artist, False, True)
        for song in songs
    )
    charts, report = builder.merge_ddrworld_chart_data(
        songs, (), source, official_availability_entries=availability
    )

    assert {(chart.song_id, chart.level) for chart in charts} == {
        (song.song_id, level)
        for song in songs if song.artist in paired_artists
        for level in (3, 4)
    }
    counts = report["counts"]
    assert counts[expected_status] == 2
    assert counts[f"{expected_status}_song_count"] == 1
    assert counts["unmatchable_gp_candidate"] == 0
    assert counts["ambiguous_gp_candidate"] + counts["world_only_outside_gp"] == 2
    assert {
        (row["status"], row["reason"], row["song_id"])
        for row in report["rows"] if row["artist"] == "Other Artist"
    } == {(expected_status, expected_reason, "")}


def test_ddrworld_non_gp_chart_is_excluded_without_level_override() -> None:
    song = builder.MasterSong(
        song_id=builder.stable_id("song", "NON GP", "Artist"),
        title="NON GP",
        artist="Artist",
        version="fixture",
        source_version="fixture",
        bpm="100",
        category="fixture",
        movie_stage="",
        availability="",
        notes="",
        grand_prix_play_available=False,
    )
    chart = builder.MasterChart(
        chart_id=builder.stable_id("chart", song.song_id, "SINGLE", "BEGINNER"),
        song_id=song.song_id,
        play_style="SINGLE",
        difficulty="BEGINNER",
        level=5,
        raw_level="5",
        shock_arrow=False,
        is_removed=False,
        is_limited=False,
        notes="wiki baseline",
    )
    source = builder.ddrworld_source_from_html(
        '<table class="table-ui"><tbody>'
        + _ddrworld_row(
            "NON GP",
            "Artist",
            (6, None, None, None, None),
            (None, None, None, None),
        )
        + "</tbody></table>"
    )

    charts, report = builder.merge_ddrworld_chart_data((song,), (chart,), source)

    assert charts == (chart,)
    assert report["counts"]["excluded_non_gp"] == 1
    row = report["rows"][0]
    assert row["status"] == "excluded_non_gp"
    assert row["baseline_level"] == 5
    assert row["official_level"] == 6


def test_ddrworld_confirmed_challenge_without_official_chart_is_supplement_only() -> None:
    song = builder.MasterSong(
        song_id=builder.stable_id("song", "SUPPLEMENT SONG", "Artist"),
        title="SUPPLEMENT SONG",
        artist="Artist",
        version="fixture",
        source_version="fixture",
        bpm="100",
        category="fixture",
        movie_stage="",
        availability="",
        notes="",
        grand_prix_play_available=True,
    )
    challenge = builder.MasterChart(
        chart_id=builder.stable_id("chart", song.song_id, "SINGLE", "CHALLENGE"),
        song_id=song.song_id,
        play_style="SINGLE",
        difficulty="CHALLENGE",
        level=16,
        raw_level="16",
        shock_arrow=False,
        is_removed=False,
        is_limited=False,
        notes=f"{builder.CONFIRMED_CHALLENGE_NOTE_MARKER} fixture",
    )
    source = builder.ddrworld_source_from_html(
        '<table class="table-ui"><tbody>'
        + _ddrworld_row(
            "SUPPLEMENT SONG",
            "Artist",
            (2, None, None, None, None),
            (None, None, None, None),
        )
        + "</tbody></table>"
    )

    charts, report = builder.merge_ddrworld_chart_data(
        (song,),
        (challenge,),
        source,
    )

    assert len(charts) == 2
    assert report["counts"]["official_only"] == 1
    assert report["counts"]["supplement_only"] == 1
    supplement = next(
        row for row in report["rows"] if row["status"] == "supplement_only"
    )
    assert supplement["chart_id"] == challenge.chart_id
    assert supplement["baseline_level"] == 16


def test_ddrworld_gp_candidate_without_master_match_is_blocking() -> None:
    source = builder.ddrworld_source_from_html(
        '<table class="table-ui"><tbody>'
        + _ddrworld_row(
            "GP CANDIDATE",
            "Official Artist",
            (3, None, None, None, None),
            (4, None, None, None),
        )
        + _ddrworld_row(
            "GP CANDIDATE",
            "Other Artist",
            (5, None, None, None, None),
            (6, None, None, None),
        )
        + "</tbody></table>"
    )
    availability = (
        builder.OfficialSongAvailability(
            title="GP CANDIDATE",
            artist="Official Artist",
            free_play_available=False,
            grand_prix_play_available=True,
        ),
    )

    charts, report = builder.merge_ddrworld_chart_data(
        (),
        (),
        source,
        official_availability_entries=availability,
    )

    assert charts == ()
    assert report["counts"]["unmatchable_gp_candidate"] == 2
    assert report["counts"]["unmatchable_gp_candidate_song_count"] == 1
    assert report["counts"]["world_only_outside_gp"] == 2
    assert {(row["artist"], row["status"], row["reason"]) for row in report["rows"]} == {
        ("Official Artist", "unmatchable_gp_candidate", "gp_candidate_not_found_in_master"),
        ("Other Artist", "world_only_outside_gp", "song_not_confirmed_for_grand_prix"),
    }


def test_inspect_rejects_blocking_ddrworld_gp_candidate(tmp_path: Path) -> None:
    base = builder.parse_master_html(
        FIXTURE_HTML,
        source_url="https://example.test/wiki",
        fetched_at="2026-08-31T00:00:00+00:00",
    )
    source = builder.ddrworld_source_from_html(
        '<table class="table-ui"><tbody>'
        + _ddrworld_row(
            "GP CANDIDATE",
            "Official Artist",
            (3, None, None, None, None),
            (None, None, None, None),
        )
        + "</tbody></table>",
        fetched_at="2026-08-31T00:00:01+00:00",
    )
    charts, report = builder.merge_ddrworld_chart_data(
        base.songs,
        base.charts,
        source,
        official_availability_entries=(
            builder.OfficialSongAvailability(
                title="GP CANDIDATE",
                artist="Official Artist",
                free_play_available=False,
                grand_prix_play_available=True,
            ),
        ),
    )
    build = replace(
        base,
        charts=charts,
        ddrworld_snapshot=source,
        ddrworld_merge_report=report,
    )
    output_path = tmp_path / "blocking.sqlite"
    builder.write_master_database(output_path, build, master_version="blocking-v1")

    try:
        master_inspect.inspect_master_database(output_path)
    except ValueError as exc:
        assert "blocking GP candidates" in str(exc)
        assert "unmatchable_gp_candidate=1" in str(exc)
    else:
        raise AssertionError("blocking DDR WORLD GP candidate should fail inspection")


def test_inspect_rejects_ambiguous_ddrworld_gp_candidate(tmp_path: Path) -> None:
    base = builder.parse_master_html(
        FIXTURE_HTML,
        source_url="https://example.test/wiki",
        fetched_at="2026-08-31T00:00:00+00:00",
    )
    duplicate_songs = tuple(
        builder.MasterSong(
            song_id=builder.stable_id("song", "AMBIGUOUS GP", artist),
            title="AMBIGUOUS GP",
            artist=artist,
            version="fixture",
            source_version="fixture",
            bpm="100",
            category="fixture",
            movie_stage="",
            availability="",
            notes="",
            grand_prix_play_available=True,
        )
        for artist in ("Artist A", "Artist B")
    )
    songs = base.songs + duplicate_songs
    source = builder.ddrworld_source_from_html(
        '<table class="table-ui"><tbody>'
        + _ddrworld_row(
            "AMBIGUOUS GP",
            "Other Artist",
            (3, None, None, None, None),
            (None, None, None, None),
        )
        + "</tbody></table>",
        fetched_at="2026-08-31T00:00:01+00:00",
    )
    charts, report = builder.merge_ddrworld_chart_data(
        songs,
        base.charts,
        source,
    )
    build = replace(
        base,
        songs=songs,
        charts=charts,
        ddrworld_snapshot=source,
        ddrworld_merge_report=report,
    )
    output_path = tmp_path / "ambiguous.sqlite"
    builder.write_master_database(output_path, build, master_version="ambiguous-v1")

    try:
        master_inspect.inspect_master_database(output_path)
    except ValueError as exc:
        assert "blocking GP candidates" in str(exc)
        assert "ambiguous_gp_candidate=1" in str(exc)
    else:
        raise AssertionError("ambiguous DDR WORLD GP candidate should fail inspection")


def confirmed_challenge_fixture_build() -> builder.MasterBuild:
    songs = tuple(
        builder.MasterSong(
            song_id=builder.stable_id("song", title, f"Artist for {title}"),
            title=title,
            artist=f"Artist for {title}",
            version="fixture",
            source_version="fixture",
            bpm="100",
            category="fixture",
            movie_stage="",
            availability="GP pack",
            notes="",
            grand_prix_play_available=True,
        )
        for title in EXPECTED_CONFIRMED_CHALLENGE_LEVELS
    )
    control_song = builder.MasterSong(
        song_id=builder.stable_id("song", "CONTROL SONG", "Control Artist"),
        title="CONTROL SONG",
        artist="Control Artist",
        version="fixture",
        source_version="fixture",
        bpm="120",
        category="fixture",
        movie_stage="",
        availability="",
        notes="",
    )
    control_chart = builder.MasterChart(
        chart_id=builder.stable_id(
            "chart", control_song.song_id, "SINGLE", "CHALLENGE"
        ),
        song_id=control_song.song_id,
        play_style="SINGLE",
        difficulty="CHALLENGE",
        level=12,
        raw_level="12",
        shock_arrow=False,
        is_removed=False,
        is_limited=False,
        notes="control",
    )
    all_songs = songs + (control_song,)
    charts, supplements = builder.apply_confirmed_challenge_supplements(
        all_songs,
        (control_chart,),
    )
    return builder.MasterBuild(
        songs=all_songs,
        charts=charts,
        snapshot=builder.SourceSnapshot(
            source_url="https://example.test/source",
            fetched_at="2026-08-09T00:00:00+00:00",
            content_hash="a" * 64,
            parser_version=builder.PARSER_VERSION,
            html_content="fixture",
        ),
        confirmed_challenge_supplements=supplements,
    )


def test_parse_level_uses_first_numeric_token_without_joining_notes() -> None:
    assert builder.parse_level("10(旧9)") == 10
    assert builder.parse_level("[SA] 12") == 12
    assert builder.parse_level("10;") == 10
    assert builder.parse_level("-") is None


def test_parse_master_html_extracts_songs_and_available_charts() -> None:
    build = builder.parse_master_html(
        FIXTURE_HTML,
        source_url="https://example.test/source",
        fetched_at="2026-07-04T00:00:00+00:00",
    )

    assert len(build.songs) == 3
    assert len(build.charts) == 23
    assert build.snapshot.source_url == "https://example.test/source"
    assert len(build.snapshot.content_hash) == 64

    first_song = next(song for song in build.songs if song.title == "MAKE IT BETTER")
    assert first_song.version == "DDR 1st"
    assert first_song.artist == "mitsu-O!"
    assert first_song.availability == "F 譜2"

    first_song_charts = [chart for chart in build.charts if chart.song_id == first_song.song_id]
    assert len(first_song_charts) == 9
    assert {
        (chart.play_style, chart.difficulty, chart.level, chart.is_limited)
        for chart in first_song_charts
    } >= {
        ("SINGLE", "BEGINNER", 3, True),
        ("SINGLE", "CHALLENGE", 14, True),
        ("DOUBLE", "CHALLENGE", 14, True),
    }

    paranoia = next(song for song in build.songs if song.title == "PARANOiA")
    paranoia_charts = [chart for chart in build.charts if chart.song_id == paranoia.song_id]
    assert len(paranoia_charts) == 7
    assert ("SINGLE", "CHALLENGE") not in {
        (chart.play_style, chart.difficulty) for chart in paranoia_charts
    }


def test_parse_master_html_applies_official_grand_prix_availability() -> None:
    build = builder.parse_master_html(
        FIXTURE_HTML,
        source_url="https://example.test/source",
        official_html=OFFICIAL_FIXTURE_HTML,
        official_source_url="https://example.test/official",
        fetched_at="2026-07-04T00:00:00+00:00",
    )

    make = next(song for song in build.songs if song.title == "MAKE IT BETTER")
    paranoia = next(song for song in build.songs if song.title == "PARANOiA")
    fever = next(song for song in build.songs if song.title == "踊るフィーバーロボ Eu-Robot mix")

    assert make.free_play_available
    assert make.grand_prix_play_available
    assert make.official_availability_match == "title_artist"
    assert paranoia.free_play_available
    assert not paranoia.grand_prix_play_available
    assert fever.grand_prix_play_available
    assert build.official_snapshot is not None
    assert build.official_snapshot.source_url == "https://example.test/official"


def test_parse_master_html_uses_official_title_artist_as_canonical_alias_match() -> None:
    build = builder.parse_master_html(
        ALIAS_FIXTURE_HTML,
        source_url="https://example.test/source",
        official_html=OFFICIAL_ALIAS_FIXTURE_HTML,
        official_source_url="https://example.test/official",
        fetched_at="2026-07-04T00:00:00+00:00",
    )

    song = build.songs[0]

    assert song.title == "RЁVOLUTIФN"
    assert song.artist == "TЁЯRA"
    assert song.grand_prix_play_available
    assert song.official_availability_match == "alias_title_artist"
    assert build.song_aliases == (
        builder.MasterSongAlias(
            alias_id=builder.stable_id(
                "alias",
                song.song_id,
                "RËVOLUTIФN",
                "TËЯRA",
                "wiki_source",
            ),
            song_id=song.song_id,
            alias_title="RËVOLUTIФN",
            alias_artist="TËЯRA",
            alias_type="wiki_source",
            source="bemaniwiki",
        ),
    )


def test_parse_master_html_uses_official_empty_artist_and_preserves_remix_title() -> None:
    build = builder.parse_master_html(
        NEW_SONG_FIXTURE_HTML,
        source_url="https://example.test/source",
        new_song_html=NEW_SONG_FIXTURE_HTML,
        new_song_source_url="https://example.test/new-songs",
        official_html=OFFICIAL_CANONICAL_FIXTURE_HTML,
        official_source_url="https://example.test/official",
        fetched_at="2026-07-04T00:00:00+00:00",
    )

    remix = next(song for song in build.songs if song.title.startswith("Party Lights"))
    licensed = next(song for song in build.songs if song.title == "LICENSED EMPTY ARTIST")

    assert remix.title == "Party Lights (Tommie Sunshine's Brooklyn Fire Remix)"
    assert remix.artist == "Tommie Sunshine"
    assert licensed.artist == ""
    assert licensed.grand_prix_play_available
    assert any(alias.alias_title.endswith("Remix)") for alias in build.song_aliases)
    assert any(alias.alias_artist == "Copyright Artist" for alias in build.song_aliases)


def test_parse_master_html_keeps_all_official_gp_rows_and_normalizes_ellipsis(
    tmp_path: Path,
) -> None:
    wiki_html = FIXTURE_HTML.replace(
        "<td>MAKE IT BETTER</td><td>mitsu-O!</td>",
        "<td>Leaving･･･</td><td>seiya-murai meets “eimy”</td>",
    )
    build = builder.parse_master_html(
        wiki_html,
        source_url="https://example.test/source",
        official_html=OFFICIAL_GP_ONLY_FIXTURE_HTML,
        official_source_url="https://example.test/official",
        fetched_at="2026-07-04T00:00:00+00:00",
    )

    leaving = next(song for song in build.songs if song.title == "Leaving…")
    assert leaving.artist == "seiya-murai meets “eimy”"
    assert leaving.grand_prix_play_available
    assert leaving.official_availability_match == "title_artist"
    assert any(alias.alias_title == "Leaving･･･" for alias in build.song_aliases)

    official_only_titles = {
        "Din Don Dan (にじさんじダンス部 ver.)",
        "打打打打打打打打打打 (にじさんじダンス部 ver.)",
        "創聖のアクエリオン",
    }
    official_only = [song for song in build.songs if song.title in official_only_titles]
    assert {song.title for song in official_only} == official_only_titles
    assert all(song.official_availability_match == "official_only" for song in official_only)
    assert all(song.grand_prix_play_available for song in official_only)
    assert next(song for song in official_only if song.title == "創聖のアクエリオン").artist == ""
    official_only_by_title = {song.title: song for song in official_only}
    assert all(
        chart.song_id != official_only_by_title["創聖のアクエリオン"].song_id
        for chart in build.charts
    )
    for title in (
        "Din Don Dan (にじさんじダンス部 ver.)",
        "打打打打打打打打打打 (にじさんじダンス部 ver.)",
    ):
        charts = [
            chart
            for chart in build.charts
            if chart.song_id == official_only_by_title[title].song_id
        ]
        assert {(chart.play_style, chart.difficulty, chart.level) for chart in charts} == {
            ("SINGLE", "CHALLENGE", 16),
            ("DOUBLE", "CHALLENGE", 16),
        }

    output_path = tmp_path / "ddrgp-master.sqlite"
    builder.write_master_database(output_path, build, master_version="fixture-v1")
    with sqlite3.connect(output_path) as connection:
        metadata = dict(connection.execute("SELECT key, value FROM master_metadata"))
    assert metadata["grand_prix_play_available_song_count"] == "4"
    assert metadata["official_availability_matched_song_count"] == "4"


def test_parse_master_html_merges_new_song_levels_and_records_snapshot() -> None:
    build = builder.parse_master_html(
        FIXTURE_HTML,
        source_url="https://example.test/source",
        new_song_html=NEW_SONG_FIXTURE_HTML,
        new_song_source_url="https://example.test/new-songs",
        fetched_at="2026-07-04T00:00:00+00:00",
    )

    new_song = next(song for song in build.songs if song.title == "NEW ONLY")
    charts = [chart for chart in build.charts if chart.song_id == new_song.song_id]
    assert len(charts) == 5
    assert {chart.level for chart in charts} == {5, 9, 13}
    assert build.new_song_snapshot is not None
    assert build.new_song_snapshot.source_url == "https://example.test/new-songs"


def test_confirmed_challenge_supplement_generates_expected_96_charts(
    tmp_path: Path,
) -> None:
    build = confirmed_challenge_fixture_build()
    output_path = tmp_path / "ddrgp-master.sqlite"

    assert len(build.confirmed_challenge_supplements) == 96
    assert len({row.chart_id for row in build.confirmed_challenge_supplements}) == 96
    builder.write_master_database(output_path, build)

    with sqlite3.connect(output_path) as connection:
        rows = connection.execute(
            """
            SELECT s.title, c.play_style, c.level, c.chart_id, c.song_id, c.notes
            FROM charts c
            JOIN songs s ON s.song_id = c.song_id
            WHERE c.notes LIKE '%confirmed CHALLENGE supplement;%'
            ORDER BY s.title, c.play_style
            """
        ).fetchall()
        metadata = dict(connection.execute("SELECT key, value FROM master_metadata"))
        control_rows = connection.execute(
            """
            SELECT c.play_style, c.difficulty, c.level, c.raw_level, c.notes
            FROM charts c
            JOIN songs s ON s.song_id = c.song_id
            WHERE s.title = 'CONTROL SONG'
            """
        ).fetchall()

    actual_levels: dict[str, dict[str, int]] = {}
    for title, play_style, level, chart_id, song_id, notes in rows:
        actual_levels.setdefault(title, {})[play_style] = level
        assert chart_id == builder.stable_id(
            "chart", song_id, play_style, "CHALLENGE"
        )
        assert "source_url=" in notes
        assert "acquired_on=" in notes
    assert actual_levels == {
        title: {"SINGLE": levels[0], "DOUBLE": levels[1]}
        for title, levels in EXPECTED_CONFIRMED_CHALLENGE_LEVELS.items()
    }
    assert control_rows == [("SINGLE", "CHALLENGE", 12, "12", "control")]

    manifest = json.loads(metadata["confirmed_challenge_supplement_json"])
    assert metadata["confirmed_challenge_chart_count"] == "96"
    assert len(manifest) == 96
    assert sum(row["acquired_on"] == "2026-07-25" for row in manifest) == 50
    assert sum(row["acquired_on"] == "2026-08-09" for row in manifest) == 18
    assert sum(row["acquired_on"] == "2026-10-25" for row in manifest) == 6
    assert sum(row["acquired_on"] == "2026-10-29" for row in manifest) == 20
    assert sum(row["acquired_on"] == "2026-12-24" for row in manifest) == 2
    assert all(
        row["source_url"] == builder.BEMANIWIKI_PACK_SOURCE_URL
        for row in manifest
        if row["acquired_on"] == "2026-10-29"
    )
    assert all(
        row["source_url"] == builder.OFFICIAL_BEMANI_SELECTION_PACK6_SOURCE_URL
        for row in manifest
        if row["acquired_on"] == "2026-12-24"
    )
    assert metadata["confirmed_challenge_supplement_hash"] == (
        builder.confirmed_challenge_supplements_hash(
            build.confirmed_challenge_supplements
        )
    )

    summary = master_inspect.inspect_master_database(output_path)
    assert summary["confirmed_challenge_chart_count"] == 96
    assert summary["confirmed_challenge_supplement_hash"] == metadata[
        "confirmed_challenge_supplement_hash"
    ]


def test_confirmed_challenge_supplement_resolves_representative_song_chart_ids() -> None:
    build = confirmed_challenge_fixture_build()
    charts_by_song_and_style = {
        (supplement.title, supplement.play_style): supplement
        for supplement in build.confirmed_challenge_supplements
    }

    for title, expected_level in (("Ace out", 14), ("和風インザ洋風", 17)):
        song = next(song for song in build.songs if song.title == title)
        resolved = [
            charts_by_song_and_style[(title, play_style)]
            for play_style in ("SINGLE", "DOUBLE")
        ]
        assert {chart.level for chart in resolved} == {expected_level}
        assert all(chart.song_id == song.song_id for chart in resolved)
        assert all(
            chart.chart_id
            == builder.stable_id(
                "chart", song.song_id, chart.play_style, "CHALLENGE"
            )
            for chart in resolved
        )

    wiki_titles = {
        "7 Colors",
        "Harmonia",
        "In The Breeze",
        "Superior MAXXX",
        "Touch My Body",
        "True Blue",
        "クリムゾンゲイト",
        "パ→ピ→プ→Yeah!",
        "和風インザ洋風",
    }
    wiki_rows = [
        row
        for row in build.confirmed_challenge_supplements
        if row.title in wiki_titles
    ]
    assert len(wiki_rows) == 18
    assert all(row.source_url == builder.BEMANIWIKI_PACK_SOURCE_URL for row in wiki_rows)

    world_old_song_rows = [
        row for row in build.confirmed_challenge_supplements
        if row.title in {"華爛漫 -Flowers-", "BE LOVIN", "PARANOIA EVOLUTION"}
    ]
    assert len(world_old_song_rows) == 6
    assert all(
        row.source_url == builder.BEMANIWIKI_WORLD_OLD_SONGS_SOURCE_URL
        and row.acquired_on == "2026-10-25"
        for row in world_old_song_rows
    )


@pytest.mark.parametrize("play_style,level", [("SINGLE", 15), ("DOUBLE", 16)])
def test_vol8_existing_challenge_is_preserved(play_style: str, level: int) -> None:
    build = confirmed_challenge_fixture_build()
    song = next(song for song in build.songs if song.title == "GENOM SCREAMS")
    existing = builder.MasterChart(
        chart_id=builder.stable_id("chart", song.song_id, play_style, "CHALLENGE"),
        song_id=song.song_id,
        play_style=play_style,
        difficulty="CHALLENGE",
        level=level,
        raw_level=str(level),
        shock_arrow=True,
        is_removed=False,
        is_limited=True,
        notes="existing Wiki chart",
    )

    charts, supplements = builder.apply_confirmed_challenge_supplements((song,), (existing,))

    assert len(charts) == 2
    assert next(chart for chart in charts if chart.chart_id == existing.chart_id) == existing
    assert len(supplements) == 1
    assert supplements[0].play_style != play_style
    assert supplements[0].source_url == builder.BEMANIWIKI_PACK_SOURCE_URL
    assert supplements[0].acquired_on == "2026-10-29"

    with pytest.raises(ValueError, match="conflicts with source chart"):
        builder.apply_confirmed_challenge_supplements(
            (song,), (replace(existing, level=16 if play_style == "SINGLE" else 15),)
        )


def test_confirmed_challenge_supplement_rejects_level_conflict() -> None:
    song = builder.MasterSong(
        song_id=builder.stable_id("song", "Ace out", "Artist"),
        title="Ace out",
        artist="Artist",
        version="fixture",
        source_version="fixture",
        bpm="100",
        category="fixture",
        movie_stage="",
        availability="",
        notes="",
    )
    conflicting_chart = builder.MasterChart(
        chart_id=builder.stable_id("chart", song.song_id, "SINGLE", "CHALLENGE"),
        song_id=song.song_id,
        play_style="SINGLE",
        difficulty="CHALLENGE",
        level=15,
        raw_level="15",
        shock_arrow=False,
        is_removed=False,
        is_limited=False,
        notes="",
    )

    try:
        builder.apply_confirmed_challenge_supplements((song,), (conflicting_chart,))
    except ValueError as exc:
        assert "conflicts with source chart" in str(exc)
    else:
        raise AssertionError("conflicting confirmed CHALLENGE level should be rejected")


def test_write_master_database_creates_expected_schema_and_metadata(tmp_path: Path) -> None:
    build = builder.parse_master_html(
        FIXTURE_HTML,
        source_url="https://example.test/source",
        fetched_at="2026-07-04T00:00:00+00:00",
    )
    output_path = tmp_path / "ddrgp-master.sqlite"

    builder.write_master_database(
        output_path,
        build,
        master_version="fixture-v1",
        generated_at="2026-07-04T01:23:45+00:00",
    )

    with sqlite3.connect(output_path) as connection:
        song_count = connection.execute("SELECT COUNT(*) FROM songs").fetchone()[0]
        chart_count = connection.execute("SELECT COUNT(*) FROM charts").fetchone()[0]
        assert song_count == 3
        assert chart_count == 23

        metadata = dict(connection.execute("SELECT key, value FROM master_metadata"))
        assert metadata["master_version"] == "fixture-v1"
        assert metadata["source_url"] == "https://example.test/source"
        assert metadata["song_count"] == "3"
        assert metadata["chart_count"] == "23"
        assert metadata["song_alias_count"] == "0"
        assert metadata["generator_version"] == builder.PARSER_VERSION
        assert metadata["grand_prix_play_available_song_count"] == "0"

        rows = connection.execute(
            """
            SELECT s.title, c.play_style, c.difficulty, c.level, c.raw_level
            FROM charts c
            JOIN songs s ON s.song_id = c.song_id
            WHERE s.title = '踊るフィーバーロボ Eu-Robot mix'
            ORDER BY c.play_style, c.difficulty
            """
        ).fetchall()
        assert ("踊るフィーバーロボ Eu-Robot mix", "DOUBLE", "BASIC", 8, "8") in rows
        assert ("踊るフィーバーロボ Eu-Robot mix", "SINGLE", "CHALLENGE", 0, "-") not in rows

        snapshot = connection.execute(
            "SELECT source_url, content_hash, parser_version, html_content FROM source_snapshots"
        ).fetchone()
        assert snapshot[0] == "https://example.test/source"
        assert snapshot[1] == build.snapshot.content_hash
        assert snapshot[2] == builder.PARSER_VERSION
        assert "MAKE IT BETTER" in snapshot[3]


def test_write_master_database_records_official_availability_snapshot(
    tmp_path: Path,
) -> None:
    build = builder.parse_master_html(
        FIXTURE_HTML,
        source_url="https://example.test/source",
        official_html=OFFICIAL_FIXTURE_HTML,
        official_source_url="https://example.test/official",
        fetched_at="2026-07-04T00:00:00+00:00",
    )
    output_path = tmp_path / "ddrgp-master.sqlite"

    builder.write_master_database(
        output_path,
        build,
        master_version="fixture-v1",
        generated_at="2026-07-04T01:23:45+00:00",
    )

    with sqlite3.connect(output_path) as connection:
        metadata = dict(connection.execute("SELECT key, value FROM master_metadata"))
        assert metadata["official_source_url"] == "https://example.test/official"
        assert metadata["official_source_hash"] == build.official_snapshot.content_hash
        assert metadata["grand_prix_play_available_song_count"] == "2"
        assert metadata["free_play_available_song_count"] == "2"
        assert metadata["official_availability_matched_song_count"] == "3"
        assert metadata["song_alias_count"] == "0"
        rows = connection.execute(
            """
            SELECT title, free_play_available, grand_prix_play_available,
                   official_availability_match
            FROM songs
            ORDER BY title
            """
        ).fetchall()
        assert ("MAKE IT BETTER", 1, 1, "title_artist") in rows
        assert ("PARANOiA", 1, 0, "title_artist") in rows
        assert ("踊るフィーバーロボ Eu-Robot mix", 0, 1, "title_artist") in rows
        assert connection.execute("SELECT COUNT(*) FROM source_snapshots").fetchone()[0] == 2

    summary = master_inspect.inspect_master_database(output_path)
    assert summary["snapshot_count"] == 2
    assert summary["official_source_url"] == "https://example.test/official"
    assert summary["official_source_hash"] == build.official_snapshot.content_hash
    assert summary["grand_prix_play_available_song_count"] == "2"
    assert summary["song_alias_count"] == 0


def test_write_master_database_records_new_song_snapshot_and_inspects_it(
    tmp_path: Path,
) -> None:
    build = builder.parse_master_html(
        FIXTURE_HTML,
        source_url="https://example.test/source",
        new_song_html=NEW_SONG_FIXTURE_HTML,
        new_song_source_url="https://example.test/new-songs",
        official_html=OFFICIAL_FIXTURE_HTML,
        official_source_url="https://example.test/official",
        fetched_at="2026-07-04T00:00:00+00:00",
    )
    output_path = tmp_path / "ddrgp-master.sqlite"
    builder.write_master_database(output_path, build, master_version="fixture-v2")

    with sqlite3.connect(output_path) as connection:
        metadata = dict(connection.execute("SELECT key, value FROM master_metadata"))
        assert metadata["new_song_source_url"] == "https://example.test/new-songs"
        assert metadata["new_song_source_hash"] == build.new_song_snapshot.content_hash
        assert connection.execute("SELECT COUNT(*) FROM source_snapshots").fetchone()[0] == 3

    summary = master_inspect.inspect_master_database(output_path)
    assert summary["snapshot_count"] == 3
    assert summary["new_song_source_url"] == "https://example.test/new-songs"
    assert summary["new_song_source_hash"] == build.new_song_snapshot.content_hash


def test_auto_master_version_changes_when_only_official_snapshot_changes(
    tmp_path: Path,
) -> None:
    changed_official_html = OFFICIAL_FIXTURE_HTML.replace(
        "<td>MAKE IT BETTER</td><td>mitsu-O!</td><td>〇　※１</td><td>〇</td>",
        "<td>MAKE IT BETTER</td><td>mitsu-O!</td><td>〇　※１</td><td></td>",
    )
    original_build = builder.parse_master_html(
        FIXTURE_HTML,
        source_url="https://example.test/source",
        new_song_html=NEW_SONG_FIXTURE_HTML,
        new_song_source_url="https://example.test/new-songs",
        official_html=OFFICIAL_FIXTURE_HTML,
        official_source_url="https://example.test/official",
        fetched_at="2026-07-04T00:00:00+00:00",
    )
    changed_build = builder.parse_master_html(
        FIXTURE_HTML,
        source_url="https://example.test/source",
        new_song_html=NEW_SONG_FIXTURE_HTML,
        new_song_source_url="https://example.test/new-songs",
        official_html=changed_official_html,
        official_source_url="https://example.test/official",
        fetched_at="2026-07-04T00:00:00+00:00",
    )
    original_path = tmp_path / "original.sqlite"
    changed_path = tmp_path / "changed.sqlite"

    builder.write_master_database(original_path, original_build)
    builder.write_master_database(changed_path, changed_build)

    with sqlite3.connect(original_path) as original_connection:
        original_metadata = dict(
            original_connection.execute("SELECT key, value FROM master_metadata")
        )
    with sqlite3.connect(changed_path) as changed_connection:
        changed_metadata = dict(
            changed_connection.execute("SELECT key, value FROM master_metadata")
        )

    assert original_metadata["official_source_hash"] != changed_metadata["official_source_hash"]
    assert original_metadata["master_version"] != changed_metadata["master_version"]


def test_write_master_database_records_song_aliases_for_official_canonical_match(
    tmp_path: Path,
) -> None:
    build = builder.parse_master_html(
        ALIAS_FIXTURE_HTML,
        source_url="https://example.test/source",
        official_html=OFFICIAL_ALIAS_FIXTURE_HTML,
        official_source_url="https://example.test/official",
        fetched_at="2026-07-04T00:00:00+00:00",
    )
    output_path = tmp_path / "ddrgp-master.sqlite"

    builder.write_master_database(
        output_path,
        build,
        master_version="fixture-v1",
        generated_at="2026-07-04T01:23:45+00:00",
    )

    with sqlite3.connect(output_path) as connection:
        metadata = dict(connection.execute("SELECT key, value FROM master_metadata"))
        assert metadata["grand_prix_play_available_song_count"] == "1"
        assert metadata["official_availability_matched_song_count"] == "1"
        assert metadata["song_alias_count"] == "1"
        assert connection.execute(
            "SELECT title, artist, official_availability_match FROM songs"
        ).fetchone() == ("RЁVOLUTIФN", "TЁЯRA", "alias_title_artist")
        assert connection.execute(
            "SELECT alias_title, alias_artist, alias_type, source FROM song_aliases"
        ).fetchone() == ("RËVOLUTIФN", "TËЯRA", "wiki_source", "bemaniwiki")

    summary = master_inspect.inspect_master_database(output_path)
    assert summary["song_alias_count"] == 1


def test_inspect_master_database_writes_summary_for_valid_database(tmp_path: Path) -> None:
    build = builder.parse_master_html(
        FIXTURE_HTML,
        source_url="https://example.test/source",
        fetched_at="2026-07-04T00:00:00+00:00",
    )
    output_path = tmp_path / "ddrgp-master.sqlite"
    summary_path = tmp_path / "master-summary.json"
    builder.write_master_database(
        output_path,
        build,
        master_version="fixture-v1",
        generated_at="2026-07-04T01:23:45+00:00",
    )

    summary = master_inspect.inspect_master_database(output_path)
    master_inspect.write_summary(summary_path, summary)

    assert summary["song_count"] == 3
    assert summary["chart_count"] == 23
    assert summary["snapshot_count"] == 1
    assert summary["master_version"] == "fixture-v1"
    assert summary["source_hash"] == build.snapshot.content_hash
    assert summary["snapshot_source_hash"] == build.snapshot.content_hash
    assert summary["source_url"] == "https://example.test/source"
    assert summary["snapshot_source_url"] == "https://example.test/source"
    assert summary["snapshot_parser_version"] == builder.PARSER_VERSION
    assert json.loads(summary_path.read_text(encoding="utf-8")) == summary


def test_inspect_master_database_rejects_missing_required_metadata(tmp_path: Path) -> None:
    build = builder.parse_master_html(
        FIXTURE_HTML,
        source_url="https://example.test/source",
        fetched_at="2026-07-04T00:00:00+00:00",
    )
    output_path = tmp_path / "ddrgp-master.sqlite"
    builder.write_master_database(output_path, build, master_version="fixture-v1")

    with sqlite3.connect(output_path) as connection:
        connection.execute("DELETE FROM master_metadata WHERE key = 'generator_version'")

    try:
        master_inspect.inspect_master_database(output_path)
    except ValueError as exc:
        assert "missing required keys" in str(exc)
        assert "generator_version" in str(exc)
    else:
        raise AssertionError("inspect_master_database should reject missing metadata")


def test_inspect_master_database_rejects_metadata_count_mismatch(tmp_path: Path) -> None:
    build = builder.parse_master_html(
        FIXTURE_HTML,
        source_url="https://example.test/source",
        fetched_at="2026-07-04T00:00:00+00:00",
    )
    output_path = tmp_path / "ddrgp-master.sqlite"
    builder.write_master_database(output_path, build, master_version="fixture-v1")

    with sqlite3.connect(output_path) as connection:
        connection.execute(
            "UPDATE master_metadata SET value = '999' WHERE key = 'song_count'"
        )

    try:
        master_inspect.inspect_master_database(output_path)
    except ValueError as exc:
        assert "song_count" in str(exc)
    else:
        raise AssertionError("inspect_master_database should reject mismatched metadata")


def test_inspect_master_database_rejects_source_hash_mismatch(tmp_path: Path) -> None:
    build = builder.parse_master_html(
        FIXTURE_HTML,
        source_url="https://example.test/source",
        fetched_at="2026-07-04T00:00:00+00:00",
    )
    output_path = tmp_path / "ddrgp-master.sqlite"
    builder.write_master_database(output_path, build, master_version="fixture-v1")

    with sqlite3.connect(output_path) as connection:
        connection.execute(
            "UPDATE master_metadata SET value = 'mismatched' WHERE key = 'source_hash'"
        )

    try:
        master_inspect.inspect_master_database(output_path)
    except ValueError as exc:
        assert "source_hash" in str(exc)
    else:
        raise AssertionError("inspect_master_database should reject mismatched source hash")


def test_inspect_master_database_rejects_source_url_mismatch(tmp_path: Path) -> None:
    build = builder.parse_master_html(
        FIXTURE_HTML,
        source_url="https://example.test/source",
        fetched_at="2026-07-04T00:00:00+00:00",
    )
    output_path = tmp_path / "ddrgp-master.sqlite"
    builder.write_master_database(output_path, build, master_version="fixture-v1")

    with sqlite3.connect(output_path) as connection:
        connection.execute(
            "UPDATE master_metadata SET value = 'https://example.test/other' "
            "WHERE key = 'source_url'"
        )

    try:
        master_inspect.inspect_master_database(output_path)
    except ValueError as exc:
        assert "source_url" in str(exc)
    else:
        raise AssertionError("inspect_master_database should reject mismatched source URL")


def test_parse_master_html_handles_edge_level_and_chart_identity_cases() -> None:
    build = builder.parse_master_html(
        EDGE_FIXTURE_HTML,
        source_url="https://example.test/edge-source",
        fetched_at="2026-07-04T00:00:00+00:00",
    )

    assert len(build.songs) == 4
    assert len(build.charts) == 11

    limited_song = next(song for song in build.songs if song.title == "LIMITED TEST")
    limited_charts = [chart for chart in build.charts if chart.song_id == limited_song.song_id]
    assert len(limited_charts) == 3
    assert {(chart.difficulty, chart.level, chart.raw_level) for chart in limited_charts} == {
        ("BEGINNER", 10, "10(旧9)"),
        ("BASIC", 12, "[SA] 12"),
        ("DIFFICULT", 10, "10;"),
    }
    assert all(chart.is_removed for chart in limited_charts)
    assert all(chart.is_limited for chart in limited_charts)
    assert all(chart.notes == "削 GP99" for chart in limited_charts)
    assert {
        (chart.difficulty, chart.shock_arrow) for chart in limited_charts
    } >= {
        ("BASIC", True),
        ("BEGINNER", False),
    }

    side_only_song = next(song for song in build.songs if song.title == "SIDE ONLY")
    side_only_charts = [chart for chart in build.charts if chart.song_id == side_only_song.song_id]
    assert len(side_only_charts) == 6
    assert {
        (chart.play_style, chart.difficulty, chart.level) for chart in side_only_charts
    } == {
        ("DOUBLE", "BASIC", 6),
        ("DOUBLE", "DIFFICULT", 8),
        ("SINGLE", "BEGINNER", 1),
        ("SINGLE", "BASIC", 4),
        ("SINGLE", "DIFFICULT", 7),
        ("SINGLE", "EXPERT", 10),
    }

    ix_song = next(song for song in build.songs if song.artist == "dj TAKA VS DJ TOTTO feat.藍")
    assert ix_song.title == "IX"
    assert any(song.title == "neko*neko" for song in build.songs)


def test_parse_master_html_rejects_conflicting_duplicate_chart_identity() -> None:
    conflicting_html = EDGE_FIXTURE_HTML.replace(
        "    <td>1</td><td>4</td><td>7</td><td>10</td><td>-</td>\n"
        "    <td>-</td><td>-</td><td>-</td><td>-</td>",
        "    <td>1</td><td>4</td><td>7</td><td>10</td><td>-</td>\n"
        "    <td>9</td><td>-</td><td>-</td><td>-</td>",
    )

    try:
        builder.parse_master_html(conflicting_html)
    except ValueError as exc:
        assert "conflicting chart rows" in str(exc)
    else:
        raise AssertionError("parse_master_html should reject conflicting chart rows")


def test_bpm_annotation_does_not_split_wiki_and_official_song_identity() -> None:
    from master.identity_registry import SongIdentityRegistry

    title = "Nostalgic Blood of the Strife"
    html = FIXTURE_HTML.replace(
        "MAKE IT BETTER", title + '<br class="spacer"/><a href="#BPM">※</a>'
    ).replace("mitsu-O!", "Laur")
    official_html = OFFICIAL_FIXTURE_HTML.replace("MAKE IT BETTER", title).replace(
        "mitsu-O!", "Laur"
    )

    build = builder.parse_master_html(
        html,
        new_song_html=html.replace('<br class="spacer"/><a href="#BPM">※</a>', ""),
        official_html=official_html,
        identity_registry=SongIdentityRegistry.load(),
    )

    songs = [song for song in build.songs if song.title.startswith(title)]
    assert len(songs) == 1
    assert songs[0].title == title
    assert songs[0].song_id == "song_563b7bc934ac8d92"
    assert songs[0].grand_prix_play_available
    assert songs[0].official_availability_match == "title_artist"
    charts = [chart for chart in build.charts if chart.song_id == songs[0].song_id]
    assert len(charts) == 9
    assert len({chart.chart_id for chart in charts}) == 9


@pytest.mark.parametrize("cell_html", ['<td>曲名※</td>', '<td>曲名<a href="#other">※</a></td>'])
def test_literal_annotation_symbol_is_preserved(cell_html: str) -> None:
    cell = builder.parse_soup(cell_html).find("td")

    assert "※" in builder.normalize_table_cell_text(cell)


def test_registered_arcade_only_song_stays_outside_grand_prix(tmp_path: Path) -> None:
    from master.identity_registry import SongIdentityRegistry

    title = "access super [hyper] focus"
    html = FIXTURE_HTML.replace("MAKE IT BETTER", title).replace("mitsu-O!", "kiraku")
    official_html = OFFICIAL_FIXTURE_HTML + """
    <table class="m_list">
      <tr><th>タイトル</th><th>アーティスト</th><th>トライアルノーマルプレー</th>
          <th>アーケードノーマルプレー</th><th>アーケードプレミアムプレー</th></tr>
      <tr><td>access super [hyper] focus</td><td>kiraku</td>
          <td>〇</td><td>〇</td><td>〇</td></tr>
    </table>
    """

    build = builder.parse_master_html(
        html,
        official_html=official_html,
        identity_registry=SongIdentityRegistry.load(),
    )
    song = next(song for song in build.songs if song.title == title)
    assert song.song_id == "song_5efa1f4b770dea46"
    assert not song.grand_prix_play_available
    assert not song.free_play_available
    assert song.official_availability_match == "not_found"
    assert len([chart for chart in build.charts if chart.song_id == song.song_id]) == 9

    output = tmp_path / "master.sqlite"
    builder.write_master_database(output, build)
    master_inspect.inspect_master_database(output)
    with sqlite3.connect(output) as connection:
        assert connection.execute(
            "SELECT grand_prix_play_available FROM songs WHERE song_id = ?", (song.song_id,)
        ).fetchone() == (0,)


def test_aquarion_keeps_only_official_id_charts_active(tmp_path: Path) -> None:
    wiki_song_id = "song_9a2fd399aa09627f"
    gp_song_id = "song_a6e09308f6d45eea"
    wiki_html = FIXTURE_HTML.replace(
        '<td colspan="15">DDR 1st</td>', '<td colspan="15">DDR GRAND PRIX</td>'
    ).replace(
        "<td>MAKE IT BETTER</td><td>mitsu-O!</td>",
        "<td>創世のアクエリオン</td><td>(AKINO)</td>",
    ).replace(
        "<td>3</td><td>7</td><td>9</td><td>11</td><td>14</td>\n"
        "    <td>7</td><td>9</td><td>11</td><td>14</td>",
        "<td>1</td><td>4</td><td>7</td><td>11</td><td>-</td>\n"
        "    <td>4</td><td>7</td><td>11</td><td>-</td>",
    )
    official_html = OFFICIAL_FIXTURE_HTML.replace(
        "<td>MAKE IT BETTER</td><td>mitsu-O!</td>", "<td>創聖のアクエリオン</td><td></td>"
    )
    registry = SongIdentityRegistry.load()
    assert registry.resolve("創世のアクエリオン", "(AKINO)") == wiki_song_id
    assert registry.resolve("創聖のアクエリオン", "") == gp_song_id

    wiki_build = builder.parse_master_html(wiki_html, identity_registry=registry)
    build = builder.parse_master_html(
        wiki_html, official_html=official_html, identity_registry=registry
    )
    by_id = {song.song_id: song for song in build.songs}
    gp_song = by_id[gp_song_id]
    assert (gp_song.title, gp_song.artist) == ("創聖のアクエリオン", "")
    assert gp_song.grand_prix_play_available
    wiki_song = by_id[wiki_song_id]
    assert not wiki_song.grand_prix_play_available
    assert gp_song.version == wiki_song.version == "DDR GRAND PRIX"
    assert (gp_song.source_version, gp_song.bpm, gp_song.category) == (
        wiki_song.source_version, wiki_song.bpm, wiki_song.category,
    )
    wiki_charts = tuple(chart for chart in wiki_build.charts if chart.song_id == wiki_song_id)
    assert len(wiki_charts) == 7
    assert tuple(chart for chart in build.charts if chart.song_id == wiki_song_id) == tuple(
        replace(chart, is_removed=True) for chart in wiki_charts
    )
    assert tuple(chart for chart in build.charts if chart.song_id == gp_song_id) == tuple(
        replace(
            chart, song_id=gp_song_id,
            chart_id=stable_identity_id_v1("chart", gp_song_id, chart.play_style, chart.difficulty),
        )
        for chart in wiki_charts
    )

    output = tmp_path / "master.sqlite"
    builder.write_master_database(output, build)
    with sqlite3.connect(output) as connection:
        assert connection.execute(
            "SELECT COUNT(*) FROM charts WHERE song_id IN (?, ?) AND is_removed=0",
            (gp_song_id, wiki_song_id),
        ).fetchone() == (7,)
        assert connection.execute(
            "SELECT status FROM song_ac_history WHERE song_id=?", (gp_song_id,)
        ).fetchone() == ("confirmed_no_ac",)
        candidates = connection.execute(
            "SELECT song_id, chart_id FROM charts JOIN songs USING (song_id) "
            "WHERE play_style='SINGLE' AND difficulty='BEGINNER' AND level=1 "
            "AND grand_prix_play_available=1"
        ).fetchall()
    assert candidates == [
        (gp_song_id, stable_identity_id_v1("chart", gp_song_id, "SINGLE", "BEGINNER"))
    ]


def test_apply_official_availability_does_not_overwrite_same_title_non_gp_song() -> None:
    from master.identity_registry import SongIdentityRegistry

    registry = SongIdentityRegistry(
        {
            ("PARANOiA", "180"): "song_d8d54b9cb84bcca3",
            ("PARANOiA", "180 (169-183)"): "song_d8d54b9cb84bcca3",
            ("Paranoia", "DiGiTAL WiNG feat. 花たん"): "song_d242f9db8d21d1ff",
        }
    )
    gp_song = builder.MasterSong(
        song_id="song_d8d54b9cb84bcca3",
        title="PARANOiA",
        artist="180 (169-183)",
        version="DanceDanceRevolution",
        source_version="",
        bpm="180",
        category="",
        movie_stage="",
        availability="",
        notes="",
    )
    non_gp_song = builder.MasterSong(
        song_id="song_d242f9db8d21d1ff",
        title="Paranoia",
        artist="DiGiTAL WiNG feat. 花たん",
        version="DanceDanceRevolution WORLD",
        source_version="",
        bpm="150",
        category="",
        movie_stage="",
        availability="",
        notes="",
    )
    official_entries = (
        builder.OfficialSongAvailability(
            title="PARANOiA",
            artist="180",
            free_play_available=True,
            grand_prix_play_available=True,
        ),
    )

    updated, aliases = builder.apply_official_availability(
        (gp_song, non_gp_song),
        official_entries,
        identity_registry=registry,
    )
    by_id = {song.song_id: song for song in updated}

    assert by_id["song_d8d54b9cb84bcca3"].title == "PARANOiA"
    assert by_id["song_d8d54b9cb84bcca3"].artist == "180"
    assert by_id["song_d8d54b9cb84bcca3"].grand_prix_play_available is True
    assert by_id["song_d8d54b9cb84bcca3"].official_availability_match == "alias_title_artist"

    assert by_id["song_d242f9db8d21d1ff"].title == "Paranoia"
    assert by_id["song_d242f9db8d21d1ff"].artist == "DiGiTAL WiNG feat. 花たん"
    assert by_id["song_d242f9db8d21d1ff"].grand_prix_play_available is False
    assert by_id["song_d242f9db8d21d1ff"].official_availability_match == "not_found"
    assert len(aliases) == 1
    assert aliases[0].song_id == "song_d8d54b9cb84bcca3"


def test_parse_master_html_rejects_missing_song_list_table() -> None:
    try:
        builder.parse_master_html("<html><table><tr><td>not songs</td></tr></table></html>")
    except ValueError as exc:
        assert "song list tables" in str(exc)
    else:
        raise AssertionError("parse_master_html should reject unrelated HTML")
