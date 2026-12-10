import { createMemoryHistory } from "@tanstack/react-router";
import { vi } from "vitest";
import { fireEvent, render, screen, within } from "@testing-library/react";
import axe from "axe-core";
import { signedInAuth } from "@karry/auth/testing";
import { createI18n } from "@karry/i18n";
import { App } from "../App";
import { fakeApi, site } from "../testing/fakeApi";
import { periodDays, type Dashboard, type Leaderboard } from "./dashboardApi";

const reader = ["integrity.flags.read", "organization.sites.read"];
const executive = [...reader, "integrity.leaderboard.read"];
const nord = site();
const today = periodDays(30, new Date()).at(-1) ?? "";

const dashboard: Dashboard = {
  open: [
    { rule: "RULE-FO-01", severity: "high", count: 2 },
    { rule: "RULE-FUEL-05", severity: "high", count: 3 },
    { rule: "RULE-WB-02", severity: "medium", count: 4 },
    { rule: "RULE-WB-05", severity: "high", count: 1 },
  ],
  trend: [{ day: today, rule: "RULE-FUEL-05", opened: 3 }],
  counts: [{ tile: "overdue_reviews", count: 6 }, { tile: "reversals", count: 2 }, { tile: "unsynced_devices", count: 1 }],
};

const boards: Leaderboard[] = [
  { board: "sites", rows: [{ key: nord.id, name: null, total: 9, flagged: 5 }] },
  { board: "weighmasters", rows: [{ key: "w-1", name: "Mariama Bah", total: 40, flagged: 3 }] },
  { board: "controllers", rows: [] },
];

async function renderAt(path: string, permissions: string[], language: "fr" | "en" | "ar" | "emk" | "nqo" = "en") {
  const api = fakeApi({ permissions, sites: [nord], dashboard, boards });
  const i18n = await createI18n({ language, pseudo: false });
  const auth = await signedInAuth({ stepUp: true });
  render(<App i18n={i18n} auth={auth} api={api.client} history={createMemoryHistory({ initialEntries: [path] })} />);
  return { api, i18n };
}

/** The tile of that label: the label, its figure and its link. */
async function tile(label: string): Promise<HTMLElement> {
  const holder = (await screen.findByText(label)).parentElement;
  if (!holder) {
    throw new Error(`No tile labelled ${label}.`);
  }

  return holder;
}

describe("the integrity dashboard (US-P3-INT-01)", () => {
  it("counts the open flags by severity and kind, and each module's own numbers", async () => {
    await renderAt("/assets/integrity/dashboard", reader);

    expect(await within(await tile("Open, high")).findByText("6")).toBeInTheDocument();
    expect(within(await tile("Ticket flags")).getByText("5")).toBeInTheDocument();
    expect(within(await tile("Reviews overdue")).getByText("6")).toBeInTheDocument();
    expect(within(await tile("Fuel use above normal")).getByRole("link", { name: "See the flags" })).toHaveAttribute("href", "/assets/integrity?rule=RULE-FUEL-05");
    expect(await screen.findByRole("img", { name: "3 opened in the last 30 days" })).toBeInTheDocument();
  });

  it("shows no ranking, and asks for none, without the leaderboard permission", async () => {
    const { api } = await renderAt("/assets/integrity/dashboard", reader);

    await screen.findByRole("table", { name: "Flags opened" });
    expect(screen.queryByRole("heading", { name: "Weighmasters" })).not.toBeInTheDocument();
    expect(api.requests().some((r) => r.path.endsWith("/leaderboard"))).toBe(false);
  });

  it("ranks sites and weighmasters by name for those allowed", async () => {
    await renderAt("/assets/integrity/dashboard", executive);

    expect(await within(await screen.findByRole("table", { name: "Sites" })).findByText(nord.name)).toBeInTheDocument();
    expect(within(screen.getByRole("table", { name: "Weighmasters" })).getByText("Mariama Bah")).toBeInTheDocument();
  });

  it("opens the flag list filtered on the rule a tile counts", async () => {
    const { api } = await renderAt("/assets/integrity?rule=RULE-FUEL-05", reader);

    expect(await screen.findByRole("heading", { level: 1, name: "Integrity flags" })).toBeInTheDocument();
    await vi.waitFor(() => { expect(api.requests().some((r) => r.path.endsWith("/integrity/flags") && (r.query ?? "").includes("rule=RULE-FUEL-05"))).toBe(true); });
  });

  it("leads from the fuel anomaly tile to the flag, its two refuels and the machine (demo step 4)", async () => {
    const flag = {
      id: "0192f0c1-0000-7000-8000-00000000f005", rule: "RULE-FUEL-05", severity: "high", subject: { type: "fuel_dispense", id: "d-2" },
      key: "consumption", siteId: nord.id, related: [], evidence: [], openedAt: "2026-12-05T08:00:00Z", closedAt: null, closeReason: null,
      details: {
        asset: "CAM-2", meterKind: "km", rate: "0.8", expected: "0.5", percent: "60", source: "asset", samples: "9", estimated: "no",
        assetId: "machine-1", storageId: "tank-1", previousStorageId: "bowser-1",
      },
    };
    const api = fakeApi({ permissions: reader, sites: [nord], dashboard, integrityFlags: [flag] });
    const i18n = await createI18n({ language: "en", pseudo: false });
    render(<App i18n={i18n} auth={await signedInAuth({ stepUp: true })} api={api.client} history={createMemoryHistory({ initialEntries: ["/assets/integrity/dashboard"] })} />);

    fireEvent.click(within(await tile("Fuel use above normal")).getByRole("link", { name: "See the flags" }));

    expect(await screen.findByRole("link", { name: "Open the storage" })).toHaveAttribute("href", "/settings/fuel-storages/tank-1");
    expect(screen.getByRole("link", { name: "Open the previous refuel's storage" })).toHaveAttribute("href", "/settings/fuel-storages/bowser-1");
    expect(screen.getByRole("link", { name: "Open the machine" })).toHaveAttribute("href", "/assets/machine-1");
  });

  it.each(["fr", "en", "ar", "emk", "nqo"] as const)("has no serious accessibility violation (%s)", async (language) => {
    const { i18n } = await renderAt("/assets/integrity/dashboard", executive, language);

    await screen.findByRole("table", { name: i18n.t("portal.integrity.dashboard.board.weighmasters") });
    await screen.findByRole("img");
    expect((await axe.run(document.body, { rules: { "color-contrast": { enabled: false } } })).violations).toEqual([]);
  });
});
