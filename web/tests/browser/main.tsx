import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import Home from "@/app/page";
import AccountsPage from "@/app/accounts/page";
import RatesPage from "@/app/rates/page";
import TransactionsPage from "@/app/transactions/page";
import ReportsPage from "@/app/reports/page";
import DashboardPage from "@/app/dashboard/page";
import OnboardingPage from "@/app/onboarding/page";
import SettingsPage from "@/app/settings/page";
import { AppShell } from "@/components/AppShell";
import { Providers } from "@/components/Providers";
import "@/app/globals.css";

const page = new URLSearchParams(window.location.search).get("page");
const content =
  page === "reports" ? (
    <ReportsPage />
  ) : page === "transactions" ? (
    <TransactionsPage />
  ) : page === "rates" ? (
    <RatesPage />
  ) : page === "accounts" ? (
    <AccountsPage />
  ) : page === "onboarding" ? (
    <OnboardingPage />
  ) : page === "settings" ? (
    <SettingsPage />
  ) : page === "home" ? (
    <Home />
  ) : (
    <DashboardPage />
  );
createRoot(document.getElementById("root")!).render(
  <StrictMode>
    <Providers>
      <AppShell>{content}</AppShell>
    </Providers>
  </StrictMode>,
);
