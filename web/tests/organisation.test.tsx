import {
  act,
  fireEvent,
  render,
  screen,
  waitFor,
} from "@testing-library/react";
import { beforeEach, describe, expect, it, vi } from "vitest";
import type { ReactNode } from "react";
import { useQueryClient, type QueryClient } from "@tanstack/react-query";
import type {
  Api,
  OrganisationResponse,
  WalletOverview,
} from "@/lib/generated/api";
import { ApiError } from "@/lib/api";
import { Providers } from "@/components/Providers";
import DashboardPage from "@/app/dashboard/page";
import OnboardingPage from "@/app/onboarding/page";
import SettingsPage from "@/app/settings/page";

const { auth, getCurrent, createCurrent } = vi.hoisted(() => ({
  auth: {
    isLoaded: true,
    isSignedIn: true,
    userId: "user_a",
    sessionId: "session_a",
    orgId: "org_a",
    orgRole: "org:admin",
    getToken: vi.fn(async () => "test-session"),
  },
  getCurrent: vi.fn<Api<unknown>["organisations"]["getCurrentOrganisation"]>(),
  createCurrent:
    vi.fn<Api<unknown>["organisations"]["createCurrentOrganisation"]>(),
}));

vi.mock("@clerk/react", () => ({
  useAuth: () => auth,
  SignInButton: ({ children }: { children: ReactNode }) => children,
  OrganizationSwitcher: () => <button>Switch organisation</button>,
  CreateOrganization: () => <div>Create Clerk organisation</div>,
  OrganizationProfile: () => <div>Clerk organisation profile</div>,
  UserButton: () => <button>User account</button>,
  ClerkFailed: () => null,
}));
vi.mock("@/lib/use-api", () => ({
  useApi: () => ({
    reports: {
      getAllTimeOperating: async () => ({
        data: {
          revision: 1,
          baseCurrency: "XAF",
          operating: {
            income: "30.00",
            expenses: "12.00",
            profit: "18.00",
            realisedFx: "0.00",
          },
        },
      }),
      getWalletOverview: async () => ({
        data: {
          at: "2026-10-01T12:00:00Z",
          revision: 1,
          baseCurrency: "XAF",
          book: "0.00",
          marketValue: "0.00",
          unrealisedFx: "0.00",
          currencies: [],
        } satisfies WalletOverview,
      }),
    },
    organisations: {
      getCurrentOrganisation: getCurrent,
      createCurrentOrganisation: createCurrent,
    } satisfies Pick<
      Api<unknown>["organisations"],
      "getCurrentOrganisation" | "createCurrentOrganisation"
    >,
  }),
}));

const organisation: OrganisationResponse = {
  id: "organisation-a",
  clerkOrganisationId: "org_a",
  baseCurrency: "XAF",
  timeZone: "Africa/Douala",
};
type CurrentOrganisationResponse = Awaited<
  ReturnType<Api<unknown>["organisations"]["getCurrentOrganisation"]>
>;
function response(
  data: OrganisationResponse,
  status = 200,
): CurrentOrganisationResponse {
  // The generator declares a non-null error type, but successful responses carry null.
  return Object.assign(new Response(null, { status }), {
    data,
    error: null,
  }) as unknown as CurrentOrganisationResponse;
}
function deferred<T>() {
  let resolve!: (value: T) => void;
  const promise = new Promise<T>((done) => {
    resolve = done;
  });
  return { promise, resolve };
}
const missing = () =>
  new ApiError(404, "Not configured", "organisation_not_initialised");
const renderPage = (page: ReactNode = <DashboardPage />) =>
  render(<Providers>{page}</Providers>);

beforeEach(() => {
  vi.stubEnv("NEXT_PUBLIC_API_URL", "https://api.alizep.test");
  Object.assign(auth, {
    isLoaded: true,
    isSignedIn: true,
    userId: "user_a",
    sessionId: "session_a",
    orgId: "org_a",
    orgRole: "org:admin",
  });
  getCurrent.mockReset().mockResolvedValue(response(organisation));
  createCurrent.mockReset().mockResolvedValue(response(organisation, 201));
});

describe("organisation boundary", () => {
  it("waits for Clerk without requesting organisation data", () => {
    auth.isLoaded = false;
    renderPage();
    expect(screen.getByRole("status")).toHaveTextContent("Loading");
    expect(getCurrent).not.toHaveBeenCalled();
  });
  it("offers sign in without requesting organisation data", () => {
    auth.isSignedIn = false;
    renderPage();
    expect(screen.getByRole("button", { name: "Sign in" })).toBeInTheDocument();
    expect(getCurrent).not.toHaveBeenCalled();
  });
  it("offers Clerk organisation creation when no organisation is active", () => {
    auth.orgId = "";
    renderPage();
    expect(screen.getByText("Choose an organisation")).toBeInTheDocument();
    expect(screen.getByText("Create Clerk organisation")).toBeInTheDocument();
    expect(getCurrent).not.toHaveBeenCalled();
  });
  it("renders the actual member organisation read-only and forwards an AbortSignal", async () => {
    auth.orgRole = "org:member";
    renderPage();
    expect(await screen.findByText(organisation.id)).toBeInTheDocument();
    expect(screen.getByText("XAF")).toBeInTheDocument();
    expect(screen.getByText("Africa/Douala")).toBeInTheDocument();
    expect(
      screen.queryByRole("button", { name: "Save accounting settings" }),
    ).not.toBeInTheDocument();
    expect(getCurrent.mock.calls[0][0]?.signal).toBeInstanceOf(AbortSignal);
  });
  it("sets up accounting inline for the active Clerk organisation without creating a second entity", async () => {
    getCurrent.mockRejectedValue(missing());
    renderPage();
    const zone = await screen.findByRole("textbox", { name: /Time zone/ });
    expect(createCurrent).not.toHaveBeenCalled();
    expect(
      screen.queryByText("Create Clerk organisation"),
    ).not.toBeInTheDocument();
    fireEvent.change(zone, { target: { value: "Africa/Douala" } });
    fireEvent.click(
      screen.getByRole("button", { name: "Save accounting settings" }),
    );
    expect(await screen.findByText("View accounts")).toBeInTheDocument();
    expect(createCurrent).toHaveBeenCalledTimes(1);
    expect(createCurrent).toHaveBeenCalledWith(
      { baseCurrency: "XAF", timeZone: "Africa/Douala" },
      expect.objectContaining({ signal: expect.any(AbortSignal) }),
    );
  });
  it("does not grant members organisation-creation controls", async () => {
    auth.orgRole = "org:member";
    getCurrent.mockRejectedValue(missing());
    renderPage(<OnboardingPage />);
    expect(
      await screen.findByText(
        "An admin must set up accounting for this organisation.",
      ),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole("button", { name: "Save accounting settings" }),
    ).not.toBeInTheDocument();
  });
  it("fails closed for unknown roles", async () => {
    auth.orgRole = "org:unknown";
    getCurrent.mockRejectedValue(missing());
    renderPage(<OnboardingPage />);
    expect(
      await screen.findByText(
        "An admin must set up accounting for this organisation.",
      ),
    ).toBeInTheDocument();
    expect(createCurrent).not.toHaveBeenCalled();
  });
  it.each([
    [401, "unauthenticated", "Sign in again"],
    [403, "forbidden", "Access denied"],
    [404, "organisation_not_found", "Organisation unavailable"],
    [503, "dependency_unavailable", "Service temporarily unavailable"],
    [500, "internal_error", "Unable to load organisation"],
  ])("distinguishes HTTP %s from onboarding", async (status, code, title) => {
    getCurrent.mockRejectedValue(new ApiError(status, "Server error", code));
    renderPage();
    expect(await screen.findByRole("alert")).toHaveTextContent(title);
    expect(
      screen.queryByRole("button", { name: "Save accounting settings" }),
    ).not.toBeInTheDocument();
  });
  it("allows an explicit retry after a network failure", async () => {
    getCurrent.mockRejectedValueOnce(new TypeError("Failed to fetch"));
    renderPage();
    expect(await screen.findByRole("alert")).toHaveTextContent(
      "Unable to load organisation",
    );
    fireEvent.click(screen.getByRole("button", { name: "Try again" }));
    expect(await screen.findByText(organisation.id)).toBeInTheDocument();
    expect(getCurrent).toHaveBeenCalledTimes(2);
  });
  it("rejects an organisation response for another organisation", async () => {
    getCurrent.mockResolvedValue(
      response({ ...organisation, clerkOrganisationId: "org_other" }),
    );
    renderPage();
    expect(await screen.findByRole("alert")).toHaveTextContent(
      "Unable to load organisation",
    );
    expect(screen.queryByText(organisation.id)).not.toBeInTheDocument();
  });
});

describe("onboarding and settings", () => {
  it.each([
    [401, "Sign in again"],
    [403, "Access denied"],
    [503, "Service temporarily unavailable"],
  ])(
    "shows backend creation denial %s even for a browser admin",
    async (status, message) => {
      getCurrent.mockRejectedValue(missing());
      createCurrent.mockRejectedValue(new ApiError(status, "Denied"));
      renderPage(<OnboardingPage />);
      fireEvent.change(
        await screen.findByRole("textbox", { name: /Time zone/ }),
        { target: { value: "UTC" } },
      );
      fireEvent.click(
        screen.getByRole("button", { name: "Save accounting settings" }),
      );
      expect(await screen.findByRole("alert")).toHaveTextContent(message);
      expect(screen.getByRole("alert")).toHaveFocus();
      expect(
        screen.queryByRole("link", { name: "Open dashboard" }),
      ).not.toBeInTheDocument();
    },
  );
  it.each([200, 201])(
    "creates with typed settings and accepts %s",
    async (status) => {
      getCurrent.mockRejectedValue(missing());
      createCurrent.mockResolvedValue(response(organisation, status));
      renderPage(<OnboardingPage />);
      fireEvent.change(
        await screen.findByRole("textbox", { name: /Time zone/ }),
        { target: { value: "Africa/Douala" } },
      );
      fireEvent.click(
        screen.getByRole("button", { name: "Save accounting settings" }),
      );
      expect(
        await screen.findByRole("link", { name: "Open dashboard" }),
      ).toBeInTheDocument();
      expect(createCurrent).toHaveBeenCalledWith(
        { baseCurrency: "XAF", timeZone: "Africa/Douala" },
        expect.objectContaining({ signal: expect.any(AbortSignal) }),
      );
    },
  );
  it("shows conflicts without replacing organisation settings", async () => {
    getCurrent.mockRejectedValue(missing());
    createCurrent.mockRejectedValue(
      new ApiError(409, "Settings conflict", "organisation_conflict"),
    );
    renderPage(<OnboardingPage />);
    fireEvent.change(
      await screen.findByRole("textbox", { name: /Time zone/ }),
      { target: { value: "UTC" } },
    );
    fireEvent.click(
      screen.getByRole("button", { name: "Save accounting settings" }),
    );
    expect(await screen.findByRole("alert")).toHaveTextContent(
      "different settings",
    );
    expect(screen.getByRole("textbox", { name: /Time zone/ })).toHaveValue(
      "UTC",
    );
    expect(createCurrent).toHaveBeenCalledTimes(1);
  });
  it("shows validation errors as accessible field feedback", async () => {
    getCurrent.mockRejectedValue(missing());
    createCurrent.mockRejectedValue(
      new ApiError(400, "Invalid settings", "validation_failed", {
        timeZone: ["Choose an IANA time zone"],
      }),
    );
    renderPage(<OnboardingPage />);
    fireEvent.change(
      await screen.findByRole("textbox", { name: /Time zone/ }),
      { target: { value: "invalid" } },
    );
    fireEvent.click(
      screen.getByRole("button", { name: "Save accounting settings" }),
    );
    expect(
      await screen.findByText("Choose an IANA time zone"),
    ).toBeInTheDocument();
    expect(screen.getByRole("textbox", { name: /Time zone/ })).toHaveAttribute(
      "aria-invalid",
      "true",
    );
  });
  it("exposes Clerk management and read-only settings without key controls for members", async () => {
    auth.orgRole = "org:member";
    renderPage(<SettingsPage />);
    expect(
      await screen.findByText("Clerk organisation profile"),
    ).toBeInTheDocument();
    expect(screen.getByText("Integration keys")).toBeInTheDocument();
    expect(
      screen.queryByRole("button", { name: "Create API key" }),
    ).not.toBeInTheDocument();
  });
});

describe("identity isolation", () => {
  it("clears both cache types when a user signs out", async () => {
    let scopedClient: QueryClient | undefined;
    function Probe() {
      scopedClient = useQueryClient();
      return <DashboardPage />;
    }
    const view = renderPage(<Probe />);
    expect(await screen.findByText(organisation.id)).toBeInTheDocument();
    const previous = scopedClient!;
    previous
      .getMutationCache()
      .build(previous, { mutationKey: ["sensitive-mutation"] });
    expect(
      await screen.findByText("No active wallets in this organisation."),
    ).toBeInTheDocument();
    expect(await screen.findByText("18.00")).toHaveTextContent("18.00 XAF");
    expect(
      previous.getQueryState([
        "accounts",
        organisation.id,
        "all-time-operating",
        1,
      ])?.status,
    ).toBe("success");
    expect(
      previous.getQueryState(["accounts", organisation.id, "wallet-overview"])
        ?.status,
    ).toBe("success");
    expect(previous.getMutationCache().getAll()).toHaveLength(1);
    auth.isSignedIn = false;
    view.rerender(
      <Providers>
        <Probe />
      </Providers>,
    );
    expect(previous.getQueryCache().getAll()).toHaveLength(0);
    expect(previous.getMutationCache().getAll()).toHaveLength(0);
    expect(screen.queryByText("18.00")).not.toBeInTheDocument();
    expect(scopedClient).not.toBe(previous);
    expect(screen.queryByText(organisation.id)).not.toBeInTheDocument();
  });
  it("aborts A's pending query and never displays its late response in B", async () => {
    const pending = deferred<CurrentOrganisationResponse>();
    getCurrent.mockReturnValueOnce(pending.promise);
    const view = renderPage();
    await waitFor(() => expect(getCurrent).toHaveBeenCalledTimes(1));
    const signal = getCurrent.mock.calls[0][0]?.signal;
    auth.orgId = "org_b";
    getCurrent.mockResolvedValue(
      response({
        ...organisation,
        id: "organisation-b",
        clerkOrganisationId: "org_b",
      }),
    );
    view.rerender(
      <Providers>
        <DashboardPage />
      </Providers>,
    );
    expect(await screen.findByText("organisation-b")).toBeInTheDocument();
    expect(signal?.aborted).toBe(true);
    await act(async () => pending.resolve(response(organisation)));
    expect(screen.queryByText("organisation-a")).not.toBeInTheDocument();
  });
  it.each(["orgId", "userId"] as const)(
    "clears cached UI on %s change",
    async (field) => {
      const view = renderPage();
      expect(await screen.findByText("organisation-a")).toBeInTheDocument();
      auth[field] = `${field}_b`;
      getCurrent.mockReturnValue(new Promise(() => {}));
      view.rerender(
        <Providers>
          <DashboardPage />
        </Providers>,
      );
      expect(screen.queryByText("organisation-a")).not.toBeInTheDocument();
      expect(screen.getByRole("status")).toHaveTextContent(
        "Loading organisation",
      );
    },
  );
  it("clears draft and pending mutation state on switching organisations", async () => {
    getCurrent.mockRejectedValue(missing());
    const pending = deferred<CurrentOrganisationResponse>();
    createCurrent.mockReturnValue(pending.promise);
    const view = renderPage(<OnboardingPage />);
    fireEvent.change(
      await screen.findByRole("textbox", { name: /Time zone/ }),
      { target: { value: "Africa/Douala" } },
    );
    fireEvent.click(
      screen.getByRole("button", { name: "Save accounting settings" }),
    );
    await waitFor(() => expect(createCurrent).toHaveBeenCalledTimes(1));
    const signal = createCurrent.mock.calls[0][1]?.signal;
    auth.orgId = "org_b";
    view.rerender(
      <Providers>
        <OnboardingPage />
      </Providers>,
    );
    expect(
      await screen.findByRole("textbox", { name: /Time zone/ }),
    ).toHaveValue("");
    expect(signal?.aborted).toBe(true);
    await act(async () => pending.resolve(response(organisation)));
    expect(
      screen.queryByRole("link", { name: "Open dashboard" }),
    ).not.toBeInTheDocument();
    fireEvent.change(screen.getByRole("textbox", { name: /Time zone/ }), {
      target: { value: "UTC" },
    });
    expect(
      screen.getByRole("button", { name: "Save accounting settings" }),
    ).toBeEnabled();
  });
});
