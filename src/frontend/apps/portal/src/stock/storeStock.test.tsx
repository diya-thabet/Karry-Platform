import { createMemoryHistory } from "@tanstack/react-router";
import { fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import axe from "axe-core";
import { signedInAuth } from "@karry/auth/testing";
import { createI18n } from "@karry/i18n";
import { App } from "../App";
import { fakeApi, site } from "../testing/fakeApi";
import type { Bin, Item, Store, StockRow } from "./api";

const clerk = ["inventory.stores.read", "inventory.stock.read", "inventory.stock.receive", "inventory.items.read", "organization.sites.read"];
const reader = ["inventory.stores.read", "inventory.stock.read", "organization.sites.read"];
const north = site();
const store: Store = { id: "0192f0c1-0000-7000-8000-000000000501", siteId: north.id, name: "Magasin Nord", kind: "site", status: "active", changedAt: "2026-12-17T09:00:00Z", version: "\"1\"" };
const sheet = { code: "FLT-001", name: "Filtre à huile", category: "filter", unit: "pcs", tracking: "none", criticality: "B", partNumbers: [], packs: [{ name: "Carton", quantity: 12 }] };
const filter: Item = { id: "0192f0c1-0000-7000-8000-000000000701", sheet, archived: false, changedAt: "2026-12-17T09:00:00Z", version: "\"1\"" };
const injector: Item = { ...filter, id: "0192f0c1-0000-7000-8000-000000000702", sheet: { ...sheet, code: "INJ-01", name: "Injecteur", tracking: "serial", packs: [] } };
const grease: Item = { ...filter, id: "0192f0c1-0000-7000-8000-000000000703", sheet: { ...sheet, code: "GRS-01", name: "Graisse", unit: "kg", tracking: "lot", packs: [] } };
const held: StockRow = { siteId: north.id, itemId: filter.id, code: "FLT-001", name: "Filtre à huile", quantity: 24, unit: "pcs", averageCost: 12.5, value: 300, currency: "MAD", lots: [], placed: [{ bin: "A-01", lot: null, quantity: 24 }] };
const bin: Bin = { id: "0192f0c1-0000-7000-8000-000000000801", code: "A-01", name: null, status: "active" };

function world(permissions: string[], more: { bins?: Bin[]; lost?: number; kind?: string } = {}) {
  return fakeApi({
    permissions,
    features: ["inventory"],
    sites: [north],
    stores: [{ ...store, kind: more.kind ?? store.kind }],
    items: [filter, injector, grease],
    stock: { [store.id]: [held] },
    bins: { [store.id]: more.bins ?? [] },
    receiptAnswersLost: more.lost ?? 0,
  });
}

async function renderAt(path: string, api: ReturnType<typeof fakeApi>) {
  const i18n = await createI18n({ language: "en", pseudo: false });
  const auth = await signedInAuth({ stepUp: true });
  return render(<App i18n={i18n} auth={auth} api={api.client} history={createMemoryHistory({ initialEntries: [path] })} />);
}

async function choose(label: string | RegExp, option: string) {
  fireEvent.click(await screen.findByRole("combobox", { name: label }));
  fireEvent.click(await screen.findByRole("option", { name: option }));
}

const type = (name: RegExp, value: string) => { fireEvent.change(screen.getByRole("textbox", { name }), { target: { value } }); };

async function paperOf(delivery: string) {
  await screen.findByRole("heading", { name: "Goods received in Magasin Nord" });
  type(/^Supplier/, "Comptoir du Sud");
  type(/^Delivery note/, delivery);
}

describe("stock of a store (US-P5-INV-08)", () => {
  it("shows what the store holds with its average cost, and where it is put", async () => {
    const { container } = await renderAt(`/stock/stores/${store.id}/stock`, world(reader));

    const row = (await screen.findByRole("link", { name: "FLT-001 — Filtre à huile" })).closest("tr") as HTMLElement;
    expect(within(row).getByText("24 pieces")).toBeInTheDocument();
    expect(within(row).getByText(/12\.50/)).toBeInTheDocument();
    expect(within(row).getByText("A-01: 24")).toBeInTheDocument();
    expect(screen.queryByRole("link", { name: "Receive goods" })).not.toBeInTheDocument();
    const results = await axe.run(container, { rules: { "color-contrast": { enabled: false } } });
    expect(results.violations).toEqual([]);
  });

  it("offers neither goods nor another kind for a quarantine store", async () => {
    const quarantine = world(["inventory.stores.read", "inventory.stores.manage", "inventory.stock.read", "inventory.stock.receive"], { kind: "quarantine" });
    const { unmount } = await renderAt(`/stock/stores/${store.id}/stock`, quarantine);
    await screen.findByRole("link", { name: "FLT-001 — Filtre à huile" });
    expect(screen.queryByRole("link", { name: "Receive goods" })).not.toBeInTheDocument();
    unmount();

    await renderAt(`/stock/stores/${store.id}`, quarantine);
    fireEvent.click(await screen.findByRole("combobox", { name: "Kind" }));
    expect((await screen.findAllByRole("option")).map((option) => option.textContent)).toEqual(["Quarantine store"]);
  });

  it("shows a dash where the cost is masked", async () => {
    const masked: StockRow = { ...held, averageCost: null, value: null };
    const api = fakeApi({ permissions: reader, features: ["inventory"], sites: [north], stores: [store], items: [filter], stock: { [store.id]: [masked] } });
    await renderAt(`/stock/stores/${store.id}/stock`, api);

    const row = (await screen.findByRole("link", { name: "FLT-001 — Filtre à huile" })).closest("tr") as HTMLElement;
    expect(within(row).getAllByText("—")).toHaveLength(2);
  });
});

describe("goods received (US-P5-INV-04)", () => {
  it("is reached from the stock and posts a line with the decimal comma kept exact", async () => {
    const api = world(clerk);
    await renderAt(`/stock/stores/${store.id}/stock`, api);

    fireEvent.click(await screen.findByRole("link", { name: "Receive goods" }));
    await paperOf("BL-2026-1");
    await choose(/^Item of line 1/, "FLT-001 — Filtre à huile");
    type(/^Quantity of line 1/, "2,5");
    type(/^Unit price of line 1/, "13,25");
    expect(screen.queryByRole("combobox", { name: /^Bin of line 1/ })).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Post the receipt" }));

    await screen.findByRole("heading", { name: "Stock of Magasin Nord" });
    const [call] = api.writes();
    expect(call?.body).toMatchObject({ supplier: "Comptoir du Sud", reference: "BL-2026-1", lines: [{ itemId: filter.id, quantity: "2.5", unitPrice: "13.25", pack: null, binId: null }] });
    expect(await screen.findByText("26.5 pieces")).toBeInTheDocument();
  });

  it("counts the serial numbers and asks for a bin only where the store has bins", async () => {
    const api = world(clerk, { bins: [bin] });
    await renderAt(`/stock/stores/${store.id}/receive`, api);

    await paperOf("BL-2");
    await choose(/^Item of line 1/, "INJ-01 — Injecteur");
    expect(screen.queryByRole("textbox", { name: /^Quantity of line 1/ })).not.toBeInTheDocument();
    fireEvent.change(screen.getByRole("textbox", { name: /^Serial numbers of line 1/ }), { target: { value: "SN-1\nSN-2, SN-3" } });
    expect(screen.getByRole("textbox", { name: /^Serial numbers of line 1 \(3\)/ })).toBeInTheDocument();
    await choose(/^Bin of line 1/, "A-01");
    fireEvent.click(screen.getByRole("button", { name: "Post the receipt" }));

    await waitFor(() => { expect(api.writes()).toHaveLength(1); });
    expect(api.writes()[0]?.body).toMatchObject({ lines: [{ itemId: injector.id, quantity: "3", serials: ["SN-1", "SN-2", "SN-3"], binId: bin.id }] });
  });

  it("shows a lot field only for an item followed by lot", async () => {
    await renderAt(`/stock/stores/${store.id}/receive`, world(clerk));

    await screen.findByRole("heading", { name: "Goods received in Magasin Nord" });
    await choose(/^Item of line 1/, "FLT-001 — Filtre à huile");
    expect(screen.queryByRole("textbox", { name: /^Lot of line 1/ })).not.toBeInTheDocument();
    await choose(/^Item of line 1/, "GRS-01 — Graisse");
    expect(screen.getByRole("textbox", { name: /^Lot of line 1/ })).toBeInTheDocument();
  });

  it("sends the same key again when the answer was lost, so the receipt is posted once", async () => {
    const api = world(clerk, { lost: 1 });
    await renderAt(`/stock/stores/${store.id}/receive`, api);

    await paperOf("BL-3");
    await choose(/^Item of line 1/, "FLT-001 — Filtre à huile");
    type(/^Quantity of line 1/, "4");
    fireEvent.click(screen.getByRole("button", { name: "Post the receipt" }));
    for (const closer of (await screen.findAllByRole("button", { name: "Close" })).slice(-1)) {
      fireEvent.click(closer);
    }
    expect(api.receiptKeys).toHaveLength(1);
    await waitFor(() => { expect(screen.getByRole("button", { name: "Post the receipt" })).toBeEnabled(); });
    fireEvent.click(screen.getByRole("button", { name: "Post the receipt" }));

    await screen.findByRole("heading", { name: "Stock of Magasin Nord" });
    expect(api.receiptKeys).toHaveLength(2);
    expect(api.receiptKeys[1]).toBe(api.receiptKeys[0]);
    expect(await screen.findByText("28 pieces")).toBeInTheDocument();
  });

  it("is not offered to someone who may not receive goods", async () => {
    await renderAt(`/stock/stores/${store.id}/receive`, world(reader));

    expect(await screen.findByText("This page does not exist.")).toBeInTheDocument();
  });
});
