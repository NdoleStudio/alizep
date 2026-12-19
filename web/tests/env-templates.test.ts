import { readFileSync } from "node:fs";
import { parseEnv } from "node:util";
import { describe, expect, it } from "vitest";
import { liveClerkConfig } from "../e2e/live-clerk-config";
import { validateApiUrl } from "../lib/api-config";

function template(path: string) {
  return parseEnv(readFileSync(new URL(path, import.meta.url), "utf8"));
}

describe("noncredential environment templates", () => {
  it("keeps browser configuration public and usable for offline builds", () => {
    const env = template("../.env.example");
    const publishableKey = env.NEXT_PUBLIC_CLERK_PUBLISHABLE_KEY;
    if (!publishableKey)
      throw new Error("Publishable key placeholder is missing");
    expect(Object.keys(env).sort()).toEqual([
      "NEXT_PUBLIC_API_URL",
      "NEXT_PUBLIC_CLERK_PUBLISHABLE_KEY",
    ]);
    expect(
      Buffer.from(publishableKey.slice(8), "base64").toString("utf8"),
    ).toBe("clerk.alizep.test$");
    expect(validateApiUrl(env.NEXT_PUBLIC_API_URL)).toBe(
      "http://localhost:8080",
    );
  });

  it("supplies server-only placeholders and exact browser origins", () => {
    const env = template("../../api/Api/.env.example");
    expect(env.Clerk__BackendSecret).toContain("REPLACE_WITH_");
    expect(env.Clerk__WebhookSecret).toContain("REPLACE_WITH_");
    expect(env.ConnectionStrings__Postgres).toContain("REPLACE_WITH_");
    expect(env.Clerk__Issuer).toBe("https://clerk.alizep.test");
    expect(env.Clerk__AuthorizedParties__0).toBe(env.Cors__Origins__0);
    expect(env.Clerk__AuthorizedParties__1).toBe(env.Cors__Origins__1);
    expect(Object.keys(env).some((key) => key.startsWith("NEXT_PUBLIC_"))).toBe(
      false,
    );
  });

  it("refuses live acceptance with unedited placeholders, even after opt-in", () => {
    const env = template("../.env.clerk.example");
    expect(() => liveClerkConfig(env)).toThrow(
      "Explicit development-resource approval is required",
    );
    expect(() =>
      liveClerkConfig({ ...env, ALIZEP_E2E_APPROVED: "development" }),
    ).toThrow("not the synthetic offline build key");
  });
});
