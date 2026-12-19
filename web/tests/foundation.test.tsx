import { render, screen } from "@testing-library/react";
import { describe, expect, it, vi } from "vitest";
import type { ReactNode } from "react";
import Home from "@/app/page";
import { AppShell } from "@/components/AppShell";

vi.mock("@clerk/react", () => ({
  useAuth: () => ({ isLoaded: true, isSignedIn: false }),
  SignInButton: ({ children }: { children: ReactNode }) => children,
  ClerkFailed: () => null,
}));

describe("static foundation", () => {
  it("shows an accessible public sign-in shell without invented financial data", () => {
    render(
      <AppShell>
        <Home />
      </AppShell>,
    );
    expect(screen.getByRole("main")).toBeInTheDocument();
    expect(
      screen.getByRole("heading", { level: 1, name: "Alizep" }),
    ).toBeVisible();
    expect(screen.getByRole("button", { name: "Sign in" })).toBeVisible();
    expect(
      screen.getByRole("link", { name: "Skip to content" }),
    ).toHaveAttribute("href", "#main-content");
  });
});
