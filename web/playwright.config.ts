import { defineConfig } from "@playwright/test";

export default defineConfig({
  testDir: "./e2e",
  testMatch: "foundation.spec.ts",
  fullyParallel: false,
  workers: 1,
  retries: 0,
  reporter: "list",
  use: {
    browserName: "chromium",
    trace: "off",
    screenshot: "off",
    video: "off",
  },
  projects: [
    {
      name: "static-export",
      grep: /static export/,
      use: { baseURL: "http://127.0.0.1:4173" },
    },
    {
      name: "mock-desktop",
      grep: /mock fixture/,
      use: {
        baseURL: "http://127.0.0.1:4178",
        viewport: { width: 1280, height: 900 },
      },
    },
    {
      name: "mock-mobile",
      grep: /mock fixture/,
      use: {
        baseURL: "http://127.0.0.1:4178",
        viewport: { width: 390, height: 844 },
        isMobile: true,
        hasTouch: true,
      },
    },
  ],
  webServer: [
    {
      command:
        "node node_modules/serve/build/main.js out -l tcp://127.0.0.1:4173",
      url: "http://127.0.0.1:4173",
      reuseExistingServer: false,
    },
    {
      command:
        "node node_modules/vite/bin/vite.js --config tests/browser/vite.config.ts",
      url: "http://127.0.0.1:4178/tests/browser/index.html",
      reuseExistingServer: false,
    },
  ],
});
