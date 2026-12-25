import { createMemoryHistory } from "@tanstack/react-router";
import { fireEvent, render, screen } from "@testing-library/react";
import axe from "axe-core";
import { signedInAuth } from "@karry/auth/testing";
import { createI18n } from "@karry/i18n";
import { App } from "../App";
import { fakeApi, site } from "../testing/fakeApi";
import type { Bin, Item, Store } from "./api";
import type { Transfer } from "./transferApi";

/** Two stores with a transfer between them, for the tests of its screens. */
const reader = ["inventory.stores.read", "inventory.stock.read", "inventory.items.read"];
export const id = (last: number) => `0192f0c1-0000-7000-8000-000000000${String(last)}`;
const place = site();
const central: Store = { id: id(501), siteId: place.id, name: "Magasin Général", kind: "central", status: "active", changedAt: "2026-12-17T09:00:00Z", version: "\"1\"" };
const north: Store = { ...central, id: id(502), name: "Magasin Nord", kind: "site" };
const sheet = { code: "INJ-01", name: "Injecteur", category: "spare-part", unit: "pcs", tracking: "serial", criticality: "A", partNumbers: [], packs: [] };
export const injector: Item = { id: id(702), sheet, archived: false, changedAt: "2026-12-17T09:00:00Z", version: "\"1\"" };
const bin = (last: number, code: string): Bin => ({ id: id(last), code, name: null, status: "active" });
const [a1, b1, b2, old] = [bin(801, "A-01"), bin(802, "B-01"), bin(803, "B-02"), { ...bin(804, "Z-09"), status: "archived" }];
const held = { siteId: place.id, itemId: injector.id, code: "INJ-01", name: "Injecteur", quantity: 2, unit: "pcs", averageCost: 450, value: 900, currency: "TND", lots: [], placed: [{ bin: "A-01", lot: null, quantity: 2 }] };
export const road: Transfer = {
  id: id(970), siteId: place.id, number: "TR-2026-0007", status: "dispatched", fromWarehouseId: central.id, fromName: central.name, toWarehouseId: north.id, toName: north.name,
  carrier: "Transports Sahel", vehicle: "142 TU 5560", driver: null, expectedOn: "2099-01-05", note: null, currency: "TND", total: 900,
  lines: [{ siteId: place.id, itemId: injector.id, itemCode: "INJ-01", quantity: 2, unit: "pcs", value: 900, binId: a1.id, lot: null, serials: ["S-1", "S-2"], open: 0, openSerials: [] }],
  extra: [], settlements: [], preparedAt: "2026-12-23T08:00:00Z", dispatchedAt: "2026-12-23T09:00:00Z", receivedAt: null, cancelledAt: null,
};
export const prepared: Transfer = { ...road, status: "prepared", dispatchedAt: null, total: null };

export const world = (permissions: string[], more: Partial<Parameters<typeof fakeApi>[0]> = {}) => fakeApi({
  permissions: [...reader, ...permissions], features: ["inventory", "inventory.multi-store"], sites: [place], stores: [central, north], items: [injector],
  stock: { [central.id]: [held], [north.id]: [] }, bins: { [central.id]: [a1], [north.id]: [b1, b2, old] }, transfers: [road],
  transferDestinations: [{ id: north.id, name: north.name, siteId: place.id, siteName: "Carrière Nord" }], ...more,
});

export const stores = { central, north };
export const bins = { a1, b1, b2 };

type Page = "stock" | "transfers" | "transfer" | `transfers/${string}`;

export async function renderAt(store: Store, page: Page, api: ReturnType<typeof fakeApi>) {
  const [i18n, auth] = [await createI18n({ language: "en", pseudo: false }), await signedInAuth({ stepUp: true })];
  return render(<App i18n={i18n} auth={auth} api={api.client} history={createMemoryHistory({ initialEntries: [`/stock/stores/${store.id}/${page}`] })} />);
}

export const press = async (name: RegExp | string) => { fireEvent.click(await screen.findByRole("button", { name })); };
export const fill = (name: RegExp, value: string) => { fireEvent.change(screen.getByLabelText(name), { target: { value } }); };
export const choose = async (field: RegExp, option: RegExp) => {
  fireEvent.click(await screen.findByRole("combobox", { name: field }));
  fireEvent.click(await screen.findByRole("option", { name: option }));
};
export const clean = async (container: HTMLElement) => { expect((await axe.run(container, { rules: { "color-contrast": { enabled: false } } })).violations).toEqual([]); };
