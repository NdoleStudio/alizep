import assert from "node:assert/strict";
import test from "node:test";
import { mkdtemp, mkdir, writeFile, unlink, rmdir } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { verifyExport, verifySettings } from "./verify.mjs";

const sha = "a".repeat(40);
const settings = {
  GITHUB_SHA: sha,
  RELEASE_SHA: sha,
  GITHUB_REF: "refs/heads/main",
  NEXT_PUBLIC_API_URL: "https://api.example.com",
  NEXT_PUBLIC_CLERK_PUBLISHABLE_KEY:
    "pk_live_" + Buffer.from("clerk.example.com$").toString("base64"),
  PAGES_PROJECT: "example-app",
};

test("requires the exact reviewed main SHA and production public values", () => {
  verifySettings(settings);
  for (const invalid of [
    { GITHUB_REF: "refs/heads/feature" },
    { RELEASE_SHA: "b".repeat(40) },
    { RELEASE_SHA: "" },
    { NEXT_PUBLIC_API_URL: "http://localhost:8080" },
    { NEXT_PUBLIC_API_URL: "https://api.alizep.test" },
    { NEXT_PUBLIC_API_URL: "https://api.example.com/path" },
    { NEXT_PUBLIC_API_URL: "https://*.example.com" },
    { NEXT_PUBLIC_CLERK_PUBLISHABLE_KEY: "pk_test_offline" },
    { NEXT_PUBLIC_CLERK_PUBLISHABLE_KEY: "pk_live_invalid" },
    { PAGES_PROJECT: "" },
  ])
    assert.throws(() => verifySettings({ ...settings, ...invalid }));
});

test("checks actual public values and rejects worker output and offline assets", async (t) => {
  const root = await mkdtemp(join(tmpdir(), "pages-check-"));
  const paths = [];
  const directories = [];
  t.after(async () => {
    for (const path of paths) await unlink(path);
    for (const dir of directories) await rmdir(dir);
    await rmdir(root);
  });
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
    const dir = join(root, route);
    if (route) {
      await mkdir(dir);
      directories.push(dir);
    }
    const file = join(dir, "index.html");
    await writeFile(file, "static");
    paths.push(file);
  }
  await assert.rejects(verifyExport(root, settings), /public values/);
  const assets = join(root, "assets.js");
  const values = JSON.stringify([
    settings.NEXT_PUBLIC_API_URL,
    settings.NEXT_PUBLIC_CLERK_PUBLISHABLE_KEY,
  ]);
  await writeFile(assets, values);
  paths.push(assets);
  await verifyExport(root, settings);
  await writeFile(assets, values + "api.alizep.test");
  await assert.rejects(verifyExport(root, settings), /Offline/);
  await writeFile(assets, values);
  const worker = join(root, "_worker.js");
  await writeFile(worker, "not a static asset");
  paths.push(worker);
  await assert.rejects(verifyExport(root, settings), /static Pages/);
});
