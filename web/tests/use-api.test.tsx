import { act, renderHook } from "@testing-library/react";
import { beforeEach, expect, it, vi } from "vitest";
import { useApi, validateApiUrl } from "@/lib/use-api";
import { StrictMode, type ReactNode } from "react";

const { auth } = vi.hoisted(() => ({
  auth: {
    isLoaded: true,
    isSignedIn: true,
    userId: "user_a",
    orgId: "org_a",
    getToken: vi
      .fn<
        (options?: {
          organizationId?: string;
          skipCache: boolean;
        }) => Promise<string>
      >()
      .mockResolvedValue("token-a"),
  },
}));
vi.mock("@clerk/react", () => ({ useAuth: () => auth }));

beforeEach(() => {
  vi.stubEnv("NEXT_PUBLIC_API_URL", "https://api.alizep.test");
  auth.userId = "user_a";
  auth.orgId = "org_a";
  auth.getToken.mockReset().mockResolvedValue("token-a");
});

it.each([
  "",
  "relative",
  "ftp://api.test",
  "https://user:pass@api.test",
  "https://api.test?x=1",
  "https://api.test#x",
  "https://api.test?",
  "https://api.test#",
  "http://remote.test",
])("rejects invalid API configuration: %s", (value) => {
  expect(() => validateApiUrl(value)).toThrow("NEXT_PUBLIC_API_URL");
});
it("permits an explicit local development URL and removes trailing slash", () => {
  expect(validateApiUrl("http://localhost:5000/")).toBe(
    "http://localhost:5000",
  );
  expect(validateApiUrl("https://api.test/")).toBe("https://api.test");
});
it("gets explicitly scoped, fresh tokens and preserves types/headers/abort", async () => {
  const fetcher = vi.spyOn(globalThis, "fetch").mockResolvedValue(
    Response.json({
      clerkUserId: "user_a",
      activeClerkOrganisationId: "org_a",
      role: "admin",
    }),
  );
  const { result } = renderHook(useApi);
  const controller = new AbortController();
  const response = await result.current.identity.getMe({
    signal: controller.signal,
    headers: new Headers({ "X-Request-Id": "request-a" }),
  });
  expect(response.data.clerkUserId).toBe("user_a");
  expect(auth.getToken).toHaveBeenCalledWith({
    organizationId: "org_a",
    skipCache: true,
  });
  expect(
    new Headers(fetcher.mock.calls[0][1]?.headers).get("X-Request-Id"),
  ).toBe("request-a");
  controller.abort();
  expect(fetcher.mock.calls[0][1]?.signal?.aborted).toBe(true);
});
it("does not send an old request when its token arrives after an identity change", async () => {
  let resolve!: (token: string) => void;
  auth.getToken.mockReturnValueOnce(
    new Promise((done) => {
      resolve = done;
    }),
  );
  const fetcher = vi.spyOn(globalThis, "fetch");
  const { result, rerender } = renderHook(useApi);
  const old = result.current;
  const request = old.identity.getMe();
  const rejection = expect(request).rejects.toMatchObject({
    name: "AbortError",
  });
  auth.orgId = "org_b";
  rerender();
  await act(async () => resolve("old-token"));
  await rejection;
  expect(fetcher).not.toHaveBeenCalled();
  expect(result.current).not.toBe(old);
  fetcher.mockResolvedValue(Response.json({}));
  await result.current.identity.getMe();
  expect(auth.getToken).toHaveBeenLastCalledWith({
    organizationId: "org_b",
    skipCache: true,
  });
});
it("rejects future calls on an unmounted client", async () => {
  const fetcher = vi
    .spyOn(globalThis, "fetch")
    .mockResolvedValue(Response.json({}));
  const { result, unmount } = renderHook(useApi);
  const old = result.current;
  await old.identity.getMe();
  unmount();
  await expect(old.identity.getMe()).rejects.toMatchObject({
    name: "AbortError",
  });
  expect(fetcher).toHaveBeenCalledTimes(1);
});

it("remains usable after StrictMode's effect replay", async () => {
  vi.spyOn(globalThis, "fetch").mockResolvedValue(Response.json({}));
  const wrapper = ({ children }: { children: ReactNode }) => (
    <StrictMode>{children}</StrictMode>
  );
  const { result } = renderHook(useApi, { wrapper });
  await expect(result.current.identity.getMe()).resolves.toMatchObject({
    status: 200,
  });
});

it("aborts an in-flight mutation when the user changes", async () => {
  let signal: AbortSignal | null | undefined;
  const fetcher = vi
    .spyOn(globalThis, "fetch")
    .mockImplementation(async (_input, init) => {
      signal = init?.signal;
      return new Promise<Response>((_resolve, reject) => {
        signal?.addEventListener("abort", () => reject(signal?.reason), {
          once: true,
        });
      });
    });
  const { result, rerender } = renderHook(useApi);
  const pending = result.current.organisations.createCurrentOrganisation({
    baseCurrency: "XAF",
    timeZone: "UTC",
  });
  const rejection = expect(pending).rejects.toMatchObject({
    name: "AbortError",
  });
  await act(async () => {
    await Promise.resolve();
  });
  expect(fetcher).toHaveBeenCalledTimes(1);
  auth.userId = "user_b";
  rerender();
  expect(signal?.aborted).toBe(true);
  await rejection;
});

it.each(["identity", "unmount"] as const)(
  "preserves %s cancellation with a generated token through response-body reads",
  async (change) => {
    let signal: AbortSignal;
    const read = vi.fn(
      () =>
        new Promise<never>((_resolve, reject) => {
          signal.addEventListener("abort", () => reject(signal.reason), {
            once: true,
          });
        }),
    );
    vi.spyOn(globalThis, "fetch").mockImplementation(async (_input, init) => {
      signal = init!.signal!;
      const response = Response.json({});
      const body = response.clone();
      vi.spyOn(body, "json").mockImplementation(read);
      vi.spyOn(response, "clone").mockReturnValue(body);
      return response;
    });
    const { result, rerender, unmount } = renderHook(useApi);
    const api = result.current;
    const pending = api.identity.getMe({
      signal: new AbortController().signal,
      cancelToken: "lifecycle",
    });
    const rejection = expect(pending).rejects.toMatchObject({
      name: "AbortError",
    });
    await vi.waitFor(() => expect(read).toHaveBeenCalledOnce());
    if (change === "identity") {
      auth.userId = "user_b";
      rerender();
    } else unmount();
    expect(signal!.aborted).toBe(true);
    await rejection;
    const abort = vi.spyOn(AbortController.prototype, "abort");
    api.abortRequest("lifecycle");
    expect(abort).not.toHaveBeenCalled();
  },
);
