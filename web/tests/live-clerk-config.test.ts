import { describe, expect, it } from "vitest";
import {
  liveClerkConfig,
  validateLiveResources,
  type ReadClerk,
} from "../e2e/live-clerk-config";
import offline from "../playwright.config";

const env: Record<string, string | undefined> = {
  ALIZEP_E2E_APPROVED: "development",
  NEXT_PUBLIC_CLERK_PUBLISHABLE_KEY: `pk_test_${Buffer.from("fixture-only.clerk.accounts.dev$").toString("base64")}`,
  CLERK_SECRET_KEY: "sk_test_not-a-real-secret",
  NEXT_PUBLIC_API_URL: "https://api.alizep.test",
  ALIZEP_E2E_EMAIL: "admin@example.test",
  ALIZEP_E2E_MEMBER_EMAIL: "member@example.test",
  ALIZEP_E2E_ORGANISATION_ID: "org_first",
  ALIZEP_E2E_OTHER_ORGANISATION_ID: "org_second",
};
describe("live Clerk preflight (offline validation tests, no real identities)", () => {
  it("fails explicitly on absent resources and does not silently skip", () => {
    expect(() => liveClerkConfig({})).toThrow("Live Clerk acceptance BLOCKED");
  });
  it.each([
    { ALIZEP_E2E_APPROVED: "production" },
    { NEXT_PUBLIC_CLERK_PUBLISHABLE_KEY: "pk_live_not-real" },
    { CLERK_SECRET_KEY: "sk_live_not-real" },
    {
      NEXT_PUBLIC_CLERK_PUBLISHABLE_KEY: `pk_test_${Buffer.from("offline.example.test$").toString("base64")}`,
    },
    { ALIZEP_E2E_MEMBER_EMAIL: env.ALIZEP_E2E_EMAIL },
    { ALIZEP_E2E_ORGANISATION_ID: "../invalid" },
    { ALIZEP_E2E_OTHER_ORGANISATION_ID: env.ALIZEP_E2E_ORGANISATION_ID },
    { NEXT_PUBLIC_API_URL: "http://remote.example.test" },
  ])("rejects unsafe or incomplete configuration %#", (change) => {
    expect(() => liveClerkConfig({ ...env, ...change })).toThrow();
  });
  it("keeps reserved live specs out of default Playwright selection", () => {
    expect(offline.testMatch).toBe("foundation.spec.ts");
    expect(offline.globalSetup).toBeUndefined();
  });
  function readFixture(
    missingUser = false,
    memberRole = "org:member",
    missingOrg = false,
  ): ReadClerk {
    return async <T>(path: string): Promise<T> => {
      if (path.startsWith("/users?"))
        return (
          missingUser
            ? []
            : [{ id: path.includes("admin") ? "user_admin" : "user_member" }]
        ) as T;
      if (path.includes("/memberships"))
        return {
          data: [
            { role: "org:admin", public_user_data: { user_id: "user_admin" } },
            { role: memberRole, public_user_data: { user_id: "user_member" } },
          ],
          total_count: 2,
        } as T;
      return { id: missingOrg ? "missing" : path.split("/").at(-1) } as T;
    };
  }
  it("validates existing users, both organisations and memberships via reads only", async () => {
    const calls: string[] = [];
    const read: ReadClerk = async <T>(path: string) => {
      calls.push(path);
      return readFixture()<T>(path);
    };
    await expect(
      validateLiveResources(liveClerkConfig(env), read),
    ).resolves.toBeUndefined();
    expect(calls).toHaveLength(6);
  });
  it("fails if an identity or organisation does not exist", async () => {
    await expect(
      validateLiveResources(liveClerkConfig(env), readFixture(true)),
    ).rejects.toThrow("No user will be created");
    await expect(
      validateLiveResources(
        liveClerkConfig(env),
        readFixture(false, "org:member", true),
      ),
    ).rejects.toThrow("does not exist");
  });
  it("fails instead of altering a mismatched Member membership", async () => {
    await expect(
      validateLiveResources(
        liveClerkConfig(env),
        readFixture(false, "org:admin"),
      ),
    ).rejects.toThrow("No memberships will be changed");
  });
});
