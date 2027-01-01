import { expect, test, type Page } from "@playwright/test";
import { readdirSync, readFileSync } from "node:fs";
import { join } from "node:path";
import type {
  ApiKeySummary,
  CreatedApiKeyResponse,
  OrganisationResponse,
} from "../lib/generated/api";

test.describe("static export (no live authentication claim)", () => {
  test.beforeEach(async ({ page }) => {
    // Keep offline checks offline. Do not replace Clerk with an authenticated mock.
    await page.route("**/*", (route) =>
      new URL(route.request().url()).origin === "http://127.0.0.1:4173"
        ? route.continue()
        : route.abort(),
    );
  });
  for (const [path, heading] of [
    ["/", "Alizep"],
    ["/dashboard/", "Dashboard"],
    ["/accounts/", "Accounts"],
    ["/rates/", "Exchange rates"],
    ["/transactions/", "Transactions"],
    ["/reports/", "Daily movements"],
    ["/onboarding/", "Organisation accounting settings"],
    ["/settings/", "Settings"],
  ]) {
    test(`serves and reloads ${path}`, async ({ page, request }) => {
      expect((await request.get(path)).status()).toBe(200);
      const response = await page.goto(`${path}?return_to=%2Fsettings%2F`);
      expect(response?.status()).toBe(200);
      await expect(
        page.getByRole("heading", { name: heading, exact: true }),
      ).toBeVisible();
      await expect(
        page.getByRole("navigation", { name: "Main navigation" }),
      ).toBeVisible();
      expect((await page.reload())?.status()).toBe(200);
      await expect(
        page.getByRole("heading", { name: heading, exact: true }),
      ).toBeVisible();
      await expect(page.getByLabel("New API key")).toHaveCount(0);
      expect(await page.getByText("(mock)", { exact: false }).count()).toBe(0);
    });
  }
  test("does not mask unknown paths with an SPA fallback", async ({
    request,
  }) => {
    expect((await request.get("/not-a-foundation-route/")).status()).toBe(404);
    expect((await request.get("/tests/browser/index.html")).status()).toBe(404);
  });
  test("exported assets contain no test-only auth fixture", () => {
    const files = readdirSync("out", {
      withFileTypes: true,
      recursive: true,
    }).filter((file) => file.isFile() && /\.(js|html)$/.test(file.name));
    expect(files.length).toBeGreaterThan(0);
    for (const file of files) {
      const source = readFileSync(join(file.parentPath, file.name), "utf8");
      for (const marker of [
        "browser-test-token",
        "not-a-credential-browser-display-only",
        "Switch organisation (mock)",
        "org_browser",
      ])
        expect(
          source.includes(marker),
          `test-only marker in exported ${file.name}`,
        ).toBe(false);
    }
  });
});

const organisation: OrganisationResponse = {
  id: "11111111-1111-4111-8111-111111111111",
  clerkOrganisationId: "org_browser",
  baseCurrency: "XAF",
  timeZone: "Africa/Douala",
};
const key: ApiKeySummary = {
  id: "33333333-3333-4333-8333-333333333333",
  name: "Order sender",
  scopes: ["financial:read"],
  createdAt: "2026-10-07T10:00:00Z",
  revokedAt: null,
};
const created: CreatedApiKeyResponse = {
  key,
  token: "not-a-credential-browser-display-only",
};
async function fixture(
  page: Page,
  options: {
    listError?: boolean;
    createError?: boolean;
    revokeError?: boolean;
  } = {},
) {
  let keys: ApiKeySummary[] = [];
  let other = false;
  const calls: string[] = [];
  await page.route("https://api.alizep.test/**", async (route) => {
    const request = route.request();
    calls.push(request.method());
    if (request.url().endsWith("/current")) {
      await route.fulfill({
        json: other
          ? {
              ...organisation,
              id: "22222222-2222-4222-8222-222222222222",
              clerkOrganisationId: "org_other",
            }
          : organisation,
      });
    } else if (request.method() === "POST") {
      if (options.createError) {
        options.createError = false;
        await route.fulfill({
          status: 400,
          json: {
            title: "Validation failed",
            errors: { name: ["Choose another name."] },
          },
        });
      } else {
        keys = [key];
        await route.fulfill({ status: 201, json: created });
      }
    } else if (request.method() === "DELETE") {
      if (options.revokeError) {
        options.revokeError = false;
        await route.fulfill({ status: 503, json: { title: "Unavailable" } });
      } else {
        keys = [{ ...key, revokedAt: "2026-10-07T11:00:00Z" }];
        await route.fulfill({ status: 204 });
      }
    } else if (options.listError) {
      options.listError = false;
      await route.fulfill({ status: 503, json: { title: "Unavailable" } });
    } else await route.fulfill({ json: keys });
  });
  return {
    calls,
    switch: () => {
      other = true;
      keys = [];
    },
  };
}
async function openSettings(page: Page, scenario = "") {
  await page.goto(
    `/tests/browser/index.html?page=settings&scenario=${scenario}`,
  );
  await expect(
    page.getByRole("heading", { name: "Settings", exact: true }),
  ).toBeVisible();
}
async function createKey(page: Page) {
  await expect(
    page.getByRole("heading", { name: "Create integration key" }),
  ).toBeVisible();
  await page.getByLabel("Key name").fill("Order sender");
  await page.getByLabel("Read financial data").check();
  await page.getByRole("button", { name: "Create API key" }).click();
}
async function noOverflow(page: Page) {
  expect(
    await page.evaluate(
      () => document.documentElement.scrollWidth <= window.innerWidth,
    ),
  ).toBe(true);
}

test.describe("mock fixture (real UI/adapter, mocked Clerk and HTTP)", () => {
  const journalAt = (id: string, revision: number) =>
    `https://api.alizep.test/**/journals/${id}?revision=${revision}`;

  test("only admins can open and page organisation audit history", async ({
    page,
  }) => {
    await fixture(page);
    const cursors: (string | null)[] = [];
    await page.route("https://api.alizep.test/**/audit-events**", (route) => {
      const after = new URL(route.request().url()).searchParams.get("after");
      cursors.push(after);
      return route.fulfill({
        json: {
          items: [
            {
              id: after ? "older" : "newest",
              recordedAt: "2026-10-01T11:00:00Z",
              actorId: after ? "clerk:user_a" : "api-key:integration",
              action: after ? "key.created" : "journalGroup.created",
              targetId: "item",
            },
            ...(after
              ? []
              : [
                  "ratePreview.requested",
                  "journalGroup.queued",
                  "journal.queued",
                ].map((action, index) => ({
                  id: `event-${index}`,
                  recordedAt: "2026-10-01T10:00:00Z",
                  actorId: "clerk:user_a",
                  action,
                  targetId: `job-${index}`,
                }))),
          ],
          next: after ? null : "newest",
        },
      });
    });
    await openSettings(page, "member");
    await expect(
      page.getByText("Organisation accounting settings"),
    ).toBeVisible();
    const open = page.getByRole("button", { name: "Show audit history" });
    await expect(open).toHaveCount(0);
    await openSettings(page, "admin");
    await expect(open).toBeVisible();
    expect(cursors).toEqual([]);
    await open.click();
    await expect(page.getByText("Transaction group posted")).toBeVisible();
    await expect(page.getByText("Rate preview ID: job-0")).toBeVisible();
    await expect(page.getByText("Correction job ID: job-1")).toBeVisible();
    await expect(page.getByText("Correction job ID: job-2")).toBeVisible();
    await expect(
      page.getByText("Historical transaction group queued"),
    ).toBeVisible();
    await expect(
      page.getByText("Historical journal append queued"),
    ).toBeVisible();
    const older = page.getByRole("button", { name: "Load older events" });
    await older.click();
    await expect(page.getByText("Integration key created")).toBeVisible();
    await expect(older).toHaveCount(0);
    expect(cursors).toEqual([null, "newest"]);
    await noOverflow(page);
  });
  test("expense refunds and selected fee recoveries retain the original journal", async ({
    page,
  }) => {
    await fixture(page);
    const group = { id: "order", reference: "Purchase", journals: ["expense"] };
    const posted: unknown[] = [];
    const attempts: string[] = [];
    await page.route(
      "https://api.alizep.test/**/correction-jobs/refund-job",
      (route) =>
        route.fulfill({
          json: {
            id: "refund-job",
            state: "queued",
            evaluated: 0,
            sourceRevision: 3,
          },
        }),
    );
    await page.route("https://api.alizep.test/**/groups**", (route) => {
      const req = route.request();
      if (req.method() === "GET")
        return route.fulfill({
          json: req.url().endsWith("/groups/order?revision=3")
            ? group
            : { items: [group], next: null, revision: 3 },
        });
      const body = req.postDataJSON();
      if (body.kind === "providerRefund") {
        attempts.push(req.headers()["idempotency-key"]);
        expect(body.effectiveAt).toBe("2026-10-02T12:00:00Z");
        const replay = new URL(req.url()).searchParams.get("replay");
        if (attempts.length === 1) {
          expect(replay).toBeNull();
          return route.fulfill({
            status: 409,
            json: { title: "Replay required", code: "replay_required" },
          });
        }
        if (req.url().endsWith("/correction-jobs/groups/order/journals")) {
          if (attempts.length === 4)
            return route.fulfill({
              status: 202,
              json: {
                id: "  ",
                sourceRevision: 3,
                groupId: "order",
                journals: ["refund"],
              },
            });
          posted.push(body);
          return route.fulfill({
            status: 202,
            json: {
              id: "refund-job",
              sourceRevision: 3,
              groupId: "order",
              journals: ["refund"],
            },
          });
        }
        expect(replay).toBe("true");
        if (attempts.length === 2) return route.abort();
        return route.fulfill({
          status: 409,
          json: { code: "replay_requires_background", title: "Too large" },
        });
      }
      posted.push(body);
      return route.fulfill({
        status: 201,
        json: {
          id: "order",
          revision: 3 + posted.length,
          journals: [`returned-${posted.length}`],
        },
      });
    });
    await page.route(journalAt("expense", 3), (route) =>
      route.fulfill({
        json: {
          id: "expense",
          groupId: "order",
          effectiveAt: "2026-10-01T00:00:00Z",
          kind: "expense",
          version: 3,
          revision: 3,
          facts: {
            amount: "30.00",
            walletId: "cash",
            categoryId: "cost",
            fees: [
              { categoryId: "one", amount: "1.00" },
              { categoryId: "two", amount: "2.00" },
            ],
          },
          entries: [
            {
              accountId: "cash",
              native: "-30.00",
              book: "-30.00",
              currency: "XAF",
              ordinal: 1,
            },
          ],
        },
      }),
    );
    await page.route("https://api.alizep.test/**/accounts/cash", (route) =>
      route.fulfill({
        json: {
          id: "cash",
          name: "Cash",
          currency: "XAF",
          code: "BANK",
          kind: "wallet",
          archived: false,
        },
      }),
    );
    const dialog = page.getByRole("dialog");
    await page.goto(
      "/tests/browser/index.html?page=transactions&scenario=member",
    );
    await page.getByRole("button", { name: "Purchase" }).click();
    await expect(dialog.getByText("cash", { exact: true })).toBeVisible();
    await expect(
      dialog.getByRole("button", { name: /Refund|Recover fee|Void journal/ }),
    ).toHaveCount(0);
    await page.goto("/tests/browser/index.html?page=transactions");
    for (const [choice, label, amount] of [
      [/^Refund$/, "refund", "5.00"],
      [/Recover fee 2/, "fee recovery", "1.50"],
    ] as const) {
      await page.getByRole("button", { name: "Purchase" }).click();
      await dialog.getByRole("button", { name: choice }).click();
      await dialog.getByLabel("Refund amount", { exact: false }).fill(amount);
      if (label === "refund")
        await dialog.getByLabel("Refund time (UTC)").fill("2026-10-02T12:00");
      await dialog.getByRole("button", { name: `Review ${label}` }).click();
      await dialog.getByRole("button", { name: `Confirm ${label}` }).click();
      if (label === "refund") {
        await expect(
          dialog.getByText(/recalculate later balances/),
        ).toBeVisible();
        expect(attempts).toHaveLength(1);
        await dialog
          .getByRole("button", { name: "Post and recalculate" })
          .click();
        await dialog
          .getByRole("button", { name: "Retry", exact: true })
          .click();
        expect(attempts[0]).not.toBe(attempts[1]);
        expect(attempts[1]).toBeTruthy();
        expect(attempts[1]).toBe(attempts[2]);
        await dialog.getByRole("button", { name: "Queue refund" }).click();
        await dialog
          .getByRole("button", { name: "Retry", exact: true })
          .click();
        await expect(page.getByText(/Correction job refund-job/)).toBeVisible();
        expect(attempts[3]).not.toBe(attempts[2]);
        expect(attempts[4]).toBe(attempts[3]);
      }
      await expect(dialog).toHaveCount(0);
    }
    expect(posted[0]).toMatchObject({
      kind: "providerRefund",
      walletId: "cash",
      refundOf: "expense",
      amount: "5.00",
    });
    expect(posted[0]).not.toHaveProperty("feeIndex");
    expect(posted[1]).toMatchObject({
      kind: "feeRecovery",
      walletId: "cash",
      refundOf: "expense",
      feeIndex: 1,
      amount: "1.50",
    });
  });
  test("journal actions link refunds to their source and void the selected version only after review", async ({
    page,
  }) => {
    await fixture(page);
    const group = { id: "order", reference: "Invoice A", journals: ["sale"] };
    const other = {
      id: "other",
      reference: "Invoice B",
      journals: ["other-sale"],
    };
    const requests: string[] = [];
    await page.route("https://api.alizep.test/**/groups**", async (route) => {
      const req = route.request();
      if (req.method() === "GET")
        return route.fulfill({
          json: req.url().endsWith("/groups/order?revision=9")
            ? group
            : req.url().endsWith("/groups/other?revision=9")
              ? other
              : { items: [group, other], next: null, revision: 9 },
        });
      expect(req.url()).toContain("/groups/order/journals");
      expect(req.postDataJSON()).toMatchObject({
        kind: "customerRefund",
        refundOf: "sale",
        walletId: "cash",
        amount: "4.25",
      });
      requests.push(req.headers()["idempotency-key"]);
      if (requests.length === 1) return route.abort();
      if (requests.length === 2)
        return route.fulfill({
          status: 201,
          json: { id: "order", revision: 10, journals: [""] },
        });
      return route.fulfill({
        status: 201,
        json: { id: "order", revision: 10, journals: ["refund"] },
      });
    });
    await page.route(journalAt("*sale", 9), (route) =>
      route.fulfill({
        json: {
          id: route.request().url().endsWith("/sale?revision=9")
            ? "sale"
            : "other-sale",
          groupId: route.request().url().endsWith("/sale?revision=9")
            ? "order"
            : "other",
          effectiveAt: "2026-10-01T00:00:00Z",
          kind: "collection",
          version: 3,
          revision: 9,
          facts: {
            amount: "8.50",
            walletId: "cash",
            categoryId: "sales",
            fees: [],
          },
          entries: [
            {
              accountId: "cash",
              native: "8.50",
              book: "8.50",
              currency: "XAF",
              ordinal: 1,
            },
          ],
        },
      }),
    );
    await page.route("https://api.alizep.test/**/accounts/cash", (route) =>
      route.fulfill({
        json: {
          id: "cash",
          name: "Cash",
          currency: "XAF",
          code: "BANK",
          kind: "wallet",
          archived: false,
        },
      }),
    );
    await page.route("https://api.alizep.test/**/corrections", (route) => {
      const req = route.request();
      const linked = req.postDataJSON().changes[0].journalId === "sale";
      expect(req.postDataJSON()).toEqual({
        reason: "Duplicate charge",
        changes: [
          {
            journalId: linked ? "sale" : "other-sale",
            expectedVersion: 3,
            void: true,
          },
        ],
      });
      requests.push(req.headers()["idempotency-key"]);
      if (linked)
        return route.fulfill({
          status: 409,
          json: {
            code: "linked_refunds",
            title: "Correct linked refunds together",
          },
        });
      return route.fulfill({
        json: { revision: 11, journals: ["other-sale"] },
      });
    });
    const dialog = page.getByRole("dialog");
    for (const scenario of ["member", "admin"]) {
      await page.goto(
        `/tests/browser/index.html?page=transactions&scenario=${scenario}`,
      );
      await page.getByRole("button", { name: "Invoice A" }).click();
      await expect(dialog.getByText("cash", { exact: true })).toBeVisible();
      if (scenario === "member")
        await expect(
          dialog.getByRole("button", { name: /Refund|Void journal/ }),
        ).toHaveCount(0);
    }
    await dialog
      .getByRole("button", { name: "Refund", exact: true })
      .click({ timeout: 5000 });
    await dialog.getByLabel("Refund amount", { exact: false }).fill("4.25");
    await dialog.getByRole("button", { name: "Review refund" }).click();
    expect(requests).toHaveLength(0);
    await dialog.getByRole("button", { name: "Confirm refund" }).click();
    await dialog.getByRole("button", { name: "Close for now" }).click();
    await page.getByRole("button", { name: "Invoice B" }).click();
    await expect(dialog.getByText("cash", { exact: true })).toBeVisible();
    await expect(
      dialog.getByRole("button", { name: /Refund|Void journal/ }),
    ).toHaveCount(0);
    await dialog.getByRole("button", { name: "Close" }).click();
    await page.getByRole("button", { name: "Resume" }).click();
    await dialog.getByRole("button", { name: "Retry" }).click();
    await expect(dialog.getByRole("alert")).toContainText(
      "Posting could not be confirmed",
    );
    await dialog.getByRole("button", { name: "Retry" }).click();
    await expect(dialog).toHaveCount(0);
    expect(new Set(requests).size).toBe(1);
    for (const invoice of ["Invoice A", "Invoice B"]) {
      await page.getByRole("button", { name: invoice }).click();
      await dialog.getByRole("button", { name: "Void journal" }).click();
      await expect(
        dialog.getByLabel("Reason", { exact: false }),
      ).toHaveAttribute("maxlength", "512");
      await dialog
        .getByLabel("Reason", { exact: false })
        .fill("Duplicate charge");
      await dialog.getByRole("button", { name: "Review void" }).click();
      expect(requests).toHaveLength(invoice === "Invoice A" ? 3 : 4);
      await dialog.getByRole("button", { name: "Confirm void" }).click();
      if (invoice === "Invoice A") {
        await expect(
          dialog.getByText("Correct linked refunds together"),
        ).toBeVisible();
        await dialog.getByRole("button", { name: "Cancel" }).click();
      }
      await expect(dialog).toHaveCount(0);
    }
    expect(new Set(requests).size).toBe(3);
  });
  test("monthly dispatch retries one command and tracks its revision after ledger changes", async ({
    page,
  }) => {
    await fixture(page);
    const keys: string[] = [];
    const month = "2026-02";
    let resumed = false;
    const resumeKeys: string[] = [];
    await page.route(
      "https://api.alizep.test/**/reports/daily-movements**",
      (route) => route.fulfill({ status: 404, json: { title: "Not found" } }),
    );
    await page.route("https://api.alizep.test/**/reports/jobs?*", (route) =>
      route.fulfill({
        json: {
          enabled: true,
          ledgerRevision: 7,
          job:
            keys.length >= 3
              ? {
                  id: "queued-day",
                  date: "2026-02-14",
                  sourceRevision: 7,
                  state: "queued",
                  completedChunks: 0,
                }
              : null,
        },
      }),
    );
    await page.route(
      "https://api.alizep.test/**/reports/jobs/older-job/resume",
      (route) => {
        resumeKeys.push(route.request().headers()["idempotency-key"]);
        if (resumeKeys.length === 1) return route.abort();
        resumed = true;
        if (resumeKeys.length === 2) return route.abort();
        return route.fulfill({
          status: 202,
          json: { id: "older-job", date: "2026-02-13", sourceRevision: 7 },
        });
      },
    );
    await page.route(
      "https://api.alizep.test/**/reports/monthly-operating**",
      (route) => route.fulfill({ status: 404, json: { title: "Not found" } }),
    );
    await page.route(
      "https://api.alizep.test/**/reports/jobs/month**",
      (route) => {
        const req = route.request();
        if (req.method() === "POST") {
          expect(req.postDataJSON()).toEqual({ month });
          keys.push(req.headers()["idempotency-key"]);
          if (keys.length === 1) return route.abort();
          if (keys.length === 2)
            return route.fulfill({
              status: 401,
              json: { title: "Sign in again" },
            });
          return route.fulfill({
            status: 202,
            json: { month, sourceRevision: 7, created: 26 },
          });
        }
        const pinned = new URL(req.url()).searchParams.get("revision") === "7";
        return route.fulfill({
          json: {
            enabled: true,
            days: 28,
            sourceRevision: 7,
            ledgerRevision: pinned ? 8 : 7,
            published: 2,
            pending: pinned ? (resumed ? 26 : 25) : 0,
            failed:
              pinned && !resumed
                ? [{ id: "older-job", date: "2026-02-13", sourceRevision: 7 }]
                : [],
          },
        });
      },
    );
    await page.goto("/tests/browser/index.html?page=reports&scenario=admin");
    await page.getByLabel("Report date").fill("2026-02-14");
    await page.getByRole("button", { name: "View day" }).click();
    const dailyAction = page.getByRole("button", {
      name: "Queue report",
      exact: true,
    });
    await expect(dailyAction).toBeVisible();
    await page.getByLabel("Report month").fill(month);
    await page.getByRole("button", { name: "View month" }).click();
    await page.getByRole("button", { name: "Queue missing days" }).click();
    await page.getByRole("button", { name: "Retry month request" }).click();
    await page.getByRole("button", { name: "Retry month request" }).click();
    await expect(
      page.getByText(/2 of 28 days published.*25 pending.*Revision 7/),
    ).toBeVisible();
    await expect(page.getByText(/Failed days: 2026-02-13/)).toBeVisible();
    await page.getByLabel("Report month").fill("2026-01");
    await page.getByRole("button", { name: "View month" }).click();
    await expect(
      page.getByText(/No complete report for 2026-01/),
    ).toBeVisible();
    await page.getByLabel("Report month").fill(month);
    await page.getByRole("button", { name: "View month" }).click();
    await expect(page.getByText(/Failed days: 2026-02-13/)).toBeVisible();
    await expect(page.getByText(/Report queued/)).toBeVisible();
    await expect(dailyAction).toHaveCount(0);
    const resume = page.getByRole("button", { name: "Resume 2026-02-13" });
    await resume.click();
    await expect(
      page.getByText(/Could not confirm the resume request/),
    ).toBeVisible();
    await resume.click();
    await expect(page.getByText(/26 pending/)).toBeVisible();
    resumed = false;
    await page.getByRole("button", { name: "View month" }).click();
    await resume.click();
    await expect(page.getByText(/26 pending/)).toBeVisible();
    expect(resumeKeys).toHaveLength(3);
    expect(resumeKeys[0]).toBeTruthy();
    expect(resumeKeys[1]).toBe(resumeKeys[0]);
    expect(resumeKeys[2]).not.toBe(resumeKeys[0]);
    expect(keys).toHaveLength(3);
    expect(keys[0]).toBeTruthy();
    expect(new Set(keys).size).toBe(1);
  });
  test("monthly progress pins observed jobs and refreshes completed status explicitly", async ({
    page,
  }) => {
    await fixture(page);
    let advanced = false;
    await page.route(
      "https://api.alizep.test/**/reports/monthly-operating**",
      (route) => route.fulfill({ status: 404, json: { title: "Not found" } }),
    );
    await page.route(
      "https://api.alizep.test/**/reports/jobs/month**",
      (route) => {
        const pinned =
          new URL(route.request().url()).searchParams.get("revision") === "7";
        return route.fulfill({
          json: {
            enabled: true,
            days: 28,
            sourceRevision: pinned || !advanced ? 7 : 8,
            ledgerRevision: advanced ? 8 : 7,
            pending: pinned ? 0 : 1,
            published: pinned ? 28 : 27,
            failed: [],
          },
        });
      },
    );
    for (const scenario of ["member", "admin"]) {
      advanced = false;
      await page.goto(
        `/tests/browser/index.html?page=reports&scenario=${scenario}`,
      );
      await page.getByLabel("Report month").fill("2026-02");
      const view = page.getByRole("button", { name: "View month" });
      await view.click();
      await expect(
        page.getByText(/28 of 28 days published.*Revision 7/),
      ).toBeVisible();
      advanced = true;
      await view.click();
      await expect(page.getByText(/Revision 7.*Ledger 8/)).toBeVisible();
      await expect(
        page.getByRole("button", { name: "Queue latest revision" }),
      ).toHaveCount(scenario === "admin" ? 1 : 0);
    }
  });
  test("dashboard charts a pinned month without offering job controls", async ({
    page,
  }) => {
    await fixture(page);
    await page.route(
      "https://api.alizep.test/**/reports/wallet-overview",
      (route) =>
        route.fulfill({
          json: { currencies: [], revision: 6, baseCurrency: "XAF" },
        }),
    );
    const operating = {
      income: "10.00",
      expenses: "12.00",
      profit: "-2.00",
      realisedFx: "0.00",
    };
    await page.route(
      "https://api.alizep.test/**/reports/all-time-operating?revision=6",
      (route) =>
        route.fulfill({
          json: {
            revision: 6,
            baseCurrency: "XAF",
            operating: { ...operating, income: "80.00", profit: "68.00" },
          },
        }),
    );
    await page.route(
      "https://api.alizep.test/**/reports/monthly-operating**",
      (route) =>
        route.fulfill({
          json: {
            month: "2026-02",
            baseCurrency: "XAF",
            timeZone: "Africa/Douala",
            sourceRevision: 4,
            ledgerRevision: 6,
            publicationRecordedAt: "2026-03-01T00:00:00Z",
            operating,
            days: [
              { date: "2026-02-01", publicationId: "one", operating },
              {
                date: "2026-02-02",
                publicationId: "two",
                operating: {
                  income: "0.00",
                  expenses: "0.00",
                  profit: "0.00",
                  realisedFx: "0.00",
                },
              },
            ],
          },
        }),
    );
    await page.goto("/tests/browser/index.html?page=dashboard&scenario=admin");
    await expect(
      page.getByRole("region", { name: "All-time results" }),
    ).toContainText("68.00 XAF");
    await page.getByLabel("Report month").fill("2026-02");
    await page.getByRole("button", { name: "View month" }).click();
    await expect(
      page.getByRole("img", { name: /Operating profit by day.*2026-02/ }),
    ).toBeVisible();
    await expect(
      page.getByRole("cell", { name: "-2.00", exact: true }),
    ).toBeVisible();
    await page.getByRole("button", { name: "Income", exact: true }).click();
    await expect(
      page.getByRole("img", { name: /Income by day.*XAF/ }),
    ).toBeVisible();
    await page.getByRole("button", { name: "Expenses", exact: true }).click();
    await expect(
      page.getByRole("img", { name: /Expenses by day.*XAF/ }),
    ).toBeVisible();
    await expect(page.getByRole("button", { name: /Queue/ })).toHaveCount(0);
    await noOverflow(page);
  });
  test("monthly reporting distinguishes incomplete coverage from a complete older revision", async ({
    page,
  }) => {
    await fixture(page);
    const operating = {
      income: "7210.00",
      expenses: "7142.00",
      profit: "68.00",
      realisedFx: "-2.00",
    };
    await page.route(
      "https://api.alizep.test/**/reports/jobs/month**",
      (route) =>
        route.fulfill({
          json: {
            enabled: true,
            days: 28,
            sourceRevision: 5,
            ledgerRevision: 5,
            published: 0,
            pending: 0,
            failed: [],
          },
        }),
    );
    await page.route(
      "https://api.alizep.test/**/reports/monthly-operating**",
      (route) => {
        const month = new URL(route.request().url()).searchParams.get("month");
        if (month !== "2026-02")
          return route.fulfill({ status: 404, json: { title: "Not found" } });
        return route.fulfill({
          json: {
            month,
            baseCurrency: "XAF",
            timeZone: "Africa/Douala",
            sourceRevision: 4,
            ledgerRevision: 5,
            publicationRecordedAt: "2026-03-01T05:00:00Z",
            operating,
            days: [{ date: "2026-02-28", publicationId: "last", operating }],
          },
        });
      },
    );
    await page.goto("/tests/browser/index.html?page=reports&scenario=member");
    const month = page.getByLabel("Report month");
    await month.fill("2026-01");
    await page.getByRole("button", { name: "View month" }).click();
    await expect(
      page.getByText(/No complete report for 2026-01/),
    ).toBeVisible();
    await month.fill("2026-02");
    await page.getByRole("button", { name: "View month" }).click();
    await expect(
      page.getByText(/Report revision 4.*Ledger revision 5/),
    ).toBeVisible();
    await expect(page.getByText("68.00 XAF", { exact: true })).toBeVisible();
    await expect(page.getByText("2026-02-28")).toBeVisible();
    await expect(
      page.getByRole("button", { name: "Queue missing days" }),
    ).toHaveCount(0);
    await noOverflow(page);
  });
  test("daily reports switch to synchronous publication when dispatch is disabled", async ({
    page,
  }) => {
    await fixture(page);
    let queuedKey: string | undefined;
    let published = false;
    const receipt = { id: "report", date: "2026-10-01", sourceRevision: 2 };
    await page.route("https://api.alizep.test/**/reports/jobs**", (route) => {
      if (route.request().method() === "POST") {
        queuedKey = route.request().headers()["idempotency-key"];
        return route.fulfill({
          status: 503,
          json: { code: "jobs_unavailable", title: "Jobs disabled" },
        });
      }
      return route.fulfill({
        json: { enabled: !queuedKey, ledgerRevision: 2, job: null },
      });
    });
    await page.route(
      "https://api.alizep.test/**/reports/daily-movements**",
      (route) => {
        if (route.request().method() === "POST") {
          expect(queuedKey).toBeTruthy();
          expect(route.request().headers()["idempotency-key"]).not.toBe(
            queuedKey,
          );
          published = true;
          return route.fulfill({ status: 201, json: receipt });
        }
        return published
          ? route.fulfill({
              json: { ...receipt, ledgerRevision: 2, items: [], next: null },
            })
          : route.fulfill({ status: 404, json: { title: "Not found" } });
      },
    );
    await page.goto("/tests/browser/index.html?page=reports&scenario=admin");
    await page.getByLabel("Report date").fill(receipt.date);
    await page.getByRole("button", { name: "View day" }).click();
    await page.getByRole("button", { name: "Queue report" }).click();
    const publish = page.getByRole("button", { name: "Publish day" });
    await expect(publish).toBeVisible();
    expect(published).toBe(false);
    await publish.click();
    await expect(page.getByText("No movements on this day.")).toBeVisible();
  });
  for (const outcome of ["replayed", "conflict"]) {
    test(`daily reports retry an uncertain start before resuming the discovered job (${outcome})`, async ({
      page,
    }) => {
      await fixture(page);
      const date = "2026-10-01";
      const receipt = { id: "job", date, sourceRevision: 2 };
      const keys: string[] = [];
      await page.route(
        "https://api.alizep.test/**/reports/daily-movements**",
        (route) => route.fulfill({ status: 404, json: { title: "Not found" } }),
      );
      await page.route("https://api.alizep.test/**/reports/jobs**", (route) => {
        const req = route.request();
        if (req.method() === "POST") {
          keys.push(req.headers()["idempotency-key"]);
          if (keys.length === 1)
            return route.fulfill({ status: 504, json: { title: "Timed out" } });
          if (keys.length === 2) {
            expect(req.url()).toMatch(/\/jobs$/);
            expect(req.postDataJSON()).toEqual({ date });
            if (outcome === "conflict")
              return route.fulfill({
                status: 409,
                json: { code: "report_job_exists", title: "Already queued" },
              });
          } else expect(req.url()).toMatch(/\/jobs\/job\/resume$/);
          return route.fulfill({ status: 202, json: receipt });
        }
        return route.fulfill({
          json: {
            enabled: true,
            ledgerRevision: 2,
            job: keys.length
              ? {
                  ...receipt,
                  state: keys.length === 3 ? "queued" : "failed",
                  completedChunks: 0,
                }
              : null,
          },
        });
      });
      await page.goto("/tests/browser/index.html?page=reports&scenario=admin");
      await page.getByLabel("Report date").fill(date);
      await page.getByRole("button", { name: "View day" }).click();
      await page.getByRole("button", { name: "Queue report" }).click();
      await page.getByRole("button", { name: "Refresh", exact: true }).click();
      await expect(page.getByText(/Report job failed/)).toBeVisible();
      await page.getByRole("button", { name: "Retry queue request" }).click();
      await page.getByRole("button", { name: "Resume report" }).click();
      await expect(page.getByText(/Report queued/)).toBeVisible();
      expect(keys[0]).toBeTruthy();
      expect(keys[1]).toBe(keys[0]);
      expect(keys[2]).not.toBe(keys[0]);
    });
  }
  test("daily reports recover a failed job and refresh the completed publication", async ({
    page,
  }) => {
    await fixture(page);
    let state = "failed";
    const date = "2026-10-01";
    const receipt = { id: "job", date, sourceRevision: 2 };
    await page.route("https://api.alizep.test/**/reports/jobs**", (route) => {
      const req = route.request();
      if (req.method() === "POST") {
        expect(req.url()).toMatch(/\/jobs\/job\/resume$/);
        expect(req.headers()["idempotency-key"]).toMatch(/^[a-f0-9-]{36}$/);
        state = "running";
        return route.fulfill({ status: 202, json: receipt });
      }
      expect(new URL(req.url()).searchParams.get("date")).toBe(date);
      return route.fulfill({
        json: {
          enabled: true,
          ledgerRevision: 2,
          job: {
            ...receipt,
            state,
            completedChunks: 3,
            publicationId: state === "completed" ? "report" : null,
          },
        },
      });
    });
    await page.route(
      "https://api.alizep.test/**/reports/daily-movements**",
      (route) =>
        state === "completed"
          ? route.fulfill({
              json: {
                ...receipt,
                id: "report",
                ledgerRevision: 2,
                items: [],
                next: null,
              },
            })
          : route.fulfill({ status: 404, json: { title: "Not found" } }),
    );
    for (const scenario of ["member", "admin"]) {
      await page.goto(
        `/tests/browser/index.html?page=reports&scenario=${scenario}`,
      );
      await page.getByLabel("Report date").fill(date);
      await page.getByRole("button", { name: "View day" }).click();
      await expect(page.getByText(/Report job failed/)).toBeVisible();
      const resume = page.getByRole("button", { name: "Resume report" });
      if (scenario === "member") await expect(resume).toHaveCount(0);
      else await resume.click();
    }
    await expect(page.getByText(/Preparing report.*3 batches/)).toBeVisible();
    state = "completed";
    await expect(page.getByText("No movements on this day.")).toBeVisible({
      timeout: 10000,
    });
  });
  test("a stale resume rejection overrides an exhausted status until recovery catches up", async ({
    page,
  }) => {
    await fixture(page);
    const id = "11111111-1111-4111-8111-111111111113";
    await page.route("https://api.alizep.test/**/groups**", (route) =>
      route.fulfill({ json: { items: [], revision: 8, next: null } }),
    );
    const url = `https://api.alizep.test/**/correction-jobs/${id}`;
    await page.route(url, (route) =>
      route.fulfill({
        json: {
          id,
          sourceRevision: 7,
          state: "failed",
          failure: "delivery_exhausted",
        },
      }),
    );
    await page.route(`${url}/resume`, (route) =>
      route.fulfill({
        status: 409,
        json: { code: "stale_revision", title: "Revision changed" },
      }),
    );
    await page.goto(
      "/tests/browser/index.html?page=transactions&scenario=admin",
    );
    await page.getByText("Find a background correction").click();
    await page.getByLabel("Correction job ID", { exact: false }).fill(id);
    await page.getByRole("button", { name: "Check status" }).click();
    const resume = page.getByRole("button", { name: "Resume correction" });
    await resume.click();
    await expect(page.getByText(/The ledger changed/)).toBeVisible();
    await expect(resume).toHaveCount(0);
    await expect(page.getByText(/Resume not confirmed/)).toHaveCount(0);
  });
  test("a member can reopen a stale correction without a resume action", async ({
    page,
  }) => {
    await fixture(page);
    const id = "11111111-1111-4111-8111-111111111112";
    await page.route("https://api.alizep.test/**/groups**", (route) =>
      route.fulfill({ json: { items: [], revision: 8, next: null } }),
    );
    await page.route(
      `https://api.alizep.test/**/correction-jobs/${id}`,
      (route) =>
        route.fulfill({
          json: {
            id,
            sourceRevision: 7,
            state: "failed",
            failure: "stale_revision",
            publishedRevision: null,
          },
        }),
    );
    await page.goto(
      "/tests/browser/index.html?page=transactions&scenario=member",
    );
    await page.getByText("Find a background correction").click();
    await page.getByLabel("Correction job ID", { exact: false }).fill(id);
    await page.getByRole("button", { name: "Check status" }).click();
    await expect(
      page.getByText(/The ledger changed. Review the latest journals/),
    ).toBeVisible();
    await expect(
      page.getByRole("button", { name: "Resume correction" }),
    ).toHaveCount(0);
    await noOverflow(page);
  });
  for (const background of [
    false,
    true,
    "disabled",
    "stale_revision",
    "stale_version",
  ] as const) {
    test(`correct amount preserves the original journal facts and retries the reviewed replacement (background ${background})`, async ({
      page,
    }) => {
      await fixture(page);
      const group = { id: "order", reference: "Order 32", journals: ["sale"] };
      const facts = {
        amount: "7210.00",
        walletId: "cash",
        categoryId: "sales",
        rate: "0.6",
        statementReference: "bank-1",
        fees: [
          { categoryId: "fee", amount: "72.00", statementReference: "fee-1" },
        ],
      };
      const identity = {
        kind: "collection",
        effectiveAt: "2026-10-01T04:00:00.123456Z",
        source: "pos",
        externalId: "32",
      };
      await page.route("https://api.alizep.test/**/groups**", (route) =>
        route.fulfill({
          json: route.request().url().endsWith("/groups/order?revision=10")
            ? group
            : { items: [group], next: null, revision: 10 },
        }),
      );
      await page.route(journalAt("sale", 10), (route) =>
        route.fulfill({
          json: {
            ...identity,
            id: "sale",
            groupId: "order",
            version: 3,
            revision: 10,
            facts,
            entries: [],
          },
        }),
      );
      await page.route("https://api.alizep.test/**/accounts/cash", (route) =>
        route.fulfill({
          json: {
            id: "cash",
            code: "BANK",
            name: "Cash",
            currency: "NGN",
            archived: false,
          },
        }),
      );
      const keys: string[] = [];
      const job = {
        id: "11111111-1111-4111-8111-111111111119",
        sourceRevision: 10,
      };
      const resumeKeys: string[] = [];
      let phase = "running";
      await page.route(
        `https://api.alizep.test/**/correction-jobs/${job.id}`,
        (route) =>
          route.fulfill({
            json: {
              ...job,
              state: phase,
              evaluated: 128,
              completedChunks: 1,
              publishedRevision: phase === "completed" ? 11 : null,
              failure: phase === "failed" ? "delivery_exhausted" : null,
            },
          }),
      );
      await page.route(
        `https://api.alizep.test/**/correction-jobs/${job.id}/resume`,
        (route) => {
          expect(route.request().headers()["idempotency-key"]).toBeTruthy();
          resumeKeys.push(route.request().headers()["idempotency-key"]);
          if (resumeKeys.length === 1)
            return route.fulfill({
              status: 503,
              json: { code: "jobs_unavailable", title: "Jobs disabled" },
            });
          if (resumeKeys.length === 2) return route.abort();
          phase = "completed";
          return route.fulfill({ status: 202, json: job });
        },
      );
      await page.route(
        "https://api.alizep.test/**/{corrections,correction-jobs}",
        (route) => {
          const req = route.request();
          keys.push(req.headers()["idempotency-key"]);
          expect(req.postDataJSON()).toEqual({
            reason: "Invoice correction",
            changes: [
              {
                journalId: "sale",
                expectedVersion: 3,
                replacement: { ...identity, ...facts, amount: "7120.50" },
              },
            ],
          });
          if (background === true && keys.length === 1) return route.abort();
          if (background && keys.length === (background === true ? 2 : 1))
            return route.fulfill({
              status: 409,
              json: {
                code: "replay_requires_background",
                title: "Too many affected journals",
              },
            });
          if (background) expect(req.url()).toMatch(/\/correction-jobs$/);
          if (background === "disabled")
            return route.fulfill({
              status: 503,
              json: {
                code: "jobs_unavailable",
                title: "Correction jobs are not configured.",
              },
            });
          if (
            background === "stale_revision" ||
            background === "stale_version"
          ) {
            if (keys.length === 2) return route.abort();
            return route.fulfill({
              status: 409,
              json: {
                code: background,
                title: "Ledger changed during queueing.",
              },
            });
          }
          if (keys.length === (background ? 3 : 1)) return route.abort();
          if (background) return route.fulfill({ status: 202, json: job });
          return route.fulfill({ json: { revision: 11, journals: ["sale"] } });
        },
      );
      const dialog = page.getByRole("dialog");
      for (const scenario of ["member", "admin"]) {
        await page.goto(
          `/tests/browser/index.html?page=transactions&scenario=${scenario}`,
        );
        await page.getByRole("button", { name: group.reference }).click();
        await expect(dialog.getByText(/Collection ·/)).toBeVisible();
        const edit = dialog.getByRole("button", { name: "Correct amount" });
        if (scenario === "member") await expect(edit).toHaveCount(0);
        else await edit.click();
      }
      const amount = dialog.getByLabel("Corrected amount", { exact: false });
      await expect(amount).toHaveValue("7210.00");
      await amount.fill("7120.50");
      const review = dialog.getByRole("button", { name: "Review correction" });
      await expect(review).toBeDisabled();
      await dialog
        .getByLabel("Reason", { exact: false })
        .fill("Invoice correction");
      await review.click();
      await expect(
        dialog.getByText("7210.00 NGN to 7120.50 NGN"),
      ).toBeVisible();
      expect(keys).toHaveLength(0);
      await dialog.getByRole("button", { name: "Confirm correction" }).click();
      if (background) {
        if (background === true) {
          await dialog.getByRole("button", { name: "Retry" }).click();
        }
        await expect(dialog.getByText(/balances stay unchanged/)).toBeVisible();
        expect(keys).toHaveLength(background === true ? 2 : 1);
        expect(new Set(keys).size).toBe(1);
        await dialog.getByRole("button", { name: "Queue correction" }).click();
        if (background === "stale_revision" || background === "stale_version") {
          await dialog.getByRole("button", { name: "Retry" }).click();
          await expect(
            dialog.getByText("Ledger changed during queueing."),
          ).toBeVisible();
          expect(keys[1]).toBe(keys[2]);
          await dialog.getByRole("button", { name: "Cancel" }).click();
          await expect(dialog).toHaveCount(0);
          return;
        }
        if (background === "disabled") {
          await expect(
            dialog.getByText("Correction jobs are not configured."),
          ).toBeVisible();
          await dialog.getByRole("button", { name: "Cancel" }).click();
          await expect(
            page.getByRole("button", { name: "New transaction" }),
          ).toBeVisible();
          return;
        }
      }
      await dialog.getByRole("button", { name: "Retry" }).click();
      await expect(dialog).toHaveCount(0);
      if (background) {
        expect(keys[1]).not.toBe(keys[2]);
        keys.splice(0, 2);
        await expect(page.getByText(/128 journals processed/)).toBeVisible();
        await expect(page.getByText(/Posted Order 32/)).toHaveCount(0);
        phase = "failed";
        await page.getByRole("button", { name: "Refresh correction" }).click();
        await page.getByRole("button", { name: "Resume correction" }).click();
        await expect(
          page.getByText(/Enable correction workers before resuming/),
        ).toBeVisible();
        await expect(page.getByText(/Resume not confirmed/)).toHaveCount(0);
        await page.getByRole("button", { name: "Resume correction" }).click();
        await expect(page.getByText(/Resume not confirmed/)).toBeVisible();
        await page
          .getByRole("alert")
          .filter({ hasText: job.id })
          .getByRole("button", { name: "Close" })
          .click();
        await page.getByText("Find a background correction").click();
        await page
          .getByLabel("Correction job ID", { exact: false })
          .fill(job.id);
        await page.getByRole("button", { name: "Check status" }).click();
        await page.getByRole("button", { name: "Resume correction" }).click();
        await expect(
          page.getByText(/Correction published at revision 11/),
        ).toBeVisible();
        expect(resumeKeys).toHaveLength(3);
        expect(resumeKeys[1]).toBe(resumeKeys[2]);
      }
      expect(keys).toHaveLength(2);
      expect(keys[0]).toBeTruthy();
      expect(keys[1]).toBe(keys[0]);
      await noOverflow(page);
    });
  }
  test("daily reports keep the selected publication across pages and restrict publication", async ({
    page,
  }) => {
    await fixture(page);
    let published = false;
    const publicationKeys: string[] = [];
    await page.route("https://api.alizep.test/**/reports/jobs**", (route) =>
      route.fulfill({ json: { enabled: false, ledgerRevision: 2, job: null } }),
    );
    await page.route("https://api.alizep.test/**/accounts**", (route) =>
      route.fulfill({
        json: {
          items: [
            { id: "a", code: "CASH", name: "Cash wallet" },
            { id: "b", code: "FEES", name: "Fees" },
          ],
          revision: 3,
          next: null,
        },
      }),
    );
    await page.route(
      "https://api.alizep.test/**/reports/daily-movements**",
      async (route) => {
        const req = route.request();
        if (req.method() === "POST") {
          expect(req.headers()["idempotency-key"]).toMatch(/^[a-f0-9-]{36}$/);
          expect(req.postDataJSON()).toEqual({ date: "2026-10-01" });
          publicationKeys.push(req.headers()["idempotency-key"]);
          if (publicationKeys.length === 1)
            return route.fulfill({
              status: 201,
              contentType: "application/json",
              body: "{",
            });
          if (publicationKeys.length === 2)
            return route.fulfill({
              status: 408,
              json: { title: "Request timeout" },
            });
          published = true;
          return route.fulfill({
            status: 201,
            json: { id: "report", date: "2026-10-01", sourceRevision: 2 },
          });
        }
        const params = new URL(req.url()).searchParams;
        if (!published)
          return route.fulfill({
            status: 404,
            json: { title: "Not found", code: "not_found" },
          });
        const second = params.has("after");
        if (second) expect(params.get("publicationId")).toBe("report");
        await route.fulfill({
          json: {
            id: "report",
            date: "2026-10-01",
            baseCurrency: "XAF",
            sourceRevision: 2,
            ledgerRevision: second ? 3 : 2,
            operating: second
              ? null
              : {
                  income: "7138.00",
                  expenses: "7070.00",
                  profit: "68.00",
                  realisedFx: "-2.00",
                },
            timeZone: "Africa/Douala",
            publicationRecordedAt: "2026-10-02T08:00:00Z",
            sourceRecordedAt: "2026-10-02T07:00:00Z",
            items: [
              {
                accountId: second ? "b" : "a",
                currency: "NGN",
                nativeDebit: "0.00",
                nativeCredit: "20.00",
                nativeNet: "-20.00",
                bookDebit: "0.00",
                bookCredit: "10.00",
                bookNet: "-10.00",
              },
            ],
            next: second ? null : "a",
          },
        });
      },
    );
    for (const scenario of ["member", "admin"]) {
      await page.goto(
        `/tests/browser/index.html?page=reports&scenario=${scenario}`,
      );
      await page.getByLabel("Report date").fill("2026-10-01");
      await page.getByRole("button", { name: "View day" }).click();
      await expect(
        page.getByText("No report published for this day."),
      ).toBeVisible();
      const publish = page.getByRole("button", { name: "Publish day" });
      if (scenario === "member") await expect(publish).toHaveCount(0);
      else {
        await publish.click();
        await expect(page.getByRole("alert")).toBeVisible();
        await publish.click();
        await expect(page.getByRole("alert")).toContainText("Request timeout");
        await publish.click();
      }
    }
    await expect(page.getByText("Cash wallet")).toBeVisible();
    expect(new Set(publicationKeys).size).toBe(1);
    await expect(page.getByText(/Ledger revision 2/)).toBeVisible();
    await page.getByRole("button", { name: "Load more movements" }).click();
    await expect(page.getByText("Fees", { exact: true })).toBeVisible();
    await expect(page.getByText(/Ledger revision 3/)).toBeVisible();
    await expect(page.getByText("68.00 XAF", { exact: true })).toBeVisible();
    await expect(page.getByText("-2.00 XAF", { exact: true })).toBeVisible();
    await expect(
      page.getByRole("button", { name: "Publish day" }),
    ).toBeVisible();
    await noOverflow(page);
  });
  test("replacement preserves a microsecond effective instant", async ({
    page,
  }) => {
    await fixture(page);
    const point = {
      currency: "EUR",
      effectiveFrom: "2026-10-01T00:00:00.500001Z",
      rate: "655.9",
      id: "rate",
      revision: 3,
    };
    await page.route("https://api.alizep.test/**/rates**", async (route) => {
      if (route.request().method() === "GET")
        return route.fulfill({
          json: { items: [point], revision: 3, next: null },
        });
      expect(route.request().postDataJSON()).toEqual({
        currency: point.currency,
        effectiveFrom: point.effectiveFrom,
        rate: "656",
      });
      return route.fulfill({
        json: {
          ...point,
          rate: "656",
          before: point.rate,
          after: "656",
          previewId: "replace",
          effectiveUntil: null,
        },
      });
    });
    await page.goto("/tests/browser/index.html?page=rates");
    await page
      .getByRole("button", { name: /Replace EUR/ })
      .click({ timeout: 5000 });
    const dialog = page.getByRole("dialog");
    await dialog.getByLabel("Rate in XAF", { exact: false }).fill("656");
    await dialog.getByRole("button", { name: "Preview rate" }).click();
    await expect(dialog.getByText("After: 656 XAF")).toBeVisible();
    await expect(dialog.getByText(/500001Z/)).toBeVisible();
  });
  for (const mode of ["forward", "backdated", "queued"]) {
    test(`transactions preserve the exact amount and retry an uncertain post with the same key (${mode})`, async ({
      page,
    }) => {
      await fixture(page);
      const keys: string[] = [];
      let rejectedKey: string | undefined;
      const wallet = {
        id: "wallet",
        name: "Bank",
        currency: "XAF",
        code: "CASH",
        kind: "wallet",
        classification: "asset",
        archived: false,
      };
      await page.route("https://api.alizep.test/**/accounts**", (route) =>
        route.fulfill({
          json: {
            items: [
              wallet,
              {
                ...wallet,
                id: "sales",
                name: "Sales",
                kind: "category",
                classification: "income",
                code: "SALES",
              },
            ],
            revision: 2,
            next: null,
          },
        }),
      );
      await page.route("https://api.alizep.test/**/groups**", async (route) => {
        const r = route.request();
        if (r.method() === "GET")
          return route.fulfill({
            json: { items: [], next: null, revision: 2 },
          });
        expect(r.postDataJSON()).toMatchObject({
          reference: "Example",
          description: "Delivery",
          journals: [
            {
              kind: "collection",
              notes: "Counter sale",
              walletId: "wallet",
              categoryId: "sales",
              amount: "7210.01",
            },
          ],
        });
        const replay = new URL(r.url()).searchParams.get("replay");
        if (mode !== "forward" && !rejectedKey) {
          expect(replay).toBeNull();
          rejectedKey = r.headers()["idempotency-key"];
          return route.fulfill({
            status: 409,
            json: {
              code: "replay_required",
              title: "Historical replay required",
            },
          });
        }
        if (mode === "queued" && replay === "true") {
          expect(r.headers()["idempotency-key"]).not.toBe(rejectedKey);
          rejectedKey = r.headers()["idempotency-key"];
          return route.fulfill({
            status: 409,
            json: { code: "replay_requires_background", title: "Too large" },
          });
        }
        if (mode === "queued")
          expect(r.url()).toMatch(/\/correction-jobs\/groups$/);
        expect(replay).toBe(mode === "backdated" ? "true" : null);
        keys.push(r.headers()["idempotency-key"]);
        if (keys.length === 1) return route.abort();
        if (keys.length === 2)
          return route.fulfill({
            status: 401,
            json: { title: "Sign in again" },
          });
        if (keys.length === 3 && mode === "queued")
          return route.fulfill({
            status: 202,
            json: {
              id: {},
              groupId: "group",
              journals: ["entry"],
              sourceRevision: 2,
            },
          });
        if (keys.length === 3)
          return route.fulfill({
            status: 201,
            contentType: "application/json",
            body: "{",
          });
        if (mode === "queued")
          return route.fulfill({
            status: 202,
            json: {
              id: "group-job",
              groupId: "group",
              journals: ["entry"],
              sourceRevision: 2,
            },
          });
        return route.fulfill({
          status: 201,
          json: { id: "group", journals: ["entry"], revision: 3 },
        });
      });
      await page.goto(
        "/tests/browser/index.html?page=transactions&scenario=member",
      );
      await expect(page.getByText("No transactions found.")).toBeVisible();
      await expect(
        page.getByRole("button", { name: "New transaction" }),
      ).toHaveCount(0);
      await page.goto("/tests/browser/index.html?page=transactions");
      await page.getByRole("button", { name: "New transaction" }).click();
      const dialog = page.getByRole("dialog");
      await dialog
        .getByLabel("Order reference", { exact: false })
        .fill("Example");
      await dialog.getByLabel("Group description").fill("Delivery");
      await dialog.getByLabel("Notes").fill("Counter sale");
      await dialog.getByRole("combobox", { name: /Wallet/ }).click();
      await page.getByRole("option", { name: /Bank/ }).click();
      await dialog.getByRole("combobox", { name: /Category/ }).click();
      await page.getByRole("option", { name: /Sales/ }).click();
      await dialog
        .getByLabel("Amount", { exact: false })
        .first()
        .fill("7210.01");
      await dialog.getByRole("button", { name: "Review transaction" }).click();
      await expect(
        dialog.getByText("7210.01 XAF", { exact: true }),
      ).toBeVisible();
      await dialog.getByRole("button", { name: "Post transaction" }).click();
      if (mode !== "forward") {
        await expect(
          dialog.getByText(/predates existing activity/),
        ).toBeVisible();
        expect(keys).toHaveLength(0);
        await dialog
          .getByRole("button", { name: "Post and recalculate" })
          .click();
        if (mode === "queued") {
          await page.route(
            "https://api.alizep.test/**/correction-jobs/group-job",
            (route) =>
              route.fulfill({
                json: {
                  id: "group-job",
                  state: "running",
                  evaluated: 128,
                  sourceRevision: 2,
                },
              }),
          );
          await dialog
            .getByRole("button", { name: "Queue transaction" })
            .click();
        }
      }
      await expect(
        dialog.getByText(/Posting could not be confirmed/),
      ).toBeVisible();
      await dialog.getByRole("button", { name: "Close without retry" }).click();
      await expect(
        page.getByRole("button", { name: "New transaction" }),
      ).toHaveCount(0);
      await page
        .getByRole("button", { name: "Resume posting" })
        .click({ timeout: 5000 });
      await expect(dialog.getByText("Example", { exact: true })).toBeVisible();
      await dialog.getByRole("button", { name: "Retry posting" }).click();
      await expect(
        dialog
          .getByRole("alert")
          .filter({ hasText: "Posting could not be confirmed" }),
      ).toContainText("Posting could not be confirmed");
      await expect(dialog.getByRole("button", { name: "Edit" })).toHaveCount(0);
      await dialog.getByRole("button", { name: "Retry posting" }).click();
      await expect(
        dialog
          .getByRole("alert")
          .filter({ hasText: "Posting could not be confirmed" }),
      ).toContainText("Posting could not be confirmed");
      await expect(dialog.getByRole("button", { name: "Edit" })).toHaveCount(0);
      await dialog.getByRole("button", { name: "Retry posting" }).click();
      await expect(dialog).toHaveCount(0);
      expect(keys[0]).toMatch(/^[a-f0-9-]{36}$/);
      expect(keys[0]).toBe(keys[1]);
      expect(keys[0]).toBe(keys[2]);
      expect(keys[0]).toBe(keys[3]);
      if (mode !== "forward") expect(keys[0]).not.toBe(rejectedKey);
      if (mode === "queued") {
        await expect(page.getByText(/128 journals processed/)).toBeVisible();
        await expect(page.getByText(/Posted Example/)).toHaveCount(0);
      }
      await noOverflow(page);
    });
  }
  for (const mode of ["replace", "mixed", "void", "category"]) {
    test(`an admin corrects a sale and its linked refund in one reviewed request (${mode})`, async ({
      page,
    }) => {
      await fixture(page);
      const group = {
        id: "order",
        reference: "Order linked",
        journals: ["sale", "refund"],
      };
      if (mode === "category")
        await page.route("https://api.alizep.test/**/accounts?**", (route) =>
          route.fulfill({
            json: {
              items: [
                {
                  id: "bank",
                  name: "Bank",
                  kind: "wallet",
                  code: "BANK",
                  currency: "XAF",
                },
                ...["income", "retail"].map((id) => ({
                  id,
                  name: id,
                  kind: "category",
                  code: id.toUpperCase(),
                  currency: "XAF",
                  classification: "income",
                })),
              ],
              revision: 9,
            },
          }),
        );
      await page.route("https://api.alizep.test/**/groups**", (route) =>
        route.fulfill({
          json: route.request().url().endsWith("/groups/order?revision=9")
            ? group
            : { items: [group], next: null, revision: 9 },
        }),
      );
      await page.route("https://api.alizep.test/**/accounts/bank", (route) =>
        route.fulfill({
          json: {
            name: "Bank",
            currency: "XAF",
            code: "BANK",
            archived: false,
          },
        }),
      );
      const effectiveAt = "2026-10-01T12:00:00.000001Z";
      await page.route(journalAt("*", 9), (route) => {
        const refund = route.request().url().endsWith("/refund?revision=9");
        return route.fulfill({
          json: {
            id: refund ? "refund" : "sale",
            groupId: "order",
            kind: refund ? "customerRefund" : "collection",
            version: refund ? 7 : 3,
            revision: 9,
            effectiveAt,
            facts: {
              walletId: "bank",
              amount: refund ? "8.00" : "10.00",
              fees: [],
              categoryId: "income",
              ...(refund && { refundOf: "sale" }),
            },
            entries: [
              {
                accountId: "bank",
                ordinal: 1,
                native: refund ? "-8.00" : "10.00",
                currency: "XAF",
                book: "0.00",
              },
            ],
          },
        });
      });
      const keys: string[] = [];
      await page.route("https://api.alizep.test/**/corrections", (route) => {
        const req = route.request();
        expect(req.postDataJSON()).toEqual({
          reason: "Correct linked amounts",
          changes: [
            mode === "void"
              ? { journalId: "sale", expectedVersion: 3, void: true }
              : {
                  journalId: "sale",
                  expectedVersion: 3,
                  replacement: {
                    kind: "collection",
                    effectiveAt,
                    walletId: "bank",
                    amount: mode === "category" ? "10.00" : "6.50",
                    fees: [],
                    categoryId: mode === "category" ? "retail" : "income",
                  },
                },
            mode === "mixed" || mode === "void"
              ? { journalId: "refund", expectedVersion: 7, void: true }
              : {
                  journalId: "refund",
                  expectedVersion: 7,
                  replacement: {
                    kind: "customerRefund",
                    effectiveAt,
                    walletId: "bank",
                    amount: mode === "category" ? "8.00" : "4.00",
                    fees: [],
                    refundOf: "sale",
                  },
                },
          ],
        });
        keys.push(req.headers()["idempotency-key"]);
        return route.fulfill({
          json: {
            revision: 10,
            journals: keys.length === 1 ? ["sale", "sale"] : ["refund", "sale"],
          },
        });
      });
      await page.goto(
        "/tests/browser/index.html?page=transactions&scenario=admin",
      );
      await page.getByRole("button", { name: group.reference }).click();
      const dialog = page.getByRole("dialog");
      const select = dialog.getByRole("checkbox", {
        name: "Include in correction",
      });
      await select.check();
      await dialog.getByRole("button", { name: "Next" }).click();
      await expect(dialog.getByText(/Customer refund ·/)).toBeVisible();
      await select.check();
      await dialog.getByRole("button", { name: "Correct 2 journals" }).click();
      if (mode === "category") {
        await dialog
          .getByRole("button", { name: "Edit details" })
          .first()
          .click();
        await dialog.getByRole("combobox", { name: /Category/ }).click();
        await page.getByRole("option", { name: /retail/ }).click();
      } else if (mode === "void")
        await dialog
          .getByRole("checkbox", { name: "Void this journal (10.00 XAF)" })
          .check();
      else await dialog.getByLabel("Amount for sale").fill("6.50");
      if (mode === "mixed" || mode === "void")
        await dialog
          .getByRole("checkbox", { name: "Void this journal (8.00 XAF)" })
          .check();
      else if (mode === "replace")
        await dialog.getByLabel("Amount for refund").fill("4.00");
      await dialog
        .getByLabel("Reason", { exact: false })
        .fill("Correct linked amounts");
      await dialog.getByRole("button", { name: "Review changes" }).click();
      if (mode === "category") {
        await expect(dialog.getByText(/Category: retail/)).toBeVisible();
        await expect(
          dialog.getByText(/Category follows the corrected source/),
        ).toBeVisible();
      } else {
        await expect(
          dialog.getByText(
            mode === "void" ? "10.00 XAF to void" : "10.00 XAF to 6.50 XAF",
          ),
        ).toBeVisible();
        await expect(
          dialog.getByText(
            mode === "replace" ? "8.00 XAF to 4.00 XAF" : "8.00 XAF to void",
          ),
        ).toBeVisible();
      }
      expect(keys).toHaveLength(0);
      await dialog.getByRole("button", { name: "Confirm changes" }).click();
      await dialog.getByRole("button", { name: "Retry", exact: true }).click();
      await expect(dialog).toHaveCount(0);
      expect(keys).toHaveLength(2);
      expect(keys[0]).toBeTruthy();
      expect(keys[0]).toBe(keys[1]);
    });
  }
  test("transaction date order starts a fresh list and keeps the exact reference", async ({
    page,
  }) => {
    await fixture(page);
    await page.route("https://api.alizep.test/**/groups**", (route) => {
      const params = new URL(route.request().url()).searchParams;
      const order = params.get("order");
      const nextPage =
        params.get("after") === "order" && params.get("revision") === "2";
      const reference =
        params.get("reference") ?? params.get("search") ?? "All";
      return route.fulfill({
        json: {
          items: [
            {
              id: nextPage ? "second" : "order",
              reference,
              effectiveAt: "2026-10-01T12:00:00Z",
              description: `${reference} ${order} ${nextPage ? "second" : "first"}`,
            },
          ],
          next: nextPage ? null : "order",
          revision: 2,
        },
      });
    });
    await page.goto(
      "/tests/browser/index.html?page=transactions&scenario=member",
    );
    await expect(page.getByText("All newest first")).toBeVisible();
    const timestamp = page.locator('time[datetime="2026-10-01T12:00:00Z"]');
    await expect(timestamp).toBeVisible();
    await expect(timestamp).toHaveText(
      /Oct 1, 2026,? 1:00:00 PM · Africa\/Douala/,
    );
    await page.getByLabel("Exact reference").fill("sale");
    await page.getByRole("button", { name: "Search", exact: true }).click();
    await expect(page.getByText("sale newest first")).toBeVisible();
    await page.getByRole("button", { name: "Load more transactions" }).click();
    await expect(page.getByText("sale newest second")).toBeVisible();
    await page.getByRole("button", { name: "Newest first" }).click();
    await expect(page.getByText("sale oldest first")).toBeVisible();
    await expect(
      page.getByRole("button", { name: "sale", exact: true }),
    ).toBeVisible();
    await page.getByLabel("Broader search").check();
    await page.getByLabel("Reference, description or account").fill("FULFIL");
    const request = page.waitForRequest((request) => {
      const params = new URL(request.url()).searchParams;
      return (
        params.get("search") === "FULFIL" &&
        !params.has("reference") &&
        !params.has("after")
      );
    });
    await page.getByRole("button", { name: "Search", exact: true }).click();
    await request;
    await expect(page.getByText("FULFIL oldest first")).toBeVisible();
  });
  for (const kind of ["openingFunds", "exchange"]) {
    test(`admins can clear an optional base value when correcting ${kind}`, async ({
      page,
    }) => {
      await fixture(page);
      const group = {
        id: "order",
        reference: "Opening",
        journals: ["original"],
      };
      const bank = {
        id: "bank",
        code: "BANK",
        name: "Bank",
        currency: "XAF",
        kind: "wallet",
      };
      const other = {
        ...bank,
        id: "other",
        code: "OTHER",
        name: "Other",
        currency: "NGN",
      };
      await page.route("https://api.alizep.test/**/accounts**", (route) =>
        route.fulfill({
          json: route.request().url().endsWith("/bank")
            ? bank
            : { items: [bank, other], revision: 6 },
        }),
      );
      await page.route("https://api.alizep.test/**/groups**", (route) =>
        route.fulfill({
          json: route.request().url().endsWith("/order?revision=6")
            ? group
            : { items: [group], revision: 6 },
        }),
      );
      await page.route(journalAt("original", 6), (route) =>
        route.fulfill({
          json: {
            id: "original",
            groupId: "order",
            version: 4,
            revision: 6,
            kind,
            effectiveAt: "2026-10-01T00:00:00Z",
            facts: {
              walletId: "bank",
              amount: "20.00",
              baseValue: "20.00",
              fees: [],
              ...(kind === "exchange" && {
                destinationWalletId: "other",
                destinationAmount: "40.00",
              }),
            },
            entries: [],
          },
        }),
      );
      await page.route("https://api.alizep.test/**/corrections", (route) => {
        const replacement = route.request().postDataJSON()
          .changes[0].replacement;
        expect(replacement).toMatchObject({ kind, amount: "23.00" });
        expect(replacement).not.toHaveProperty("baseValue");
        return route.fulfill({ json: { revision: 7, journals: ["original"] } });
      });
      await page.goto(
        "/tests/browser/index.html?page=transactions&scenario=admin",
      );
      await page.getByRole("button", { name: group.reference }).click();
      const dialog = page.getByRole("dialog");
      await dialog.getByRole("button", { name: "Edit details" }).click();
      await dialog.getByLabel(/Amount XAF/).fill("23.00");
      const base = dialog.getByLabel(/Base value in XAF/);
      await expect(base).toHaveValue("20.00");
      await base.clear();
      await dialog.getByLabel(/Reason/).fill("Correct amount");
      await dialog.getByRole("button", { name: "Review changes" }).click();
      await dialog.getByRole("button", { name: "Confirm changes" }).click();
      await expect(dialog).toHaveCount(0);
    });
  }
  for (const action of ["append", "edit"]) {
    test(`admins ${action} transaction details with notes and fee references`, async ({
      page,
    }) => {
      await fixture(page);
      const group = { id: "order", reference: "Order ABC", journals: ["sale"] };
      const bank = {
        id: "bank",
        name: "Bank",
        code: "CASH",
        kind: "wallet",
        currency: "XAF",
        classification: "asset",
      };
      const accounts = [
        bank,
        {
          ...bank,
          id: "sales",
          kind: "category",
          code: "INC",
          name: "Sales",
          classification: "income",
        },
        {
          ...bank,
          id: "fee",
          kind: "category",
          code: "COST",
          name: "Fees",
          classification: "expense",
        },
      ];
      await page.route("https://api.alizep.test/**/accounts**", (route) =>
        route.fulfill({
          json: route.request().url().endsWith("/bank")
            ? bank
            : { items: accounts, revision: 6 },
        }),
      );
      const keys: string[] = [];
      const effectiveAt = "2026-10-01T12:00:00.000001Z";
      await page.route(journalAt("sale", 6), (route) =>
        route.fulfill({
          json: {
            id: "sale",
            groupId: "order",
            kind: "collection",
            source: "pos",
            externalId: "32",
            version: 4,
            revision: 6,
            effectiveAt,
            facts: {
              walletId: "bank",
              categoryId: "sales",
              amount: "20.00",
              fees: [],
              notes: "Old note",
            },
            entries: [],
          },
        }),
      );
      await page.route("https://api.alizep.test/**/groups**", (route) => {
        const req = route.request();
        if (req.method() === "GET")
          return route.fulfill({
            json: req.url().endsWith("/order?revision=6")
              ? group
              : { items: [group], revision: 6 },
          });
        expect(req.url()).toContain("/groups/order/journals");
        expect(req.postDataJSON()).toMatchObject({
          walletId: "bank",
          categoryId: "sales",
          amount: "20.00",
          notes: "New note",
          fees: [
            {
              categoryId: "fee",
              amount: "1.25",
              statementReference: "processor-42",
            },
          ],
        });
        keys.push(req.headers()["idempotency-key"]);
        return route.fulfill({
          status: 201,
          json: {
            id: keys.length === 1 ? "wrong" : "order",
            revision: 7,
            journals: ["new"],
          },
        });
      });
      await page.route("https://api.alizep.test/**/corrections", (route) => {
        const req = route.request();
        expect(req.postDataJSON()).toEqual({
          reason: "Add fee",
          changes: [
            {
              journalId: "sale",
              expectedVersion: 4,
              replacement: {
                kind: "collection",
                effectiveAt,
                source: "pos",
                externalId: "32",
                walletId: "bank",
                categoryId: "sales",
                amount: "20.00",
                notes: "New note",
                fees: [
                  {
                    categoryId: "fee",
                    amount: "1.25",
                    statementReference: "processor-42",
                  },
                ],
              },
            },
          ],
        });
        keys.push(req.headers()["idempotency-key"]);
        return route.fulfill({ json: { revision: 7, journals: ["sale"] } });
      });
      await page.goto(
        "/tests/browser/index.html?page=transactions&scenario=admin",
      );
      await page.getByRole("button", { name: group.reference }).click();
      const dialog = page.getByRole("dialog");
      await expect(dialog.getByText("Notes: Old note")).toBeVisible();
      await dialog
        .getByRole("button", {
          name: action === "append" ? "Append event" : "Edit details",
        })
        .click();
      if (action === "append") {
        await expect(
          dialog.getByRole("button", { name: "Add event" }),
        ).toHaveCount(0);
        await dialog.getByRole("combobox", { name: /Wallet/ }).click();
        await page.getByRole("option", { name: /Bank/ }).click();
        await dialog.getByRole("combobox", { name: /Category/ }).click();
        await page.getByRole("option", { name: /Sales/ }).click();
        await dialog.getByLabel(/Amount XAF/).fill("20.00");
      } else await dialog.getByLabel(/Reason/).fill("Add fee");
      await dialog.getByLabel("Notes").fill("New note");
      await dialog.getByRole("button", { name: "Add fee" }).click();
      await dialog.getByRole("combobox", { name: /Fee category/ }).click();
      await page.getByRole("option", { name: /Fees/ }).click();
      await dialog.getByLabel(/Fee amount/).fill("1.25");
      await dialog.getByLabel("Fee statement reference").fill("processor-42");
      await dialog
        .getByRole("button", {
          name: action === "append" ? "Review transaction" : "Review changes",
        })
        .click();
      await expect(dialog.getByText(/processor-42/)).toBeVisible();
      expect(keys).toHaveLength(0);
      await dialog
        .getByRole("button", {
          name: action === "append" ? "Post transaction" : "Confirm changes",
        })
        .click();
      if (action === "append")
        await dialog.getByRole("button", { name: "Retry posting" }).click();
      await expect(dialog).toHaveCount(0);
      expect(keys[0]).toBeTruthy();
      if (action === "append") expect(keys[1]).toBe(keys[0]);
    });
  }
  test("transaction entries identify both accounts sharing one statement reference", async ({
    page,
  }) => {
    await fixture(page);
    const group = { id: "order", reference: "Order ABC", journals: ["sale"] };
    await page.route("https://api.alizep.test/**/groups**", (route) =>
      route.fulfill({
        json: route.request().url().endsWith("/groups/order?revision=2")
          ? group
          : { items: [group], next: null, revision: 2 },
      }),
    );
    await page.route(journalAt("sale", 2), (route) =>
      route.fulfill({
        json: {
          kind: "collection",
          effectiveAt: "2026-12-01T00:00:00Z",
          entries: ["wallet", "sales"].map((accountId, i) => ({
            accountId,
            ordinal: i + 1,
            currency: "XAF",
            native: i ? "-1.00" : "1.00",
            book: i ? "-1.00" : "1.00",
            statementReference: "bank reference",
          })),
        },
      }),
    );
    await page.goto(
      "/tests/browser/index.html?page=transactions&scenario=member",
    );
    await page.getByRole("button", { name: "Order ABC" }).click();
    const dialog = page.getByRole("dialog");
    await expect(dialog.getByText("wallet", { exact: true })).toBeVisible();
    await expect(dialog.getByText("sales", { exact: true })).toBeVisible();
    await expect(dialog.getByText("bank reference")).toHaveCount(2);
  });
  test("a recovered rate preview renews exhausted commands and refreshes a completed schedule", async ({
    page,
  }) => {
    await fixture(page);
    const id = "11111111-1111-4111-8111-111111111118";
    let state = "failed";
    const keys: string[] = [];
    await page.route("https://api.alizep.test/**/rates**", (route) => {
      if (route.request().url().endsWith(`/preview-jobs/${id}`))
        return route.fulfill({
          json: {
            id,
            sourceRevision: 7,
            state,
            evaluated: 128,
            failure: state === "failed" ? "delivery_exhausted" : null,
            preview: null,
          },
        });
      const items =
        state === "completed"
          ? [
              {
                id,
                currency: "NGN",
                effectiveFrom: "2026-10-01T00:00:00Z",
                rate: "0.625",
                revision: 8,
              },
            ]
          : [];
      return route.fulfill({
        json: { items, revision: items.length ? 8 : 7, next: null },
      });
    });
    await page.route(
      `https://api.alizep.test/**/correction-jobs/${id}/resume`,
      (route) => {
        keys.push(route.request().headers()["idempotency-key"]);
        if (keys.length > 1) state = "running";
        return route.abort();
      },
    );
    await page.goto("/tests/browser/index.html?page=rates");
    const open = async () => {
      await page.getByText("Find a background rate preview").click();
      await page.getByLabel("Preview ID", { exact: false }).fill(id);
      await page.getByRole("button", { name: "Check preview" }).click();
    };
    await open();
    const dialog = page.getByRole("dialog");
    const resume = dialog.getByRole("button", { name: "Resume preview" });
    await resume.click();
    await expect(dialog.getByText(/Unable to reach/)).toBeVisible();
    await resume.click();
    await expect(dialog.getByText(/128 journals evaluated/)).toBeVisible();
    expect(keys[0]).toBeTruthy();
    expect(keys[1]).toBe(keys[0]);
    state = "failed";
    await dialog.getByRole("button", { name: "Refresh preview" }).click();
    await resume.click();
    await expect(dialog.getByText(/128 journals evaluated/)).toBeVisible();
    expect.soft(keys[2]).not.toBe(keys[1]);
    await dialog.getByRole("button", { name: "Close" }).click();
    state = "completed";
    await open();
    await expect(dialog.getByText("Rate already published.")).toBeVisible();
    await dialog.getByRole("button", { name: "Close" }).click();
    await expect(page.getByText("0.625 XAF", { exact: true })).toBeVisible();
  });
  test("large rate previews require explicit queue, impact review and confirmation", async ({
    page,
  }) => {
    await fixture(page);
    const id = "11111111-1111-4111-8111-111111111119";
    const proposal = {
      currency: "NGN",
      effectiveFrom: "2026-10-01T00:00:00Z",
      rate: "0.625",
    };
    const queued: string[] = [];
    const confirmed: string[] = [];
    let ready = false;
    await page.route("https://api.alizep.test/**/rates**", (route) => {
      const req = route.request();
      const key = req.headers()["idempotency-key"];
      if (req.url().endsWith("/preview"))
        return route.fulfill({
          status: 409,
          json: { code: "replay_requires_background", title: "Too large" },
        });
      if (req.url().endsWith("/preview-jobs")) {
        expect(req.postDataJSON()).toEqual(proposal);
        queued.push(key);
        if (queued.length === 1) return route.abort();
        return route.fulfill({ status: 202, json: { id, sourceRevision: 7 } });
      }
      if (req.url().endsWith(`/preview-jobs/${id}`))
        return route.fulfill({
          json: {
            id,
            sourceRevision: 7,
            state: ready ? "preview" : "running",
            evaluated: ready ? 1200 : 128,
            preview: ready
              ? {
                  ...proposal,
                  previewId: id,
                  revision: 7,
                  after: proposal.rate,
                  before: null,
                  effectiveUntil: null,
                  impact: {
                    journalCount: 1200,
                    operatingProfitChange: "42.00",
                    realisedFxChange: "0.00",
                    wallets: [],
                  },
                }
              : null,
          },
        });
      if (req.method() === "GET")
        return route.fulfill({ json: { revision: 7, items: [], next: null } });
      expect(req.url()).toContain(`/preview-jobs/${id}/confirm`);
      confirmed.push(key);
      if (confirmed.length === 1) return route.abort();
      return route.fulfill({ json: { ...proposal, id, revision: 8 } });
    });
    await page.goto("/tests/browser/index.html?page=rates");
    await page.getByRole("button", { name: "New rate" }).click();
    const dialog = page.getByRole("dialog");
    await dialog
      .getByLabel("Effective from (UTC)", { exact: false })
      .fill("2026-10-01T00:00");
    await dialog
      .getByLabel("Rate in XAF", { exact: false })
      .fill(proposal.rate);
    await dialog.getByRole("button", { name: "Preview rate" }).click();
    const queue = dialog.getByRole("button", { name: "Queue preview" });
    await expect(queue).toBeVisible();
    expect(queued).toHaveLength(0);
    await queue.click();
    await dialog.getByRole("button", { name: "Retry queue" }).click();
    await expect(dialog.getByText(/128 journals evaluated/)).toBeVisible();
    expect(queued[0]).toBeTruthy();
    expect(queued[1]).toBe(queued[0]);
    await dialog.getByRole("button", { name: "Close" }).click();
    await page.reload();
    await page.getByText("Find a background rate preview").click();
    await page.getByLabel("Preview ID", { exact: false }).fill(id);
    await page.getByRole("button", { name: "Check preview" }).click();
    await expect(dialog.getByText(/128 journals evaluated/)).toBeVisible();
    ready = true;
    await dialog.getByRole("button", { name: "Refresh preview" }).click();
    await dialog.getByRole("button", { name: "Review impact" }).click();
    await expect(
      dialog.getByText(/Operating profit change: 42.00 XAF/),
    ).toBeVisible();
    expect(confirmed).toHaveLength(0);
    const confirm = dialog.getByRole("button", { name: "Confirm rate" });
    await confirm.click();
    await expect(dialog.getByRole("alert")).toBeVisible();
    await confirm.click();
    await expect(
      page.getByText(/NGN rate published at revision 8/),
    ).toBeVisible();
    expect(confirmed[0]).toBeTruthy();
    expect(confirmed[0]).not.toBe(queued[0]);
    expect(confirmed[1]).toBe(confirmed[0]);
    await noOverflow(page);
  });
  test("an admin reviews the exact new rate again after a stale confirmation", async ({
    page,
  }) => {
    await fixture(page);
    let previews = 0;
    const input = {
      currency: "NGN",
      rate: "0.123456789012",
      effectiveFrom: "2026-10-01T00:00:00Z",
    };
    await page.route("https://api.alizep.test/**/rates**", async (route) => {
      const req = route.request();
      if (req.method() === "GET")
        return route.fulfill({ json: { revision: 1, items: [], next: null } });
      if (req.url().endsWith("/preview")) {
        expect(req.postDataJSON()).toEqual(input);
        previews++;
        if (previews === 2)
          return route.fulfill({
            status: 503,
            json: { title: "Refresh unavailable" },
          });
        return route.fulfill({
          json: {
            ...input,
            previewId: `preview-${previews}`,
            impact: {
              journalCount: 2,
              operatingProfitChange: "-15.00",
              realisedFxChange: "10.00",
              wallets: [
                {
                  accountId: "wallet",
                  currency: "NGN",
                  nativeChange: "0.00",
                  bookChange: "-5.00",
                },
              ],
            },
            revision: previews,
            before: null,
            after: input.rate,
            effectiveUntil: null,
          },
        });
      }
      expect(req.postDataJSON()).toEqual({ previewId: `preview-${previews}` });
      if (previews === 1)
        return route.fulfill({
          status: 409,
          json: { title: "Ledger changed", code: "stale_revision" },
        });
      return route.fulfill({ json: { ...input, id: "point", revision: 3 } });
    });
    await page.goto("/tests/browser/index.html?page=rates");
    await page.getByRole("button", { name: "New rate" }).click();
    const dialog = page.getByRole("dialog");
    await dialog
      .getByLabel("Effective from (UTC)", { exact: false })
      .fill("2026-10-01T00:00");
    await dialog.getByLabel("Rate in XAF", { exact: false }).fill(input.rate);
    await dialog.getByRole("button", { name: "Preview rate" }).click();
    await expect(dialog.getByText(`After: ${input.rate} XAF`)).toBeVisible();
    await expect(
      dialog.getByText("Operating profit change: -15.00 XAF"),
    ).toBeVisible();
    await expect(
      dialog.getByText("Realised FX change: 10.00 XAF"),
    ).toBeVisible();
    await expect(dialog.getByText(/Book change: -5.00 XAF/)).toBeVisible();
    await dialog.getByRole("button", { name: "Confirm rate" }).click();
    await dialog.getByRole("button", { name: "Preview again" }).click();
    await expect(dialog.getByRole("alert")).toContainText(
      "Refresh unavailable",
    );
    await expect(dialog.getByText(`After: ${input.rate} XAF`)).toBeVisible();
    await dialog.getByRole("button", { name: "Preview again" }).click();
    await expect(dialog.getByText(/Revision 3/)).toBeVisible();
    await dialog.getByRole("button", { name: "Confirm rate" }).click();
    await expect(page.getByText(/NGN rate published/)).toBeVisible();
    expect(previews).toBe(3);
  });
  test("rate changes preserve decimal text, require preview and retry confirmation safely", async ({
    page,
  }) => {
    await fixture(page);
    const keys: string[] = [];
    const rate = "0.123456789012";
    const point = {
      id: "quote",
      currency: "NGN",
      effectiveFrom: "2026-10-01T00:00:00Z",
      revision: 4,
      rate,
    };
    await page.route("https://api.alizep.test/**/rates**", async (route) => {
      const req = route.request();
      if (req.method() === "GET")
        return route.fulfill({
          json: { revision: 4, items: [point], next: null },
        });
      keys.push(req.headers()["idempotency-key"]);
      if (req.url().endsWith("/preview")) {
        expect(req.postDataJSON()).toEqual({
          currency: "NGN",
          effectiveFrom: point.effectiveFrom,
          rate: null,
        });
        return route.fulfill({
          json: {
            ...point,
            rate: null,
            previewId: "preview",
            before: rate,
            after: null,
            effectiveUntil: null,
          },
        });
      }
      expect(req.postDataJSON()).toEqual({ previewId: "preview" });
      if (keys.length === 2)
        return route.fulfill({ status: 503, json: { title: "Unavailable" } });
      return route.fulfill({ json: { ...point, rate: null, revision: 5 } });
    });
    await page.goto("/tests/browser/index.html?page=rates&scenario=member");
    await expect(page.getByText(`${rate} XAF`, { exact: true })).toBeVisible();
    await expect(page.getByRole("button", { name: "New rate" })).toHaveCount(0);
    await expect(page.getByRole("button", { name: /Retire/ })).toHaveCount(0);
    await page.goto("/tests/browser/index.html?page=rates");
    await page.getByRole("button", { name: /Retire NGN/ }).click();
    const dialog = page.getByRole("dialog");
    await expect(dialog.getByText("No applicable rate")).toBeVisible();
    expect(keys).toHaveLength(1);
    await dialog.getByRole("button", { name: "Confirm retirement" }).click();
    await expect(dialog.getByRole("alert")).toContainText("Unavailable");
    await dialog.getByRole("button", { name: "Confirm retirement" }).click();
    await expect(dialog).toHaveCount(0);
    expect(keys[0]).not.toBe(keys[1]);
    expect(keys[1]).toBe(keys[2]);
    await noOverflow(page);
  });
  test("members read exact statement balances and keep the revision when paging", async ({
    page,
  }) => {
    await fixture(page);
    const valuations: string[] = [];
    const pendingQuote = Promise.withResolvers<void>();
    await page.route(
      "https://api.alizep.test/**/accounts/cash/valuation?*",
      async (route) => {
        const params = new URL(route.request().url()).searchParams;
        expect(params.get("revision")).toBe("7");
        const at = params.get("at")!;
        valuations.push(at);
        if (at === "2026-10-01T12:00:00Z") {
          await pendingQuote.promise;
          return route.fulfill({
            status: 409,
            json: {
              code: "missing_rate",
              title: "No reporting quote is available at this instant.",
            },
          });
        }
        return route.fulfill({
          json: {
            accountId: "cash",
            currency: "NGN",
            baseCurrency: "XAF",
            revision: 7,
            at,
            native: "456.00",
            book: "228.00",
            rate: "0.6",
            marketValue: "273.60",
            unrealisedFx: "45.60",
          },
        });
      },
    );
    await page.route("https://api.alizep.test/**/accounts", (route) =>
      route.fulfill({
        json: {
          revision: 7,
          next: null,
          items: [
            {
              id: "cash",
              name: "Cash wallet",
              code: "CASH",
              kind: "wallet",
              classification: "asset",
              currency: "NGN",
              native: "20.00",
              book: "10.00",
              archived: false,
            },
          ],
        },
      }),
    );
    await page.route(
      "https://api.alizep.test/**/accounts/cash/statement?*",
      async (route) => {
        const params = new URL(route.request().url()).searchParams;
        const second = params.get("after") === "cursor";
        if (second) expect(params.get("revision")).toBe("7");
        await route.fulfill({
          json: {
            accountId: "cash",
            currency: "NGN",
            baseCurrency: "XAF",
            timeZone: "Africa/Douala",
            revision: 7,
            openingNative: "0.00",
            openingBook: "0.00",
            closingNative: "20.00",
            closingBook: "10.00",
            items: [
              {
                journalId: second ? "b" : "a",
                ordinal: 1,
                effectiveAt: "2026-12-10T20:00:00Z",
                reference: second ? "Payment B" : "Payment A",
                native: "10.00",
                book: "5.00",
                runningNative: second ? "20.00" : "10.00",
                runningBook: second ? "10.00" : "5.00",
              },
            ],
            next: second ? null : "cursor",
          },
        });
      },
    );
    await page.goto("/tests/browser/index.html?page=accounts&scenario=member");
    const trigger = page.getByRole("button", {
      name: "View statement for Cash wallet",
    });
    await trigger.focus();
    await trigger.press("Enter");
    const dialog = page.getByRole("dialog");
    await expect(dialog.getByText("Payment A")).toBeVisible();
    await dialog.getByRole("button", { name: "Load more entries" }).click();
    await expect(dialog.getByText("Payment B")).toBeVisible();
    await expect(dialog.getByText("Payment A")).toBeVisible();
    await expect(dialog.getByText("20.00 NGN", { exact: true })).toHaveCount(2);
    await expect(
      dialog.getByText("10.00 XAF book", { exact: true }),
    ).toBeVisible();
    expect(valuations).toEqual([]);
    const at = dialog.getByLabel("Valuation time (UTC)", { exact: false });
    await at.fill("2026-10-02T12:00");
    const value = dialog.getByRole("button", { name: "Value wallet" });
    await value.click();
    await expect(dialog.getByText("Market value: 273.60 XAF")).toBeVisible();
    await expect(dialog.getByText("Unrealised FX: 45.60 XAF")).toBeVisible();
    await at.fill("2026-10-01T12:00");
    await value.focus();
    await page.keyboard.press("Enter");
    try {
      await expect(dialog.getByText("Loading valuation…")).toBeVisible();
      await expect(value).toBeFocused();
      await page.keyboard.press("Enter");
    } finally {
      pendingQuote.resolve();
    }
    await expect(dialog.getByText(/No reporting quote/)).toBeVisible();
    await expect(dialog.getByText("Market value: 273.60 XAF")).toHaveCount(0);
    expect(valuations).toEqual([
      "2026-10-02T12:00:00Z",
      "2026-10-01T12:00:00Z",
    ]);
    await noOverflow(page);
    await page.keyboard.press("Escape");
    await expect(dialog).toHaveCount(0);
    await expect(trigger).toBeFocused();
  });
  test("account chart preserves exact values and restricts changes to admins", async ({
    page,
  }) => {
    await fixture(page);
    const wallet = {
      id: "wallet",
      code: "BANK",
      name: "Operating account",
      kind: "wallet",
      currency: "NGN",
      classification: "asset",
      native: "123456789012345678.90",
      book: "11.23",
      archived: false,
      revision: 1,
    };
    const commands: string[] = [];
    let finishArchive!: () => void;
    const archive = new Promise<void>((resolve) => {
      finishArchive = resolve;
    });
    await page.route("https://api.alizep.test/**/accounts**", async (route) => {
      const req = route.request();
      if (req.method() === "GET") {
        if (new URL(req.url()).searchParams.get("after") === "wallet")
          return route.fulfill({
            json: {
              items: [
                {
                  ...wallet,
                  kind: "group",
                  id: "parent",
                  code: "ASSETS",
                  name: "Assets",
                },
              ],
              revision: 1,
              next: null,
            },
          });
        return route.fulfill({
          json: { items: [wallet], revision: 1, next: "wallet" },
        });
      }
      commands.push(req.headers()["idempotency-key"]);
      if (req.url().endsWith("/archive")) {
        await archive;
        wallet.archived = true;
      } else
        expect(req.postDataJSON()).toMatchObject({
          code: "BANK2",
          name: "Second",
          currency: "XAF",
          kind: "wallet",
          classification: "asset",
          parentId: "parent",
        });
      await route.fulfill({ json: wallet });
    });
    await page.goto("/tests/browser/index.html?page=accounts&scenario=member");
    await expect(page.getByText("123456789012345678.90 NGN")).toBeVisible();
    await expect(page.getByRole("button", { name: "New account" })).toHaveCount(
      0,
    );
    await expect(page.getByRole("button", { name: /Archive/ })).toHaveCount(0);
    await noOverflow(page);
    await page.goto("/tests/browser/index.html?page=accounts");
    await page.getByRole("button", { name: "New account" }).click();
    await page.getByLabel("Account code", { exact: false }).fill("BANK2");
    await page.getByLabel("Account name", { exact: false }).fill("Second");
    await page.getByRole("combobox", { name: "Account type" }).click();
    await page.getByRole("option", { name: "Category" }).click();
    await page.getByRole("combobox", { name: "Classification" }).click();
    await page.getByRole("option", { name: "income" }).click();
    await page.getByRole("combobox", { name: "Account type" }).click();
    await page.getByRole("option", { name: "Wallet" }).click();
    await expect(page.getByRole("combobox", { name: "Currency" })).toHaveText(
      "XAF",
    );
    await page.getByRole("combobox", { name: "Parent group" }).click();
    await page.getByRole("option", { name: "Assets (ASSETS)" }).click();
    await page.getByRole("button", { name: "Create account" }).click();
    await expect(page.getByRole("dialog")).toHaveCount(0);
    expect(commands[0]).toMatch(/^[a-f0-9-]{36}$/);
    await page
      .getByRole("button", { name: "Archive Operating account" })
      .click();
    await expect(
      page.getByRole("button", { name: "New account" }),
    ).toBeDisabled();
    finishArchive();
    await expect(
      page.getByRole("button", { name: "Restore Operating account" }),
    ).toBeVisible();
  });
  test("organisation navigation keeps the organisation above the account controls", async ({
    page,
  }) => {
    await fixture(page);
    await openSettings(page);
    const menu = page.getByRole("button", { name: "Open navigation" });
    const switcher = page.getByRole("button", {
      name: "Switch organisation (mock)",
    });
    await expect(switcher).toBeVisible();
    const top = await switcher.boundingBox();
    if (await menu.isVisible()) await menu.click();
    const sidebar = page.getByRole("complementary", {
      name: "Organisation navigation",
    });
    await expect(sidebar).toBeVisible();
    const logout = sidebar.getByRole("button", {
      name: "Sign out",
      exact: true,
    });
    await expect(logout).toBeVisible();
    const bottom = await logout.boundingBox();
    expect(top!.x).toBeLessThan(290);
    expect(top!.y).toBeLessThan(160);
    expect(bottom!.y).toBeGreaterThan(page.viewportSize()!.height - 100);
    if (
      await page.getByRole("button", { name: "Close navigation" }).isVisible()
    ) {
      await page.keyboard.press("Escape");
      await expect(menu).toBeFocused();
    }
  });
  test("admin creates, copies explicitly, confirms revocation and retains history", async ({
    page,
    context,
  }, info) => {
    const backend = await fixture(page);
    await context.grantPermissions(["clipboard-read", "clipboard-write"]);
    await openSettings(page);
    await expect(page.getByText("No integration keys yet.")).toBeVisible();
    await noOverflow(page);
    await createKey(page);
    await expect(page.getByLabel("New API key")).toHaveValue(created.token);
    await page.getByRole("button", { name: "Copy key" }).click();
    await expect(page.getByText("Key copied.")).toBeVisible();
    expect(await page.evaluate(() => navigator.clipboard.readText())).toBe(
      created.token,
    );
    await noOverflow(page);
    // Synthetic fixture token only; live suite never captures screenshots or traces.
    await page.screenshot({
      path: info.outputPath("mock-key-settings.png"),
      fullPage: true,
    });
    await page.getByRole("button", { name: "Revoke Order sender" }).click();
    const dialog = page.getByRole("dialog", { name: "Revoke API key?" });
    await expect(dialog).toBeVisible();
    await expect(dialog.getByRole("button", { name: "Cancel" })).toBeFocused();
    await page.keyboard.press("Escape");
    await expect(dialog).toHaveCount(0);
    expect(backend.calls.filter((method) => method === "DELETE")).toHaveLength(
      0,
    );
    await page.getByRole("button", { name: "Revoke Order sender" }).click();
    await dialog.getByRole("button", { name: "Revoke key" }).click();
    await expect(page.getByText("Revoked", { exact: true })).toBeVisible();
    await expect(page.getByLabel("New API key")).toHaveCount(0);
    await page.reload();
    await expect(page.getByText("Revoked", { exact: true })).toBeVisible();
    await expect(page.getByLabel("New API key")).toHaveCount(0);
  });
  test("list, create, clipboard and revoke errors are actionable", async ({
    page,
  }) => {
    await fixture(page, {
      listError: true,
      createError: true,
      revokeError: true,
    });
    await page.addInitScript(() =>
      Object.defineProperty(navigator, "clipboard", {
        value: {
          writeText: async () => {
            throw new Error("test denial");
          },
        },
      }),
    );
    await openSettings(page);
    await expect(page.getByRole("alert")).toContainText(
      "Unable to load integration keys",
    );
    await page.getByRole("button", { name: "Retry key list" }).click();
    await expect(page.getByText("No integration keys yet.")).toBeVisible();
    await page.getByRole("button", { name: "Create API key" }).click();
    await expect(page.getByText("Select at least one scope.")).toBeVisible();
    await createKey(page);
    await expect(page.getByText("Choose another name.")).toBeVisible();
    await expect(page.getByLabel("New API key")).toHaveCount(0);
    await page.getByRole("button", { name: "Create API key" }).click();
    await expect(page.getByLabel("New API key")).toHaveValue(created.token);
    await page.getByRole("button", { name: "Copy key" }).click();
    await expect(page.getByRole("alert")).toContainText("Could not copy");
    await page.getByRole("button", { name: "Revoke Order sender" }).click();
    const dialog = page.getByRole("dialog");
    await dialog.getByRole("button", { name: "Revoke key" }).click();
    await expect(dialog.getByRole("alert")).toContainText(
      "Unable to revoke API key",
    );
    await dialog.getByRole("button", { name: "Revoke key" }).click();
    await expect(page.getByText("Revoked", { exact: true })).toBeVisible();
  });
  test("wallet overview never displays an incomplete market total", async ({
    page,
  }) => {
    await fixture(page);
    let quoted = false;
    await page.route(
      "https://api.alizep.test/**/reports/all-time-operating**",
      (route) =>
        route.fulfill({
          json: {
            revision: 4,
            baseCurrency: "XAF",
            operating: {
              income: "15.00",
              expenses: "4.00",
              profit: "11.00",
              realisedFx: "0.00",
            },
          },
        }),
    );
    await page.route(
      "https://api.alizep.test/**/reports/wallet-overview",
      (route) =>
        route.fulfill({
          json: {
            at: "2026-10-03T00:00:00Z",
            revision: quoted ? 4 : 3,
            baseCurrency: "XAF",
            book: "328.00",
            marketValue: quoted ? "373.60" : null,
            unrealisedFx: quoted ? "45.60" : null,
            currencies: [
              {
                currency: "NGN",
                wallets: 1,
                native: "456.00",
                book: "228.00",
                marketValue: quoted ? "273.60" : null,
                unrealisedFx: quoted ? "45.60" : null,
              },
              {
                currency: "XAF",
                wallets: 1,
                native: "100.00",
                book: "100.00",
                marketValue: "100.00",
                unrealisedFx: "0.00",
              },
            ],
          },
        }),
    );
    await page.goto("/tests/browser/index.html?page=dashboard&scenario=member");
    await expect(page.getByText(/Missing reporting rate: NGN/)).toBeVisible();
    await expect(page.getByText("456.00 NGN")).toBeVisible();
    await expect(page.getByText("328.00 XAF")).toBeVisible();
    await expect(
      page.getByText("Unable to load all-time results."),
    ).toBeVisible();
    await expect(page.getByText("11.00 XAF")).toHaveCount(0);
    quoted = true;
    await page.getByRole("button", { name: "Refresh balances" }).click();
    await expect(page.getByText("373.60 XAF")).toBeVisible();
    await expect(page.getByText("11.00 XAF")).toBeVisible();
    await expect(page.getByText("273.60 XAF")).toBeVisible();
    await expect(page.getByText(/Missing reporting rate/)).toHaveCount(0);
    await noOverflow(page);
  });
  test("scope switching and logout clear a revealed key", async ({ page }) => {
    const backend = await fixture(page);
    await openSettings(page);
    await createKey(page);
    await expect(page.getByLabel("New API key")).toHaveValue(created.token);
    backend.switch();
    const menu = page.getByRole("button", { name: "Open navigation" });
    const mobile = await menu.isVisible();
    if (mobile)
      await expect(
        page
          .getByRole("banner")
          .getByRole("button", { name: "Switch organisation (mock)" }),
      ).toBeVisible();
    await page
      .getByRole("button", { name: "Switch organisation (mock)" })
      .click();
    if (mobile) {
      await expect(menu).toHaveAttribute("aria-expanded", "false");
      await expect(
        page.getByRole("complementary", { name: "Organisation navigation" }),
      ).toHaveCount(0);
    }
    await expect(page.getByLabel("New API key")).toHaveCount(0);
    await expect(page.getByText("No integration keys yet.")).toBeVisible();
    await createKey(page);
    await expect(page.getByLabel("New API key")).toBeVisible();
    if (await menu.isVisible()) await menu.click();
    await page.getByRole("button", { name: "Sign out", exact: true }).click();
    await expect(page.getByRole("button", { name: "Sign in" })).toBeVisible();
    await expect(page.getByLabel("New API key")).toHaveCount(0);
  });
  for (const scenario of ["member", "signed-out", "no-org", "loading"]) {
    test(`${scenario} cannot manage keys`, async ({ page }) => {
      const backend = await fixture(page);
      await openSettings(page, scenario);
      if (scenario === "member")
        await expect(
          page.getByText(
            "Only organisation admins can manage integration keys.",
          ),
        ).toBeVisible();
      else if (scenario === "signed-out")
        await expect(
          page.getByRole("button", { name: "Sign in" }),
        ).toBeVisible();
      else if (scenario === "no-org")
        await expect(page.getByText("Choose an organisation")).toBeVisible();
      else
        await expect(page.getByRole("status")).toHaveText("Loading sign-in…");
      await expect(
        page.getByRole("button", { name: "Create API key" }),
      ).toHaveCount(0);
      expect(backend.calls).toHaveLength(scenario === "member" ? 1 : 0);
      await noOverflow(page);
    });
  }
});
