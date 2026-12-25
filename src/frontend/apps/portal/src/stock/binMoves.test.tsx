import { createMemoryHistory } from "@tanstack/react-router";
import { fireEvent, render, screen, waitFor } from "@testing-library/react";
import axe from "axe-core";
import { signedInAuth } from "@karry/auth/testing";
import { createI18n } from "@karry/i18n";
import { App } from "../App";
import { fakeApi, site } from "../testing/fakeApi";
import type { Bin, Item, StockRow, Store } from "./api";

const reader = ["inventory.stores.read", "inventory.stock.read", "inventory.items.read"];
const clerk = [...reader, "inventory.stock.adjust"];
const north = site();
const store: Store = { id: "0192f0c1-0000-7000-8000-000000000501", siteId: north.id, name: "Magasin Nord", kind: "site", status: "active", changedAt: "2026-12-17T09:00:00Z", version: "\"1\"" };
const sheet = { code: "FLT-001", name: "Filtre", category: "filter", unit: "pcs", tracking: "none", criticality: "B", partNumbers: [], packs: [] };
const filter: Item = { id: "0192f0c1-0000-7000-8000-000000000701", sheet, archived: false, changedAt: "2026-12-17T09:00:00Z", version: "\"1\"" };
const injector: Item = { ...filter, id: "0192f0c1-0000-7000-8000-000000000702", sheet: { ...sheet, code: "INJ-01", name: "Injecteur", tracking: "serial" } };
const grease: Item = { ...filter, id: "0192f0c1-0000-7000-8000-000000000703", sheet: { ...sheet, code: "GRS-01", name: "Graisse", tracking: "lot" }, archived: true };
const gone: Item = { ...filter, id: "0192f0c1-0000-7000-8000-000000000704", sheet: { ...sheet, code: "BLT-01", name: "Courroie" } };
const bin = (code: string, last: number, status = "active"): Bin => ({ id: `0192f0c1-0000-7000-8000-00000000080${String(last)}`, code, name: null, status });
const [a1, b2] = [bin("A-01", 1), bin("B-02", 2)];
const held = (item: Item, quantity: number, more: Partial<StockRow> = {}): StockRow =>
  ({ siteId: north.id, itemId: item.id, code: item.sheet.code, name: item.sheet.name, quantity, unit: "pcs", averageCost: 10, value: 50, currency: "MAD", lots: [], placed: [], ...more });
const stock = [
  held(filter, 5, { placed: [{ bin: "A-01", lot: null, quantity: 2 }] }),
  held(injector, 2),
  held(grease, 9, { lots: [{ lot: "L-1", quantity: 5 }, { lot: "L-2", quantity: 4 }], placed: [{ bin: "A-01", lot: "L-1", quantity: 5 }] }),
  held(gone, 0),
];

const world = (permissions: string[], more: { status?: string; bins?: Bin[] } = {}) => fakeApi({
  permissions, features: ["inventory"], sites: [north], stores: [{ ...store, status: more.status ?? "active" }], items: [filter, injector, grease, gone],
  stock: { [store.id]: stock }, bins: { [store.id]: more.bins ?? [a1, b2, bin("Z-09", 3, "archived")] },
});

async function renderAt(page: string, api: ReturnType<typeof fakeApi>) {
  const [i18n, auth] = [await createI18n({ language: "en", pseudo: false }), await signedInAuth({ stepUp: true })];
  return render(<App i18n={i18n} auth={auth} api={api.client} history={createMemoryHistory({ initialEntries: [`/stock/stores/${store.id}/${page}`] })} />);
}

const optionsOf = async (label: RegExp) => {
  fireEvent.click(await screen.findByRole("combobox", { name: label }));
  return (await screen.findAllByRole("option")).map((option) => option.textContent);
};

async function choose(label: RegExp, option: string) {
  fireEvent.click(await screen.findByRole("combobox", { name: label }));
  fireEvent.click(await screen.findByRole("option", { name: option }));
}

const move = () => screen.getByRole("button", { name: "Move" });

describe("stock moved between the bins of a store (C-50, ADR-0060 §14)", () => {
  it("is reached from the stock, and says how much lies in each bin and in none", async () => {
    const api = world(clerk);
    const { container } = await renderAt("stock", api);

    fireEvent.click(await screen.findByRole("link", { name: "Move between bins" }));
    await screen.findByText("Nothing was moved yet.");
    await waitFor(() => { expect(api.requested.some((path) => path.endsWith("/stock"))).toBe(true); });
    expect(await optionsOf(/^Item of line 1/)).toEqual(["FLT-001 — Filtre", "INJ-01 — Injecteur", "GRS-01 — Graisse"]);
    fireEvent.click(screen.getByRole("option", { name: "FLT-001 — Filtre" }));
    expect(await optionsOf(/^Where line 1 is now/)).toEqual(["Not in a bin yet (3)", "A-01 (2)"]);
    fireEvent.click(screen.getByRole("option", { name: "A-01 (2)" }));
    expect(move()).toBeDisabled();
    expect(await optionsOf(/^Bin line 1 goes to/)).toEqual(["B-02"]);
    fireEvent.click(screen.getByRole("option", { name: "B-02" }));
    fireEvent.change(screen.getByRole("textbox", { name: /^Quantity of line 1/ }), { target: { value: "1,5" } });
    const results = await axe.run(container, { rules: { "color-contrast": { enabled: false } } });
    expect(results.violations).toEqual([]);
    fireEvent.click(move());

    expect(await screen.findByText("FLT-001: 1.5 pieces, from A-01 to B-02")).toBeInTheDocument();
    expect(api.writes().map((call) => call.body)).toEqual([{ lines: [{ itemId: filter.id, quantity: "1.5", lot: null, serials: null, fromBinId: a1.id, toBinId: b2.id }] }]);
  });

  it("places what has no bin yet: pieces by their number, a lot by its own quantity", async () => {
    const api = world(clerk);
    await renderAt("bin-moves", api);

    await choose(/^Item of line 1/, "INJ-01 — Injecteur");
    await choose(/^Where line 1 is now/, "Not in a bin yet (2)");
    fireEvent.change(screen.getByRole("textbox", { name: /^Serial numbers of line 1/ }), { target: { value: "SN-1" } });
    await choose(/^Bin line 1 goes to/, "A-01");
    fireEvent.click(screen.getByRole("button", { name: "Add a line" }));
    await choose(/^Item of line 2/, "GRS-01 — Graisse");
    await choose(/^Lot of line 2/, "L-1 (5)");
    expect(await optionsOf(/^Where line 2 is now/)).toEqual(["A-01 (5)"]);
    fireEvent.keyDown(screen.getByRole("listbox"), { key: "Escape" });
    await choose(/^Lot of line 2/, "L-2 (4)");
    await choose(/^Where line 2 is now/, "Not in a bin yet (4)");
    await choose(/^Bin line 2 goes to/, "B-02");
    fireEvent.change(screen.getByRole("textbox", { name: /^Quantity of line 2/ }), { target: { value: "4" } });
    fireEvent.click(move());

    expect(await screen.findByText("INJ-01 (SN-1): 1 pieces, put in A-01")).toBeInTheDocument();
    expect(api.writes()[0]?.body).toEqual({ lines: [
      { itemId: injector.id, quantity: "1", lot: null, serials: ["SN-1"], fromBinId: null, toBinId: a1.id },
      { itemId: grease.id, quantity: "4", lot: "L-2", serials: null, fromBinId: null, toBinId: b2.id },
    ] });
  });

  it("is only read by those who do not correct stock, and in an archived store", async () => {
    for (const api of [world(reader), world(clerk, { status: "archived" })]) {
      const { unmount } = await renderAt("bin-moves", api);
      await screen.findByText("Nothing was moved yet.");
      expect(screen.queryByRole("button", { name: "Move" })).not.toBeInTheDocument();
      unmount();
    }
  });

  it("is not offered in a store without bins in use", async () => {
    const api = world(clerk, { bins: [bin("Z-09", 3, "archived")] });
    await renderAt("stock", api);
    await screen.findByRole("link", { name: "Adjustments" });
    await waitFor(() => { expect(api.requested.some((path) => path.endsWith("/bins"))).toBe(true); });
    expect(screen.queryByRole("link", { name: "Move between bins" })).not.toBeInTheDocument();
  });
});
