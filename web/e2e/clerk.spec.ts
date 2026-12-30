import { createHash } from "node:crypto";
import { clerk } from "@clerk/testing/playwright";
import { expect, test, type Page } from "@playwright/test";
import { liveClerkConfig } from "./live-clerk-config";
import type { OrganisationResponse } from "../lib/generated/api";

const config = liveClerkConfig();

test.afterEach(async ({ page }) => {
  if (await page.evaluate(() => Boolean(window.Clerk?.session)))
    await clerk.signOut({ page });
});

async function signIn(page: Page, emailAddress: string, role: string) {
  await page.goto("/");
  await expect(
    page.getByRole("heading", { name: "Alizep", exact: true }),
  ).toBeVisible();
  await clerk.signIn({ page, emailAddress });
  // The browser must use the very same real development instance as preflight.
  expect(await page.evaluate(() => window.Clerk.publishableKey)).toBe(
    config.publishableKey,
  );
  await page.evaluate(
    async (organisation) =>
      window.Clerk.setActive({ organization: organisation }),
    config.organisationId,
  );
  expect(await page.evaluate(() => window.Clerk.organization?.id)).toBe(
    config.organisationId,
  );
  expect(
    await page.evaluate(() => window.Clerk.session?.lastActiveOrganizationId),
  ).toBe(config.organisationId);
  const identity = await page.evaluate(
    async ({ apiUrl, org }) => {
      const token = await window.Clerk.session?.getToken({
        organizationId: org,
        skipCache: true,
      });
      if (!token) throw new Error("No live session token");
      const response = await fetch(`${apiUrl}/v1/me`, {
        headers: { Authorization: `Bearer ${token}` },
      });
      return {
        status: response.status,
        data: response.ok ? await response.json() : null,
      };
    },
    { apiUrl: config.apiUrl, org: config.organisationId },
  );
  expect(identity.status).toBe(200);
  expect(identity.data.activeClerkOrganisationId).toBe(config.organisationId);
  expect(identity.data.role).toBe(role);
}
async function currentOrganisation(
  page: Page,
  navigate: () => Promise<unknown>,
  org = config.organisationId,
) {
  const responsePromise = page.waitForResponse(
    (response) =>
      response.url() === `${config.apiUrl}/v1/organisations/current` &&
      response.request().method() === "GET",
  );
  await navigate();
  const response = await responsePromise;
  expect(response.status()).toBe(200);
  const organisation = (await response.json()) as OrganisationResponse;
  expect(organisation.clerkOrganisationId).toBe(org);
  expect(organisation.id).toMatch(/^[0-9a-f-]{36}$/i);
  await expect(page.getByText(organisation.id, { exact: true })).toBeVisible();
  return organisation;
}
function observeTokens(page: Page) {
  const tokens: { digest: string; issued: number; expires: number }[] = [];
  page.on("request", (request) => {
    if (request.url() !== `${config.apiUrl}/v1/organisations/current`) return;
    const bearer = request.headers().authorization?.replace(/^Bearer /, "");
    if (!bearer) return;
    const claims = JSON.parse(
      Buffer.from(bearer.split(".")[1], "base64url").toString("utf8"),
    );
    tokens.push({
      digest: createHash("sha256").update(bearer).digest("hex"),
      issued: claims.iat,
      expires: claims.exp,
    });
  });
  return tokens;
}
async function renew(page: Page, tokens: ReturnType<typeof observeTokens>) {
  const initial = tokens.at(-1)!;
  expect(
    Number.isFinite(initial.issued) && Number.isFinite(initial.expires),
  ).toBe(true);
  expect(initial.expires - initial.issued).toBeGreaterThan(0);
  expect(initial.expires - initial.issued).toBeLessThanOrEqual(60);
  // Contract-specific: cross both the maximum 60-second JWT lifetime and 5-second skew.
  await page.waitForTimeout(70000);
  await currentOrganisation(page, () => page.reload());
  const refreshed = tokens.at(-1)!;
  expect(refreshed.digest !== initial.digest).toBe(true);
  expect(refreshed.issued).toBeGreaterThan(initial.issued);
  expect(refreshed.expires - refreshed.issued).toBeLessThanOrEqual(60);
}
async function signOut(page: Page) {
  await clerk.signOut({ page });
  await expect(page.getByRole("button", { name: "Sign in" })).toBeVisible();
  await page.goto("/settings/?signed-out=1");
  await expect(page.getByRole("button", { name: "Sign in" })).toBeVisible();
  await expect(
    page.getByRole("button", { name: "Create API key" }),
  ).toHaveCount(0);
}

test("live Admin authenticates, reloads static routes, renews API tokens, switches and logs out", async ({
  page,
}) => {
  await signIn(page, config.email, "admin");
  const tokens = observeTokens(page);
  await currentOrganisation(page, () => page.goto("/dashboard/?live-check=1"));
  await expect(
    page.getByRole("heading", { name: "Dashboard", exact: true }),
  ).toBeVisible();
  await renew(page, tokens);
  await currentOrganisation(page, () => page.goto("/settings/"));
  await expect(
    page.getByRole("button", { name: "Create API key" }),
  ).toBeVisible();
  await currentOrganisation(
    page,
    () =>
      page.evaluate(
        async (organisation) =>
          window.Clerk.setActive({ organization: organisation }),
        config.otherOrganisationId,
      ),
    config.otherOrganisationId,
  );
  await expect(page.getByLabel("New API key")).toHaveCount(0);
  await signOut(page);
});

test("live Member stays read-only and backend denies key operations before and after renewal", async ({
  page,
}) => {
  await signIn(page, config.memberEmail, "member");
  const tokens = observeTokens(page);
  const organisation = await currentOrganisation(page, () =>
    page.goto("/settings/?live-check=1"),
  );
  await expect(
    page.getByText("Only organisation admins can manage integration keys."),
  ).toBeVisible();
  await expect(
    page.getByRole("button", { name: "Create API key" }),
  ).toHaveCount(0);
  async function denial() {
    const statuses = await page.evaluate(
      async ({ apiUrl, organisationId, alizepOrganisationId }) => {
        const token = await window.Clerk.session?.getToken({
          organizationId: organisationId,
          skipCache: true,
        });
        if (!token) throw new Error("No live member session token");
        const url = `${apiUrl}/v1/organisations/${alizepOrganisationId}/api-keys`;
        const results = [];
        for (const method of ["GET", "POST", "DELETE"]) {
          const response = await fetch(
            method === "DELETE"
              ? `${url}/00000000-0000-0000-0000-000000000000`
              : url,
            {
              method,
              headers: {
                Authorization: `Bearer ${token}`,
                "Content-Type": "application/json",
              },
              // Invalid body is intentional: a broken role guard must not create a credential.
              ...(method === "POST"
                ? { body: JSON.stringify({ name: "", scopes: [] }) }
                : {}),
            },
          );
          results.push(response.status);
        }
        return results;
      },
      {
        apiUrl: config.apiUrl,
        organisationId: config.organisationId,
        alizepOrganisationId: organisation.id,
      },
    );
    expect(statuses).toEqual([403, 403, 403]);
  }
  await denial();
  await renew(page, tokens);
  await expect(
    page.getByText("Only organisation admins can manage integration keys."),
  ).toBeVisible();
  await denial();
  await signOut(page);
});
