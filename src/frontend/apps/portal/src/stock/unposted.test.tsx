import { createMemoryHistory } from "@tanstack/react-router";
import { fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import axe from "axe-core";
import { signedInAuth } from "@karry/auth/testing";
import { createI18n } from "@karry/i18n";
import { App } from "../App";
import { asset, fakeApi, site } from "../testing/fakeApi";
import { workOrder } from "../testing/fake/factories";
import type { Bin, Item, StockRow, Store, Unposted } from "./api";

const reader = ["inventory.stores.read", "inventory.stock.read", "inventory.items.read", "maintenance.workorders.read", "assets.registry.read"];
const [mayPost, mayClose] = ["inventory.stock.issue", "inventory.stock.approve-adjustment"];
const north = site();
const store: Store = { id: "0192f0c1-0000-7000-8000-000000000501", siteId: north.id, name: "Magasin Nord", kind: "site", status: "active", changedAt: "2026-12-17T09:00:00Z", version: "\"1\"" };
const sheet = { code: "GRS-01", name: "Graisse", category: "lubricant", unit: "kg", tracking: "lot", criticality: "B", partNumbers: [], packs: [] };
const grease: Item = { id: "0192f0c1-0000-7000-8000-000000000703", sheet, archived: true, changedAt: "2026-12-17T09:00:00Z", version: "\"1\"" };
const injector: Item = { ...grease, id: "0192f0c1-0000-7000-8000-000000000702", sheet: { ...sheet, code: "INJ-01", name: "Injecteur", unit: "pcs", tracking: "serial" } };
const bin = (code: string, last: number, status = "active"): Bin => ({ id: `0192f0c1-0000-7000-8000-00000000080${String(last)}`, code, name: null, status });
const [a1, b2, old] = [bin("A-01", 1), bin("B-02", 2), bin("Z-09", 3, "archived")];
const row: StockRow = { siteId: north.id, itemId: grease.id, code: "GRS-01", name: "Graisse", quantity: 9, unit: "kg", averageCost: null, value: null, currency: "MAD", lots: [{ lot: "L-1", quantity: 9 }], placed: [{ bin: "B-02", lot: "L-1", quantity: 9 }] };
const order = workOrder({ status: "approved" });
const waiting: Unposted = {
  id: "0192f0c1-0000-7000-8000-000000000a01", status: "open", code: "inventory.stock_short_in_bin", workOrderId: order.id, assetId: null, reason: null,
  lines: [{ itemId: grease.id, quantity: 2, pack: null, lot: "L-7", serials: null, binId: old.id }, { itemId: injector.id, quantity: 1, pack: null, lot: null, serials: ["SN-3"], binId: a1.id }],
  flags: ["SIGNER_NOT_KEEPER", "NOT_POSTED"], signedAt: "2026-12-23T10:00:00Z",
  issuer: { userId: "0192f0c1-0000-7000-8000-000000000b01", name: "Sami Magasinier" }, receiver: { userId: "0192f0c1-0000-7000-8000-000000000b02", name: "" },
  settledAt: null, settledBy: null, corrections: [], closedFor: null,
};

const world = (permissions: string[], more: Partial<Parameters<typeof fakeApi>[0]> = {}) => fakeApi({
  permissions: [...reader, ...permissions], features: ["inventory"], sites: [north], stores: [store], items: [grease, injector], stock: { [store.id]: [row] },
  bins: { [store.id]: [a1, b2, old] }, workOrders: [order], assets: [asset()], unposted: { [store.id]: [waiting] }, ...more,
});

async function renderAt(page: string, api: ReturnType<typeof fakeApi>) {
  const [i18n, auth] = [await createI18n({ language: "en", pseudo: false }), await signedInAuth({ stepUp: true })];
  return render(<App i18n={i18n} auth={auth} api={api.client} history={createMemoryHistory({ initialEntries: [`/stock/stores/${store.id}/${page}`] })} />);
}

async function choose(label: RegExp, option: string) {
  fireEvent.click(await screen.findByRole("combobox", { name: label }));
  fireEvent.click(await screen.findByRole("option", { name: option }));
}

const press = async (name: string) => { fireEvent.click(await screen.findByRole("button", { name })); };

describe("signed issues the stock could not post (US-P5-INV-05 AC4, ADR-0059 §5)", () => {
  it("says on the store's stock how many wait, and shows who signed what and why it waits", async () => {
    const { container } = await renderAt("stock", world([mayPost, mayClose]));

    fireEvent.click(await screen.findByRole("link", { name: "Signed issues to settle (1)" }));
    await screen.findByRole("heading", { name: /^OT-2026-0001, / });
    expect(screen.getByText("Given by Sami Magasinier, taken by —")).toBeInTheDocument();
    expect(await screen.findByText(/GRS-01 Graisse: 2 kilograms \(L-7, Z-09\)/)).toBeInTheDocument();
    expect(screen.getByText("Not posted: This bin holds less of this item than is asked for.")).toBeInTheDocument();
    expect(within(screen.getByText(/was not a keeper/).closest("ul") ?? container).getAllByRole("listitem")).toHaveLength(1);
    const results = await axe.run(container, { rules: { "color-contrast": { enabled: false } } });
    expect(results.violations).toEqual([]);
  });

  it("corrects only the line that was wrong, and keeps the rest of where it came from", async () => {
    const api = world([mayPost]);
    await renderAt("signed-issues", api);

    await screen.findByText(/GRS-01 Graisse/);
    fireEvent.click(await screen.findByRole("combobox", { name: /^Bin of line 1/ }));
    expect((await screen.findAllByRole("option")).map((one) => one.textContent)).toEqual(["A-01 (0)", "B-02 (0)", "Z-09 (0)"]);
    fireEvent.click(screen.getByRole("option", { name: "B-02 (0)" }));
    await press("Post this issue");

    await screen.findByText(/^Posted on /);
    expect(api.writes().map((call) => call.body)).toEqual([{ corrections: [{ line: 0, binId: b2.id, lot: "L-7", serials: null }] }]);
    expect(screen.getByText(/found: \(L-7, B-02\)/)).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Post this issue" })).not.toBeInTheDocument();
  });

  it("offers the lot signed for beside those held, and takes other serial numbers", async () => {
    const api = world([mayPost]);
    await renderAt("signed-issues", api);

    await screen.findByText(/GRS-01 Graisse/);
    fireEvent.click(await screen.findByRole("combobox", { name: /^Lot of line 1/ }));
    expect((await screen.findAllByRole("option")).map((one) => one.textContent)).toEqual(["L-1 (9)", "L-7 (0)"]);
    fireEvent.click(screen.getByRole("option", { name: "L-1 (9)" }));
    await choose(/^Bin of line 1/, "B-02 (9)");
    fireEvent.change(screen.getByRole("textbox", { name: /^Serial numbers of line 2/ }), { target: { value: "SN-8" } });
    await press("Post this issue");

    await waitFor(() => { expect(api.writes()).toHaveLength(1); });
    expect(api.writes()[0]?.body).toEqual({ corrections: [{ line: 0, binId: b2.id, lot: "L-1", serials: null }, { line: 1, binId: a1.id, lot: null, serials: ["SN-8"] }] });
  });

  it("posts what was refused once the stock is right, though nothing on screen changed", async () => {
    const api = world([mayPost], { unpostedShort: 1 });
    await renderAt("signed-issues", api);

    await press("Post this issue");
    await screen.findByText("The store holds less of this item than is asked for.");
    for (const closer of (await screen.findAllByRole("button", { name: "Close" })).slice(-1)) {
      fireEvent.click(closer);
    }

    await press("Post this issue");

    await screen.findByText(/^Posted on /);
    expect(api.writes().map((call) => call.body)).toEqual([{ corrections: [] }, { corrections: [] }]);
  });

  it("is closed with a reason by those who approve corrections, also in a store that issues nothing", async () => {
    const api = world([mayPost, mayClose], { stores: [{ ...store, status: "archived" }] });
    await renderAt("signed-issues", api);

    await press("Close without posting");
    expect(screen.queryByRole("button", { name: "Post this issue" })).not.toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Close this issue" })).toBeDisabled();
    fireEvent.change(screen.getByRole("textbox", { name: /^Why it will not be posted/ }), { target: { value: " Counted again " } });
    await press("Close this issue");

    expect(await screen.findByText(/^Closed on .*: Counted again$/)).toBeInTheDocument();
    expect(api.writes().map((call) => call.body)).toEqual([{ reason: "Counted again" }]);
  });

  it("offers each way to settle only to those who may", async () => {
    const first = await renderAt("signed-issues", world([]));
    await screen.findByText(/^Given by/);
    expect(screen.queryByRole("button", { name: /Post this issue|Close without posting/ })).not.toBeInTheDocument();
    first.unmount();

    await renderAt("signed-issues", world([mayClose]));
    await screen.findByRole("button", { name: "Close without posting" });
    expect(screen.queryByRole("button", { name: "Post this issue" })).not.toBeInTheDocument();
  });

  it("says so when nothing waits", async () => {
    await renderAt("signed-issues", world([mayPost], { unposted: {} }));
    expect(await screen.findByText("Nothing waits. Every issue signed on a tablet is posted.")).toBeInTheDocument();
  });
});
