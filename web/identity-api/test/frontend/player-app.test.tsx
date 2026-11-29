import { act, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { PlayerApp } from "../../src/client/App";
import type { PublicBestItem, PublicFlareResponse, PublicPlayer } from "../../src/client/types";
import { readPageState } from "../../src/client/url-state";

function bestItem(title: string, overrides: Partial<PublicBestItem> = {}): PublicBestItem {
  return { chart_id: title, title, artist: "Artist", difficulty: "EXPERT",
    level: 17, version: "DDRMAX", is_removed: false, best: null, ...overrides };
}

function bestPage(items: PublicBestItem[], nextCursor: string | null = null) {
  return Response.json({ style: "SP", mode: "title", summary: null, items, next_cursor: nextCursor });
}

const goldBest = { score: 990000, ex_score: 1250, rank: "AAA", clear_type: "PFC", flare_rank: "IX" } as const;
const level = (value: number, done: number) => ({
  level: value, active_chart_count: 4, active_published_best_count: done,
  rank_counts: { aaa: Math.min(1, done), aa_plus: 0, aa: Math.max(0, done - 1), a: 0, b_or_below: 0 },
  clear_counts: { mfc: 0, pfc: Math.min(1, done), gfc: 0, fc: Math.max(0, done - 1), clear: 0, failed: 0 },
  flare_counts: { ex: 0, ix: Math.min(1, done), viii: 0, vii: 0, i_to_vi: 0 },
});

function summary(bestCount: number, levels: ReturnType<typeof level>[] = [level(17, bestCount)]) {
  return {
    published_best_count: bestCount, aaa_count: bestCount, fc_plus_count: bestCount,
    active_chart_count: 4, active_published_best_count: bestCount, levels,
    flare_skill: {
      total: bestCount > 0 ? 977 : 0,
      rank: { main: "NONE", sub: bestCount > 0 ? "+" as const : null },
      categories: {
        CLASSIC: { total: 0, target_count: 0 },
        WHITE: { total: 0, target_count: 0 },
        GOLD: { total: bestCount > 0 ? 977 : 0, target_count: bestCount > 0 ? 1 : 0 },
      },
    },
  };
}

const player: PublicPlayer = {
  public_player_id: "p_test", display_name: "2TEN",
  public_bests_updated_at: "2026-09-21T01:02:03.000Z", default_style: "SP",
  styles: { SP: summary(2, [level(5, 1), level(17, 2), level(19, 0)]), DP: summary(1, [level(13, 1)]) },
};
const emptyPlayer: PublicPlayer = {
  ...player, public_bests_updated_at: null, styles: { SP: summary(0), DP: summary(0) },
};

function openAt(query: string) {
  history.replaceState(null, "", `/player/p_test${query}`);
}

function mockBests(items: PublicBestItem[] = []) {
  const fetchMock = vi.fn<typeof fetch>(() => Promise.resolve(bestPage(items)));
  vi.stubGlobal("fetch", fetchMock);
  return fetchMock;
}

function activeLevel(value: number) {
  return screen.getByRole("button", { name: new RegExp(`^Lv\\.${value}（`) });
}

function flareResponse(style: PublicFlareResponse["style"] = "SP", title = "Target", total = 55000): PublicFlareResponse {
  return {
    style, total, rank: total === 90000 ? { main: "WORLD", sub: null } : { main: "URANUS", sub: "++" },
    categories: (["CLASSIC", "WHITE", "GOLD"] as const).map((category, index) => {
      const target_count = [30, 12, 0][index];
      return { category, total: [30000, 25000, 0][index], target_count,
        targets: Array.from({ length: target_count }, (_, row) => ({
          chart_id: `${category}-${row}`, title: `${title} ${category} ${row + 1}`,
          difficulty: "EXPERT", level: 17, flare_rank: "IX", flare_skill: 1000 - row,
        })) };
    }),
  };
}

afterEach(() => vi.unstubAllGlobals());

describe("PlayerApp", () => {
  it.each(["", "?view=overview", "?view=best&mode=unknown"])(
    "renders the banner from bootstrap and fetches the highest recorded level (%s)", async (query) => {
      openAt(query);
      const fetchMock = mockBests([bestItem("Recorded", { best: goldBest })]);
      render(<PlayerApp player={player} />);
      expect(screen.getByRole("heading", { name: "2TEN" })).toBeInTheDocument();
      expect(screen.getByText("AAA 2 · FC+ 2")).toBeInTheDocument();
      expect(screen.getByText("C 0 · W 0 · G 977")).toBeInTheDocument();
      expect(screen.getByRole("tab", { name: "自己ベスト" })).toHaveAttribute("aria-selected", "true");
      expect(screen.getByRole("tab", { name: "レベル" })).toHaveAttribute("aria-selected", "true");
      expect(activeLevel(17)).toHaveAttribute("aria-pressed", "true");
      expect(within(screen.getByRole("group", { name: "レベル" })).getAllByRole("button").map((button) =>
        button.querySelector("strong")?.textContent)).toEqual(["Lv.19", "Lv.17", "Lv.5"]);
      expect(screen.getByText("公開記録 2 / 4 譜面")).toBeInTheDocument();
      expect(within(screen.getByRole("list", { name: "レベル別達成状況" })).getAllByRole("listitem").map((item) =>
        item.textContent)).toEqual(["AAA 1", "AA+ 0", "AA〜AA- 1", "A+〜A- 0", "B+〜D 0", "未記録 2"]);
      expect(await screen.findByRole("button", { name: "Recorded" })).toBeInTheDocument();
      expect(screen.getByRole("columnheader", { name: "曲名" })).toBeInTheDocument();
      expect(screen.getByRole("link", { name: "利用ガイド" })).toHaveAttribute(
        "href", "https://github.com/tts1374/ddrgp_scorelog/blob/main/docs/user-guide.md",
      );
      expect(screen.getByRole("link", { name: "GitHub" })).toHaveAttribute("href", "https://github.com/tts1374/ddrgp_scorelog");
      expect(fetchMock).toHaveBeenCalledExactlyOnceWith(
        "/api/v1/public/players/p_test/bests?style=SP&mode=level&sort=score_desc&level=17", expect.anything(),
      );
      expect(window.location.search).not.toContain("view=");
    },
  );

  it("retains each style's level and restores an explicit level from history", async () => {
    openAt("?style=SP&mode=level&level=12");
    const fetchMock = mockBests();
    render(<PlayerApp player={player} />);
    expect(activeLevel(12)).toHaveAttribute("aria-pressed", "true");
    fireEvent.click(activeLevel(5));
    fireEvent.click(screen.getByRole("button", { name: "DOUBLE" }));
    expect(activeLevel(13)).toHaveAttribute("aria-pressed", "true");
    expect(screen.getByText("AAA 1 · FC+ 1")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "SINGLE" }));
    expect(activeLevel(5)).toHaveAttribute("aria-pressed", "true");
    const length = history.length;
    openAt("?style=SP&mode=level&level=12");
    fireEvent.popState(window);
    expect(activeLevel(12)).toHaveAttribute("aria-pressed", "true");
    expect(history.length).toBe(length);
    await screen.findByText("条件に一致する自己ベストの対象譜面はありません");
    expect(fetchMock.mock.calls.at(-1)?.[0]).toContain("level=12");
    expect(readPageState("?style=DP&level=invalid", emptyPlayer)).toMatchObject({ mode: "level", level: 1 });
  });

  it("restores a version deep link, changes exploration modes, and replaces history for title search", async () => {
    openAt("?style=DP&view=best&mode=version&version=UnknownVersion&sort=level_asc");
    const fetchMock = mockBests([bestItem("Version result")]);
    render(<PlayerApp player={player} />);
    expect(screen.getByRole("button", { name: "DOUBLE" })).toHaveAttribute("aria-pressed", "true");
    expect(screen.getByRole("button", { name: "UnknownVersion" })).toHaveAttribute("aria-pressed", "true");
    expect(screen.getByRole("heading", { name: "UnknownVersion" })).toBeInTheDocument();
    expect(fetchMock.mock.calls[0]?.[0]).toContain("version=UnknownVersion");
    fireEvent.click(screen.getByRole("button", { name: "DDRMAX" }));
    expect(fetchMock.mock.calls.at(-1)?.[0]).toContain("version=DDRMAX");
    fireEvent.click(screen.getByRole("tab", { name: "曲名" }));
    const search = screen.getByRole("searchbox", { name: "曲名" });
    expect(search).toHaveAttribute("placeholder", "曲名で検索");
    const length = history.length;
    fireEvent.change(search, { target: { value: " max " } });
    expect(history.length).toBe(length);
    expect(fetchMock.mock.calls.at(-1)?.[0]).toContain("q=max");
    expect(screen.getByRole("heading", { name: "「max」" })).toBeInTheDocument();
    const sort = screen.getByRole("combobox", { name: "並び順" });
    expect(sort).toHaveValue("level_asc");
    expect(within(sort).getAllByRole("option").map((option) => option.getAttribute("value"))).toEqual([
      "score_desc", "score_asc", "ex_score_desc", "title_asc", "level_asc",
    ]);
    fireEvent.change(sort, { target: { value: "ex_score_desc" } });
    expect(fetchMock.mock.calls.at(-1)?.[0]).toContain("sort=ex_score_desc");
    fireEvent.click(screen.getByRole("tab", { name: "レベル" }));
    expect(activeLevel(13)).toHaveAttribute("aria-pressed", "true");
    expect(await screen.findByRole("button", { name: "Version result" })).toBeInTheDocument();
  });

  it("switches level breakdowns locally and retains the selected breakdown across levels and styles", async () => {
    const fetchMock = mockBests([bestItem("Recorded", { best: goldBest }), bestItem("Missing record")]);
    render(<PlayerApp player={player} />);
    const missing = (await screen.findByRole("button", { name: "Missing record" })).closest("tr")!;
    expect(within(missing).getAllByText("—")).toHaveLength(4);
    expect(missing.querySelector(".result-badge")).toBeNull();
    expect(screen.queryByRole("group", { name: "クイックフィルター" })).not.toBeInTheDocument();

    const url = location.href;
    const historyLength = history.length;
    const tabs = within(screen.getByRole("tablist", { name: "レベル別達成状況の種別" }));
    const rank = tabs.getByRole("tab", { name: "RANK" });
    const clear = tabs.getByRole("tab", { name: "CLEAR" });
    const flare = tabs.getByRole("tab", { name: "FLARE" });
    const expectBreakdown = (name: string, labels: string[], widths: string[]) => {
      const panel = screen.getByRole("tabpanel", { name });
      expect(within(panel).getAllByRole("listitem").map((item) => item.textContent)).toEqual(labels);
      expect([...panel.querySelectorAll("rect")].map((rect) => rect.getAttribute("width"))).toEqual(widths);
    };
    expect(rank).toHaveAttribute("aria-selected", "true");
    expectBreakdown("RANK", ["AAA 1", "AA+ 0", "AA〜AA- 1", "A+〜A- 0", "B+〜D 0", "未記録 2"],
      ["25", "0", "25", "0", "0", "50"]);
    fireEvent.click(clear);
    expectBreakdown("CLEAR", ["MFC 0", "PFC 1", "GFC 0", "FC 1", "CLEAR 0", "FAILED 0", "未記録 2"],
      ["0", "25", "0", "25", "0", "0", "50"]);
    fireEvent.keyDown(clear, { key: "ArrowRight" });
    expect(flare).toHaveFocus();
    expectBreakdown("FLARE", ["EX 0", "IX 1", "VIII 0", "VII 0", "I〜VI 0", "未取得 3"],
      ["0", "25", "0", "0", "0", "75"]);
    fireEvent.keyDown(flare, { key: "Home" });
    expect(rank).toHaveFocus();
    fireEvent.keyDown(rank, { key: "End" });
    expect(flare).toHaveFocus();
    expect(location.href).toBe(url);
    expect(history.length).toBe(historyLength);
    expect(fetchMock).toHaveBeenCalledTimes(1);

    fireEvent.click(activeLevel(19));
    expect(flare).toHaveAttribute("aria-selected", "true");
    expectBreakdown("FLARE", ["EX 0", "IX 0", "VIII 0", "VII 0", "I〜VI 0", "未取得 4"],
      ["0", "0", "0", "0", "0", "100"]);
    fireEvent.click(screen.getByRole("button", { name: "DOUBLE" }));
    expect(flare).toHaveAttribute("aria-selected", "true");
    for (const mode of ["バージョン", "曲名"]) {
      fireEvent.click(screen.getByRole("tab", { name: mode }));
      expect(screen.queryByRole("tablist", { name: "レベル別達成状況の種別" })).not.toBeInTheDocument();
      expect(document.querySelector(".attainment-bar")).toBeNull();
    }
    await screen.findByRole("button", { name: "Recorded" });
  });
  it("expands rows with master category points and suppresses points on removed charts", async () => {
    const title = "50th Memorial Songs -二人の時 ～under the cherry blossoms～-";
    mockBests([
      bestItem(title, { artist: "Original Artist", version: "DDR GRAND PRIX", flare_category: "WHITE", best: goldBest }),
      bestItem("Removed chart", { is_removed: true, best: goldBest }),
    ]);
    render(<PlayerApp player={player} />);
    const trigger = await screen.findByRole("button", { name: title });
    const artist = within(trigger.closest("tr")!).getByText("Original Artist");
    expect(artist).toHaveAttribute("title", "Original Artist");
    const drawer = document.getElementById(trigger.getAttribute("aria-controls")!)!;
    expect(drawer).not.toBeVisible();
    fireEvent.click(trigger);
    expect(trigger).toHaveAttribute("aria-expanded", "true");
    expect(drawer).toBeVisible();
    expect(within(drawer).getByText(title)).toBeInTheDocument();
    expect(within(drawer).getByText("Original Artist")).toBeInTheDocument();
    expect(within(drawer).getByText("初出：DDR GRAND PRIX")).toBeInTheDocument();
    expect(within(drawer).getByText("フレアスキル枠：WHITE")).toBeInTheDocument();
    expect(within(drawer).getByText("算出ポイント：977 pt")).toBeInTheDocument();
    fireEvent.click(artist);
    expect(drawer).not.toBeVisible();
    fireEvent.click(screen.getByRole("button", { name: "Removed chart" }));
    expect(screen.getByText("フレアスキル枠：CLASSIC")).toBeVisible();
    expect(screen.getByText("算出ポイント：—")).toBeVisible();
  });

  it("excludes an active AC chart from Flare Skill when the API category is explicitly null", async () => {
    mockBests([bestItem("Excluded AC chart", { version: "DDRMAX", flare_category: null, best: goldBest })]);
    render(<PlayerApp player={player} />);
    const trigger = await screen.findByRole("button", { name: "Excluded AC chart" });
    fireEvent.click(trigger);
    const drawer = document.getElementById(trigger.getAttribute("aria-controls")!)!;
    expect(within(drawer).getByText("フレアスキル枠：対象外")).toBeVisible();
    expect(within(drawer).getByText("算出ポイント：—")).toBeVisible();
  });

  it("replaces the desktop table with mobile cards if the media query changes", async () => {
    const media = Object.assign(new EventTarget(), { matches: false });
    vi.stubGlobal("matchMedia", vi.fn(() => media));
    mockBests([bestItem("Recorded")]);
    render(<PlayerApp player={player} />);
    expect(await screen.findByRole("table")).toBeInTheDocument();
    expect(document.querySelector(".mobile-best-card")).toBeNull();
    act(() => {
      media.matches = true;
      media.dispatchEvent(new Event("change"));
    });
    expect(screen.queryByRole("table")).not.toBeInTheDocument();
    const select = screen.getByRole("combobox", { name: "レベル" });
    expect(select).toHaveValue("17");
    expect(within(select).getByRole("option", { name: "Lv.17（2 / 4 譜面）" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Recordedの詳細" })).toBeInTheDocument();
  });

  it("shows loading and retries a failed initial request", async () => {
    let resolveFetch: ((response: Response) => void) | undefined;
    const fetchMock = vi.fn()
      .mockImplementationOnce(() => new Promise<Response>((resolve) => { resolveFetch = resolve; }))
      .mockResolvedValueOnce(bestPage([]));
    vi.stubGlobal("fetch", fetchMock);
    render(<PlayerApp player={player} />);
    expect(screen.getByLabelText("自己ベストを読み込んでいます")).toBeInTheDocument();
    resolveFetch?.(new Response("", { status: 503 }));
    expect(await screen.findByRole("alert")).toHaveTextContent("公開データを読み込めませんでした");
    fireEvent.click(screen.getByRole("button", { name: "もう一度読み込む" }));
    expect(await screen.findByText("条件に一致する自己ベストの対象譜面はありません")).toBeInTheDocument();
  });

  it("keeps loaded rows after a 503 and retries that cursor exactly once", async () => {
    openAt("?mode=title");
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(bestPage([bestItem("First"), bestItem("Second")], "same-page-2"))
      .mockResolvedValueOnce(new Response("", { status: 503 }))
      .mockResolvedValueOnce(bestPage([bestItem("Third")]));
    vi.stubGlobal("fetch", fetchMock);
    render(<PlayerApp player={player} />);
    expect(await screen.findByRole("button", { name: "First" })).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "続きを見る" }));
    expect(await screen.findByRole("alert")).toHaveTextContent("続きを読み込めませんでした");
    expect(document.querySelectorAll(".score-row")).toHaveLength(2);
    expect(screen.getByText("2譜面")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "続きをもう一度読み込む" }));
    expect(await screen.findByRole("button", { name: "Third" })).toBeInTheDocument();
    expect(document.querySelectorAll(".score-row")).toHaveLength(3);
    expect(screen.getByText("3譜面")).toBeInTheDocument();
    expect(fetchMock.mock.calls[1][0]).toBe(fetchMock.mock.calls[2][0]);
    expect(fetchMock.mock.calls[2][0]).toContain("cursor=same-page-2");
    expect(screen.queryByRole("alert")).not.toBeInTheDocument();
  });

  it("shows zero-best players with banner data and skips both list requests", () => {
    const fetchMock = mockBests();
    render(<PlayerApp player={emptyPlayer} />);
    expect(screen.getByRole("heading", { name: "2TEN" })).toBeVisible();
    expect(screen.getByText("最終更新：まだありません")).toBeInTheDocument();
    expect(screen.getByText("AAA 0 · FC+ 0")).toBeInTheDocument();
    expect(screen.getByRole("heading", { name: "自己ベストはまだありません" })).toBeInTheDocument();
    expect(screen.queryByRole("heading", { name: "Playerが見つかりません" })).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole("tab", { name: "フレアスキル" }));
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it("announces clipboard success and failure", async () => {
    const writeText = vi.fn().mockResolvedValueOnce(undefined).mockRejectedValueOnce(new Error("denied"));
    vi.stubGlobal("navigator", { clipboard: { writeText } });
    render(<PlayerApp player={emptyPlayer} />);
    const button = screen.getByRole("button", { name: "URLをコピー" });
    fireEvent.click(button);
    expect(writeText).toHaveBeenCalledWith(window.location.href);
    const status = screen.getByRole("status");
    expect(status).toHaveAttribute("aria-live", "polite");
    await waitFor(() => expect(status).toHaveTextContent("公開URLをコピーしました"));
    fireEvent.click(button);
    await waitFor(() => expect(status).toHaveTextContent("URLをコピーできませんでした"));
  });

  it("shows next-rank progress and expands and collapses Flare categories independently", async () => {
    openAt("?view=flare");
    const fetchMock = vi.fn(() => Promise.resolve(Response.json(flareResponse())));
    vi.stubGlobal("fetch", fetchMock);
    render(<PlayerApp player={player} />);
    expect(await screen.findByRole("heading", { name: "SINGLE フレアスキルランク" })).toBeInTheDocument();
    const progress = screen.getByRole("progressbar", { name: "次のランク URANUS+++ まであと 1,250 pt" });
    expect(progress).toHaveAttribute("value", "2500");
    expect(progress).toHaveAttribute("max", "3750");
    expect(screen.getByText("30位ボーダー 971 pt")).toBeInTheDocument();
    expect(screen.getByText("対象譜面はまだありません")).toBeInTheDocument();
    const classic = screen.getByRole("heading", { name: "CLASSIC" }).closest("article")!;
    const white = screen.getByRole("heading", { name: "WHITE" }).closest("article")!;
    expect(within(classic).getByText("上位 10 / 30 譜面")).toBeInTheDocument();
    fireEvent.click(within(classic).getByRole("button", { name: "全30件を見る" }));
    expect(within(classic).getByText("Target CLASSIC 30")).toBeInTheDocument();
    expect(within(white).queryByText("Target WHITE 12")).not.toBeInTheDocument();
    fireEvent.click(within(white).getByRole("button", { name: "全12件を見る" }));
    fireEvent.click(within(classic).getByRole("button", { name: "折りたたむ" }));
    expect(within(classic).queryByText("Target CLASSIC 30")).not.toBeInTheDocument();
    expect(within(white).getByText("Target WHITE 12")).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledTimes(1);
  });

  it("ignores an older Flare response after switching style and caps progress at WORLD", async () => {
    openAt("?view=flare");
    let finishSingle: ((response: Response) => void) | undefined;
    vi.stubGlobal("fetch", vi.fn((url: string) => url.includes("style=SP")
      ? new Promise<Response>((resolve) => { finishSingle = resolve; })
      : Promise.resolve(Response.json(flareResponse("DP", "Current DP", 90000)))));
    render(<PlayerApp player={player} />);
    await waitFor(() => expect(finishSingle).toBeDefined());
    fireEvent.click(screen.getByRole("button", { name: "DOUBLE" }));
    expect(await screen.findByText("Current DP CLASSIC 1")).toBeInTheDocument();
    const progress = screen.getByRole("progressbar", { name: "最高ランク到達済み" }) as HTMLProgressElement;
    expect(progress.position).toBe(1);
    await act(async () => { finishSingle!(Response.json(flareResponse("SP", "Old SP"))); });
    expect(screen.getByText("Current DP CLASSIC 1")).toBeInTheDocument();
    expect(screen.queryByText("Old SP CLASSIC 1")).not.toBeInTheDocument();
  });
});
