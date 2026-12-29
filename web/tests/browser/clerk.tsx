import { useSyncExternalStore, type ReactNode } from "react";

// Browser fixture only: Vite aliases Clerk here; Next's production build never does.
const scenario = new URLSearchParams(window.location.search).get("scenario");
let auth = {
  isLoaded: scenario !== "loading",
  isSignedIn: scenario !== "signed-out",
  userId: "browser-user",
  sessionId: "browser-session",
  orgId: scenario === "no-org" ? "" : "org_browser",
  orgRole: scenario === "member" ? "org:member" : "org:admin",
  getToken: async () => "browser-test-token",
};
const listeners = new Set<() => void>();
function subscribe(listener: () => void) {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
}
export const useAuth = () => useSyncExternalStore(subscribe, () => auth);
export function OrganizationSwitcher() {
  return (
    <button
      onClick={() => {
        auth = { ...auth, orgId: "org_other" };
        listeners.forEach((listener) => listener());
      }}
    >
      Switch organisation (mock)
    </button>
  );
}
export const UserButton = () => <button>User account</button>;
export const SignOutButton = ({ children }: { children: ReactNode }) => (
  <div
    onClick={() => {
      auth = {
        ...auth,
        isSignedIn: false,
        userId: "",
        sessionId: "",
        orgId: "",
      };
      listeners.forEach((listener) => listener());
    }}
  >
    {children}
  </div>
);
export const ClerkFailed = () => null;
export const CreateOrganization = () => (
  <p>Clerk create-organisation component (mock)</p>
);
export const OrganizationProfile = () => (
  <p>Clerk organisation profile (mock)</p>
);
export const SignInButton = ({ children }: { children: ReactNode }) => children;
