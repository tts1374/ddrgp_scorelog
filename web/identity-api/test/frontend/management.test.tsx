import { act, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { HomePage } from "../../src/client/HomePage";
import { ManagementApp } from "../../src/client/ManagementApp";

const session = { email: "owner@example.com", google_linked: true, csrf_token: "csrf" };
const profile = { display_name: "Player", public_player_id: "p_owner", public_url: "https://example.com/player/p_owner" };
const confirm = { status: "PENDING", intent: "register", purpose: "connect", player: null, registered_google: false, comparison_code: "482719AB" };
function mockApi(extra: (path: string, options: RequestInit) => unknown = () => undefined) {
  const fetcher = vi.fn(async (url: string, options: RequestInit = {}) => {
    const path = url.replace("/api/v1/", "");
    let body = extra(path, options);
    if (body === undefined) {
      if (path === "account/session") body = session;
      else if (path === "account/profile") body = profile;
      else if (path === "auth/web/context") body = { csrf_token: "browser-csrf" };
      else if (path.endsWith("/confirmation")) body = confirm;
      else throw new Error(`Unexpected request ${path}`);
    }
    return body instanceof Response ? body : new Response(JSON.stringify(body), { status: 200 });
  });
  vi.stubGlobal("fetch", fetcher);
  return fetcher;
}
afterEach(() => { vi.useRealTimers(); vi.unstubAllGlobals(); });

it("introduces GP Score Log, sample results, setup steps and the scope of Web sharing", () => {
  const { container } = render(<HomePage />);
  expect(screen.getByRole("heading", { level: 1 })).toHaveTextContent("GP Score Log");
  expect(screen.getByRole("link", { name: "アプリをダウンロード" })).toHaveAttribute("href", expect.stringMatching(/\/releases\/latest$/u));
  expect(screen.getByLabelText("記録されるデータのイメージ")).toHaveTextContent("POSSESSION");
  const steps = within(screen.getByRole("region", { name: "はじめる手順" }));
  expect(steps.getAllByRole("listitem")).toHaveLength(3);
  for (const label of ["アプリを準備する", "普段どおりプレーする", "必要なら Web に公開する"]) expect(steps.getByText(label)).toBeVisible();
  expect(screen.getByRole("article", { name: "PC アプリでできること" })).toBeVisible();
  expect(screen.getByRole("article", { name: "Web でできること" })).toHaveTextContent(
    "Web に送られるのは自動記録した自己ベストのみです。リザルト画像から追加した記録や、バックアップから復元した記録は PC 内に留まります。",
  );
  expect(container.querySelectorAll("[style]")).toHaveLength(0);
});

describe("Web management", () => {
  it.each([
    ["/my/profile", "マイページ"],
    ["/my/app-connect?request=app-request", "アカウントの作成を確認"],
    ["/my/public-data-delete", "公開記録を削除する"],
    ["/my/account-delete", "アカウントを削除する"],
    ["/my/auth-error", "ログインを確認できませんでした"],
  ])("links the %s brand to the top page", async (path, heading) => {
    window.history.replaceState(null, "", path);
    mockApi(endpoint => {
      if (endpoint === "account/deletion-confirmations/current") return { id: "dc_test", status: "UNCONFIRMED" };
      if (endpoint === "account/bests/deletion-confirmation") return { status: "UNCONFIRMED" };
    });
    render(<ManagementApp />);
    await screen.findByRole("heading", { name: heading, level: 1 });
    const header = within(screen.getByRole("banner"));
    expect(header.getByRole("link", { name: "GP Score Log" })).toHaveAttribute("href", "/");
    if (path !== "/my/profile") expect(header.getByRole("link", { name: "マイページへ" })).toHaveAttribute("href", "/my/profile");
  });

  it.each([
    [false, "公開URLをコピーしました"],
    [true, "URLをコピーできませんでした"],
  ])("announces the clipboard result and clears it, rejected=%s", async (rejected, message) => {
    window.history.replaceState(null, "", "/my/profile");
    mockApi();
    const writeText = vi.fn(async () => { if (rejected) throw new Error("Clipboard permission denied"); });
    vi.stubGlobal("navigator", { clipboard: { writeText } });
    const { container } = render(<ManagementApp />);
    const button = await screen.findByRole("button", { name: "URLをコピー" });
    const liveRegion = container.querySelector('.copy-status[aria-live="polite"]');
    expect(liveRegion).toBeEmptyDOMElement();
    vi.useFakeTimers();
    await act(async () => fireEvent.click(button));
    expect(writeText).toHaveBeenCalledWith(profile.public_url);
    expect(liveRegion).toHaveTextContent(message);
    expect(screen.queryByRole("status")).toBeNull();
    act(() => vi.advanceTimersByTime(3499));
    expect(liveRegion).toHaveTextContent(message);
    act(() => vi.advanceTimersByTime(1));
    expect(liveRegion).toBeEmptyDOMElement();
  });

  it.each([
    [new Date(2026, 10, 28, 14, 26).toISOString(), "2026/11/28 14:26"],
    [null, "まだありません"],
  ])("displays the public best update time %s in the app connection card", async (timestamp, expected) => {
    window.history.replaceState(null, "", "/my/profile");
    mockApi(path => path === "account/profile" ? { ...profile, public_bests_updated_at: timestamp } : undefined);
    render(<ManagementApp />);
    const card = await screen.findByRole("heading", { name: "PC アプリとの連携" });
    expect(within(card.closest("section")!).getByText(`公開データ更新：${expected}`)).toBeVisible();
  });

  it.each(["link", "unlink"].flatMap(intent => [false, true].map(signedIn => ({ intent, signedIn }))))(
    "$intent initial entry is operation-neutral with signedIn=$signedIn", async ({ intent, signedIn }) => {
      window.history.replaceState(null, "", `/my/app-connect?request=${intent}-request`);
      const fetcher = mockApi(path => {
        if (path === "account/session" && !signedIn) return new Response(JSON.stringify({ error: { code: "WEB_SESSION_REQUIRED" } }), { status: 401 });
        if (path.endsWith("/confirmation")) return new Response(JSON.stringify({ error: { code: "AUTHORIZATION_INVALID" } }), { status: 403 });
      });
      render(<ManagementApp />);
      expect(await screen.findByRole("button", { name: "Googleで続ける" })).toBeEnabled();
      expect(screen.getByRole("heading", { name: "アプリの操作を確認" })).toBeVisible();
      expect(document.title).toBe("アプリの操作を確認 - GP Score Log");
      expect(screen.getByText("ログイン後に対象のアカウントと操作内容を表示します。内容を確認してから、操作を確定してください。")).toBeVisible();
      expect(screen.queryByText(/初めて利用する場合はアカウントを作成/u)).toBeNull();
      expect(screen.queryByText(/このPCへ引き継ぎます/u)).toBeNull();
      expect(screen.queryByText(/前のPCのスコア履歴/u)).toBeNull();
      expect(screen.queryByRole("checkbox")).toBeNull();
      expect(fetcher.mock.calls.some(([path]) => path.endsWith("/approve"))).toBe(false);
    });
  it("an unresolved unified request shows the entry without premature consent or approval", async () => {
    window.history.replaceState(null, "", "/my/app-connect?request=app-request");
    const fetcher = mockApi(path => path.endsWith("/confirmation") ? { ...confirm, intent: null } : undefined);
    render(<ManagementApp />);
    expect(await screen.findByRole("button", { name: "Googleで続ける" })).toBeEnabled();
    expect(screen.queryByRole("checkbox")).toBeNull();
    expect(screen.queryByRole("button", { name: "新規登録" })).toBeNull();
    expect(screen.queryByRole("button", { name: "ログイン" })).toBeNull();
    expect(fetcher.mock.calls.some(([path]) => path.endsWith("/approve"))).toBe(false);
  });
  it("public-record deletion requires stopped-sync consent, preserves the account and recovers a lost response", async () => {
    window.history.replaceState(null, "", "/my/public-data-delete");
    let deleted = false;
    const fetcher = mockApi((path, options) => {
      if (path === "account/bests/deletion-confirmation") return { status: deleted ? "DELETED" : "UNCONFIRMED" };
      if (path === "account/bests" && options.method === "DELETE") { deleted = true; throw new TypeError("Network failure"); }
    });
    render(<ManagementApp />);
    const button = await screen.findByRole("button", { name: "Webの公開記録を削除" });
    expect(screen.getByText(profile.display_name)).toBeVisible();
    expect(screen.getByText(/アカウント、Googleとの連携、公開ページのURL、PC内のスコア履歴は残ります/u)).toBeVisible();
    const boxes = screen.getAllByRole("checkbox");
    expect(boxes).toHaveLength(2);
    expect(boxes[0]).not.toBeChecked(); expect(boxes[1]).not.toBeChecked();
    expect(button).toBeDisabled();
    fireEvent.click(boxes[1]); expect(button).toBeDisabled();
    fireEvent.click(boxes[0]); expect(button).toBeEnabled();
    expect(screen.getByRole("button", { name: "キャンセル" })).toBeEnabled();
    fireEvent.click(button);
    expect(await screen.findByRole("heading", { name: "公開記録を削除しました" })).toBeVisible();
    expect(screen.getByText(/Webへの送信を再開する/u)).toBeVisible();
    const [, options] = fetcher.mock.calls.find(([path]) => path === "/api/v1/account/bests")!;
    expect(options?.body).toBe(JSON.stringify({ confirmed: true, sync_stopped: true }));
    expect(options?.headers).toHaveProperty("X-CSRF-Token", "csrf");
    expect(fetcher.mock.calls.some(([path]) => path === "/api/v1/account")).toBe(false);
  });
  it("public-record deletion without its purpose proof starts Google verification without a delete button", async () => {
    window.history.replaceState(null, "", "/my/public-data-delete");
    const fetcher = mockApi(path => path === "account/bests/deletion-confirmation"
      ? new Response(JSON.stringify({ error: { code: "OPERATION_PROOF_REQUIRED" } }), { status: 403 }) : undefined);
    render(<ManagementApp />);
    expect(await screen.findByRole("button", { name: "Googleでアカウントを確認" })).toBeEnabled();
    expect(screen.queryByRole("checkbox")).toBeNull();
    expect(screen.queryByRole("button", { name: "Webの公開記録を削除" })).toBeNull();
    expect(fetcher.mock.calls.some(([, options]) => options?.method === "DELETE")).toBe(false);
  });
  it("requires Google login and renders no editing controls for an expired session", async () => {
    window.history.replaceState(null, "", "/my/profile");
    mockApi(path => path === "account/session" ? new Response(JSON.stringify({ error: { code: "WEB_SESSION_REQUIRED" } }), { status: 401 }) : undefined);
    render(<ManagementApp />);
    expect(await screen.findByRole("link", { name: "Googleでログイン" })).toHaveAttribute("href", "/api/v1/auth/web/google/start");
    expect(screen.queryByRole("textbox", { name: "公開プレーヤー名" })).toBeNull();
  });
  it("unlinked Google can log out but never sees a creation or editing form", async () => {
    window.history.replaceState(null, "", "/my/profile");
    const fetcher = mockApi(path => path === "account/session" ? { ...session, google_linked: false } : undefined);
    render(<ManagementApp />);
    expect(await screen.findByText("アカウントが登録・連携されていません")).toBeVisible();
    expect(screen.getByRole("button", { name: "ログアウト" })).toBeEnabled();
    expect(fetcher.mock.calls.some(([path]) => path.includes("account/profile"))).toBe(false);
    expect(screen.queryByRole("button", { name: "新規登録" })).toBeNull();
  });
  it("validates trimmed Unicode name boundaries, sends only name+CSRF, and recovers a lost save response", async () => {
    window.history.replaceState(null, "", "/my/profile");
    let saved = false;
    const fetcher = mockApi((path, options) => {
      if (path === "account/profile" && options.method === "PATCH") { saved = true; throw new TypeError("Network failure"); }
      if (path === "account/profile" && saved) return { ...profile, display_name: "新しい名前" };
    });
    render(<ManagementApp />);
    const input = await screen.findByRole("textbox", { name: "公開プレーヤー名" });
    fireEvent.change(input, { target: { value: "   " } });
    fireEvent.click(screen.getByRole("button", { name: "名前を保存" }));
    expect(await screen.findByRole("alert")).toHaveTextContent("1〜64文字");
    fireEvent.change(input, { target: { value: "名".repeat(65) } });
    fireEvent.click(screen.getByRole("button", { name: "名前を保存" }));
    expect(fetcher.mock.calls.some(([, options]) => options?.method === "PATCH")).toBe(false);
    fireEvent.change(input, { target: { value: " 新しい名前 " } });
    fireEvent.click(screen.getByRole("button", { name: "名前を保存" }));
    expect(await screen.findByText("公開プレーヤー名を保存しました。")).toBeVisible();
    const [, options] = fetcher.mock.calls.find(([, options]) => options?.method === "PATCH")!;
    expect(options?.body).toBe(JSON.stringify({ display_name: "新しい名前" }));
    expect(options?.headers).toHaveProperty("X-CSRF-Token", "csrf");
    expect(input).toHaveValue("新しい名前");
  });
  it("keeps the draft distinct from the saved name after a failed save and permits retry", async () => {
    window.history.replaceState(null, "", "/my/profile");
    let failure = true;
    mockApi((path, options) => path === "account/profile" && options.method === "PATCH"
      ? failure ? new Response(JSON.stringify({ error: { code: "SERVICE_UNAVAILABLE" } }), { status: 503 }) : { ...profile, display_name: "編集中" }
      : undefined);
    render(<ManagementApp />);
    const input = await screen.findByRole("textbox", { name: "公開プレーヤー名" });
    expect(screen.queryByText(/^保存済み:/u)).toBeNull();
    fireEvent.change(input, { target: { value: "編集中" } });
    fireEvent.click(screen.getByRole("button", { name: "名前を保存" }));
    expect(await screen.findByRole("alert")).toHaveTextContent("通信結果を確認できませんでした。");
    expect(input).toHaveValue("編集中");
    expect(screen.getByText(/^保存済み:/u)).toHaveTextContent("保存済み: Player");
    expect(screen.getByRole("button", { name: "名前を保存" })).toBeEnabled();
    failure = false;
    fireEvent.click(screen.getByRole("button", { name: "名前を保存" }));
    expect(await screen.findByRole("status")).toHaveTextContent("公開プレーヤー名を保存しました。");
    expect(screen.queryByText(/^保存済み:/u)).toBeNull();
  });
  it("clears editing on session expiry and safely displays HTML-like names", async () => {
    window.history.replaceState(null, "", "/my/profile");
    mockApi((path, options) => path === "account/profile" ? options.method === "PATCH"
      ? new Response(JSON.stringify({ error: { code: "WEB_SESSION_REQUIRED" } }), { status: 401 })
      : { ...profile, display_name: "<img src=x onerror=alert(1)>" } : undefined);
    render(<ManagementApp />);
    const input = await screen.findByRole("textbox", { name: "公開プレーヤー名" });
    expect(document.querySelector("img")).toBeNull();
    fireEvent.change(input, { target: { value: "変更" } });
    fireEvent.click(screen.getByRole("button", { name: "名前を保存" }));
    expect(await screen.findByRole("link", { name: "Googleでログイン" })).toBeVisible();
    expect(screen.queryByRole("textbox", { name: "公開プレーヤー名" })).toBeNull();
  });
  it("requires two unchecked confirmations and keeps APPROVED separate from activation", async () => {
    window.history.replaceState(null, "", "/my/app-connect?request=app-request");
    const fetcher = mockApi(path => path.endsWith("/approve") ? { status: "APPROVED" } : undefined);
    render(<ManagementApp />);
    const button = await screen.findByRole("button", { name: "このアカウントを作成する" });
    expect(screen.getByText(confirm.comparison_code, { exact: true })).toBeVisible();
    expect(screen.getByText("操作を始めたアプリにも、同じコードが表示されていることを確認してください。")).toBeVisible();
    const boxes = screen.getAllByRole("checkbox");
    expect(boxes[0]).not.toBeChecked(); expect(boxes[1]).not.toBeChecked(); expect(button).toBeDisabled();
    fireEvent.click(boxes[0]); expect(button).toBeDisabled(); fireEvent.click(boxes[1]); expect(button).toBeEnabled();
    fireEvent.click(button);
    expect(await screen.findByRole("heading", { name: "アプリで完了を確認してください" })).toBeVisible();
    expect(screen.queryByText("アカウントの作成とこのPCへの連携が完了しました")).toBeNull();
    expect(fetcher.mock.calls.find(([path]) => path.endsWith("/approve"))?.[1]?.body).toBe(JSON.stringify({ confirmed: true, app_compared: true }));
    expect(fetcher.mock.calls.some(([path]) => path.endsWith("/result") || path.endsWith("/activate"))).toBe(false);
  });
  it.each([
    ["register", true, "既に登録済みのアカウントです", "ログインして引き継ぎへ"],
    ["login", false, "アカウントが見つかりません", "新規登録へ"],
  ])("%s intent requires explicit reselection for registered=%s", async (intent, registered, title, button) => {
    window.history.replaceState(null, "", "/my/app-connect?request=app-request");
    const fetcher = mockApi(path => path.endsWith("/confirmation") ? { ...confirm, intent, registered_google: registered } : undefined);
    render(<ManagementApp />);
    expect(await screen.findByRole("heading", { name: title as string })).toBeVisible();
    expect(screen.getByRole("button", { name: button as string })).toBeEnabled();
    expect(screen.queryByRole("checkbox")).toBeNull();
    expect(fetcher.mock.calls.some(([path]) => path.endsWith("/approve"))).toBe(false);
  });
  it("OAuth cancellation returns App start without restoring stale consent", async () => {
    window.history.replaceState(null, "", "/my/app-connect?request=app-request&auth_error=cancelled");
    const fetcher = mockApi(); render(<ManagementApp />);
    expect(await screen.findByRole("button", { name: "Googleで続ける" })).toBeEnabled();
    expect(screen.getByRole("alert")).toHaveTextContent("Googleログインを中止");
    expect(fetcher.mock.calls.some(([path]) => path.endsWith("/approve"))).toBe(false);
  });
  it("deletion re-displays target with unchecked consent and recovers both lost responses via result proof", async () => {
    window.history.replaceState(null, "", "/my/account-delete");
    let resultCount = 0;
    const fetcher = mockApi((path, options) => {
      if (path.endsWith("/current")) return { id: "dc_test", status: "UNCONFIRMED" };
      if (path === "account/deletion-confirmations" || (path === "account" && options.method === "DELETE")) throw new TypeError("Network failure");
      if (path.endsWith("/result")) return { id: "dc_test", status: ++resultCount === 1 ? "CONFIRMED" : "DELETED" };
    });
    render(<ManagementApp />);
    const checkbox = await screen.findByRole("checkbox");
    const button = screen.getByRole("button", { name: "アカウントを削除する" });
    expect(checkbox).not.toBeChecked(); expect(button).toBeDisabled();
    expect(screen.getByText(profile.display_name)).toBeVisible();
    fireEvent.click(checkbox); fireEvent.click(button);
    expect(await screen.findByRole("heading", { name: "アカウントを削除しました" })).toBeVisible();
    expect(resultCount).toBe(2);
    expect(fetcher.mock.calls.filter(([path]) => path.endsWith("/result")).every(([, options]) => options?.body === undefined)).toBe(true);
  });
  it("deletion start sends the empty JSON object required by the Worker", async () => {
    window.history.replaceState(null, "", "/my/account-delete");
    const fetcher = mockApi((path, options) => {
      if (path.endsWith("/current")) return new Response(JSON.stringify({ error: { code: "DELETION_CONFIRMATION_EXPIRED" } }), { status: 409 });
      if (path === "account/deletion-start") {
        expect(options.body).toBe("{}");
        expect(options.headers).toHaveProperty("Content-Type", "application/json");
        return new Response(JSON.stringify({ error: { code: "OPERATION_PROOF_REQUIRED" } }), { status: 403 });
      }
    });
    render(<ManagementApp />);
    fireEvent.click(await screen.findByRole("button", { name: "Googleでアカウントを確認" }));
    await waitFor(() => expect(fetcher.mock.calls.some(([path]) => path.endsWith("/deletion-start"))).toBe(true));
    const [, options] = fetcher.mock.calls.find(([path]) => path.endsWith("/deletion-start"))!;
    expect(options?.body).toBe("{}");
    expect(options?.headers).toHaveProperty("X-CSRF-Token", "csrf");
  });
  it("waits five seconds before initial and continued Web activation status polls", async () => {
    window.history.replaceState(null, "", "/my/app-connect?request=app-request");
    let polls = 0;
    const fetcher = mockApi(path => {
      if (path.endsWith("/approve")) return { status: "APPROVED" };
      if (path.endsWith("/status")) return { status: ++polls === 1 ? "APPROVED" : "ACTIVATED" };
    });
    render(<ManagementApp />);
    const button = await screen.findByRole("button", { name: "このアカウントを作成する" });
    for (const checkbox of screen.getAllByRole("checkbox")) fireEvent.click(checkbox);
    vi.useFakeTimers();
    await act(async () => { fireEvent.click(button); });
    await act(async () => { await vi.advanceTimersByTimeAsync(4999); });
    expect(polls).toBe(0);
    await act(async () => { await vi.advanceTimersByTimeAsync(1); });
    expect(polls).toBe(1);
    await act(async () => { await vi.advanceTimersByTimeAsync(4999); });
    expect(polls).toBe(1);
    await act(async () => { await vi.advanceTimersByTimeAsync(1); });
    expect(polls).toBe(2);
    expect(fetcher.mock.calls.filter(([path]) => path.endsWith("/status"))).toHaveLength(2);
    expect(screen.getByRole("heading", { name: "アカウントの作成とこのPCへの連携が完了しました" })).toBeVisible();
  });
  it("an unconfirmed lost result never advances to DELETE", async () => {
    window.history.replaceState(null, "", "/my/account-delete");
    const fetcher = mockApi(path => {
      if (path.endsWith("/current") || path.endsWith("/result")) return { id: "dc_test", status: "UNCONFIRMED" };
      if (path === "account/deletion-confirmations") throw new TypeError("Network failure");
    });
    render(<ManagementApp />);
    fireEvent.click(await screen.findByRole("checkbox")); fireEvent.click(screen.getByRole("button", { name: "アカウントを削除する" }));
    await waitFor(() => expect(screen.getByRole("alert")).toHaveTextContent("通信結果"));
    expect(fetcher.mock.calls.some(([, options]) => options?.method === "DELETE")).toBe(false);
  });
});
