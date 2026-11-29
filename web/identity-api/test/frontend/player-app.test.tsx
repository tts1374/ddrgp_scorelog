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
  aaa_count: done > 0 ? 1 : 0, aa_count: Math.max(0, done - 1), a_or_below_count: 0,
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
        item.textContent)).toEqual(["AAA 1", "AA帯 1", "A以下 0", "未記録 2"]);
      expect(await screen.findByRole("button", { name: "Recorded" })).toBeInTheDocument();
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

  it("filters loaded charts by rank, clear and flare without changing the URL or query", async () => {
    const fetchMock = vi.fn(() => Promise.resolve(bestPage([
      bestItem("AAA PFC", { best: goldBest }),
      bestItem("Full Combo", { best: { ...goldBest, rank: "AA", clear_type: "FULL COMBO", flare_rank: "V" } }),
      bestItem("Flare EX", { best: { ...goldBest, rank: "AA", clear_type: "CLEAR", flare_rank: "EX" } }),
      bestItem("Missing record"),
    ], "page-2")));
    vi.stubGlobal("fetch", fetchMock);
    render(<PlayerApp player={player} />);
    const url = location.href;
    await screen.findByRole("button", { name: "Missing record" });
    for (const [filter, titles] of [
      ["AAA のみ", ["AAA PFC"]],
      ["FC 以上", ["AAA PFC", "Full Combo"]],
      ["FLARE IX / EX", ["AAA PFC", "Flare EX"]],
      ["すべて", ["AAA PFC", "Full Combo", "Flare EX", "Missing record"]],
    ] as const) {
      fireEvent.click(screen.getByRole("button", { name: filter }));
      expect(screen.getByRole("button", { name: filter })).toHaveAttribute("aria-pressed", "true");
      expect(Array.from(document.querySelectorAll(".music-title"), (node) => node.textContent)).toEqual(titles);
      if (filter !== "すべて") {
        expect(screen.getByText(`表示中 ${titles.length} / 4件`)).toBeInTheDocument();
        expect(screen.getByText(/読み込み済みの譜面を絞り込んでいます/)).toBeInTheDocument();
      }
    }
    expect(location.href).toBe(url);
    expect(fetchMock).toHaveBeenCalledTimes(1);
    const missing = screen.getByRole("button", { name: "Missing record" }).closest("tr")!;
    expect(within(missing).getAllByText("—")).toHaveLength(4);
    expect(missing.querySelector(".result-badge")).toBeNull();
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

  it("opens the color legend, traps focus and restores it after Escape", () => {
    render(<PlayerApp player={emptyPlayer} />);
    const trigger = screen.getByRole("button", { name: "色の見方" });
    fireEvent.click(trigger);
    const dialog = screen.getByRole("dialog", { name: "色の見方" });
    expect(dialog.querySelectorAll("dt")).toHaveLength(4);
    const close = within(dialog).getByRole("button", { name: "閉じる" });
    expect(close).toHaveFocus();
    fireEvent.keyDown(close, { key: "Tab", shiftKey: true });
    expect(close).toHaveFocus();
    fireEvent.keyDown(close, { key: "Escape" });
    expect(screen.queryByRole("dialog")).not.toBeInTheDocument();
    expect(trigger).toHaveFocus();
  });

  it("opens native information popovers and closes them on Escape or outside click", async () => {
    mockBests();
    render(<PlayerApp player={player} />);
    const summary = document.querySelector<HTMLElement>('summary[aria-label="自己ベスト一覧について"]')!;
    const details = summary.closest("details")!;
    fireEvent.click(summary);
    expect(details.open).toBe(true);
    expect(within(details).getByText(/「—」は公開された記録がないことを表し、未プレーを意味しません/)).toBeInTheDocument();
    fireEvent.keyDown(summary, { key: "Escape" });
    expect(details.open).toBe(false);
    expect(summary).toHaveFocus();
    fireEvent.click(summary);
    fireEvent.click(screen.getByRole("heading", { name: "2TEN" }));
    expect(details.open).toBe(false);
    const guide = screen.getByRole("button", { name: "色の見方" });
    fireEvent.click(guide);
    const dialog = screen.getByRole("dialog");
    details.open = true;
    fireEvent.keyDown(document, { key: "Escape" });
    expect(details.open).toBe(true);
    fireEvent.keyDown(within(dialog).getByRole("button", { name: "閉じる" }), { key: "Escape" });
    expect(details.open).toBe(true);
    expect(guide).toHaveFocus();
    fireEvent.keyDown(summary, { key: "Escape" });
    expect(details.open).toBe(false);
    await screen.findByText("条件に一致する自己ベストの対象譜面はありません");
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
