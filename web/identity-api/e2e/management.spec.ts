import { expect, test, type Page } from "@playwright/test";

const profile = {
  display_name: "DDR GP Player", public_player_id: "p_owner", public_url: "http://127.0.0.1:5173/player/p_owner",
  public_bests_updated_at: "2026-11-28T05:26:00.000Z",
};
async function mockManagement(page: Page, options: { app?: boolean; delete?: boolean; unlinked?: boolean } = {}) {
  let name = profile.display_name;
  let appStatus = "PENDING";
  await page.route("**/api/v1/account/**", async route => {
    const path = new URL(route.request().url()).pathname;
    if (path.endsWith("/session")) return route.fulfill({ json: { email: "owner@example.com", google_linked: !options.unlinked, csrf_token: "csrf" } });
    if (path.endsWith("/profile")) {
      if (route.request().method() === "PATCH") name = route.request().postDataJSON().display_name;
      return route.fulfill({ json: { ...profile, display_name: name } });
    }
    if (path.endsWith("/current")) return route.fulfill({ json: { id: "dc_test", status: "UNCONFIRMED" } });
    if (path.endsWith("/deletion-confirmations")) return route.fulfill({ json: { id: "dc_test", status: "CONFIRMED" } });
    await route.fulfill({ status: 400, json: { error: { code: "UNEXPECTED_TEST_REQUEST" } } });
  });
  await page.route("**/api/v1/account", route => route.fulfill({ json: { id: "dc_test", status: "DELETED" } }));
  if (options.app) await page.route("**/api/v1/auth/app-authorizations/**", async route => {
    const path = new URL(route.request().url()).pathname;
    if (path.endsWith("/confirmation")) return route.fulfill({ json: { status: appStatus, intent: "login", purpose: "connect", player: profile, registered_google: true, comparison_code: "482719AB" } });
    if (path.endsWith("/approve")) { appStatus = "APPROVED"; return route.fulfill({ json: { status: appStatus } }); }
    if (path.endsWith("/status")) { appStatus = "ACTIVATED"; return route.fulfill({ json: { status: appStatus } }); }
    return route.fulfill({ status: 400, json: { error: { code: "UNEXPECTED_TEST_REQUEST" } } });
  });
}

const managementScreens = [
  { name: "profile", path: "/my/profile", heading: "マイページ" },
  { name: "app-connect", path: "/my/app-connect?request=app-test", heading: "このPCへ引き継ぐ" },
  { name: "public-delete", path: "/my/public-data-delete", heading: "公開記録を削除する" },
  { name: "account-delete", path: "/my/account-delete", heading: "アカウントを削除する" },
  { name: "auth-error", path: "/my/auth-error", heading: "ログインを確認できませんでした" },
];

for (const width of [1280, 768, 390]) {
  for (const scheme of ["light", "dark"] as const) {
    test(`management at ${width}px in ${scheme} fits each screen and links to the top`, async ({ page }) => {
      await page.setViewportSize({ width, height: 844 });
      await page.emulateMedia({ colorScheme: scheme });
      await mockManagement(page, { app: true });
      await page.route("**/api/v1/account/bests/deletion-confirmation", route => route.fulfill({ json: { status: "UNCONFIRMED" } }));

      for (const { name, path, heading } of managementScreens) {
        await test.step(name, async () => {
          const response = await page.goto(path);
          expect(response?.status()).toBe(200);
          expect(response?.headers()["cache-control"]).toContain("no-store");
          expect(response?.headers()["content-security-policy"]).not.toContain("unsafe-inline");
          await expect(page.getByRole("heading", { name: heading, level: 1 })).toBeVisible();
          await expect(page.locator("[style]")).toHaveCount(0);
          await expect(page.locator("html")).toHaveCSS("color-scheme", scheme);
          expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(width);
          expect(await page.evaluate(() => [localStorage.length, sessionStorage.length])).toEqual([0, 0]);
          expect((await page.context().cookies()).some(cookie => /theme|appearance/i.test(cookie.name))).toBe(false);
          if (name === "profile") {
            const columns = await page.locator(".mypage-grid").evaluate(element => getComputedStyle(element).gridTemplateColumns.split(" ").length);
            expect(columns).toBe(width > 900 ? 2 : 1);
            await expect(page.getByRole("banner").getByRole("link", { name: "公開ページ", exact: true })).toHaveAttribute("href", profile.public_url);
            if (width <= 500) {
              const links = await page.locator(".danger-action-item > a").evaluateAll(elements => elements.map(element => ({
                link: element.getBoundingClientRect().width,
                container: element.parentElement!.getBoundingClientRect().width,
              })));
              expect(links).toHaveLength(2);
              for (const { link, container } of links) expect(link).toBe(container);
            }
          } else {
            await expect(page.getByRole("banner").getByRole("link", { name: "マイページへ" })).toHaveAttribute("href", "/my/profile");
          }
          if (name === "public-delete" || name === "account-delete") {
            const group = page.locator(".management-danger-card .management-actions");
            const remove = group.getByRole("button", { name: name === "public-delete" ? "Webの公開記録を削除" : "アカウントを削除する" });
            const cancel = group.getByRole(name === "public-delete" ? "button" : "link", { name: "キャンセル" });
            await expect(remove).toBeVisible();
            await expect(cancel).toBeVisible();
            const removeBox = (await remove.boundingBox())!;
            const cancelBox = (await cancel.boundingBox())!;
            if (width <= 500) {
              expect(removeBox.width).toBe((await group.boundingBox())!.width);
              expect(cancelBox.width).toBe(removeBox.width);
              expect(cancelBox.x).toBe(removeBox.x);
              expect(cancelBox.y).toBeGreaterThan(removeBox.y);
            } else {
              expect(cancelBox.x).toBeGreaterThan(removeBox.x);
              expect(cancelBox.y).toBe(removeBox.y);
            }
          }
          if (name === "app-connect") await expect(page.locator(".management-code")).toHaveText("482719AB");
          if (name === "auth-error") {
            await expect(page).toHaveTitle("ログインを確認できませんでした - GP Score Log");
            await expect(page.getByRole("main").getByRole("link", { name: "マイページへ" })).toHaveAttribute("href", "/my/profile");
          }
          if (name !== "auth-error" && (width !== 768 || name === "profile" || name === "app-connect")) {
            await page.screenshot({ path: `../../logs/issue-297/${name}-${width}-${scheme}.png`, fullPage: true });
          }
          const brand = page.getByRole("link", { name: "GP Score Log", exact: true });
          await expect(brand).toHaveAttribute("href", "/");
          await brand.click();
          await expect(page).toHaveURL(new URL("/", test.info().project.use.baseURL).href);
          await expect(page.getByRole("heading", { name: "GP Score Log", level: 1 })).toBeVisible();
        });
      }
    });
  }
}

test("My Page copies the visible public URL", async ({ page, context }) => {
  await context.grantPermissions(["clipboard-read", "clipboard-write"]);
  await mockManagement(page);
  await page.goto("/my/profile");
  await page.getByRole("button", { name: "URLをコピー" }).click();
  await expect(page.locator('.copy-status[aria-live="polite"]')).toHaveText("公開URLをコピーしました");
  expect(await page.evaluate(() => navigator.clipboard.readText())).toBe(profile.public_url);
});

for (const width of [1280, 390]) {
  for (const intent of ["register", "login", "link", "unlink"] as const) {
    const registered = intent === "login" || intent === "unlink";
    const heading = { register: "アカウントの作成を確認", login: "このPCへ引き継ぐ", link: "Googleアカウントを連携", unlink: "Google連携を解除" }[intent];
    const button = { register: "このアカウントを作成する", login: "このPCへ引き継ぐ", link: "このアカウントに連携する", unlink: "Google連携を解除する" }[intent];
    test(`unified App entry at ${width}px confirms ${intent} after Google`, async ({ page }) => {
      const errors: string[] = [];
      page.on("pageerror", error => errors.push(error.message));
      page.on("console", message => {
        if (message.type() === "error" && !(message.location().url.endsWith("/api/v1/account/session") && message.text().includes("401"))) errors.push(message.text());
      });
      await page.setViewportSize({ width, height: 900 });
      let authenticated = false;
      let approvals = 0;
      await page.route("**/api/v1/account/**", route => {
        const path = new URL(route.request().url()).pathname;
        if (path.endsWith("/session")) return authenticated
          ? route.fulfill({ json: { email: "owner@example.com", google_linked: registered, csrf_token: "csrf" } })
          : route.fulfill({ status: 401, json: { error: { code: "WEB_SESSION_REQUIRED" } } });
        if (path.endsWith("/profile")) return route.fulfill({ json: profile });
        return route.fulfill({ status: 400 });
      });
      await page.route("**/api/v1/auth/web/context", route => route.fulfill({ json: { csrf_token: "browser-csrf" } }));
      await page.route("**/api/v1/auth/app-authorizations/**", route => {
        const path = new URL(route.request().url()).pathname;
        if (path.endsWith("/web-start")) {
          expect(route.request().postDataJSON()).toEqual({});
          expect(route.request().headers()["x-csrf-token"]).toBe("browser-csrf");
          authenticated = true;
          return route.fulfill({ json: { url: "/my/app-connect?request=unified-test" } });
        }
        if (path.endsWith("/confirmation")) return route.fulfill({ json: { status: "PENDING", intent, purpose: intent === "unlink" ? "unlink" : "connect", player: intent === "register" ? null : profile, registered_google: registered, comparison_code: "482719AB" } });
        if (path.endsWith("/approve")) approvals++;
        return route.fulfill({ status: 400 });
      });
      await page.goto("/my/app-connect?request=unified-test");
      await expect(page.getByRole("button", { name: "Googleで続ける", exact: true })).toBeEnabled();
      await expect(page).toHaveTitle("アプリの操作を確認 - GP Score Log");
      await expect(page.getByRole("heading", { name: "アプリの操作を確認", exact: true })).toBeVisible();
      await expect(page.getByText("ログイン後に対象のアカウントと操作内容を表示します。内容を確認してから、操作を確定してください。", { exact: true })).toBeVisible();
      await expect(page.getByText(/初めて利用する場合はアカウントを作成|このPCへ引き継ぎます|前のPCのスコア履歴/)).toHaveCount(0);
      await expect(page.getByRole("button", { name: /^(新規登録|ログイン)$/ })).toHaveCount(0);
      await page.getByRole("button", { name: "Googleで続ける", exact: true }).click();
      await expect(page.getByRole("heading", { name: heading, exact: true })).toBeVisible();
      if (intent === "login") await expect(page.getByText("前のPCのスコア履歴を使う場合は、バックアップから読み込んでください。", { exact: true })).toBeVisible();
      const approve = page.getByRole("button", { name: button, exact: true });
      await expect(approve).toBeDisabled();
      await page.getByRole("checkbox", { name: "手元のアプリとコードが一致しています。" }).check();
      await expect(approve).toBeDisabled();
      await page.getByRole("checkbox", { name: intent === "unlink" ? "Googleでの引き継ぎができなくなることを確認しました。" : "アカウントと、この後に行うことを確認しました。" }).check();
      await expect(approve).toBeEnabled();
      expect(approvals).toBe(0);
      expect(await page.evaluate(() => document.documentElement.scrollWidth > innerWidth)).toBe(false);
      expect(errors).toEqual([]);
    });
  }
  test(`management profile at ${width}px preserves draft and saved name on failure and disables pending actions`, async ({ page }) => {
    await page.setViewportSize({ width, height: 900 });
    await mockManagement(page);
    let releaseSave!: () => void;
    const savePending = new Promise<void>(resolve => { releaseSave = resolve; });
    let patches = 0;
    await page.route("**/api/v1/account/profile", async route => {
      if (route.request().method() === "PATCH") {
        patches++;
        expect(route.request().postDataJSON()).toEqual({ display_name: "編集中の名前" });
        await savePending;
        return route.fulfill({ status: 503, json: { error: { code: "SERVICE_UNAVAILABLE" } } });
      }
      return route.fulfill({ json: profile });
    });
    await page.goto("/my/profile");
    const input = page.getByRole("textbox", { name: "公開プレーヤー名", exact: true });
    await input.fill("編集中の名前");
    await page.getByRole("button", { name: "名前を保存", exact: true }).click();
    await expect(page.getByRole("button", { name: "名前を保存", exact: true })).toBeDisabled();
    await expect(page.getByRole("button", { name: "URLをコピー", exact: true })).toBeDisabled();
    await expect(input).toBeDisabled();
    await expect(page.getByRole("button", { name: "ログアウト", exact: true })).toBeDisabled();
    await expect(page.getByRole("button", { name: "別のアカウントでログイン", exact: true })).toBeDisabled();
    releaseSave();
    await expect(page.getByRole("alert")).toContainText("通信結果を確認できませんでした。");
    await expect(input).toHaveValue("編集中の名前");
    await expect(input).toBeEnabled();
    await expect(page.getByText(`保存済み: ${profile.display_name}`, { exact: true })).toBeVisible();
    await expect(page.getByRole("button", { name: "名前を保存", exact: true })).toBeEnabled();
    await expect(page.getByRole("button", { name: "情報を更新", exact: true })).toBeEnabled();
    expect(patches).toBe(1);
    expect(await page.evaluate(() => document.documentElement.scrollWidth > innerWidth)).toBe(false);
  });
  test(`management profile at ${width}px saves the public name and exposes only Web management actions`, async ({ page }) => {
    const errors: string[] = [];
    page.on("pageerror", e => errors.push(e.message));
    page.on("console", message => { if (message.type() === "error") errors.push(message.text()); });
    await page.setViewportSize({ width, height: 900 });
    await mockManagement(page);
    const response = await page.goto("/my/profile");
    expect(response?.headers()["cache-control"]).toContain("no-store");
    await expect(page).toHaveTitle("マイページ - GP Score Log");
    await expect(page.getByRole("heading", { name: "マイページ" })).toBeVisible();
    await expect(page.getByRole("heading", { name: "Google アカウント", exact: true })).toBeVisible();
    await expect(page.getByRole("link", { name: "公開ページを開く", exact: true })).toHaveAttribute("href", profile.public_url);
    await expect(page.getByRole("textbox", { name: "公開URL", exact: true })).toHaveValue(profile.public_url);
    await expect(page.getByText("owner@example.com", { exact: true })).toBeVisible();
    await expect(page.getByText("このメールアドレスはマイページにだけ表示され、公開ページには出ません。", { exact: true })).toBeVisible();
    await expect(page.getByRole("button", { name: "ログアウト", exact: true })).toBeEnabled();
    await expect(page.getByRole("button", { name: "別のアカウントでログイン", exact: true })).toBeEnabled();
    await expect(page.getByRole("link", { name: "アカウントを削除する", exact: true })).toHaveAttribute("href", "/my/account-delete");
    await page.getByRole("textbox", { name: "公開プレーヤー名" }).fill("  2TEN  ");
    await expect(page.getByText(`保存済み: ${profile.display_name}`, { exact: true })).toBeVisible();
    await page.getByRole("button", { name: "名前を保存" }).click();
    await expect(page.getByRole("status")).toHaveText("公開プレーヤー名を保存しました。");
    await expect(page.getByRole("textbox", { name: "公開プレーヤー名" })).toHaveValue("2TEN");
    await expect(page.getByText(/^保存済み:/)).toHaveCount(0);
    await expect(page.getByRole("button", { name: "Google連携を解除", exact: true })).toHaveCount(0);
    await expect(page.getByRole("link", { name: "公開記録を削除する", exact: true })).toBeVisible();
    expect(await page.evaluate(() => document.documentElement.scrollWidth > innerWidth)).toBe(false);
    expect(errors).toEqual([]);
  });
}
test("App comparison starts unchecked, waits for activation, and completes with sync enabled", async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await mockManagement(page, { app: true });
  await page.goto("/my/app-connect?request=app-test");
  const approve = page.getByRole("button", { name: "このPCへ引き継ぐ", exact: true });
  await expect(approve).toBeDisabled();
  await page.getByRole("checkbox", { name: "手元のアプリとコードが一致しています。" }).check();
  await expect(approve).toBeDisabled();
  await page.getByRole("checkbox", { name: "アカウントと、この後に行うことを確認しました。" }).check();
  await approve.click();
  await expect(page.getByRole("heading", { name: "アプリで完了を確認してください" })).toBeVisible();
  await expect(page.getByRole("heading", { name: "このPCへの引き継ぎが完了しました" })).toBeVisible({ timeout: 15000 });
  await expect(page.getByText("同期がONになります。", { exact: false })).toBeVisible();
});
test("Web account deletion without App repeats target and requires explicit consent", async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await mockManagement(page, { delete: true });
  await page.goto("/my/account-delete");
  const remove = page.getByRole("button", { name: "アカウントを削除する", exact: true });
  await expect(remove).toBeDisabled();
  await expect(page.getByText(profile.display_name, { exact: true })).toBeVisible();
  await expect(page.getByText("PC内のスコア履歴は残ります。", { exact: false })).toBeVisible();
  await page.getByRole("checkbox").check();
  await remove.click();
  await expect(page.getByRole("heading", { name: "アカウントを削除しました" })).toBeVisible();
});

test("public-record deletion at mobile width confirms stopped sending and guides manual recreation", async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await mockManagement(page);
  let deleted = false;
  const requests: unknown[] = [];
  await page.route("**/api/v1/account/bests/deletion-confirmation", route => route.fulfill({ json: { status: "UNCONFIRMED" } }));
  await page.route("**/api/v1/account/bests", route => {
    requests.push(route.request().postDataJSON()); deleted = true;
    return route.fulfill({ json: { status: "DELETED" } });
  });
  await page.goto("/my/profile");
  await page.getByRole("link", { name: "公開記録を削除する", exact: true }).click();
  await expect(page).toHaveTitle("公開記録の削除 - GP Score Log");
  await expect(page.getByText(profile.display_name, { exact: true })).toBeVisible();
  const remove = page.getByRole("button", { name: "Webの公開記録を削除", exact: true });
  await expect(remove).toBeDisabled();
  await page.getByRole("checkbox", { name: "このアカウントの公開記録をすべて削除することを確認しました。" }).check();
  await expect(remove).toBeDisabled();
  await page.getByRole("checkbox", { name: "アプリでWebへの送信を止めました。" }).check();
  await expect(remove).toBeEnabled();
  expect(deleted).toBe(false);
  expect(await page.evaluate(() => document.documentElement.scrollWidth > innerWidth)).toBe(false);
  await remove.click();
  await expect(page.getByRole("heading", { name: "公開記録を削除しました" })).toBeVisible();
  await expect(page.getByText("Webへの送信を再開する", { exact: false })).toBeVisible();
  expect(requests).toEqual([{ confirmed: true, sync_stopped: true }]);
});

test("cancelling public-record deletion clears its consent and returns to the profile without deleting", async ({ page }) => {
  await mockManagement(page);
  let cancelled = false;
  let deletes = 0;
  await page.route("**/api/v1/account/bests/deletion-confirmation", route => cancelled
    ? route.fulfill({ status: 403, json: { error: { code: "OPERATION_PROOF_REQUIRED" } } })
    : route.fulfill({ json: { status: "UNCONFIRMED" } }));
  await page.route("**/api/v1/account/bests/deletion-cancel", route => {
    expect(route.request().postDataJSON()).toEqual({});
    expect(route.request().headers()["x-csrf-token"]).toBe("csrf");
    cancelled = true;
    return route.fulfill({ status: 204 });
  });
  await page.route("**/api/v1/account/bests", route => { deletes++; return route.fulfill({ json: { status: "DELETED" } }); });
  await page.goto("/my/public-data-delete");
  await page.getByRole("checkbox").first().check();
  await page.getByRole("button", { name: "キャンセル", exact: true }).click();
  await expect(page.getByRole("heading", { name: "マイページ", exact: true })).toBeVisible();
  await page.getByRole("link", { name: "公開記録を削除する", exact: true }).click();
  await expect(page.getByRole("button", { name: "Googleでアカウントを確認", exact: true })).toBeVisible();
  await expect(page.getByRole("checkbox")).toHaveCount(0);
  expect(cancelled).toBe(true);
  expect(deletes).toBe(0);
});
test("unlinked and cancelled Google states cannot silently approve or create", async ({ page }) => {
  await mockManagement(page, { unlinked: true, app: true });
  await page.goto("/my/profile");
  await expect(page.getByText("アカウントが登録・連携されていません", { exact: true })).toBeVisible();
  await expect(page.getByRole("textbox", { name: "公開プレーヤー名" })).toHaveCount(0);
  await page.goto("/my/app-connect?request=app-test&auth_error=cancelled");
  await expect(page.getByRole("button", { name: "Googleで続ける", exact: true })).toBeVisible();
  await expect(page.getByRole("checkbox")).toHaveCount(0);
  await expect(page.getByRole("alert")).toContainText("Googleログインを中止しました。");
});

test("Google choice logs out the bound session while preserving the App transaction and clearing consent", async ({ page }) => {
  await mockManagement(page, { app: true });
  const logouts: unknown[] = [];
  let signedOut = false;
  await page.route("**/api/v1/auth/web/logout", async route => {
    logouts.push(route.request().postDataJSON()); signedOut = true;
    return route.fulfill({ status: 204 });
  });
  await page.route("**/api/v1/account/session", route => signedOut
    ? route.fulfill({ status: 401, json: { error: { code: "WEB_SESSION_REQUIRED" } } })
    : route.fulfill({ json: { email: "owner@example.com", google_linked: true, csrf_token: "csrf" } }));
  await page.route("**/api/v1/auth/web/context", route => route.fulfill({ json: { csrf_token: "browser-csrf" } }));
  await page.goto("/my/app-connect?request=app-test");
  await page.getByRole("checkbox", { name: "手元のアプリとコードが一致しています。" }).check();
  await page.getByRole("button", { name: "別のアカウントでログイン" }).click();
  await expect(page.getByRole("button", { name: "Googleで続ける", exact: true })).toBeVisible();
  expect(logouts).toEqual([{ app_authorization_id: "app-test" }]);
  await expect(page).toHaveURL(new URL("/my/app-connect?request=app-test", test.info().project.use.baseURL).href);
  await expect(page.getByRole("checkbox")).toHaveCount(0);
});

test("choosing Google before binding uses ordinary logout and retains the App entry", async ({ page }) => {
  await mockManagement(page, { app: true });
  const logouts: unknown[] = [];
  let signedOut = false;
  await page.route("**/api/v1/auth/app-authorizations/**/confirmation", route => route.fulfill({ status: 403, json: { error: { code: "AUTHORIZATION_INVALID" } } }));
  await page.route("**/api/v1/auth/web/logout", async route => { logouts.push(route.request().postDataJSON()); signedOut = true; return route.fulfill({ status: 204 }); });
  await page.route("**/api/v1/account/session", route => signedOut
    ? route.fulfill({ status: 401, json: { error: { code: "WEB_SESSION_REQUIRED" } } })
    : route.fulfill({ json: { email: "owner@example.com", google_linked: true, csrf_token: "csrf" } }));
  await page.route("**/api/v1/auth/web/context", route => route.fulfill({ json: { csrf_token: "browser-csrf" } }));
  await page.goto("/my/app-connect?request=app-test");
  await page.getByRole("button", { name: "別のアカウントでログイン" }).click();
  await expect(page.getByRole("button", { name: "Googleで続ける", exact: true })).toBeVisible();
  expect(logouts).toEqual([{}]);
  await expect(page.getByText("owner@example.com", { exact: true })).toHaveCount(0);
});
