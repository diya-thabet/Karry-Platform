import { createMemoryHistory } from "@tanstack/react-router";
import { fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { signedInAuth } from "@karry/auth/testing";
import { createI18n } from "@karry/i18n";
import { App } from "../App";
import { fakeApi, site } from "../testing/fakeApi";
import type { Bin, Item, Opening, Store } from "./api";

const north = site();
const store: Store = { id: "0192f0c1-0000-7000-8000-000000000501", siteId: north.id, name: "Magasin Nord", kind: "site", status: "active", changedAt: "2026-12-17T09:00:00Z", version: "\"1\"" };
const sheet = { code: "FLT-001", name: "Filtre à huile", category: "filter", unit: "pcs", tracking: "none", criticality: "B", partNumbers: [], packs: [] };
const filter: Item = { id: "0192f0c1-0000-7000-8000-000000000701", sheet, archived: false, changedAt: "2026-12-17T09:00:00Z", version: "\"1\"" };
const line = { siteId: null, itemId: filter.id, itemCode: "FLT-001", enteredQuantity: 10, quantity: 10, unit: "pcs", unitPrice: 5, serials: [] };
const waiting = (submittedBy: string): Opening => ({ siteId: null, id: "0192f0c1-0000-7000-8000-000000000901", status: "submitted", lines: [line], total: 50, currency: "MAD", submittedAt: "2026-12-17T09:00:00Z", submittedBy });
const clerk = ["inventory.stores.read", "inventory.stock.read", "inventory.stock.receive", "inventory.items.read"];
const approver = [...clerk, "inventory.stock.approve-opening"];
const manager = ["inventory.stores.read", "inventory.stores.manage", "inventory.stock.read"];

function world(permissions: string[], more: { openings?: Opening[]; bins?: Bin[] } = {}) {
  return fakeApi({ permissions, features: ["inventory"], sites: [north], stores: [store], items: [filter], openings: { [store.id]: more.openings ?? [] }, bins: { [store.id]: more.bins ?? [] } });
}

async function renderAt(path: string, api: ReturnType<typeof fakeApi>) {
  const i18n = await createI18n({ language: "en", pseudo: false });
  const auth = await signedInAuth({ stepUp: true });
  return render(<App i18n={i18n} auth={auth} api={api.client} history={createMemoryHistory({ initialEntries: [path] })} />);
}

describe("opening balances (US-P5-INV-03)", () => {
  it("lets another person approve what was submitted", async () => {
    const api = world(approver, { openings: [waiting("someone-else")] });
    await renderAt(`/stock/stores/${store.id}/openings`, api);

    fireEvent.click(await screen.findByRole("button", { name: "Approve" }));

    await screen.findByText(/approved/);
    expect(screen.queryByRole("button", { name: "Approve" })).not.toBeInTheDocument();
    expect(api.writes().map((call) => call.path)).toEqual([expect.stringMatching(/\/approve$/)]);
  });

  it("does not offer the person who submitted it to approve it", async () => {
    await renderAt(`/stock/stores/${store.id}/openings`, world(approver, { openings: [waiting("test-user")] }));

    await screen.findByText(/waiting for approval/);
    expect(screen.queryByRole("button", { name: "Approve" })).not.toBeInTheDocument();
    expect(screen.queryByRole("form")).not.toBeInTheDocument();
  });

  it("rejects with a reason", async () => {
    const api = world(approver, { openings: [waiting("someone-else")] });
    await renderAt(`/stock/stores/${store.id}/openings`, api);

    fireEvent.change(await screen.findByRole("textbox", { name: "Reason, if rejected" }), { target: { value: "Counted twice" } });
    fireEvent.click(screen.getByRole("button", { name: "Reject" }));

    await screen.findByText("Reason: Counted twice");
    expect(api.writes()[0]?.body).toEqual({ reason: "Counted twice" });
  });

  it("submits lines for approval with the same form as goods received", async () => {
    const api = world(clerk);
    await renderAt(`/stock/stores/${store.id}/openings`, api);

    fireEvent.click(await screen.findByRole("combobox", { name: /^Item of line 1/ }));
    fireEvent.click(await screen.findByRole("option", { name: "FLT-001 — Filtre à huile" }));
    fireEvent.change(screen.getByRole("textbox", { name: /^Quantity of line 1/ }), { target: { value: "10" } });
    fireEvent.click(screen.getByRole("button", { name: "Submit for approval" }));

    await screen.findByText(/waiting for approval/);
    expect(api.writes()[0]?.body).toMatchObject({ lines: [{ itemId: filter.id, quantity: "10" }] });
  });
});

describe("bins of a store (US-P5-INV-01)", () => {
  it("adds a bin and archives it", async () => {
    await renderAt(`/stock/stores/${store.id}`, world(manager));

    fireEvent.change(await screen.findByRole("textbox", { name: "Bin code" }), { target: { value: "a-01" } });
    fireEvent.click(within(screen.getByRole("form", { name: "Add a bin" })).getByRole("button", { name: "Add a bin" }));
    const archive = await screen.findByRole("button", { name: "Archive bin A-01" });
    fireEvent.click(archive);

    await waitFor(() => { expect(screen.queryByRole("button", { name: "Archive bin A-01" })).not.toBeInTheDocument(); });
    expect(screen.getByText("A-01")).toBeInTheDocument();
  });
});
