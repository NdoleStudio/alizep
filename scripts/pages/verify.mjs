import { readdir, readFile, stat } from "node:fs/promises";
import { join } from "node:path";

function publicHost(host) {
  return (
    host.length <= 253 &&
    host.includes(".") &&
    host
      .split(".")
      .every((label) => /^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$/.test(label)) &&
    !/\.(?:test|invalid|local|localhost|internal|\d+)$/.test(host)
  );
}

export function verifySettings(env) {
  if (
    env.GITHUB_REF !== "refs/heads/main" ||
    !/^[a-f0-9]{40}$/.test(env.RELEASE_SHA ?? "") ||
    env.RELEASE_SHA !== env.GITHUB_SHA
  )
    throw new Error("Dispatch the exact main commit.");
  const url = URL.parse(env.NEXT_PUBLIC_API_URL);
  if (
    !url ||
    url.protocol !== "https:" ||
    !publicHost(url.hostname) ||
    url.origin !== env.NEXT_PUBLIC_API_URL
  )
    throw new Error("Set the approved production API origin.");
  const key = env.NEXT_PUBLIC_CLERK_PUBLISHABLE_KEY ?? "";
  const encoded = key.slice("pk_live_".length);
  const decoded = Buffer.from(encoded, "base64").toString("utf8");
  if (
    !key.startsWith("pk_live_") ||
    !decoded.endsWith("$") ||
    !publicHost(decoded.slice(0, -1)) ||
    Buffer.from(decoded).toString("base64").replace(/=+$/, "") !==
      encoded.replace(/={1,2}$/, "")
  )
    throw new Error("Set the production Clerk publishable key.");
  if (!/^[a-z0-9][a-z0-9-]{0,57}$/.test(env.PAGES_PROJECT ?? ""))
    throw new Error("Set the existing Pages project name.");
}

export async function verifyExport(root, env) {
  for (const route of [
    "",
    "dashboard",
    "accounts",
    "transactions",
    "rates",
    "reports",
    "settings",
    "onboarding",
  ]) {
    if (!(await stat(join(root, route, "index.html"))).isFile())
      throw new Error("Missing exported route.");
  }
  const expected = new Set([
    env.NEXT_PUBLIC_API_URL,
    env.NEXT_PUBLIC_CLERK_PUBLISHABLE_KEY,
  ]);
  for (const entry of await readdir(root, {
    recursive: true,
    withFileTypes: true,
  })) {
    if (
      entry.isSymbolicLink() ||
      ["_worker.js", "functions", "_routes.json"].includes(entry.name)
    )
      throw new Error("Expected static Pages assets only.");
    if (!entry.isFile() || !/\.(js|html)$/.test(entry.name)) continue;
    const text = await readFile(join(entry.parentPath, entry.name), "utf8");
    if (text.includes("api.alizep.test") || text.includes("browser-test-token"))
      throw new Error("Offline fixture detected in release assets.");
    for (const value of expected)
      if (text.includes(value)) expected.delete(value);
  }
  if (expected.size)
    throw new Error(
      "The static build does not contain the approved public values.",
    );
}

if (import.meta.main) {
  verifySettings(process.env);
  if (process.argv[2]) await verifyExport(process.argv[2], process.env);
}
