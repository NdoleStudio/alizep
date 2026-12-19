import { validateApiUrl } from "../lib/api-config";

export function liveClerkConfig(
  env: Record<string, string | undefined> = process.env,
) {
  const required = [
    "ALIZEP_E2E_APPROVED",
    "NEXT_PUBLIC_CLERK_PUBLISHABLE_KEY",
    "CLERK_SECRET_KEY",
    "NEXT_PUBLIC_API_URL",
    "ALIZEP_E2E_EMAIL",
    "ALIZEP_E2E_MEMBER_EMAIL",
    "ALIZEP_E2E_ORGANISATION_ID",
    "ALIZEP_E2E_OTHER_ORGANISATION_ID",
  ] as const;
  const missing = required.filter((name) => !env[name]?.trim());
  if (missing.length)
    throw new Error(
      `Live Clerk acceptance BLOCKED: missing ${missing.join(", ")}. Approved existing development resources are required; nothing is provisioned by these tests.`,
    );
  if (env.ALIZEP_E2E_APPROVED !== "development")
    throw new Error(
      "Explicit development-resource approval is required (ALIZEP_E2E_APPROVED=development).",
    );
  const publishableKey = env.NEXT_PUBLIC_CLERK_PUBLISHABLE_KEY!;
  const secretKey = env.CLERK_SECRET_KEY!;
  if (
    !publishableKey.startsWith("pk_test_") ||
    !secretKey.startsWith("sk_test_")
  )
    throw new Error("Live tests refuse production Clerk credentials.");
  const frontendApi = Buffer.from(publishableKey.slice(8), "base64").toString(
    "utf8",
  );
  if (!/^[a-z0-9-]+\.clerk\.accounts\.dev\$$/.test(frontendApi))
    throw new Error(
      "An actual Clerk development publishable key is required, not the synthetic offline build key.",
    );
  if (env.ALIZEP_E2E_EMAIL === env.ALIZEP_E2E_MEMBER_EMAIL)
    throw new Error(
      "Distinct approved Admin and Member test identities are required.",
    );
  for (const name of [
    "ALIZEP_E2E_ORGANISATION_ID",
    "ALIZEP_E2E_OTHER_ORGANISATION_ID",
  ] as const)
    if (!/^org_[a-zA-Z0-9]+$/.test(env[name]!))
      throw new Error(`Invalid ${name}.`);
  if (env.ALIZEP_E2E_ORGANISATION_ID === env.ALIZEP_E2E_OTHER_ORGANISATION_ID)
    throw new Error(
      "Two distinct existing mapped organisations are required for switching.",
    );
  return {
    publishableKey,
    secretKey,
    apiUrl: validateApiUrl(env.NEXT_PUBLIC_API_URL),
    email: env.ALIZEP_E2E_EMAIL!,
    memberEmail: env.ALIZEP_E2E_MEMBER_EMAIL!,
    organisationId: env.ALIZEP_E2E_ORGANISATION_ID!,
    otherOrganisationId: env.ALIZEP_E2E_OTHER_ORGANISATION_ID!,
  };
}
export type LiveClerkConfig = ReturnType<typeof liveClerkConfig>;
type ClerkUser = { id: string };
type MembershipPage = {
  data: { role: string; public_user_data: { user_id: string } }[];
  total_count: number;
};
export type ReadClerk = <T>(path: string) => Promise<T>;

export async function validateLiveResources(
  config: LiveClerkConfig,
  read: ReadClerk,
) {
  const user = async (email: string) => {
    const users = await read<ClerkUser[]>(
      `/users?${new URLSearchParams({ email_address: email })}`,
    );
    if (
      !Array.isArray(users) ||
      users.length !== 1 ||
      typeof users[0].id !== "string"
    )
      throw new Error(
        "An approved existing Clerk test user was not uniquely found. No user will be created.",
      );
    return users[0].id;
  };
  const admin = await user(config.email);
  const member = await user(config.memberEmail);
  if (admin === member)
    throw new Error("Admin and Member must be distinct Clerk users.");
  for (const [org, expected] of [
    [
      config.organisationId,
      [
        [admin, "org:admin"],
        [member, "org:member"],
      ],
    ],
    [config.otherOrganisationId, [[admin, "org:admin"]]],
  ] as const) {
    const organisation = await read<{ id: string }>(`/organizations/${org}`);
    if (organisation.id !== org)
      throw new Error("Configured Clerk organisation does not exist.");
    const roles = new Map<string, string>();
    let offset = 0;
    let total: number;
    do {
      const page = await read<MembershipPage>(
        `/organizations/${org}/memberships?limit=100&offset=${offset}`,
      );
      if (
        !Array.isArray(page.data) ||
        !Number.isInteger(page.total_count) ||
        page.total_count > 10000
      )
        throw new Error(
          "Unable to validate Clerk memberships within the bounded preflight.",
        );
      for (const membership of page.data)
        roles.set(membership.public_user_data.user_id, membership.role);
      total = page.total_count;
      offset += 100;
    } while (offset < total);
    if (expected.some(([id, role]) => roles.get(id) !== role))
      throw new Error(
        "Approved test users do not have the required existing Admin/Member memberships. No memberships will be changed.",
      );
  }
}
