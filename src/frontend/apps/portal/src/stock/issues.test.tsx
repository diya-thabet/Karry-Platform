import { createMemoryHistory } from "@tanstack/react-router";
import { fireEvent, render, screen, waitFor } from "@testing-library/react";
import axe from "axe-core";
import { signedInAuth } from "@karry/auth/testing";
import { createI18n } from "@karry/i18n";
import { App } from "../App";
import { asset, fakeApi, site } from "../testing/fakeApi";
import { workOrder } from "../testing/fake/factories";
import type { Bin, Issue, Item, StockReturn, StockRow, Store } from "./api";
import { linesOut } from "./issueDraft";

const reader = ["inventory.stores.read", "inventory.stock.read", "inventory.items.read", "organization.sites.read", "maintenance.workorders.read", "assets.registry.read"];
const clerk = [...reader, "inventory.stock.issue"];
const north = site();
const store: Store = { id: "0192f0c1-0000-7000-8000-000000000501", siteId: north.id, name: "Magasin Nord", kind: "site", status: "active", changedAt: "2026-12-17T09:00:00Z", version: "\"1\"" };
const sheet = { code: "FLT-001", name: "Filtre à huile", category: "filter", unit: "pcs", tracking: "none", criticality: "B", partNumbers: [], packs: [] };
const filter: Item = { id: "0192f0c1-0000-7000-8000-000000000701", sheet, archived: false, changedAt: "2026-12-17T09:00:00Z", version: "\"1\"" };
const injector: Item = { ...filter, id: "0192f0c1-0000-7000-8000-000000000702", sheet: { ...sheet, code: "INJ-01", name: "Injecteur", tracking: "serial" } };
const grease: Item = { ...filter, id: "0192f0c1-0000-7000-8000-000000000703", sheet: { ...sheet, code: "GRS-01", name: "Graisse", unit: "kg", tracking: "lot" } };
const belt: Item = { ...filter, id: "0192f0c1-0000-7000-8000-000000000704", sheet: { ...sheet, code: "BLT-01", name: "Courroie" } };
const held = (item: Item, more: Partial<StockRow> = {}): StockRow => ({ siteId: north.id, itemId: item.id, code: item.sheet.code, name: item.sheet.name, quantity: 24, unit: item.sheet.unit, averageCost: 12.5, value: 300, currency: "MAD", lots: [], placed: [], ...more });
const bin = (code: string, last: number): Bin => ({ id: `0192f0c1-0000-7000-8000-00000000080${String(last)}`, code, name: null, status: "active" });
const [a1, b2] = [bin("A-01", 1), bin("B-02", 2)];
const open = workOrder({ status: "approved" });
const issue: Issue = {
  siteId: north.id, id: "0192f0c1-0000-7000-8000-000000000901", workOrderId: open.id, assetId: open.assetId, reason: null, total: 962.5, currency: "MAD", issuedAt: "2026-12-23T10:00:00Z", issuedBy: "test-user",
  lines: [
    { siteId: north.id, itemId: filter.id, itemCode: "FLT-001", quantity: 5, unit: "pcs", value: 62.5, serials: [] },
    { siteId: north.id, itemId: injector.id, itemCode: "INJ-01", quantity: 2, unit: "pcs", value: 900, serials: ["SN-1", "SN-2"] },
  ],
};

function world(permissions: string[], kind = "site") {
  return fakeApi({
    permissions,
    features: ["inventory"],
    sites: [north],
    stores: [{ ...store, kind }],
    items: [filter, injector, grease, belt],
    stock: { [store.id]: [held(filter), held(injector), held(grease, { lots: [{ lot: "L-1", quantity: 9 }, { lot: "L-2", quantity: 0 }], placed: [{ bin: "A-01", lot: "L-1", quantity: 9 }] }), held(belt, { quantity: 0, value: 0 })] },
    bins: { [store.id]: [a1, b2] },
    issues: { [store.id]: [issue] },
    workOrders: [open, workOrder({ id: "0192f0c1-0000-7000-8000-00000000e002", number: "OT-2026-0002", status: "closed" })],
    assets: [asset()],
  });
}

async function renderAt(page: string, api: ReturnType<typeof fakeApi>) {
  const i18n = await createI18n({ language: "en", pseudo: false });
  const auth = await signedInAuth({ stepUp: true });
  return render(<App i18n={i18n} auth={auth} api={api.client} history={createMemoryHistory({ initialEntries: [`/stock/stores/${store.id}/${page}`] })} />);
}

const optionsOf = async (label: string | RegExp) => {
  fireEvent.click(await screen.findByRole("combobox", { name: label }));
  return (await screen.findAllByRole("option")).map((option) => option.textContent);
};

async function choose(label: string | RegExp, option: string | RegExp) {
  fireEvent.click(await screen.findByRole("combobox", { name: label }));
  fireEvent.click(await screen.findByRole("option", { name: option }));
}

const type = (name: RegExp, value: string) => { fireEvent.change(screen.getByRole("textbox", { name }), { target: { value } }); };
const press = async (name: string) => { fireEvent.click(await screen.findByRole("button", { name })); };

describe("parts issued from a store (US-P5-INV-05)", () => {
  it("issues an item the store holds to a work order that is open", async () => {
    const api = world(clerk);
    const { container } = await renderAt("stock", api);

    fireEvent.click(await screen.findByRole("link", { name: "Issue parts" }));
    await screen.findByRole("heading", { name: "Issue parts from Magasin Nord" });
    await waitFor(() => { expect(api.requested.some((path) => path.includes("/work-orders"))).toBe(true); });
    const orders = await optionsOf("Work order");
    expect(orders).toEqual([expect.stringContaining("OT-2026-0001")]);
    fireEvent.click(screen.getByRole("option", { name: /OT-2026-0001/ }));
    const items = await optionsOf(/^Item of line 1/);
    expect(items).toEqual(["FLT-001 — Filtre à huile", "INJ-01 — Injecteur", "GRS-01 — Graisse"]);
    fireEvent.click(screen.getByRole("option", { name: "FLT-001 — Filtre à huile" }));
    expect(screen.getByText("In stock: 24 pieces")).toBeInTheDocument();
    type(/^Quantity of line 1/, "1,5");
    const results = await axe.run(container, { rules: { "color-contrast": { enabled: false } } });
    expect(results.violations).toEqual([]);
    await press("Post the issue");

    await screen.findByRole("heading", { name: "Parts issued from Magasin Nord" });
    expect(api.writes()[0]?.body).toEqual({ workOrderId: open.id, assetId: null, reason: null, lines: [{ itemId: filter.id, quantity: "1.5", pack: null, lot: null, serials: null, binId: null }] });
  });

  it("offers the lots held and the bins they are in, for a machine with a reason", async () => {
    const api = world(clerk);
    await renderAt("issue", api);

    await choose("Issued to", "a machine");
    await choose("Machine", new RegExp(asset().code));
    type(/^Reason/, "Graissage du matin");
    await choose(/^Item of line 1/, "GRS-01 — Graisse");
    await choose(/^Lot of line 1/, "L-1 (9)");
    type(/^Quantity of line 1/, "2");
    expect(await optionsOf(/^Bin of line 1/)).toEqual(["Not in a bin", "A-01"]);
    fireEvent.click(screen.getByRole("option", { name: "A-01" }));
    await press("Post the issue");

    await waitFor(() => { expect(api.writes()).toHaveLength(1); });
    expect(api.writes()[0]?.body).toMatchObject({ workOrderId: null, assetId: asset().id, reason: "Graissage du matin", lines: [{ quantity: "2", lot: "L-1", binId: a1.id }] });
  });

  it("is not offered to someone who may not issue, nor in a quarantine store", async () => {
    const first = await renderAt("issues", world(reader));
    await screen.findByText(/FLT-001: 5 pieces/);
    expect(screen.queryByRole("link", { name: "Issue parts" })).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Take back unused parts" })).not.toBeInTheDocument();
    first.unmount();

    await renderAt("issue", world(clerk, "quarantine"));
    expect(await screen.findByText("This page does not exist.")).toBeInTheDocument();
  });
});

describe("unused parts taken back (US-P5-INV-06)", () => {
  it("lists what left, and posts the same return twice as two returns", async () => {
    const api = world(clerk);
    const { container } = await renderAt("issues", api);
    await screen.findByRole("heading", { name: /^OT-2026-0001, / });
    expect(screen.getByText(/INJ-01: 2 pieces \(SN-1, SN-2\)/)).toBeInTheDocument();

    for (const back of ["1 came back", "2 came back"]) {
      await press("Take back unused parts");
      type(/^Back of line 1, FLT-001/, "1");
      await press("Take back");
      await screen.findByText(new RegExp(back));
    }

    const results = await axe.run(container, { rules: { "color-contrast": { enabled: false } } });
    expect(results.violations).toEqual([]);
    expect(api.writes().map((call) => call.body)).toEqual(Array(2).fill({ lines: [{ line: 0, quantity: "1", serials: null, binId: null }] }));
    expect(new Set(api.issueKeys).size).toBe(2);
  });

  it("offers only the serial numbers that are still out, on their own line", async () => {
    const api = world(clerk);
    await renderAt("issues", api);

    await press("Take back unused parts");
    fireEvent.click(screen.getByRole("checkbox", { name: "SN-2" }));
    await choose(/^Bin for line 2, INJ-01/, "B-02");
    await press("Take back");
    await screen.findByText(/INJ-01.*1 came back/);

    expect(api.writes()[0]?.body).toEqual({ lines: [{ line: 1, quantity: "1", serials: ["SN-2"], binId: b2.id }] });
    await press("Take back unused parts");
    expect(screen.getAllByRole("checkbox").map((box) => (box as HTMLInputElement).labels?.[0]?.textContent)).toEqual(["SN-1"]);
  });

  it("counts what is still out exactly", () => {
    const line = { ...issue.lines[0], quantity: 0.3 } as Issue["lines"][number];
    const returned = (quantity: number, issueId = issue.id) => ({ issueId, lines: [{ line: 0, quantity, serials: [] as string[] }] }) as unknown as StockReturn;

    const [out] = linesOut({ ...issue, lines: [line] }, [returned(0.1), returned(0.1), returned(0.1, "another")]);

    expect(out?.out).toBe(0.1);
  });
});
