import { createMemoryHistory } from "@tanstack/react-router";
import { fireEvent, render, screen, within } from "@testing-library/react";
import axe from "axe-core";
import { signedInAuth } from "@karry/auth/testing";
import { createI18n } from "@karry/i18n";
import { App } from "../App";
import { customer, fakeApi, product, scaleTicket, site, ticketReversal, truck } from "../testing/fakeApi";
import { reversedTickets } from "./reversals";
import { dayTotals } from "./tickets";

const reader = ["weighbridge.tickets.read", "organization.sites.read", "sales.customers.read", "sales.products.read", "weighbridge.trucks.read"];
const controller = [...reader, "weighbridge.reversals.countersign"];
const nord = site({ timeZone: "Africa/Tunis" });
const ticket = scaleTicket({});
const other = scaleTicket({ id: "0192f0c1-0000-7000-8000-00000000a002", number: 103, tonnes: 12.5, netKg: 12500, issuedAt: "2026-12-03T09:00:00Z" });

async function renderAt(path: string, api: ReturnType<typeof fakeApi>) {
  const i18n = await createI18n({ language: "en", pseudo: false });
  const auth = await signedInAuth({ stepUp: true });
  render(<App i18n={i18n} auth={auth} api={api.client} history={createMemoryHistory({ initialEntries: [path] })} />);
  return auth;
}

const setup = (more: Partial<Parameters<typeof fakeApi>[0]> = {}) => fakeApi({
  permissions: controller, sites: [nord], customers: [customer()], products: [product()], trucks: [truck()], tickets: [other, ticket],
  reversals: [ticketReversal()], ...more,
});

describe("a ticket's effective quantities (ADR-0051 §3)", () => {
  it("weighs nothing once its reversal is effective, and still counts as issued", () => {
    const reversed = reversedTickets([{ ticketId: "a", status: "effective" }, { ticketId: "b", status: "pending" }, { ticketId: "c", status: "declined" }]);
    expect([...reversed]).toEqual(["a"]);
    expect(dayTotals([{ id: "a", tonnes: 24 }, { id: "b", tonnes: 12.5 }], reversed)).toEqual({ count: 2, tonnes: 12.5 });
  });
});

describe("ticket reversals in the portal (P3.6 slice 4, ADR-0051 §2)", () => {
  it("lists what waits for a controller, and countersigns it after a recent sign-in on the version read", async () => {
    let refused = false;
    const api = setup({ needsStepUp: () => (refused ? false : (refused = true)) });
    const auth = await renderAt("/weighbridge", api);

    fireEvent.click(await screen.findByRole("link", { name: "Ticket reversals" }));
    const table = await screen.findByRole("table", { name: "Ticket reversals" });
    expect(await within(table).findByRole("row", { name: /^102 .* Wrong product: G-4\/8 was loaded Waiting for a controller/u })).toBeInTheDocument();
    const results = await axe.run(table, { rules: { "color-contrast": { enabled: false } } });
    expect(results.violations).toEqual([]);
    fireEvent.click(within(table).getByRole("button", { name: "Countersign" }));
    const dialog = await screen.findByRole("dialog", { name: "Countersign the reversal of ticket No. 102?" });
    fireEvent.click(within(dialog).getByRole("button", { name: "Countersign" }));

    expect(await screen.findByText("Reversal countersigned: the ticket no longer counts")).toBeInTheDocument();
    expect(auth.stepUps).toBe(1);
    expect(api.writes().at(-1)).toEqual({ method: "POST", path: `/api/v1/weighbridge/reversals/${ticketReversal().id}/countersign`, body: null });
    expect(await screen.findByText("No reversal is waiting for a controller.")).toBeInTheDocument();
  });

  it("declines with a reason, and the ticket stands", async () => {
    const api = setup();
    await renderAt("/weighbridge/reversals", api);

    fireEvent.click(await screen.findByRole("button", { name: "Decline" }));
    const dialog = await screen.findByRole("dialog", { name: "Decline the reversal of ticket No. 102?" });
    const decline = within(dialog).getByRole("button", { name: "Decline" });
    expect(decline).toBeDisabled();
    fireEvent.change(within(dialog).getByLabelText(/^Why you decline/), { target: { value: " The weights are right " } });
    fireEvent.click(decline);

    expect(await screen.findByText("Reversal declined: the ticket stands")).toBeInTheDocument();
    expect(api.writes()).toEqual([{ method: "POST", path: `/api/v1/weighbridge/reversals/${ticketReversal().id}/decline`, body: { reason: "The weights are right" } }]);
  });

  it("offers no decision to a person who may not countersign", async () => {
    await renderAt("/weighbridge/reversals", setup({ permissions: reader }));

    const table = await screen.findByRole("table", { name: "Ticket reversals" });
    expect(await within(table).findByRole("link", { name: "102" })).toBeInTheDocument();
    expect(within(table).queryByRole("button", { name: "Countersign" })).not.toBeInTheDocument();
  });

  it("says why the weighmaster involved may not decide", async () => {
    await renderAt("/weighbridge/reversals", setup({ refuseWrites: { status: 403, code: "weighbridge.reversal_own" } }));

    fireEvent.click(await screen.findByRole("button", { name: "Countersign" }));
    fireEvent.click(within(await screen.findByRole("dialog")).getByRole("button", { name: "Countersign" }));

    const explained = await screen.findByRole("dialog", { name: "Something went wrong" });
    expect(within(explained).getByText("Another person decides on this reversal: not the weighmaster who signed it or the ticket.")).toBeInTheDocument();
  });

  it("shows a reversed ticket as reversed, on its page and in the day, whose totals it no longer weighs in", async () => {
    const effective = ticketReversal({ status: "effective", decidedBy: "controller-1", decidedAt: "2026-12-03T10:00:00Z" });
    const api = setup({ reversals: [effective] });
    await renderAt("/weighbridge", api);
    fireEvent.change(await screen.findByLabelText(/^Day/), { target: { value: "2026-12-03" } });

    const table = await screen.findByRole("table", { name: "Scale tickets" });
    expect(await within(table).findByRole("row", { name: /^102 .* Reversed/u })).toBeInTheDocument();
    expect(await screen.findByText("2 tickets · 12.500 t")).toBeInTheDocument();
    fireEvent.click(within(table).getByRole("link", { name: "102" }));

    expect(await screen.findByText("Reversed on Dec 3, 2026, 11:00 AM: Wrong product: G-4/8 was loaded. The ticket and its reversal weigh nothing in the totals.")).toBeInTheDocument();
  });
});
