import { createMemoryHistory } from "@tanstack/react-router";
import { fireEvent, render, screen, within } from "@testing-library/react";
import axe from "axe-core";
import { signedInAuth } from "@karry/auth/testing";
import { createI18n } from "@karry/i18n";
import { App } from "../App";
import { fakeApi, site } from "../testing/fakeApi";
import { lastDays, type FuelDashboard, type IntervalPoint } from "./dashboardApi";

const reader = ["fuel.storages.read", "organization.sites.read"];
const nord = site();
const today = lastDays(1, new Date())[0] ?? "";
const month = `${today.slice(0, 7)}-01`;
const tank = "0192f0c1-0000-7000-8000-00000000aa01";
const machine = "0192f0c1-0000-7000-8000-00000000bb01";

const stolen: IntervalPoint = {
  assetId: machine, assetCode: "PEL-01", dispenseId: "d-2", storageId: tank, previousDispenseId: "d-1", previousStorageId: "elsewhere",
  at: `${today}T08:00:00Z`, litres: 300, usage: 10, meterKind: "hours", rate: 30, usual: 20, excessLitres: 100, estimated: false, anomaly: true,
};

const dashboard: FuelDashboard = {
  consumption: {
    rates: [{ assetType: "excavator", meterKind: "hours", litres: 500, usage: 20, rate: 25 }],
    months: [{ month, litres: 500, refuels: 2 }],
    intervals: [stolen],
    intervalCount: 1,
    topDeviations: [stolen],
    heat: [{ day: today, assetId: machine, assetCode: "PEL-01", litres: 300, anomaly: true }],
  },
  tanks: [{ storageId: tank, storageCode: "CUV-01", month, status: "reconciled", variance: 250, variancePercent: 5, toleranceLitres: 25, exceeds: true }],
};

async function renderPage(language: "fr" | "en" | "ar" | "emk" | "nqo" = "en", found: FuelDashboard = dashboard, permissions = reader) {
  const api = fakeApi({
    permissions, sites: [nord], fuelDashboard: found,
    storages: [{ id: tank, siteId: nord.id, code: "CUV-01", kind: "tank", product: "diesel", name: "Cuve", capacityLitres: 20000, status: "active", version: '"1"' }],
  });
  const i18n = await createI18n({ language, pseudo: false });
  const auth = await signedInAuth({ stepUp: true });
  render(<App i18n={i18n} auth={auth} api={api.client} history={createMemoryHistory({ initialEntries: ["/assets/fuel"] })} />);
  return { api, i18n };
}

describe("the fuel dashboard (US-P3-FUEL-08)", () => {
  it("shows the totals, the ranking and the tank, and links only a refuel whose storage the caller reads", async () => {
    await renderPage();

    const top = await screen.findByRole("table", { name: "Largest overuse" });
    expect(within(top).getByText("Above normal")).toBeInTheDocument();
    expect(await within(top).findAllByRole("link")).toHaveLength(1);
    expect(within(screen.getByRole("table", { name: "Tank variances" })).getByText("Beyond tolerance")).toBeInTheDocument();
    expect(screen.getByRole("img", { name: /1 intervals, 1 above normal/ })).toBeInTheDocument();
  });

  it("goes from a machine in the heatmap to its intervals", async () => {
    await renderPage();

    fireEvent.click(await screen.findByRole("button", { name: "PEL-01" }));

    expect(await screen.findByRole("table", { name: "One machine's refuels" })).toBeInTheDocument();
  });

  it("names each month, and marks a day above normal in words", async () => {
    await renderPage();

    const months = await screen.findByRole("table", { name: "Litres per month" });
    const named = new Intl.DateTimeFormat("en", { month: "long", year: "numeric", timeZone: "UTC" }).format(new Date(`${month}T00:00:00Z`));
    expect(within(months).getByText(named)).toBeInTheDocument();
    expect(screen.getByText(/300 L, above normal/)).toBeInTheDocument();
  });

  it("tells someone who may not read the storages", async () => {
    await renderPage("en", dashboard, ["organization.sites.read"]);

    expect(await screen.findByText("You do not have access to the fuel dashboard.")).toBeInTheDocument();
  });

  it("says when a period has nothing", async () => {
    await renderPage("en", { consumption: { rates: [], months: [], intervals: [], intervalCount: 0, topDeviations: [], heat: [] }, tanks: [] });

    expect(await screen.findByText("Nothing in this period.")).toBeInTheDocument();
  });

  it.each(["fr", "en", "ar", "emk", "nqo"] as const)("has no serious accessibility violation (%s)", async (language) => {
    const { i18n } = await renderPage(language);

    await screen.findByRole("table", { name: i18n.t("portal.fuel.dashboard.top") });

    expect((await axe.run(document.body, { rules: { "color-contrast": { enabled: false } } })).violations).toEqual([]);
  });
});
