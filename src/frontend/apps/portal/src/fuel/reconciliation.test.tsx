import { createMemoryHistory } from "@tanstack/react-router";
import { fireEvent, render, screen, within } from "@testing-library/react";
import axe from "axe-core";
import { signedInAuth } from "@karry/auth/testing";
import { createI18n } from "@karry/i18n";
import { App } from "../App";
import { fakeApi, site } from "../testing/fakeApi";
import type { Reconciliation, Storage } from "./api";

const tank: Storage = {
  id: "0192f0c1-0000-7000-8000-00000000f001", siteId: site().id, code: "T-01", kind: "tank", product: "diesel", name: "Cuve atelier",
  capacityLitres: 20000, meterSerial: null, status: "active", version: '"1"',
};

/** GE-16's shape: 8 000 L to start, 1 000 in, 160 out, 8 790 found: 50 L unaccounted for. */
const books = (exceeds: boolean): Reconciliation => ({
  storageId: tank.id, from: "2026-12-04", to: "2026-12-10", status: "reconciled", tolerancePercent: 0.5, dipUncertainty: 20, ruleEnabled: true,
  opening: { at: "2026-12-08T12:00:00Z", dipCm: 80, litres: 8000, source: "dip" },
  closing: { at: "2026-12-09T18:00:00Z", dipCm: 87.9, litres: 8790, source: "dip" },
  movements: { delivered: 1000, refuelled: 120, otherUses: 40 },
  result: { variance: 50, baseLitres: 160, variancePercent: 31.25, toleranceLitres: 0.8, exceeds },
});

async function renderStorage(reconciliation: Reconciliation | undefined, language: "fr" | "en" | "ar" | "emk" | "nqo" = "en") {
  const api = fakeApi({ permissions: ["fuel.storages.read", "organization.sites.read"], sites: [site()], storages: [tank], ...(reconciliation && { reconciliation }) });
  const i18n = await createI18n({ language, pseudo: false });
  const auth = await signedInAuth({ stepUp: true });
  render(<App i18n={i18n} auth={auth} api={api.client} history={createMemoryHistory({ initialEntries: [`/settings/fuel-storages/${tank.id}`] })} />);
  return { api, i18n };
}

describe("a storage's stock reconciliation (US-P3-FUEL-04)", () => {
  it("shows what was there, what moved, what is there and the gap, and says it is more than can be explained", async () => {
    await renderStorage(books(true));

    const table = await screen.findByRole("table", { name: "Stock reconciliation" });
    const row = (name: string) => within(table).getByText(name).closest("tr") ?? table;
    expect(within(row("Stock at the start")).getByText("8,000")).toBeInTheDocument();
    expect(within(row("Delivered (in)")).getByText("1,000")).toBeInTheDocument();
    expect(within(row("Refuelled (out)")).getByText("120")).toBeInTheDocument();
    expect(within(row("Other uses (out)")).getByText("40")).toBeInTheDocument();
    expect(within(row("Stock at the end")).getByText("8,790")).toBeInTheDocument();
    expect(within(row("Unaccounted for")).getByText("50")).toBeInTheDocument();
    expect(screen.getByText("More than can be explained")).toBeInTheDocument();
    expect(screen.getByText(/the dipstick tells 20 L/)).toBeInTheDocument();
  });

  it("says when the gap is within what can be measured", async () => {
    await renderStorage(books(false));

    expect(await screen.findByText("Within what can be measured")).toBeInTheDocument();
  });

  it("says there is nothing to start from, and asks the server nothing for a period it would refuse", async () => {
    const { api } = await renderStorage(undefined);
    expect(await screen.findByText(/there is no stock to start from/)).toBeInTheDocument();
    const asked = () => api.requests().filter((r) => r.path.endsWith("/reconciliation")).length;
    const before = asked();

    fireEvent.change(screen.getByLabelText("From"), { target: { value: "2020-01-01" } });

    expect(await screen.findByRole("alert")).toHaveTextContent("Choose 1 to 31 days");
    expect(asked()).toBe(before);
  });

  it.each(["fr", "en", "ar", "emk", "nqo"] as const)("has no serious accessibility violation with the books shown (%s)", async (language) => {
    const { i18n } = await renderStorage(books(true), language);

    await screen.findByRole("table", { name: i18n.t("portal.fuel.reconciliation") });
    expect((await axe.run(document.body, { rules: { "color-contrast": { enabled: false } } })).violations).toEqual([]);
  });
});
