import { defineConfig } from "@playwright/test";
import { liveClerkConfig } from "./e2e/live-clerk-config";

// Fail before launching a browser/server; never convert missing resources into skips.
liveClerkConfig();
export default defineConfig({
  testDir: "./e2e",
  testMatch: "clerk.spec.ts",
  globalSetup: "./e2e/clerk.setup.ts",
  workers: 1,
  retries: 0,
  timeout: 150000,
  reporter: "list",
  use: {
    baseURL: "http://127.0.0.1:4173",
    browserName: "chromium",
    trace: "off",
    screenshot: "off",
    video: "off",
  },
  webServer: {
    command:
      "node node_modules/serve/build/main.js out -l tcp://127.0.0.1:4173",
    url: "http://127.0.0.1:4173",
    reuseExistingServer: false,
  },
});
