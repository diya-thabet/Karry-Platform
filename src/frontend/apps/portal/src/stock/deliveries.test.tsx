import { createMemoryHistory } from "@tanstack/react-router";
import { fireEvent, render, screen, waitFor } from "@testing-library/react";
import axe from "axe-core";
import { signedInAuth } from "@karry/auth/testing";
import { createI18n } from "@karry/i18n";
import { App } from "../App";
import { fakeApi, site } from "../testing/fakeApi";
import type { Bin, Item, SignedDelivery, Store } from "./api";

const reader = ["inventory.stores.read", "inventory.stock.read", "inventory.items.read"];
const [mayReceive, mayClose] = ["inventory.stock.receive", "inventory.stock.approve-adjustment"];
const north = site();
const store: Store = { id: "0192f0c1-0000-7000-8000-000000000501", siteId: north.id, name: "Magasin Nord", kind: "site", status: "active", changedAt: "2026-12-17T09:00:00Z", version: "\"1\"" };
const sheet = { code: "GRS-01", name: "Graisse", category: "lubricant", unit: "kg", tracking: "lot", criticality: "B", partNumbers: [], packs: [{ name: "Drum", quantity: 180 }] };
const grease: Item = { id: "0192f0c1-0000-7000-8000-000000000703", sheet, archived: false, changedAt: "2026-12-17T09:00:00Z", version: "\"1\"" };
const injector: Item = { ...grease, id: "0192f0c1-0000-7000-8000-000000000702", sheet: { ...sheet, code: "INJ-01", name: "Injecteur", unit: "pcs", tracking: "serial", packs: [] } };
const bin = (code: string, last: number, status = "active"): Bin => ({ id: `0192f0c1-0000-7000-8000-00000000080${String(last)}`, code, name: null, status });
const [a1, old] = [bin("A-01", 1), bin("Z-09", 3, "archived")];
const waiting: SignedDelivery = {
  id: "0192f0c1-0000-7000-8000-000000000d01", status: "open", supplier: "Comptoir du Sud", reference: "BL-778", note: "Un carton ouvert",
  lines: [{ itemId: grease.id, quantity: 2, pack: "Drum", lot: null, serials: null, binId: old.id }, { itemId: injector.id, quantity: 2, pack: null, lot: null, serials: ["SN-3"], binId: a1.id }],
  flags: ["SIGNER_NOT_KEEPER"], signedAt: "2026-12-23T10:00:00Z", signer: { userId: "0192f0c1-0000-7000-8000-000000000b01", name: "Sami Magasinier" },
  samePaper: [], settledAt: null, settledBy: null, receiptId: null, closedFor: null,
};

const world = (permissions: string[], more: Partial<Parameters<typeof fakeApi>[0]> = {}) => fakeApi({
  permissions: [...reader, ...permissions], features: ["inventory"], sites: [north], stores: [store], items: [grease, injector], stock: { [store.id]: [] },
  bins: { [store.id]: [a1, old] }, signedDeliveries: { [store.id]: [waiting] }, ...more,
});

async function renderAt(page: string, api: ReturnType<typeof fakeApi>) {
  const [i18n, auth] = [await createI18n({ language: "en", pseudo: false }), await signedInAuth({ stepUp: true })];
  return render(<App i18n={i18n} auth={auth} api={api.client} history={createMemoryHistory({ initialEntries: [`/stock/stores/${store.id}/${page}`] })} />);
}

const press = async (name: string) => { fireEvent.click(await screen.findByRole("button", { name })); };
const fill = (name: RegExp, value: string) => { fireEvent.change(screen.getByRole("textbox", { name }), { target: { value } }); };

describe("goods signed for on the store tablet, priced in the portal (US-P5-INV-04, ADR-0059 §11)", () => {
  it("says on the store's stock how many wait, and shows who signed for what", async () => {
    const { container } = await renderAt("stock", world([mayReceive, mayClose]));

    fireEvent.click(await screen.findByRole("link", { name: "Signed deliveries to price (1)" }));
    await screen.findByRole("heading", { name: /^Comptoir du Sud, BL-778, / });
    expect(screen.getByText("Signed for by Sami Magasinier")).toBeInTheDocument();
    expect(await screen.findByText(/GRS-01 Graisse: 2 Drum \(Z-09\)/)).toBeInTheDocument();
    expect(screen.getByText(/was not a keeper of this store/)).toBeInTheDocument();
    expect(await screen.findByText("The price of one pack: Drum")).toBeInTheDocument();
    const results = await axe.run(container, { rules: { "color-contrast": { enabled: false } } });
    expect(results.violations).toEqual([]);
  });

  it("receives it at the prices given, with the lot, the numbers and the bin completed, never the quantity", async () => {
    const api = world([mayReceive]);
    await renderAt("signed-deliveries", api);

    await screen.findByRole("textbox", { name: /^Lot of line 1/ });
    expect(screen.getByRole("button", { name: "Receive at these prices" })).toBeDisabled();
    fill(/^Unit price of line 1/, "950,5");
    fill(/^Unit price of line 2/, "80");
    fill(/^Lot of line 1/, "L-7");
    // The bin signed for on line 1 is no longer in use: it is to be chosen again.
    fireEvent.click(await screen.findByRole("combobox", { name: /^Bin of line 1/ }));
    expect((await screen.findAllByRole("option")).map((one) => one.textContent)).toEqual(["A-01"]);
    fireEvent.click(screen.getByRole("option", { name: "A-01" }));
    fill(/^Serial numbers of line 2/, "SN-3\nSN-4");
    await press("Receive at these prices");

    await screen.findByText(/^Received in the stock on /);
    expect(api.writes().map((call) => call.body)).toEqual([{ lines: [
      { line: 0, unitPrice: "950.5", lot: "L-7", serials: null, binId: a1.id },
      { line: 1, unitPrice: "80", lot: null, serials: ["SN-3", "SN-4"], binId: a1.id },
    ] }]);
    expect(screen.queryByRole("button", { name: "Receive at these prices" })).not.toBeInTheDocument();
  });

  it("warns of a receipt with the same paper, and is closed with a reason by those who approve corrections", async () => {
    const api = world([mayClose], { signedDeliveries: { [store.id]: [{ ...waiting, samePaper: ["GR-2026-0004"] }] } });
    await renderAt("signed-deliveries", api);

    expect(await screen.findByText(/already has GR-2026-0004/)).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Receive at these prices" })).not.toBeInTheDocument();
    await press("Close without receiving");
    fill(/^Why these goods will not be received/, " Typed already ");
    await press("Close this delivery");

    expect(await screen.findByText(/^Closed on .*: Typed already$/)).toBeInTheDocument();
    expect(api.writes().map((call) => call.body)).toEqual([{ reason: "Typed already" }]);
  });

  it("offers no price in a store that takes no goods, nor to those who may not receive", async () => {
    const first = await renderAt("signed-deliveries", world([mayReceive, mayClose], { stores: [{ ...store, status: "archived" }] }));
    await screen.findByRole("button", { name: "Close without receiving" });
    expect(screen.queryByRole("button", { name: "Receive at these prices" })).not.toBeInTheDocument();
    first.unmount();

    await renderAt("signed-deliveries", world([]));
    await screen.findByText(/^Signed for by/);
    expect(screen.queryByRole("button", { name: /Receive at these prices|Close without receiving/ })).not.toBeInTheDocument();
  });

  it("says that a signed issue may wait for prices only", async () => {
    await renderAt("signed-issues", world([mayReceive]));
    expect(await screen.findByText(/price them first/)).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Signed deliveries to price (1)" })).toBeInTheDocument();
  });

  it("warns who types a receipt that the same paper was signed for, however it is typed", async () => {
    await renderAt("receive", world([mayReceive]));
    await screen.findByRole("textbox", { name: /^Supplier/ });
    fill(/^Supplier/, "comptoir du sud ");
    fill(/^Delivery note/, "BL-77");
    expect(screen.queryByText(/may be signed for already/)).not.toBeInTheDocument();
    fill(/^Delivery note/, "bl-778");
    expect(await screen.findByText(/may be signed for already/)).toBeInTheDocument();
  });

  it("says so when nothing waits", async () => {
    await renderAt("signed-deliveries", world([mayReceive], { signedDeliveries: {} }));
    await waitFor(() => { expect(screen.getByText(/^Nothing waits/)).toBeInTheDocument(); });
  });
});
