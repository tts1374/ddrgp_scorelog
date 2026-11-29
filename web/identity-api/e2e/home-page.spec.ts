import { expect, test } from "@playwright/test";

for (const width of [1280, 768, 390]) {
  for (const scheme of ["light", "dark"] as const) {
    test(`signed-out home at ${width}px in ${scheme} introduces current usage and opens My Page`, async ({ page }) => {
      await page.setViewportSize({ width, height: 844 });
      await page.emulateMedia({ colorScheme: scheme });
      const errors: string[] = [];
      page.on("pageerror", error => errors.push(error.message));
      const context = await page.request.get("/api/v1/auth/web/context");
      expect(context.status()).toBe(200);
      expect((await page.context().cookies()).some(cookie => cookie.name.endsWith("-browser"))).toBe(true);
      const response = await page.goto("/");
      expect(response?.status()).toBe(200);
      expect(response?.headers()["cache-control"]).toBe("no-store");
      expect(response?.headers()["content-security-policy"]).not.toContain("unsafe-inline");
      await expect(page).toHaveTitle("GP Score Log");
      await expect(page.getByRole("heading", { level: 1 })).toHaveText("GP Score Log");
      await expect(page.getByText("Windows 11・グランプリプレー・1280×720に対応")).toBeVisible();
      await expect(page.getByRole("link", { name: "アプリをダウンロード", exact: true }))
        .toHaveAttribute("href", "https://github.com/tts1374/ddrgp_scorelog/releases/latest");
      await expect(page.getByRole("navigation", { name: "利用を始める" }).getByRole("link", { name: "利用ガイド" }))
        .toHaveAttribute("href", "https://github.com/tts1374/ddrgp_scorelog/blob/main/docs/user-guide.md");
      await expect(page.getByRole("group", { name: "記録されるデータのイメージ" }).locator(".home-preview-row")).toHaveCount(3);
      await expect(page.getByRole("article", { name: "PC アプリでできること" })).toBeVisible();
      const publicData = page.getByRole("article", { name: "Web でできること" });
      await expect(publicData.getByText(/公開 URL の共有（ログイン不要で/u)).toBeVisible();
      await expect(publicData.getByText(/Web に送られるのは自動記録した自己ベストのみです/u)).toBeVisible();
      for (const [selector, columns] of [
        [".home-about", width > 900 ? 2 : 1],
        [".home-steps-grid", width > 680 ? 3 : 1],
        [".home-compare", width > 900 ? 2 : 1],
      ] as const) {
        expect(await page.locator(selector).evaluate(element => getComputedStyle(element).gridTemplateColumns.split(" ").length)).toBe(columns);
      }
      await expect(page.locator("[style]")).toHaveCount(0);
      await expect(page.locator("html")).toHaveCSS("color-scheme", scheme);
      expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(width);
      expect(await page.evaluate(() => [localStorage.length, sessionStorage.length])).toEqual([0, 0]);
      expect((await page.context().cookies()).some(cookie => /theme|appearance/i.test(cookie.name))).toBe(false);
      await page.screenshot({ path: `../../logs/issue-297/home-${width}-${scheme}.png`, fullPage: true });

      await page.getByRole("link", { name: "はじめる手順を見る", exact: true }).click();
      await expect(page).toHaveURL(/#getting-started$/);
      await expect(page.getByRole("heading", { name: "はじめる手順", exact: true })).toBeInViewport();
      await expect(page.getByText(/Web とアプリのコードを確認/u)).toBeVisible();
      await expect(page.locator("vite-error-overlay")).toHaveCount(0);
      await page.getByRole("link", { name: "マイページ", exact: true }).click();
      await expect(page).toHaveURL(/\/my\/profile$/);
      await expect(page.getByRole("link", { name: "Googleでログイン", exact: true })).toBeVisible();
      expect(errors).toEqual([]);
    });
  }
}
