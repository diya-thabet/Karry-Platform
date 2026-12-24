import { createMemoryHistory } from "@tanstack/react-router";
import { fireEvent, render, screen, waitFor } from "@testing-library/react";
import axe from "axe-core";
import { signedInAuth } from "@karry/auth/testing";
import { createI18n } from "@karry/i18n";
import { App } from "../App";
import { asset, fakeApi, site } from "../testing/fakeApi";
import { workOrder } from "../testing/fake/factories";
import type { Adjustment, Item, StockRow, Store, WornParts } from "./api";

const reader = ["inventory.stores.read", "inventory.stock.read", "inventory.items.read", "organization.sites.read", "maintenance.workorders.read", "assets.registry.read"];
const clerk = [...reader, "inventory.stock.adjust", "inventory.stock.issue"];
const approver = [...reader, "inventory.stock.approve-adjustment"];
const north = site();
const store: Store = { id: "0192f0c1-0000-7000-8000-000000000501", siteId: north.id, name: "Magasin Nord", kind: "site", status: "active", changedAt: "2026-12-17T09:00:00Z", version: "\"1\"" };
const sheet = { code: "FLT-001", name: "Filtre à huile", category: "filter", unit: "pcs", tracking: "none", criticality: "B", partNumbers: [], packs: [] };
const filter: Item = { id: "0192f0c1-0000-7000-8000-000000000701", sheet, archived: false, changedAt: "2026-12-17T09:00:00Z", version: "\"1\"" };
const injector: Item = { ...filter, id: "0192f0c1-0000-7000-8000-000000000702", sheet: { ...sheet, code: "INJ-01", name: "Injecteur", tracking: "serial" } };
const oldBelt: Item = { ...filter, id: "0192f0c1-0000-7000-8000-000000000704", sheet: { ...sheet, code: "BLT-01", name: "Courroie" }, archived: true };
const held = (item: Item, quantity = 5): StockRow => ({ siteId: north.id, itemId: item.id, code: item.sheet.code, name: item.sheet.name, quantity, unit: "pcs", averageCost: 10, value: 50, currency: "MAD", lots: [], placed: [] });
const waiting: Adjustment = {
  siteId: north.id, id: "0192f0c1-0000-7000-8000-000000000971", status: "submitted", reason: "Comptage du 23", currency: "MAD", total: -20, submittedAt: "2026-12-23T09:00:00Z", submittedBy: "somebody-else",
  lines: [{ siteId: north.id, itemId: filter.id, itemCode: "FLT-001", held: 5, quantity: -2, unit: "pcs", value: -20, serials: [] }],
};
const closed = workOrder({ status: "closed" });
const worn: WornParts = {
  siteId: north.id, id: "0192f0c1-0000-7000-8000-000000000981", workOrderId: closed.id, assetId: closed.assetId, note: "Fissuré", takenAt: "2026-12-23T09:00:00Z", takenBy: "test-user",
  lines: [{ itemId: injector.id, itemCode: "INJ-01", quantity: 1, unit: "pcs", condition: "scrap", lot: null, serials: ["OLD-1"], binId: null }],
};

function world(permissions: string[], more: { kind?: string; adjustments?: Adjustment[] } = {}) {
  return fakeApi({
    permissions,
    features: ["inventory"],
    sites: [north],
    stores: [{ ...store, kind: more.kind ?? "site" }],
    items: [filter, injector, oldBelt],
    stock: { [store.id]: [held(filter), held(injector, 0), held(oldBelt, 1)] },
    adjustments: { [store.id]: more.adjustments ?? [] },
    wornParts: { [store.id]: [worn] },
    workOrders: [closed],
    assets: [asset()],
  });
}

async function renderAt(page: string, api: ReturnType<typeof fakeApi>) {
  const i18n = await createI18n({ language: "en", pseudo: false });
  const auth = await signedInAuth({ stepUp: true });
  return render(<App i18n={i18n} auth={auth} api={api.client} history={createMemoryHistory({ initialEntries: [`/stock/stores/${store.id}/${page}`] })} />);
}

const optionsOf = async (label: RegExp) => {
  fireEvent.click(await screen.findByRole("combobox", { name: label }));
  return (await screen.findAllByRole("option")).map((option) => option.textContent);
};

async function choose(label: string | RegExp, option: string | RegExp) {
  fireEvent.click(await screen.findByRole("combobox", { name: label }));
  fireEvent.click(await screen.findByRole("option", { name: option }));
}

const type = (name: RegExp, value: string) => { fireEvent.change(screen.getByRole("textbox", { name }), { target: { value } }); };
const press = async (name: string) => { fireEvent.click(await screen.findByRole("button", { name })); };

describe("adjustments of a store (US-P5-INV-07)", () => {
  it("sends what is missing below zero, an item no longer in use too, and waits for another person", async () => {
    const api = world(clerk);
    const { container } = await renderAt("adjustments", api);

    await screen.findByText("No adjustment yet.");
    await waitFor(() => { expect(api.requested.some((path) => path.endsWith("/stock"))).toBe(true); });
    type(/^Reason for the adjustment/, "Cassé au comptage");
    expect(await optionsOf(/^Item of line 1/)).toEqual(["FLT-001 — Filtre à huile", "BLT-01 — Courroie"]);
    fireEvent.click(screen.getByRole("option", { name: "BLT-01 — Courroie" }));
    type(/^Quantity of line 1/, "1");
    expect(screen.queryByRole("textbox", { name: /^Unit cost/ })).not.toBeInTheDocument();
    const results = await axe.run(container, { rules: { "color-contrast": { enabled: false } } });
    expect(results.violations).toEqual([]);
    await press("Submit for approval");

    await screen.findByRole("heading", { name: /waiting for approval/ });
    expect(api.writes()[0]?.body).toEqual({ reason: "Cassé au comptage", lines: [{ itemId: oldBelt.id, quantity: "-1", unitCost: null, lot: null, serials: null, binId: null }] });
    expect(screen.queryByRole("button", { name: "Approve" })).not.toBeInTheDocument();
  });

  it("asks what is found for a cost only when the store holds none", async () => {
    const api = world(clerk);
    await renderAt("adjustments", api);

    await choose(/^Line 1: missing or found/, /^Found/);
    expect(await optionsOf(/^Item of line 1/)).toEqual(["FLT-001 — Filtre à huile", "INJ-01 — Injecteur"]);
    fireEvent.click(screen.getByRole("option", { name: "FLT-001 — Filtre à huile" }));
    expect(screen.queryByRole("textbox", { name: /^Unit cost/ })).not.toBeInTheDocument();
    await choose(/^Item of line 1/, "INJ-01 — Injecteur");
    type(/^Unit cost of line 1/, "7,5");
    fireEvent.change(screen.getByRole("textbox", { name: /^Serial numbers of line 1/ }), { target: { value: "SN-7" } });
    type(/^Reason for the adjustment/, "Retrouvé");
    await press("Submit for approval");

    await waitFor(() => { expect(api.writes()).toHaveLength(1); });
    expect(api.writes()[0]?.body).toMatchObject({ lines: [{ itemId: injector.id, quantity: "1", unitCost: "7.5", serials: ["SN-7"] }] });
  });

  it("is approved, or rejected with a reason, by another person", async () => {
    const api = world(approver, { adjustments: [waiting, { ...waiting, id: "0192f0c1-0000-7000-8000-000000000972", submittedBy: "test-user", reason: "Le mien" }] });
    await renderAt("adjustments", api);

    expect(await screen.findAllByText(/FLT-001: -2 pieces · 5 held · -MAD\s20\.00/)).toHaveLength(2);
    expect(screen.getAllByRole("button", { name: "Approve" })).toHaveLength(1);
    expect(screen.queryByRole("heading", { name: "Submit an adjustment" })).not.toBeInTheDocument();
    type(/^Reason, if rejected/, "Recompter");
    await press("Reject");

    expect(await screen.findByText("Rejected: Recompter")).toBeInTheDocument();
  });

  it("says that the stock has moved when the approval is refused, and reads it again", async () => {
    const api = world(approver, { adjustments: [{ ...waiting, reason: "moved" }] });
    await renderAt("adjustments", api);
    const lists = () => api.requested.filter((path) => path.endsWith("/adjustments")).length;

    await screen.findByText("moved");
    const before = lists();
    await press("Approve");

    expect(await screen.findByText(/The stock moved since this adjustment was submitted/)).toBeInTheDocument();
    await waitFor(() => { expect(lists()).toBeGreaterThan(before); });
  });
});

describe("a quarantine store (ADR-0058 §7)", () => {
  it("has worn parts and adjustments, and nothing can be found in it", async () => {
    const api = world(clerk, { kind: "quarantine" });
    const { unmount } = await renderAt("stock", api);
    expect(await screen.findByRole("link", { name: "Worn parts" })).toBeInTheDocument();
    for (const other of ["Opening balances", "Issued parts", "Issue parts"]) {
      expect(screen.queryByRole("link", { name: other })).not.toBeInTheDocument();
    }

    fireEvent.click(screen.getByRole("link", { name: "Adjustments" }));
    expect(await optionsOf(/^Line 1: missing or found/)).toEqual(["Missing: less than the store says"]);
    unmount();
  });

  it("takes worn parts of a closed work order, each with its condition", async () => {
    const api = world(clerk, { kind: "quarantine" });
    const { container } = await renderAt("worn-parts", api);

    expect(await screen.findByText(/INJ-01: 1 pieces \(OLD-1\) · to scrap/)).toBeInTheDocument();
    await choose("Work order", new RegExp(closed.number));
    await choose(/^Item of line 1/, "INJ-01 — Injecteur");
    fireEvent.change(screen.getByRole("textbox", { name: /^Serial numbers of line 1/ }), { target: { value: "OLD-2" } });
    await choose(/^Condition of line 1/, "to scrap");
    const results = await axe.run(container, { rules: { "color-contrast": { enabled: false } } });
    expect(results.violations).toEqual([]);
    await press("Put in quarantine");

    await waitFor(() => { expect(api.writes()).toHaveLength(1); });
    expect(api.writes()[0]?.body).toEqual({ workOrderId: closed.id, assetId: null, note: null, lines: [{ itemId: injector.id, quantity: "1", condition: "scrap", lot: null, serials: ["OLD-2"], binId: null }] });
  });

  it("is the only store with worn parts", async () => {
    await renderAt("worn-parts", world(clerk));

    expect(await screen.findByText("This page does not exist.")).toBeInTheDocument();
  });
});
