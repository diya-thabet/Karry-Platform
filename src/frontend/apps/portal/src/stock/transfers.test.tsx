import { createMemoryHistory } from "@tanstack/react-router";
import { fireEvent, render, screen, within } from "@testing-library/react";
import axe from "axe-core";
import { signedInAuth } from "@karry/auth/testing";
import { createI18n } from "@karry/i18n";
import { App } from "../App";
import { fakeApi, site } from "../testing/fakeApi";
import type { Bin, Item, Store } from "./api";
import type { Transfer } from "./transferApi";

const reader = ["inventory.stores.read", "inventory.stock.read", "inventory.items.read"];
const [maySend, mayReceive] = ["inventory.stock.transfer", "inventory.stock.receive"];
const id = (last: number) => `0192f0c1-0000-7000-8000-000000000${String(last)}`;
const place = site();
const central: Store = { id: id(501), siteId: place.id, name: "Magasin Général", kind: "central", status: "active", changedAt: "2026-12-17T09:00:00Z", version: "\"1\"" };
const north: Store = { ...central, id: id(502), name: "Magasin Nord", kind: "site" };
const sheet = { code: "INJ-01", name: "Injecteur", category: "spare-part", unit: "pcs", tracking: "serial", criticality: "A", partNumbers: [], packs: [] };
const injector: Item = { id: id(702), sheet, archived: false, changedAt: "2026-12-17T09:00:00Z", version: "\"1\"" };
const bin = (last: number, code: string): Bin => ({ id: id(last), code, name: null, status: "active" });
const [a1, b1, b2, old] = [bin(801, "A-01"), bin(802, "B-01"), bin(803, "B-02"), { ...bin(804, "Z-09"), status: "archived" }];
const held = { siteId: place.id, itemId: injector.id, code: "INJ-01", name: "Injecteur", quantity: 2, unit: "pcs", averageCost: 450, value: 900, currency: "TND", lots: [], placed: [{ bin: "A-01", lot: null, quantity: 2 }] };
const road: Transfer = {
  id: id(970), siteId: place.id, number: "TR-2026-0007", status: "dispatched", fromWarehouseId: central.id, fromName: central.name, toWarehouseId: north.id, toName: north.name,
  carrier: "Transports Sahel", vehicle: "142 TU 5560", driver: null, expectedOn: "2099-01-05", note: null, currency: "TND", total: 900,
  lines: [{ siteId: place.id, itemId: injector.id, itemCode: "INJ-01", quantity: 2, unit: "pcs", value: 900, binId: a1.id, lot: null, serials: ["S-1", "S-2"] }],
  preparedAt: "2026-12-23T08:00:00Z", dispatchedAt: "2026-12-23T09:00:00Z", receivedAt: null, cancelledAt: null,
};
const prepared: Transfer = { ...road, status: "prepared", dispatchedAt: null, total: null };

const at = `transfers/${road.id}` as const;

const world = (permissions: string[], more: Partial<Parameters<typeof fakeApi>[0]> = {}) => fakeApi({
  permissions: [...reader, ...permissions], features: ["inventory", "inventory.multi-store"], sites: [place], stores: [central, north], items: [injector],
  stock: { [central.id]: [held], [north.id]: [] }, bins: { [central.id]: [a1], [north.id]: [b1, b2, old] }, transfers: [road],
  transferDestinations: [{ id: north.id, name: north.name, siteId: place.id, siteName: "Carrière Nord" }], ...more,
});

type Page = "stock" | "transfers" | "transfer" | typeof at;

async function renderAt(store: Store, page: Page, api: ReturnType<typeof fakeApi>) {
  const [i18n, auth] = [await createI18n({ language: "en", pseudo: false }), await signedInAuth({ stepUp: true })];
  return render(<App i18n={i18n} auth={auth} api={api.client} history={createMemoryHistory({ initialEntries: [`/stock/stores/${store.id}/${page}`] })} />);
}

const press = async (name: RegExp | string) => { fireEvent.click(await screen.findByRole("button", { name })); };
const fill = (name: RegExp, value: string) => { fireEvent.change(screen.getByLabelText(name), { target: { value } }); };
const choose = async (field: RegExp, option: RegExp) => {
  fireEvent.click(await screen.findByRole("combobox", { name: field }));
  fireEvent.click(await screen.findByRole("option", { name: option }));
};
const clean = async (container: HTMLElement) => { expect((await axe.run(container, { rules: { "color-contrast": { enabled: false } } })).violations).toEqual([]); };

describe("transfers between stores in the portal (US-P5-INV-09, US-P5-INV-10, ADR-0060)", () => {
  it("says on the store's stock how many are on the way to it, and lists those in and out", async () => {
    const first = await renderAt(north, "stock", world([]));
    fireEvent.click(await screen.findByRole("link", { name: "Transfers (1 on the way here)" }));
    expect(await screen.findByText("From Magasin Général")).toBeInTheDocument();
    expect(screen.getByText("On the road")).toBeInTheDocument();
    expect(screen.queryByRole("link", { name: "Send to another store" })).not.toBeInTheDocument();
    await clean(first.container);
    first.unmount();

    await renderAt(central, "transfers", world([maySend]));
    expect(await screen.findByText("To Magasin Nord")).toBeInTheDocument();
    expect(await screen.findByRole("link", { name: "Send to another store" })).toBeInTheDocument();
  });

  it("shows a transfer past its day as late, only while it is on the road", async () => {
    await renderAt(north, "transfers", world([], { transfers: [{ ...road, expectedOn: "2020-01-05" }, { ...road, id: id(971), number: "TR-2026-0006", expectedOn: "2020-01-05", status: "received" }] }));
    expect(await screen.findAllByText("Late")).toHaveLength(1);
    expect(screen.getByText("Received")).toBeInTheDocument();
  });

  it("prepares one from what the store holds, then dispatches it", async () => {
    const api = world([maySend], { transfers: [] });
    const { container } = await renderAt(central, "transfer", api);

    await choose(/^Store it goes to/, /Magasin Nord — Carrière Nord/);
    fill(/^Expected on/, "2099-02-01");
    fill(/^Vehicle/, " 142 TU 5560 ");
    await choose(/^Item of line 1/, /INJ-01/);
    fireEvent.change(screen.getByRole("textbox", { name: /^Serial numbers of line 1/ }), { target: { value: "S-1\nS-2" } });
    await clean(container);
    await press("Prepare the transfer");
    await screen.findByRole("heading", { name: "Transfer TR-2026-0001" });
    expect(screen.getByText(/^INJ-01: 2 .* \(S-1, S-2, A-01\)$/)).toBeInTheDocument();
    await press("Dispatch");

    expect(await screen.findByText("On the road")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Cancel the transfer" })).not.toBeInTheDocument();
    expect(api.writes().map((call) => call.body)).toEqual([
      { fromWarehouseId: central.id, toWarehouseId: north.id, carrier: null, vehicle: "142 TU 5560", driver: null, expectedOn: "2099-02-01", note: null,
        lines: [{ itemId: injector.id, quantity: "2", pack: null, binId: a1.id, lot: null, serials: ["S-1", "S-2"] }] },
      null,
    ]);
  });

  it("cancels one that was not dispatched", async () => {
    const api = world([maySend], { transfers: [prepared] });
    await renderAt(central, at, api);
    await press("Cancel the transfer");
    expect(await screen.findByText("Cancelled")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Dispatch" })).not.toBeInTheDocument();
  });

  it("receives every line into a bin in use of the store it goes to", async () => {
    const api = world([mayReceive]);
    const { container } = await renderAt(north, at, api);

    const form = await screen.findByRole("form", { name: "Receive the goods" });
    expect(within(form).getByRole("button", { name: "Receive the goods" })).toBeDisabled();
    await clean(container);
    fireEvent.click(within(form).getByRole("combobox", { name: "Bin of line 1" }));
    expect((await screen.findAllByRole("option")).map((one) => one.textContent)).toEqual(["B-01", "B-02"]);
    fireEvent.click(screen.getByRole("option", { name: "B-02" }));
    await press("Receive the goods");

    expect(await screen.findByText("Received")).toBeInTheDocument();
    expect(api.writes().map((call) => call.body)).toEqual([{ lines: [{ line: 0, binId: b2.id }] }]);
  });

  it("asks no bin in a store without any", async () => {
    const api = world([mayReceive], { bins: {} });
    await renderAt(north, at, api);
    await press("Receive the goods");
    expect(await screen.findByText("Received")).toBeInTheDocument();
    expect(api.writes().map((call) => call.body)).toEqual([{ lines: [{ line: 0, binId: null }] }]);
  });

  it("offers each step only in the store it is for, and to those who may", async () => {
    const all = [maySend, mayReceive];
    for (const [store, transfer, permissions] of [[central, road, all], [north, prepared, all], [north, road, [maySend]], [central, prepared, [mayReceive]]] as const) {
      const shown = await renderAt(store, at, world([...permissions], { transfers: [transfer] }));
      await screen.findByRole("heading", { name: "Transfer TR-2026-0007" });
      expect(screen.queryByRole("button", { name: /^(Dispatch|Cancel the transfer|Receive the goods)$/ })).not.toBeInTheDocument();
      shown.unmount();
    }
  });

  it("tells who comes too late that someone else moved it, and shows where it stands", async () => {
    const api = world([maySend], { transfers: [prepared], refuseWrites: { status: 409, code: "inventory.transfer_not_prepared" } });
    await renderAt(central, at, api);
    await press("Dispatch");
    expect(await screen.findByText("This transfer has already been dispatched or cancelled.")).toBeInTheDocument();
  });

  it("is not found from a store that is neither of the two", async () => {
    const other: Store = { ...north, id: id(503), name: "Atelier" };
    await renderAt(other, at, world([maySend], { stores: [central, north, other] }));
    expect(await screen.findByText("This page does not exist.")).toBeInTheDocument();
  });

  it("is offered with several stores in the plan only; what was sent before stays in sight", async () => {
    const one = { features: ["inventory"] };
    const first = await renderAt(central, "stock", world([maySend], { ...one, transfers: [] }));
    await screen.findByRole("link", { name: "Issued parts" });
    expect(screen.queryByRole("link", { name: "Transfers" })).not.toBeInTheDocument();
    first.unmount();

    const second = await renderAt(central, "transfers", world([maySend], one));
    await screen.findByText("To Magasin Nord");
    expect(screen.queryByRole("link", { name: "Send to another store" })).not.toBeInTheDocument();
    second.unmount();

    await renderAt(central, "transfer", world([maySend], one));
    expect(await screen.findByText(/Several stores/)).toBeInTheDocument();
  });
});
