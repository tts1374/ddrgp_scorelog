import { expect, test, type Page } from "@playwright/test";
import { join } from "node:path";

const player = "/player/p_e2eeeeeeeeeeeeeeeeeeee";
const routes = ["/", player, `${player}?view=flare`, "/my/profile", "/player/unknown-theme-player"];
const background = { light: "rgb(245, 247, 250)", dark: "rgb(11, 15, 23)" };
const panel = { light: "rgb(255, 255, 255)", dark: "rgb(20, 28, 42)" };
const scoreColor = { light: "rgb(15, 23, 42)", dark: "rgb(241, 245, 249)" };
const categoryColors = {
  light: ["rgb(201, 124, 78)", "rgb(150, 179, 196)", "rgb(217, 163, 30)"],
  dark: ["rgb(210, 144, 103)", "rgb(185, 201, 209)", "rgb(236, 191, 47)"],
};
const categories = ["CLASSIC", "WHITE", "GOLD"];
const categoryRanges = ["1st〜X3 VS 2ndMIX", "2013〜A", "A20〜WORLD"];
const stages = ["I", "II", "III", "IV", "V", "VI", "VII", "VIII", "IX", "EX"];
const screenshotDirectory = process.env.REVIEW_SCREENSHOT_DIR;

async function stubProfile(page: Page) {
  await page.route("**/api/v1/account/session", route => route.fulfill({ json: {
    email: "theme@example.com", google_linked: true, csrf_token: "test-csrf",
  } }));
  await page.route("**/api/v1/account/profile", route => route.fulfill({ json: {
    display_name: "N".repeat(64), public_player_id: "p_fixture", public_url: "http://127.0.0.1:5173/player/p_fixture",
  } }));
}

for (const scheme of ["light", "dark", "no-preference"] as const) {
  test(`initial ${scheme} colors work before application JavaScript, including the real 404`, async ({ browser }) => {
    const context = await browser.newContext({ javaScriptEnabled: false, colorScheme: scheme });
    const page = await context.newPage();
    try {
      for (const route of routes) {
        const response = await page.goto(route);
        expect(response?.status()).toBe(route.includes("unknown-theme-player") ? 404 : 200);
        await expect(page.locator("html")).toHaveCSS("background-color", background[scheme === "dark" ? "dark" : "light"]);
        await expect(page.locator("html")).toHaveCSS("color-scheme", scheme === "dark" ? "dark" : "light");
        expect(response?.headers()["content-security-policy"]).not.toContain("unsafe-inline");
      }
    } finally { await context.close(); }
  });
}

test("open public, management and 404 pages follow live changes without theme state", async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await stubProfile(page);
  const errors: string[] = [];
  page.on("pageerror", error => errors.push(error.message));
  for (const route of routes) {
    await page.emulateMedia({ colorScheme: "light" });
    await page.goto(route);
    await expect(page.locator("h1")).toBeVisible();
    if (route === player) await expect(page).toHaveURL(/\?style=SP&/);
    const url = page.url();
    const historyLength = await page.evaluate(() => history.length);
    for (const scheme of ["dark", "light"] as const) {
      await page.emulateMedia({ colorScheme: scheme });
      await expect(page.locator("html")).toHaveCSS("background-color", background[scheme]);
      await expect(page.locator("html")).toHaveCSS("color-scheme", scheme);
      if (route === "/my/profile") await expect(page.locator(".management-card").first())
        .toHaveCSS("background-color", panel[scheme]);
      if (route === player) await expect(page.locator(".mobile-best-card").first())
        .toHaveCSS("background-color", panel[scheme]);
      if (route.includes("view=flare")) {
        for (const [index, category] of categories.entries()) {
          const card = page.locator(`.flare-category-panel[data-flare-category="${category.toLowerCase()}"]`);
          await expect(card).toHaveCSS("background-color", panel[scheme]);
          await expect(card).toHaveCSS("border-top-color", categoryColors[scheme][index]);
        }
      }
      if (route.includes("unknown-theme-player")) await expect(page.locator("main")).toHaveCSS("background-color", panel[scheme]);
      expect(await page.evaluate(() => document.documentElement.scrollWidth > innerWidth)).toBe(false);
    }
    expect(page.url()).toBe(url);
    expect(await page.evaluate(() => document.documentElement.scrollWidth > innerWidth)).toBe(false);
    expect(await page.evaluate(() => ({ history: history.length, local: localStorage.length, session: sessionStorage.length })))
      .toEqual({ history: historyLength, local: 0, session: 0 });
    await expect(page.locator("vite-error-overlay")).toHaveCount(0);
  }
  expect((await page.context().cookies()).some(cookie => /theme|appearance/i.test(cookie.name))).toBe(false);
  expect(errors).toEqual([]);
});

test("mobile best cards keep SCORE and EX side by side with readable results in both schemes", async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  for (const scheme of ["light", "dark"] as const) {
    await page.emulateMedia({ colorScheme: scheme });
    await page.goto(`${player}?view=best`);
    await expect(page.locator(".score-number").first()).toBeVisible();
    const row = page.locator(".mobile-best-card").first();
    await expect(page.locator(".w-table")).toHaveCount(0);
    const cells = await row.locator(".mobile-score-grid > div").evaluateAll(elements => elements.map(element => {
      const { x, y } = element.getBoundingClientRect();
      return { label: element.querySelector("span")?.textContent, x, y };
    }));
    expect(cells.map(cell => cell.label)).toEqual(["SCORE / RANK", "EX SCORE"]);
    expect(cells[0].y).toBe(cells[1].y);
    expect(cells[0].x).toBeLessThan(cells[1].x);
    await expect(row.locator(".rank-inline")).toHaveText("AAA");
    await expect(row.locator(".clear-lamp-pill")).toHaveText("PFC");
    await expect(row.locator('.result-badge[data-kind="flare"]')).toHaveText("FLARE IX");
    await expect(row.locator(".score-number")).toHaveCSS("font-size", "20px");
    await expect(row.locator(".score-number")).toHaveCSS("color", scoreColor[scheme]);
    await expect(row).toHaveCSS("background-color", panel[scheme]);
    await expect(page.getByRole("button", { name: "SINGLE", exact: true })).toHaveCSS("min-height", "44px");
    expect(await page.evaluate(() => document.documentElement.scrollWidth > innerWidth)).toBe(false);
    await page.screenshot({ path: `../../logs/theme-best-${scheme}-390.png`, fullPage: true });
  }
});

function contrast(foreground: string, backgroundColor: string) {
  const luminance = (rgb: string) => rgb.match(/\d+/g)!.slice(0, 3).map((value) => Number(value) / 255)
    .map((value) => value <= 0.04045 ? value / 12.92 : ((value + 0.055) / 1.055) ** 2.4)
    .reduce((sum, value, index) => sum + value * [0.2126, 0.7152, 0.0722][index], 0);
  const levels = [luminance(foreground), luminance(backgroundColor)];
  return (Math.max(...levels) + 0.05) / (Math.min(...levels) + 0.05);
}

function specimenMarkup() {
  const badge = (kind: string, value: string, label = value) => {
    const lamp = kind === "clear" ? `<span class="clear-lamp" data-value="${value}" aria-hidden="true"></span>` : "";
    return `<span class="result-badge" data-kind="${kind}" data-value="${value}">${lamp}${label}</span>`;
  };
  const group = (label: string, items: string[]) =>
    `<div class="color-legend-group"><dt>${label}</dt><dd class="color-legend-items">${items.join("")}</dd></div>`;
  return `<main class="page-shell"><section class="color-legend" aria-labelledby="guide-title">
    <h1 class="color-legend-title" id="guide-title">色の見方</h1>
    <dl>${group("難易度", ["BEGINNER", "BASIC", "DIFFICULT", "EXPERT", "CHALLENGE"].map((label, index) =>
      `<span class="difficulty-badge diff-${["bgn", "bas", "dif", "exp", "cha"][index]}">${label}</span>`))}
    ${group("判定", ["MARVELOUS", "PERFECT", "GREAT", "GOOD", "O.K.", "MISS"].map((label) =>
      `<span class="color-legend-item"><i class="judgement-swatch" data-value="${label}" aria-hidden="true"></i>${label}</span>`))}
    ${group("RANK", ["AAA", "AA+–AA-", "A+–A-", "B+–B-", "C+–C-", "D+–D", "E"].map((label, index) =>
      badge("rank", ["AAA", "AA+", "A+", "B+", "C+", "D+", "E"][index], label)))}
    ${group("CLEAR", ["MFC", "PFC", "GFC", "FC", "CLEAR", "FAILED"].map((label) => badge("clear", label)))}
    ${group("FLARE", stages.map((stage) => badge("flare", stage)))}
    ${group("フレアスキルカテゴリ", categories.map((category, index) =>
      `<span class="color-legend-item"><i class="flare-category-swatch" data-flare-category="${category.toLowerCase()}" aria-hidden="true"></i>${category} (${categoryRanges[index]})</span>`))}
    </dl></section></main>`;
}

for (const scheme of ["light", "dark"] as const) {
  test(`${scheme} management danger actions and headings meet AA contrast`, async ({ page }) => {
    await page.emulateMedia({ colorScheme: scheme });
    await stubProfile(page);
    await page.route("**/api/v1/account/bests/deletion-confirmation", route => route.fulfill({ json: { status: "UNCONFIRMED" } }));
    await page.route("**/api/v1/account/deletion-confirmations/current", route => route.fulfill({ json: { id: "dc_test", status: "UNCONFIRMED" } }));
    await page.route("**/api/v1/auth/app-authorizations/**/confirmation", route => route.fulfill({ json: {
      status: "PENDING", purpose: "unlink", intent: "unlink", registered_google: true,
      comparison_code: "482719AB", player: { display_name: "Player", public_player_id: "p_fixture" },
    } }));
    for (const [route, heading, actions] of [
      ["/my/profile", "マイページ", 3],
      ["/my/public-data-delete", "公開記録を削除する", 2],
      ["/my/account-delete", "アカウントを削除する", 2],
      ["/my/app-connect?request=theme-test", "Google連携を解除", 1],
    ] as const) {
      await page.goto(route);
      await expect(page.getByRole("heading", { name: heading, level: 1 })).toBeVisible();
      if (route !== "/my/profile") {
        await expect(page.locator("button.danger")).toBeDisabled();
        for (const checkbox of await page.getByRole("checkbox").all()) await checkbox.check();
        await expect(page.locator("button.danger")).toBeEnabled();
      }
      const danger = page.locator(".management-danger-heading, a.danger, button.danger:enabled");
      await expect(danger).toHaveCount(actions);
      const colors = await danger.evaluateAll(elements => elements.map(element => {
        const foreground = getComputedStyle(element).color;
        let surface: Element | null = element;
        while (surface) {
          const fill = getComputedStyle(surface).backgroundColor;
          if (fill !== "rgba(0, 0, 0, 0)") return { label: element.textContent, foreground, fill };
          surface = surface.parentElement;
        }
        throw new Error("A danger element has no opaque background");
      }));
      for (const { label, foreground, fill } of colors) expect(contrast(foreground, fill), label ?? route).toBeGreaterThanOrEqual(4.5);
    }
  });

  test(`${scheme} shared color guide renders distinct FLARE stages and readable badges`, async ({ page }) => {
    await page.setViewportSize({ width: 1100, height: 560 });
    await page.emulateMedia({ colorScheme: scheme });
    await page.goto("/");
    const stylesheet = await page.locator('link[rel="stylesheet"][href^="/assets/"]').getAttribute("href");
    expect(stylesheet).toBeTruthy();
    await page.route("**/theme-specimen", route => route.fulfill({
      contentType: "text/html; charset=utf-8",
      headers: { "content-security-policy": "default-src 'none'; style-src 'self'" },
      body: `<!doctype html><html lang="ja"><head><meta name="viewport" content="width=device-width, initial-scale=1"><title>色の見方</title><link rel="stylesheet" href="${stylesheet}"></head><body>${specimenMarkup()}</body></html>`,
    }));
    await page.goto("/theme-specimen");
    await expect(page.getByRole("heading", { name: "色の見方" })).toBeVisible();
    await expect(page.locator(".color-legend")).toHaveCSS("background-color", panel[scheme]);
    const colors = await page.locator('.result-badge[data-kind="flare"]').evaluateAll(badges => badges.map(badge => {
      const style = getComputedStyle(badge);
      return { label: badge.textContent, fill: style.backgroundColor, gradient: style.backgroundImage,
        border: style.borderTopColor, text: style.color };
    }));
    expect(colors.map(color => color.label)).toEqual(stages);
    expect(new Set(colors.map(color => color.fill)).size).toBe(10);
    expect(new Set(colors.map(color => color.border)).size).toBe(10);
    for (const color of colors.slice(0, -1)) expect(contrast(color.text, color.fill), color.label ?? "").toBeGreaterThanOrEqual(4.5);
    const rainbow = colors.at(-1)!;
    expect(rainbow.gradient).toContain("linear-gradient");
    for (const stop of rainbow.gradient.match(/rgb\([^)]+\)/g)!) expect(contrast(rainbow.text, stop)).toBeGreaterThanOrEqual(4.5);
    const solidBadges = await page.locator('.result-badge:is([data-kind="rank"], [data-kind="clear"]:not([data-value="MFC"]))')
      .evaluateAll(badges => badges.map(badge => {
        const style = getComputedStyle(badge);
        return { label: badge.textContent, fill: style.backgroundColor, text: style.color };
      }));
    expect(solidBadges).toHaveLength(12);
    const rankBadges = page.locator('.result-badge[data-kind="rank"]');
    const rankFills = scheme === "light"
      ? ["rgb(254, 243, 199)", "rgb(241, 245, 249)", "rgb(252, 231, 243)", "rgb(254, 226, 226)", "rgb(254, 249, 166)", "rgb(219, 234, 254)", "rgb(226, 232, 240)"]
      : ["rgb(76, 57, 17)", "rgb(39, 53, 69)", "rgb(83, 27, 60)", "rgb(84, 27, 34)", "rgb(60, 65, 18)", "rgb(23, 58, 104)", "rgb(37, 50, 70)"];
    for (const [index, fill] of rankFills.entries()) {
      await expect(rankBadges.nth(index)).toHaveCSS("background-color", fill);
    }
    for (const color of solidBadges) expect(contrast(color.text, color.fill), color.label ?? "").toBeGreaterThanOrEqual(4.5);
    const clearPills = page.locator('.result-badge[data-kind="clear"] > .clear-lamp');
    await expect(clearPills).toHaveCount(6);
    await expect(clearPills.and(page.locator('[data-value="MFC"]'))).toHaveCSS("background-image", /conic-gradient/);
    await expect(page.locator(".difficulty-badge")).toHaveCount(5);
    await expect(page.locator(".judgement-swatch")).toHaveCount(6);
    for (const [index, category] of categories.entries()) {
      await expect(page.locator(`.flare-category-swatch[data-flare-category="${category.toLowerCase()}"]`))
        .toHaveCSS("background-color", categoryColors[scheme][index]);
      await expect(page.getByText(`${category} (${categoryRanges[index]})`, { exact: true })).toBeVisible();
    }
    if (screenshotDirectory) await page.screenshot({ path: join(screenshotDirectory, `web-legend-specimen-${scheme}.png`) });
    await page.setViewportSize({ width: 390, height: 844 });
    expect(await page.evaluate(() => document.documentElement.scrollWidth > innerWidth)).toBe(false);
  });

  test(`${scheme} desktop public and management routes use the shared theme without overflow`, async ({ page }) => {
    await page.setViewportSize({ width: 1280, height: 844 });
    await page.emulateMedia({ colorScheme: scheme });
    await stubProfile(page);
    for (const [name, route, ready] of [
      ["home", "/", ".home-about"],
      ["player-bests", `${player}?view=best`, ".score-number"],
      ["player-flare", `${player}?view=flare`, ".flare-category-panel"],
      ["profile", "/my/profile", ".management-card"],
    ]) {
      const response = await page.goto(route);
      expect(response?.status()).toBe(200);
      await expect(page.locator(ready).first()).toBeVisible();
      await expect(page.locator("html")).toHaveCSS("background-color", background[scheme]);
      expect(await page.evaluate(() => document.documentElement.scrollWidth > innerWidth)).toBe(false);
      const colors = await page.locator(".home-cta-primary, .management-status-pill").evaluateAll(elements => elements.map(element => {
        const { color, backgroundColor } = getComputedStyle(element);
        return { label: element.textContent, color, backgroundColor };
      }));
      for (const { label, color, backgroundColor } of colors) expect(contrast(color, backgroundColor), label ?? name).toBeGreaterThanOrEqual(4.5);
      if (screenshotDirectory) await page.screenshot({ path: join(screenshotDirectory, `web-${name}-${scheme}.png`), fullPage: true });
    }
  });
}
