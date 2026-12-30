import {
  act,
  fireEvent,
  render,
  screen,
  waitFor,
  within,
} from "@testing-library/react";
import {
  QueryClient,
  QueryClientProvider,
  useQueryClient,
} from "@tanstack/react-query";
import { beforeEach, expect, it, vi } from "vitest";
import type { ReactNode } from "react";
import { ApiKeyManager } from "@/components/ApiKeyManager";
import { Providers } from "@/components/Providers";
import SettingsPage from "@/app/settings/page";
import type {
  ApiKeySummary,
  CreatedApiKeyResponse,
  OrganisationResponse,
} from "@/lib/generated/api";

const { auth } = vi.hoisted(() => ({
  auth: {
    isLoaded: true,
    isSignedIn: true,
    userId: "user_a",
    sessionId: "session_a",
    orgId: "org_a",
    orgRole: "org:admin",
    getToken: vi.fn(async () => "test-session"),
  },
}));
vi.mock("@clerk/react", () => ({
  useAuth: () => auth,
  OrganizationProfile: () => <p>Organisation profile fixture</p>,
  SignInButton: ({ children }: { children: ReactNode }) => children,
  CreateOrganization: () => <p>Create organisation fixture</p>,
}));
const first = "11111111-1111-4111-8111-111111111111";
const second = "22222222-2222-4222-8222-222222222222";
const token = "not-a-credential-test-display-only";
const key: ApiKeySummary = {
  id: "33333333-3333-4333-8333-333333333333",
  name: "Order sender",
  scopes: ["financial:read"],
  createdAt: "2026-10-07T10:00:00Z",
  revokedAt: null,
};
const created: CreatedApiKeyResponse = { key, token };
const organisation: OrganisationResponse = {
  id: first,
  clerkOrganisationId: "org_a",
  baseCurrency: "XAF",
  timeZone: "Africa/Douala",
};
const json = (data: unknown, status = 200) =>
  new Response(JSON.stringify(data), { status });
const fetchMock = vi.fn<typeof fetch>();
const clipboard = vi.fn<(text: string) => Promise<void>>();
let keys: ApiKeySummary[];
beforeEach(() => {
  Object.assign(auth, {
    isLoaded: true,
    isSignedIn: true,
    userId: "user_a",
    sessionId: "session_a",
    orgId: "org_a",
    orgRole: "org:admin",
  });
  auth.getToken.mockClear();
  vi.stubEnv("NEXT_PUBLIC_API_URL", "https://api.alizep.test");
  keys = [];
  fetchMock.mockReset().mockImplementation(async (input, init) => {
    if (String(input).endsWith("/current"))
      return json({ ...organisation, clerkOrganisationId: auth.orgId });
    if (init?.method === "POST") {
      keys = [key];
      return json(created, 201);
    }
    if (init?.method === "DELETE") {
      keys = [{ ...key, revokedAt: "2026-10-07T11:00:00Z" }];
      return new Response(null, { status: 204 });
    }
    return json(keys);
  });
  vi.stubGlobal("fetch", fetchMock);
  clipboard.mockReset().mockResolvedValue();
  Object.defineProperty(navigator, "clipboard", {
    configurable: true,
    value: { writeText: clipboard },
  });
});
function mount(organisationId = first) {
  const client = new QueryClient({
    defaultOptions: { queries: { retry: false } },
  });
  const wrap = (id: string) => (
    <QueryClientProvider client={client}>
      <ApiKeyManager organisationId={id} />
    </QueryClientProvider>
  );
  const view = render(wrap(organisationId));
  return { client, ...view, change: (id: string) => view.rerender(wrap(id)) };
}
async function submit() {
  await screen.findByLabelText(/Key name/);
  fireEvent.change(screen.getByLabelText(/Key name/), {
    target: { value: "Order sender" },
  });
  fireEvent.click(screen.getByLabelText("Read financial data"));
  fireEvent.click(screen.getByRole("button", { name: "Create API key" }));
}
const writes = (method: string) =>
  fetchMock.mock.calls.filter(([, init]) => init?.method === method);
function deferred<T>() {
  let resolve!: (value: T) => void;
  const promise = new Promise<T>((done) => {
    resolve = done;
  });
  return { promise, resolve };
}

it("validates absent name and scopes without a request", async () => {
  mount();
  expect(
    await screen.findByText("No integration keys yet."),
  ).toBeInTheDocument();
  fireEvent.click(screen.getByRole("button", { name: "Create API key" }));
  expect(
    screen.getByText("Use a name of 1 to 100 characters."),
  ).toBeInTheDocument();
  expect(screen.getByText("Select at least one scope.")).toBeInTheDocument();
  expect(screen.getByLabelText(/Key name/)).toHaveAttribute(
    "aria-invalid",
    "true",
  );
  expect(writes("POST")).toHaveLength(0);
});
it("creates via the real adapter, shows once, copies explicitly, dismisses and caches metadata only", async () => {
  const { client, unmount } = mount();
  await submit();
  expect(await screen.findByLabelText("New API key")).toHaveValue(token);
  expect(
    screen.getByText("Copy this key now. It will not be shown again."),
  ).toBeInTheDocument();
  expect(clipboard).not.toHaveBeenCalled();
  expect(writes("POST")).toHaveLength(1);
  const [url, init] = writes("POST")[0];
  expect(url).toBe(
    `https://api.alizep.test/v1/organisations/${first}/api-keys`,
  );
  expect(JSON.parse(String(init?.body))).toEqual({
    name: "Order sender",
    scopes: ["financial:read"],
  });
  expect(init?.signal).toBeInstanceOf(AbortSignal);
  expect(init?.cache).toBe("no-store");
  fireEvent.click(screen.getByRole("button", { name: "Copy key" }));
  await screen.findByText("Key copied.");
  expect(clipboard).toHaveBeenCalledExactlyOnceWith(token);
  expect(JSON.stringify(client.getQueryCache().getAll())).not.toContain(token);
  expect(client.getMutationCache().getAll()).toHaveLength(0);
  expect(JSON.stringify(localStorage)).not.toContain(token);
  expect(JSON.stringify(sessionStorage)).not.toContain(token);
  expect(window.location.href).not.toContain(token);
  fireEvent.click(screen.getByRole("button", { name: "Dismiss key" }));
  expect(screen.queryByLabelText("New API key")).not.toBeInTheDocument();
  unmount();
  mount();
  expect(await screen.findByText("Order sender")).toBeInTheDocument();
  expect(screen.queryByLabelText("New API key")).not.toBeInTheDocument();
});
it("clears synchronously when the organisation prop changes in the same query provider", async () => {
  const view = mount();
  await submit();
  await screen.findByLabelText("New API key");
  view.change(second);
  expect(screen.queryByLabelText("New API key")).not.toBeInTheDocument();
  view.change(first);
  expect(screen.queryByLabelText("New API key")).not.toBeInTheDocument();
});
it("rejects late old-organisation creation responses, including switching back", async () => {
  const pending = deferred<Response>();
  const view = mount();
  await screen.findByText("No integration keys yet.");
  fetchMock.mockImplementationOnce(() => pending.promise);
  await submit();
  await waitFor(() => expect(writes("POST")).toHaveLength(1));
  expect(screen.getByRole("button", { name: "Create API key" })).toBeDisabled();
  fireEvent.click(screen.getByRole("button", { name: "Create API key" }));
  expect(writes("POST")).toHaveLength(1);
  const signal = writes("POST")[0][1]?.signal;
  view.change(second);
  expect(signal?.aborted).toBe(true);
  view.change(first);
  await act(async () => {
    pending.resolve(json(created, 201));
  });
  expect(screen.queryByLabelText("New API key")).not.toBeInTheDocument();
});
it.each([
  ["logout", { isSignedIn: false }],
  ["user", { userId: "user_b" }],
  ["session", { sessionId: "session_b" }],
  ["organisation", { orgId: "org_b" }],
  ["role", { orgRole: "org:member" }],
])(
  "clears secrets on %s with real Providers and OrganisationBoundary",
  async (_, change) => {
    let client!: QueryClient;
    function Probe() {
      client = useQueryClient();
      return <SettingsPage />;
    }
    const view = render(
      <Providers>
        <Probe />
      </Providers>,
    );
    await submit();
    await screen.findByLabelText("New API key");
    const oldClient = client;
    Object.assign(auth, change);
    view.rerender(
      <Providers>
        <Probe />
      </Providers>,
    );
    expect(screen.queryByLabelText("New API key")).not.toBeInTheDocument();
    expect(oldClient.getQueryCache().getAll()).toHaveLength(0);
  },
);
it.each(["org:member", "org:unknown"])(
  "omits management for %s through actual settings boundary",
  async (role) => {
    auth.orgRole = role;
    render(
      <Providers>
        <SettingsPage />
      </Providers>,
    );
    expect(await screen.findByText(first)).toBeInTheDocument();
    expect(
      screen.getByText("Only organisation admins can manage integration keys."),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole("button", { name: "Create API key" }),
    ).not.toBeInTheDocument();
    expect(
      fetchMock.mock.calls.filter(([url]) => String(url).includes("/api-keys")),
    ).toHaveLength(0);
  },
);
it.each([{}, { token: "", key }, { token: 42, key }])(
  "rejects an invalid creation body %j",
  async (body) => {
    mount();
    await screen.findByText("No integration keys yet.");
    fetchMock.mockImplementationOnce(async () => json(body, 201));
    await submit();
    expect(await screen.findByRole("alert")).toHaveTextContent(
      "Unable to create API key",
    );
    expect(screen.queryByLabelText("New API key")).not.toBeInTheDocument();
  },
);
it("shows server field errors, does not retry or show success, and allows recovery", async () => {
  mount();
  await screen.findByText("No integration keys yet.");
  fetchMock.mockImplementationOnce(async () =>
    json(
      {
        title: "Validation failed",
        errors: {
          name: ["Choose another name."],
          scopes: ["Scope unavailable."],
        },
      },
      400,
    ),
  );
  await submit();
  await screen.findByText("Choose another name.");
  expect(screen.getByText("Scope unavailable.")).toBeInTheDocument();
  expect(screen.queryByLabelText("New API key")).not.toBeInTheDocument();
  expect(writes("POST")).toHaveLength(1);
  fireEvent.click(screen.getByRole("button", { name: "Create API key" }));
  await screen.findByLabelText("New API key");
});
it("recovers from list failure and never renders a list token", async () => {
  fetchMock.mockResolvedValueOnce(json({ title: "Unavailable" }, 503));
  mount();
  expect(await screen.findByRole("alert")).toHaveTextContent(
    "Unable to load integration keys",
  );
  keys = [key];
  fetchMock.mockResolvedValueOnce(json([{ ...key, token }]));
  fireEvent.click(screen.getByRole("button", { name: "Retry key list" }));
  await screen.findByText("Order sender");
  expect(screen.queryByLabelText("New API key")).not.toBeInTheDocument();
  expect(screen.queryByText(token)).not.toBeInTheDocument();
});
it("reports clipboard failure without automatic copying", async () => {
  clipboard.mockRejectedValue(new Error("denied"));
  mount();
  await submit();
  await screen.findByLabelText("New API key");
  fireEvent.click(screen.getByRole("button", { name: "Copy key" }));
  expect(await screen.findByRole("alert")).toHaveTextContent("Could not copy");
  expect(screen.getByLabelText("New API key")).toHaveValue(token);
});
it("confirms revocation, preserves history, clears the displayed revoked secret and refreshes metadata", async () => {
  mount();
  await submit();
  await screen.findByLabelText("New API key");
  fireEvent.click(
    await screen.findByRole("button", { name: "Revoke Order sender" }),
  );
  let dialog = screen.getByRole("dialog", { name: "Revoke API key?" });
  expect(writes("DELETE")).toHaveLength(0);
  fireEvent.click(within(dialog).getByRole("button", { name: "Cancel" }));
  await waitFor(() =>
    expect(screen.queryByRole("dialog")).not.toBeInTheDocument(),
  );
  expect(writes("DELETE")).toHaveLength(0);
  fireEvent.click(screen.getByRole("button", { name: "Revoke Order sender" }));
  dialog = screen.getByRole("dialog", { name: "Revoke API key?" });
  fireEvent.click(within(dialog).getByRole("button", { name: "Revoke key" }));
  expect(await screen.findByText("Revoked")).toBeInTheDocument();
  expect(screen.getByText("Order sender")).toBeInTheDocument();
  expect(screen.queryByLabelText("New API key")).not.toBeInTheDocument();
  expect(writes("DELETE")[0][0]).toBe(
    `https://api.alizep.test/v1/organisations/${first}/api-keys/${key.id}`,
  );
  expect(
    screen.queryByRole("button", { name: "Revoke Order sender" }),
  ).not.toBeInTheDocument();
});
it("reports revoke failure and disables duplicate pending confirmation", async () => {
  keys = [key];
  mount();
  fireEvent.click(
    await screen.findByRole("button", { name: "Revoke Order sender" }),
  );
  const pending = deferred<Response>();
  fetchMock.mockImplementationOnce(() => pending.promise);
  fireEvent.click(screen.getByRole("button", { name: "Revoke key" }));
  await waitFor(() => expect(writes("DELETE")).toHaveLength(1));
  expect(screen.getByRole("button", { name: "Revoke key" })).toBeDisabled();
  await act(async () => {
    pending.resolve(json({ title: "Unavailable" }, 503));
  });
  expect(await screen.findByRole("alert")).toHaveTextContent(
    "Unable to revoke API key",
  );
  expect(screen.getByRole("button", { name: "Revoke key" })).toBeEnabled();
  expect(writes("DELETE")).toHaveLength(1);
});
it.each([
  { isLoaded: false },
  { isSignedIn: false },
  { userId: "" },
  { orgId: "" },
])("does not request metadata with absent identity %#", (change) => {
  Object.assign(auth, change);
  mount();
  expect(screen.queryByLabelText(/Key name/)).not.toBeInTheDocument();
  expect(fetchMock).not.toHaveBeenCalled();
});
it("does not request metadata with absent organisation ID", () => {
  mount("");
  expect(fetchMock).not.toHaveBeenCalled();
});
it.each([401, 403, 503])(
  "shows creation failure HTTP %s without retry or success",
  async (status) => {
    mount();
    await screen.findByText("No integration keys yet.");
    fetchMock.mockResolvedValueOnce(json({ title: "Denied" }, status));
    await submit();
    expect(await screen.findByRole("alert")).toHaveTextContent(
      "Unable to create API key",
    );
    expect(screen.queryByLabelText("New API key")).not.toBeInTheDocument();
    expect(writes("POST")).toHaveLength(1);
  },
);
it("ignores a pending response after logout through the real Providers lifecycle", async () => {
  const view = render(
    <Providers>
      <SettingsPage />
    </Providers>,
  );
  await screen.findByText("No integration keys yet.");
  const pending = deferred<Response>();
  fetchMock.mockImplementationOnce(() => pending.promise);
  await submit();
  await waitFor(() => expect(writes("POST")).toHaveLength(1));
  auth.isSignedIn = false;
  view.rerender(
    <Providers>
      <SettingsPage />
    </Providers>,
  );
  expect(writes("POST")[0][1]?.signal?.aborted).toBe(true);
  await act(async () => pending.resolve(json(created, 201)));
  expect(screen.getByRole("button", { name: "Sign in" })).toBeInTheDocument();
  expect(screen.queryByLabelText("New API key")).not.toBeInTheDocument();
});
it("supports write-only scope without silently granting read access", async () => {
  mount();
  fireEvent.change(await screen.findByLabelText(/Key name/), {
    target: { value: "  Writer  " },
  });
  fireEvent.click(screen.getByLabelText("Write financial data"));
  fireEvent.click(screen.getByRole("button", { name: "Create API key" }));
  await screen.findByLabelText("New API key");
  expect(JSON.parse(String(writes("POST")[0][1]?.body))).toEqual({
    name: "Writer",
    scopes: ["financial:write"],
  });
});
