import { clerkSetup } from "@clerk/testing/playwright";
import { liveClerkConfig, validateLiveResources } from "./live-clerk-config";

export default async function setup() {
  const config = liveClerkConfig();
  await validateLiveResources(config, async <T>(path: string): Promise<T> => {
    const response = await fetch(`https://api.clerk.com/v1${path}`, {
      headers: { Authorization: `Bearer ${config.secretKey}` },
      redirect: "error",
      signal: AbortSignal.timeout(15000),
    });
    if (!response.ok)
      throw new Error(
        `Clerk development-resource preflight failed (HTTP ${response.status}).`,
      );
    return response.json() as Promise<T>;
  });
  await clerkSetup({
    publishableKey: config.publishableKey,
    secretKey: config.secretKey,
    dotenv: false,
  });
}
