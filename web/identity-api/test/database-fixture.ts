import { env } from "cloudflare:workers";
import { reset } from "cloudflare:test";

export async function resetDatabase() {
  await reset();
  // reset() can leave the previous D1 schema/data behind. Drop it explicitly,
  // including migration history and test failure-injection triggers.
  const { results } = await env.DB.prepare(
    "SELECT type, name FROM sqlite_master WHERE type IN ('trigger', 'table') AND name NOT LIKE 'sqlite_%' ORDER BY type DESC, rowid DESC",
  ).all<{ type: string; name: string }>();
  if (results.length === 0) return;
  await env.DB.batch([
    env.DB.prepare("PRAGMA defer_foreign_keys = ON"),
    ...results.map(({ type, name }) => env.DB.prepare(
      `DROP ${type === "trigger" ? "TRIGGER" : "TABLE"} "${name.replaceAll('"', '""')}"`,
    )),
    env.DB.prepare("PRAGMA defer_foreign_keys = OFF"),
  ]);
}
