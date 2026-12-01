import { expect, test, type Page } from "@playwright/test";
import { readFileSync } from "node:fs";
import type { PublicBestItem, PublicFlareResponse, PublicPlayer } from "../src/client/types";

const player = "/player/p_e2eeeeeeeeeeeeeeeeeeee";
const longName = "DDR_PLAYER_LONG_DISPLAY_NAME_2026".repeat(2);
const longTitles = [
  "50th Memorial Songs -二人の時 ～under the cherry blossoms～-",
  "お米の美味しい炊き方、そしてお米を食べることによるその効果。",
];
const ranks = ["AAA", "AA+", "AA", "AA-", "A+", "A", "A-", "B+", "B", "B-", "C+", "C", "C-", "D+", "D", "E"];
const clears = ["MFC", "PFC", "GFC", "FULL COMBO", "CLEAR", "FAILED"];
const flares = ["I", "II", "III", "IV", "V", "VI", "VII", "VIII", "IX", "EX"] as const;
const paletteItems: PublicBestItem[] = ranks.map((rank, index) => ({
  chart_id: `palette-${index}`, title: longTitles[index] ?? `MAX sample ${rank}`, artist: "Regression fixture",
  difficulty: "EXPERT", level: index < 2 || index % 2 === 0 ? 15 : 17,
  version: index === 0 ? "DDR GRAND PRIX" : index % 2 ? "DanceDanceRevolution WORLD" : "DDRMAX",
  flare_category: index === 0 || index % 2 === 0 ? "CLASSIC" : "GOLD", is_removed: index === 2,
  best: { score: 1000000 - index * 10000, ex_score: 1500 - index * 10,
    rank, clear_type: clears[index % clears.length], flare_rank: flares[index % flares.length] },
}));
paletteItems.push({ ...paletteItems[0], chart_id: "missing", title: "Missing record", best: null });

const flareFixture: PublicFlareResponse = {
  style: "SP", total: 55000, rank: { main: "URANUS", sub: "++" },
  categories: (["CLASSIC", "WHITE", "GOLD"] as const).map((category, index) => ({
    category, total: [30000, 17000, 8000][index], target_count: [30, 17, 8][index],
    targets: Array.from({ length: [30, 17, 8][index] }, (_, row) => ({
      chart_id: `${category}-${row}`, title: longTitles[row] ?? `${category} target ${row + 1}`,
      difficulty: "EXPERT", level: 17, flare_rank: flares[row % flares.length], flare_skill: 1000 - row,
    })),
  })),
};

async function mockBootstrap(page: Page, edit: (data: PublicPlayer) => void) {
  await page.route(`**${player}*`, async (route) => {
    const response = await route.fetch();
    const html = (await response.text()).replace(/(<script id="player-bootstrap"[^>]*>)(.*?)(<\/script>)/s, (_, start, json, end) => {
      const data: PublicPlayer = JSON.parse(json);
      edit(data);
      return `${start}${JSON.stringify(data)}${end}`;
    });
    await route.fulfill({ response, body: html });
  });
}

async function mockBrowse(page: Page) {
  await page.route("**/api/v1/public/players/*/bests?*", async (route) => {
    const query = new URL(route.request().url()).searchParams;
    const style = query.get("style");
    const mode = query.get("mode");
    const items = paletteItems.filter((item) => mode === "level" ? item.level === Number(query.get("level"))
      : mode === "version" ? item.version === query.get("version")
      : item.title.toLowerCase().includes((query.get("q") ?? "").trim().toLowerCase()));
    await route.fulfill({ json: { style, mode, summary: null, next_cursor: null,
      items: items.map((item) => ({ ...item, title: style === "DP" ? `DP ${item.title}` : item.title })) } });
  });
  await page.route("**/api/v1/public/players/*/flare-skill?*", (route) => route.fulfill({ json: {
    ...flareFixture, style: new URL(route.request().url()).searchParams.get("style"),
  } }));
}

let runtimeErrors: string[];
test.beforeEach(async ({ page }) => {
  runtimeErrors = [];
  page.on("pageerror", (error) => runtimeErrors.push(error.message));
  page.on("console", (message) => {
    const expectedFailure = (test.info().title.includes("preserves rows after 503") && message.text().includes("503")) ||
      (test.info().title === "unknown Player is a real 404" && message.text().includes("404")) ||
      (page.url().includes("/my/profile") && message.location().url.includes("/api/v1/account/") && message.text().includes("401"));
    if (["error", "warning"].includes(message.type()) && !expectedFailure) runtimeErrors.push(message.text());
  });
});
test.afterEach(async ({ page }) => {
  await expect(page.locator("vite-error-overlay")).toHaveCount(0);
  expect(runtimeErrors).toEqual([]);
});

async function noOverflow(page: Page) {
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(
    await page.evaluate(() => innerWidth),
  );
}

function browseChoice(page: Page, dimension: "レベル" | "バージョン", value: string) {
  const group = page.getByRole("group", { name: dimension, exact: true });
  const name = dimension === "レベル" ? new RegExp(`^Lv\\.${value}（`) : value;
  return group.getByRole("button", { name, exact: true });
}

async function expectChoice(page: Page, width: number, dimension: "レベル" | "バージョン", value: string) {
  if (width <= 680) await expect(page.getByRole("combobox", { name: dimension, exact: true })).toHaveValue(value);
  else await expect(browseChoice(page, dimension, value)).toHaveAttribute("aria-pressed", "true");
}

async function choose(page: Page, width: number, dimension: "レベル" | "バージョン", value: string) {
  if (width <= 680) await page.getByRole("combobox", { name: dimension, exact: true }).selectOption(value);
  else await browseChoice(page, dimension, value).click();
}

test("valid Player renders the banner and default level, and restores a Best deep link", async ({ page }) => {
  const response = await page.goto(player);
  expect(response?.status()).toBe(200);
  await expect(page).toHaveTitle("2TEN - GP Score Log");
  await expect(page.getByRole("heading", { name: "2TEN" })).toBeVisible();
  await expect(page.getByText("AAA 1 · FC+ 1")).toBeVisible();
  await expect(page.getByRole("heading", { name: "Lv.15" })).toBeVisible();
  await expect(page.locator(".music-title")).toHaveText(["MAX 300"]);
  await expect(page).toHaveURL(/mode=level&level=15/);

  await page.goto(`${player}?style=SP&view=best&mode=title&q=VOLA&sort=title_asc`);
  await expect(page.getByRole("searchbox", { name: "曲名" })).toHaveValue("VOLA");
  await expect(page.locator(".music-title")).toHaveText(["VOLAQUAS"]);

  await page.goto(`${player}?view=overview`);
  await expect(page.getByRole("tab", { name: "自己ベスト" })).toHaveAttribute("aria-selected", "true");
  expect(new URL(page.url()).searchParams.has("view")).toBe(false);
});

test("unknown Player is a real 404", async ({ page }) => {
  const response = await page.goto("/player/p_zzzzzzzzzzzzzzzzzzzzzz");
  expect(response?.status()).toBe(404);
  await expect(page.getByRole("heading", { name: "Playerが見つかりません" })).toBeVisible();
});

test("existing player without public records returns 200 and skips the list request", async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 844 });
  await page.emulateMedia({ colorScheme: "light" });
  const apiRequests: string[] = [];
  page.on("request", (request) => {
    if (request.url().includes("/api/v1/public/")) apiRequests.push(request.url());
  });
  await mockBootstrap(page, (data) => {
    for (const style of Object.values(data.styles)) {
      style.published_best_count = 0;
      style.aaa_count = 0;
      style.fc_plus_count = 0;
      style.flare_skill.total = 0;
      style.flare_skill.rank = { main: "NONE", sub: null };
      style.flare_skill.categories.CLASSIC = { total: 0, target_count: 0 };
    }
    data.public_bests_updated_at = null;
  });
  expect((await page.goto(player))?.status()).toBe(200);
  await expect(page.getByRole("heading", { name: "自己ベストはまだありません" })).toBeVisible();
  await expect(page.getByText("最終更新：まだありません")).toBeVisible();
  expect(apiRequests).toEqual([]);
  await noOverflow(page);
  await page.screenshot({ path: "../../logs/issue-296-1280-light-empty.png", caret: "initial" });
});

for (const width of [1280, 768, 390]) {
  for (const scheme of ["light", "dark"] as const) {
    test(`${width}px ${scheme} fits long titles, best results and Flare panels`, async ({ page }) => {
      await page.setViewportSize({ width, height: 844 });
      await page.emulateMedia({ colorScheme: scheme });
      await mockBootstrap(page, (data) => {
        data.display_name = longName;
        data.styles.SP.levels = [
          { level: 19, active_chart_count: 10, active_published_best_count: 0 },
          {
            level: 15, active_chart_count: 12, active_published_best_count: 8,
            rank_counts: { aaa: 2, aa_plus: 2, aa: 2, a: 1, b_or_below: 1 },
            clear_counts: { mfc: 1, pfc: 2, gfc: 1, fc: 1, clear: 2, failed: 1 },
            flare_counts: { ex: 1, ix: 1, viii: 1, vii: 1, i_to_vi: 2 },
          },
          { level: 9, active_chart_count: 10, active_published_best_count: 6 },
        ];
      });
      await mockBrowse(page);
      await page.goto(player);
      const mobile = width <= 680;
      const rowSelector = mobile ? ".mobile-best-card" : ".score-row";
      const rows = page.locator(rowSelector);
      await expect(page.locator(".music-title").nth(1)).toHaveText(longTitles[1]);
      const breakdownTabs = page.getByRole("tablist", { name: "レベル別達成状況の種別" });
      const rankTab = breakdownTabs.getByRole("tab", { name: "RANK" });
      const clearTab = breakdownTabs.getByRole("tab", { name: "CLEAR" });
      const flareTab = breakdownTabs.getByRole("tab", { name: "FLARE" });
      const legend = page.getByRole("list", { name: "レベル別達成状況" }).getByRole("listitem");
      const levelUrl = page.url();
      await expect(rankTab).toHaveAttribute("aria-selected", "true");
      await expect(rankTab).toHaveCSS("min-height", mobile ? "44px" : "28px");
      await expect(legend).toHaveText(["AAA 2", "AA+ 2", "AA〜AA- 2", "A+〜A- 1", "B+〜D 1", "未記録 4"]);
      await expect(page.locator(".attainment-bar rect.segment-aaa"))
        .toHaveCSS("fill", scheme === "dark" ? "rgb(250, 204, 21)" : "rgb(234, 179, 8)");
      await expect(page.locator(".public-player-page [style]")).toHaveCount(0);
      await noOverflow(page);
      if (mobile) await page.locator(".scope-summary").evaluate((summary) => summary.scrollIntoView({ block: "center" }));
      await expect(legend.last()).toBeInViewport();
      await page.screenshot({ path: `../../logs/issue-296-${width}-${scheme}-level.png`, caret: "initial" });
      await clearTab.click();
      await expect(legend).toHaveText(["MFC 1", "PFC 2", "GFC 1", "FC 1", "CLEAR 2", "FAILED 1", "未記録 4"]);
      await expect(page.locator(".attainment-bar rect.segment-mfc")).toHaveCSS("fill", /#attainment-rainbow/);
      await expect(page.locator(".attainment-legend .segment-mfc")).toHaveCSS("border-radius", "50%");
      await expect(page.locator(".public-player-page [style]")).toHaveCount(0);
      await noOverflow(page);
      await expect(legend.last()).toBeInViewport();
      if (width !== 768) await page.screenshot({ path: `../../logs/issue-296-${width}-${scheme}-clear.png`, caret: "initial" });
      await clearTab.press("ArrowRight");
      await expect(flareTab).toBeFocused();
      await expect(flareTab).toHaveAttribute("aria-selected", "true");
      await expect(legend).toHaveText(["EX 1", "IX 1", "VIII 1", "VII 1", "I〜VI 2", "未取得 6"]);
      await expect(page.locator(".attainment-bar rect.segment-ex")).toHaveCSS("fill", /#attainment-rainbow/);
      await expect(page.locator(".public-player-page [style]")).toHaveCount(0);
      await noOverflow(page);
      expect(page.url()).toBe(levelUrl);
      await expect(legend.last()).toBeInViewport();
      if (width !== 768) await page.screenshot({ path: `../../logs/issue-296-${width}-${scheme}-flare.png`, caret: "initial" });
      await page.getByRole("tab", { name: "曲名" }).click();
      await expect(breakdownTabs).toHaveCount(0);
      await expect(page.getByRole("group", { name: "クイックフィルター" })).toHaveCount(0);
      await expect(rows).toHaveCount(paletteItems.length);
      await expect(page.getByRole("heading", { name: longName })).toBeVisible();
      await expect(page.locator(mobile ? "table.w-table" : ".mobile-best-card")).toHaveCount(0);
      await expect(page.locator(".music-title").first()).toHaveText(longTitles[0]);
      await expect(page.locator(".music-title").nth(1)).toHaveText(longTitles[1]);
      await expect(rows.nth(3).locator(".clear-lamp-pill")).toHaveText("FC");
      await expect(rows.last().locator(".no-best")).toHaveCount(4);
      await expect(page.locator(".public-player-page [style]")).toHaveCount(0);
      if (mobile) {
        await expect(rows.first()).toHaveCSS("border-inline-start-width", "4px");
        await expect(rows.first()).toHaveCSS("border-inline-start-color", "rgb(39, 168, 90)");
        await expect(page.getByRole("link", { name: "マイページ" })).toHaveCSS("align-items", "center");
      } else {
        await expect(page.getByRole("columnheader", { name: "曲名", exact: true })).toBeVisible();
        const firstRow = rows.first();
        await expect(firstRow.locator(".diff-bar")).toHaveCSS("width", "4px");
        await expect(firstRow.locator(".diff-bar")).toHaveCSS("background-color", "rgb(39, 168, 90)");
        await expect(firstRow.getByRole("button", { name: longTitles[0], exact: true })).toBeVisible();
        await expect(firstRow.locator(".music-title")).toHaveAttribute("title", longTitles[0]);
        await expect(firstRow.locator(".music-artist")).toHaveAttribute("title", "Regression fixture");
        await expect(firstRow.locator(".music-title")).toHaveCSS("white-space", "nowrap");
        await expect(firstRow.locator(".music-title")).toHaveCSS("text-overflow", "ellipsis");
        await expect(firstRow.locator(".music-artist")).toHaveCSS("text-overflow", "ellipsis");
        expect(await rows.locator("td:not(:first-child)").evaluateAll((cells) => cells.every((cell) =>
          cell.scrollWidth <= cell.clientWidth &&
          [...cell.querySelectorAll("strong, .result-badge, .clear-lamp-pill, .chart-meta")].every((value) =>
            value.getBoundingClientRect().right <= cell.getBoundingClientRect().right),
        ))).toBe(true);
      }
      const inlineRankColors = {
        light: { A: "rgb(190, 24, 141)", B: "rgb(217, 56, 38)", C: "rgb(118, 130, 0)", D: "rgb(37, 99, 235)", E: "rgb(100, 116, 139)" },
        dark: { A: "rgb(244, 114, 208)", B: "rgb(255, 122, 102)", C: "rgb(212, 225, 87)", D: "rgb(96, 165, 250)", E: "rgb(148, 163, 184)" },
      };
      const gradients = {
        light: {
          AAA: "linear-gradient(rgb(245, 158, 11) 0%, rgb(217, 119, 6) 55%, rgb(180, 83, 9) 100%)",
          AA: "linear-gradient(rgb(155, 180, 207) 0%, rgb(99, 127, 158) 40%, rgb(57, 81, 109) 74%, rgb(93, 120, 150) 100%)",
        },
        dark: {
          AAA: "linear-gradient(rgb(255, 243, 176) 0%, rgb(251, 191, 36) 48%, rgb(217, 119, 6) 100%)",
          AA: "linear-gradient(rgb(255, 255, 255) 0%, rgb(226, 235, 245) 45%, rgb(148, 169, 194) 80%, rgb(203, 217, 232) 100%)",
        },
      };
      for (const rank of ranks) {
        const label = rows.locator(`.rank-inline[data-value="${rank}"]`);
        await expect(label).toHaveText(rank);
        await expect(label).toHaveCSS("border-top-width", "0px");
        if (rank.startsWith("AA")) {
          const group = rank === "AAA" ? "AAA" : "AA";
          // Chromium may serialize the default vertical angle explicitly.
          await expect.poll(async () => (await label.evaluate(element => getComputedStyle(element).backgroundImage))
            .replace("180deg, ", "")).toBe(gradients[scheme][group]);
          await expect(label).toHaveCSS("background-clip", "text");
          await expect(label).toHaveCSS("filter", scheme === "light" ? /drop-shadow/ : "none");
        } else {
          await expect(label).toHaveCSS("color", inlineRankColors[scheme][rank[0] as "A" | "B" | "C" | "D" | "E"]);
        }
      }
      await noOverflow(page);

      const first = rows.first().locator(".row-expand-trigger");
      const second = rows.nth(1).locator(".row-expand-trigger");
      await first.press("Enter");
      await expect(first).toHaveAttribute("aria-expanded", "true");
      const details = page.locator(mobile ? ".mobile-detail:visible" : ".detail-drawer:visible").first();
      if (mobile) {
        await expect(rows.first().locator(".music-artist")).toHaveText("Regression fixture · DDR GRAND PRIX");
        await expect(details).not.toContainText("Regression fixture");
        await expect(rows.first().locator(".mobile-result-line .row-expand-trigger")).toBeVisible();
      } else {
        await expect(details).toContainText("Regression fixture");
        await expect(details).toContainText(longTitles[0]);
      }
      await expect(details).toContainText("初出：DDR GRAND PRIX");
      await expect(details).toContainText("フレアスキル枠：CLASSIC");
      await expect(details).toContainText("算出ポイント：636 pt");
      await second.click();
      await expect(second).toHaveAttribute("aria-expanded", "true");
      await noOverflow(page);
      await expect(page.locator(".public-player-page [style]")).toHaveCount(0);
      if (width === 1280) await page.evaluate(() => window.scrollTo(0, 0));
      else await rows.first().evaluate((row) => window.scrollBy(0, row.getBoundingClientRect().top - 140));
      await page.screenshot({ path: `../../logs/issue-296-${width}-${scheme}-bests.png`, caret: "initial" });

      const search = page.getByRole("searchbox", { name: "曲名" });
      await search.fill(longTitles[1]);
      await expect(rows).toHaveCount(1);
      await search.fill("");
      await expect(rows).toHaveCount(paletteItems.length);
      const flareColors = async (selector: string) => page.locator(selector).evaluateAll((badges) =>
        Object.fromEntries(badges.map((badge) => {
          const style = getComputedStyle(badge);
          return [badge.getAttribute("data-value"), [style.backgroundColor, style.backgroundImage, style.borderTopColor, style.color]];
        })));
      const bestColors = await flareColors(`${rowSelector} .result-badge[data-kind="flare"]`);

      await page.getByRole("tab", { name: "フレアスキル" }).click();
      await expect(page.getByRole("heading", { name: "SINGLE フレアスキルランク" })).toBeVisible();
      await expect(page.getByRole("progressbar", { name: /URANUS\+\+\+.*1,250 pt/ })).toHaveAttribute("max", "3750");
      await expect(page.locator(".dossier-banner")).toHaveCSS("background-image", /linear-gradient\(265deg/);
      const progressCard = page.locator(".flare-progress-card");
      await expect(progressCard).toHaveAttribute("data-flare-rank", "URANUS");
      await expect(progressCard).toHaveCSS("background-image", /linear-gradient\(100deg/);
      await expect(progressCard.locator(".flare-rank-main")).toHaveCSS("filter", scheme === "light" ? /drop-shadow/ : "none");
      const classic = page.locator('[data-flare-category="classic"].flare-category-panel');
      const white = page.locator('[data-flare-category="white"].flare-category-panel');
      const gold = page.locator('[data-flare-category="gold"].flare-category-panel');
      await expect(classic.getByText("30位ボーダー 971 pt")).toBeVisible();
      await expect(classic.locator(".flare-target-title").first()).toHaveAttribute("title", longTitles[0]);
      await expect(classic.locator(".flare-target-song").first()).toHaveCSS("border-inline-start-color", "rgb(39, 168, 90)");
      await expect(white.getByText("17 / 30 譜面", { exact: true })).toBeVisible();
      await expect(gold.locator(".flare-target-row")).toHaveCount(8);
      const totals = await page.locator(".flare-category-score, .flare-total-value").allTextContents();
      expect(await flareColors(".flare-target-list .result-badge")).toEqual(bestColors);
      const theme = readFileSync(`../../app/src/DDRGpScoreViewer/Resources/${scheme === "dark" ? "DarkTheme" : "Theme"}.xaml`, "utf8");
      const rgb = (hex: string) => `rgb(${[0, 2, 4].map((offset) => parseInt(hex.slice(offset, offset + 2), 16)).join(", ")})`;
      for (const [index, group] of ["Blue", "Cyan", "Green", "Yellow", "Orange", "Purple", "Bronze", "Silver", "Gold", "Rainbow"].entries()) {
        const color = theme.match(new RegExp(`x:Key="Badge${group}TextBrush" Color="#([0-9A-F]{6})"`))![1];
        expect(bestColors[flares[index]][3]).toBe(rgb(color));
      }

      await classic.getByRole("button", { name: "全30件を見る" }).click();
      await expect(classic.locator(".flare-target-rank")).toHaveText(Array.from({ length: 30 }, (_, i) => String(i + 1)));
      await expect(white.locator(".flare-target-row")).toHaveCount(10);
      await white.getByRole("button", { name: "全17件を見る" }).click();
      await classic.getByRole("button", { name: "折りたたむ" }).click();
      await expect(classic.locator(".flare-target-row")).toHaveCount(10);
      await expect(white.locator(".flare-target-row")).toHaveCount(17);
      expect(await page.locator(".flare-category-score, .flare-total-value").allTextContents()).toEqual(totals);
      if (mobile) {
        const filter = page.getByRole("group", { name: "フレアスキルカテゴリ" });
        await filter.getByRole("button", { name: "WHITE" }).click();
        await expect(page.locator(".flare-category-panel")).toHaveCount(1);
        await expect(white.locator(".flare-target-row")).toHaveCount(17);
        await filter.getByRole("button", { name: "すべて" }).click();
      }
      await noOverflow(page);
      await expect(page.locator(".public-player-page [style]")).toHaveCount(0);
      await page.evaluate(() => window.scrollTo(0, 0));
      const flareViewFile = width === 768 ? "flare" : "flare-view";
      await page.screenshot({ path: `../../logs/issue-296-${width}-${scheme}-${flareViewFile}.png`, caret: "initial" });
      expect(await page.evaluate(() => ({ local: localStorage.length, session: sessionStorage.length }))).toEqual({ local: 0, session: 0 });
      expect((await page.context().cookies()).some((cookie) => /theme|appearance/i.test(cookie.name))).toBe(false);
    });
  }
}

for (const width of [1280, 390]) {
  test(`${width}px restores style, levels, browse modes, sorting and views through browser history`, async ({ page }) => {
    await page.setViewportSize({ width, height: 844 });
    await mockBootstrap(page, (data) => {
      data.styles.DP.levels = [{ level: 17, active_chart_count: 1, active_published_best_count: 1 }];
    });
    await mockBrowse(page);
    await page.goto(player);
    await expectChoice(page, width, "レベル", "15");
    await choose(page, width, "レベル", "17");
    await page.getByRole("button", { name: "DOUBLE" }).click();
    await expectChoice(page, width, "レベル", "17");
    await expect(page.locator(".music-title").first()).toContainText("DP");
    await page.getByRole("button", { name: "SINGLE" }).click();
    await expectChoice(page, width, "レベル", "17");
    await page.goBack();
    await expect(page.getByRole("button", { name: "DOUBLE" })).toHaveAttribute("aria-pressed", "true");
    await page.goBack();
    await expect(page.getByRole("button", { name: "SINGLE" })).toHaveAttribute("aria-pressed", "true");
    await page.goBack();
    await expectChoice(page, width, "レベル", "15");
    await page.goForward();
    await expectChoice(page, width, "レベル", "17");

    await page.getByRole("tab", { name: "バージョン" }).click();
    await choose(page, width, "バージョン", "DDRMAX");
    await page.getByRole("combobox", { name: "並び順" }).selectOption("level_asc");
    await page.getByRole("tab", { name: "曲名" }).click();
    const historyLength = await page.evaluate(() => history.length);
    const input = page.getByRole("searchbox", { name: "曲名" });
    for (const value of ["M", "MA", "MAX"]) await input.fill(value);
    await expect(page.locator(".music-title")).toHaveCount(14);
    expect(await page.evaluate(() => history.length)).toBe(historyLength);
    await page.getByRole("tab", { name: "フレアスキル" }).click();
    await expect(page).toHaveURL(/view=flare/);
    await expect(page.getByRole("heading", { name: "SINGLE フレアスキルランク" })).toBeVisible();
    await page.goBack();
    await expect(input).toHaveValue("MAX");
    await expect(page.getByRole("combobox", { name: "並び順" })).toHaveValue("level_asc");
    await page.goBack();
    await expectChoice(page, width, "バージョン", "DDRMAX");
    await page.goForward();
    await expect(input).toHaveValue("MAX");

    await page.getByRole("link", { name: "マイページ", exact: true }).click();
    await expect(page).toHaveURL(/\/my\/profile$/);
    await page.goBack();
    await page.getByRole("link", { name: "GP Score Log", exact: true }).click();
    await expect(page).toHaveURL("/");
    await expect(page.getByRole("link", { name: "アプリをダウンロード", exact: true })).toBeVisible();
  });

  test(`${width}px preserves rows after 503 and retries the same additional page`, async ({ page }) => {
    await page.setViewportSize({ width, height: 844 });
    let attempts = 0;
    const requests: string[] = [];
    await page.route("**/api/v1/public/players/*/bests?*", async (route) => {
      const url = route.request().url();
      requests.push(url);
      if (new URL(url).searchParams.has("cursor") && ++attempts === 1) {
        await route.fulfill({ status: 503, json: { error: { code: "UNAVAILABLE" } } });
      } else {
        await route.fulfill({ json: { style: "SP", mode: "title", summary: null,
          items: attempts ? paletteItems.slice(2, 3) : paletteItems.slice(0, 2), next_cursor: attempts ? null : "retry-page-2" } });
      }
    });
    await page.goto(`${player}?mode=title`);
    await expect(page.locator(".music-title")).toHaveCount(2);
    await page.getByRole("button", { name: "続きを見る" }).click();
    await expect(page.getByRole("alert")).toContainText("続きを読み込めませんでした");
    await expect(page.locator(".music-title")).toHaveCount(2);
    await expect(page.locator(".result-count")).toHaveText("2譜面");
    await page.getByRole("button", { name: "続きをもう一度読み込む" }).click();
    await expect(page.locator(".music-title")).toHaveText(paletteItems.slice(0, 3).map((item) => item.title));
    await expect(page.locator(".result-count")).toHaveText("3譜面");
    expect(requests[1]).toBe(requests[2]);
    await expect(page.getByRole("alert")).toHaveCount(0);
    expect(new URL(page.url()).searchParams.has("cursor")).toBe(false);
    await noOverflow(page);
  });

  test(`${width}px restores unknown and known version URLs and browses the real API`, async ({ page }) => {
    await page.setViewportSize({ width, height: 844 });
    for (const version of ["UnknownVersion", "DDRMAX"]) {
      const response = page.waitForResponse((value) => value.url().includes("/bests?") &&
        new URL(value.url()).searchParams.get("version") === version);
      await page.goto(`${player}?view=best&mode=version&version=${version}&sort=level_asc`);
      expect((await response).ok()).toBe(true);
      await expectChoice(page, width, "バージョン", version);
      await expect(page.getByRole("heading", { name: version })).toBeVisible();
      if (version === "UnknownVersion") await expect(page.locator(".empty-row")).toContainText("自己ベストの対象譜面はありません");
      else await expect(page.locator(".music-title")).toHaveText(["MAX 300"]);
      await expect(page.getByRole("combobox", { name: "並び順" })).toHaveValue("level_asc");
      await noOverflow(page);
    }
    await page.getByRole("tab", { name: "レベル" }).click();
    await expectChoice(page, width, "レベル", "15");
    await choose(page, width, "レベル", "17");
    await expect(page.locator(".music-title")).toHaveText(["VOLAQUAS"]);
    await page.getByRole("tab", { name: "曲名" }).click();
    await page.getByRole("searchbox", { name: "曲名" }).fill("MAX");
    await expect(page.locator(".music-title")).toHaveText(["MAX 300"]);
  });
}

test.describe("touch", () => {
  test.use({ hasTouch: true, viewport: { width: 390, height: 844 } });
  test("switches style and views and expands a mobile chart by tapping", async ({ page }) => {
    await mockBrowse(page);
    await page.goto(player);
    const double = page.getByRole("button", { name: "DOUBLE" });
    await double.tap();
    await expect(double).toHaveAttribute("aria-pressed", "true");
    await page.getByRole("tab", { name: "曲名" }).tap();
    const chart = page.locator(".mobile-best-card").first();
    await expect(chart.locator(".music-title")).toHaveText(`DP ${longTitles[0]}`);
    await chart.locator(".row-expand-trigger").tap();
    await expect(chart.locator(".mobile-detail")).toBeVisible();
    await noOverflow(page);
    await page.getByRole("tab", { name: "フレアスキル" }).tap();
    await expect(page.getByRole("heading", { name: "DOUBLE フレアスキルランク" })).toBeVisible();
    await noOverflow(page);
  });
});
