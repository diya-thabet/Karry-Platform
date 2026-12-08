import { createMemoryHistory } from "@tanstack/react-router";
import { fireEvent, render, screen, within } from "@testing-library/react";
import axe from "axe-core";
import { vi } from "vitest";
import { signedInAuth } from "@karry/auth/testing";
import { createI18n } from "@karry/i18n";
import { App } from "../App";
import { customer, fakeApi, product, scaleTicket, site, truck } from "../testing/fakeApi";
import { dayRange, dayStart, dayTotals, ticketNumber } from "./tickets";

const reader = ["weighbridge.tickets.read", "organization.sites.read", "sales.customers.read", "sales.products.read", "weighbridge.trucks.read", "documents.scale-tickets.read"];
const nord = site({ timeZone: "Africa/Tunis" });
const other = customer({ id: "0192f0c1-0000-7000-8000-000000007002", code: "CLI-0007", legalName: "Routes du Nord" });
const tickets = [
  scaleTicket({ id: "0192f0c1-0000-7000-8000-00000000a002", number: 103, customerId: other.id, tonnes: 12.5, netKg: 12500, issuedAt: "2026-12-03T09:00:00Z", flags: ["STORED_TARE"] }),
  scaleTicket({}),
  scaleTicket({ id: "0192f0c1-0000-7000-8000-00000000a000", number: 101, issuedAt: "2026-12-02T15:00:00Z" }),
];

async function renderAt(path: string, api: ReturnType<typeof fakeApi>) {
  const i18n = await createI18n({ language: "en", pseudo: false });
  render(<App i18n={i18n} auth={await signedInAuth()} api={api.client} history={createMemoryHistory({ initialEntries: [path] })} />);
}

const setup = (permissions = reader) =>
  fakeApi({ permissions, sites: [nord], customers: [customer(), other], products: [product()], trucks: [truck()], tickets });

async function day(value: string) {
  fireEvent.change(await screen.findByLabelText(/^Day/), { target: { value } });
}

describe("a site's day on its own clock", () => {
  it("starts at the site's midnight, and the next day's start ends it", () => {
    expect(dayStart("2026-12-03", "Africa/Tunis").toISOString()).toBe("2026-12-02T23:00:00.000Z");
    expect(dayStart("2026-12-03", "Africa/Conakry").toISOString()).toBe("2026-12-03T00:00:00.000Z");
    expect(dayRange("2026-12-31", "Africa/Tunis")).toEqual({ from: "2026-12-30T23:00:00.000Z", to: "2026-12-31T23:00:00.000Z" });
    // A day with a clock change is 23 hours long (Paris, last Sunday of March).
    const spring = dayRange("2026-03-29", "Europe/Paris");
    expect([spring.from, spring.to]).toEqual(["2026-03-28T23:00:00.000Z", "2026-03-29T22:00:00.000Z"]);
  });

  it("names a ticket by its number, or its provisional number, and adds a day's tonnes", () => {
    expect(ticketNumber({ number: 102, provisionalNumber: null })).toBe("102");
    expect(ticketNumber({ number: null, provisionalNumber: "P-D1-4" })).toBe("P-D1-4");
    expect(dayTotals([{ id: "a", tonnes: 24 }, { id: "b", tonnes: "12.5" }])).toEqual({ count: 2, tonnes: 36.5 });
  });
});

describe("the company's scale tickets (P3.6 slice 1)", () => {
  it("lists a site's day from the Weighbridge section, with the day's count and tonnes", async () => {
    await renderAt("/", setup());

    fireEvent.click(await screen.findByRole("link", { name: "Weighbridge" }));
    await day("2026-12-03");

    const table = await screen.findByRole("table", { name: "Scale tickets" });
    expect(await within(table).findByRole("row", { name: /^102 .* 123 TU 4567 CLI-0042 G-8\/16 24\.000 t TND\s?720\.00/u })).toBeInTheDocument();
    expect(within(table).getByRole("row", { name: /^103 .* CLI-0007 .* 12\.500 t .* 1 flag/u })).toBeInTheDocument();
    expect(within(table).queryByRole("link", { name: "101" })).not.toBeInTheDocument();
    expect(screen.getByRole("status")).toHaveTextContent("2 tickets · 36.500 t");
    const results = await axe.run(table, { rules: { "color-contrast": { enabled: false } } });
    expect(results.violations).toEqual([]);
  });

  it("filters by customer, and says when the day has no ticket", async () => {
    await renderAt("/weighbridge", setup());
    await day("2026-12-03");

    fireEvent.click(await screen.findByRole("combobox", { name: "Customer" }));
    fireEvent.click(await screen.findByRole("option", { name: "CLI-0007 · Routes du Nord" }));

    const table = await screen.findByRole("table", { name: "Scale tickets" });
    expect(await within(table).findByRole("link", { name: "103" })).toBeInTheDocument();
    expect(within(table).queryByRole("link", { name: "102" })).not.toBeInTheDocument();
    await day("2026-11-01");
    expect(await screen.findByText("No ticket on this day.")).toBeInTheDocument();
  });

  it("opens a ticket with its passes, quantities, price and flags, and issues its PDF", async () => {
    const api = setup();
    await renderAt("/weighbridge", api);
    await day("2026-12-03");

    fireEvent.click(await screen.findByRole("link", { name: "103" }));

    expect(await screen.findByRole("heading", { level: 1, name: "Ticket No. 103" })).toBeInTheDocument();
    expect(screen.getByText("14,250 kg at Dec 3, 2026, 9:00 AM")).toBeInTheDocument();
    expect(screen.getByText("12,500 kg")).toBeInTheDocument();
    expect(screen.getByText("Single pass on the registered tare")).toBeInTheDocument();
    expect(screen.getByText("CLI-0007 · Routes du Nord")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Ticket PDF (A5)" }));
    expect(await screen.findByText("Ticket PDF issued")).toBeInTheDocument();
    expect(api.requested.some((path) => path.includes("/documents/scale-tickets/0192f0c1-0000-7000-8000-00000000a002"))).toBe(true);
    fireEvent.click(screen.getByRole("button", { name: "Delivery note (80 mm roll)" }));
    expect(await screen.findByText("Delivery note issued")).toBeInTheDocument();
    expect(api.requested.some((path) => path.includes("/documents/delivery-notes/0192f0c1-0000-7000-8000-00000000a002"))).toBe(true);
  });

  it("hides the amount from a role that may not read prices, and says a ticket was numbered once online", async () => {
    const masked = scaleTicket({ unitPrice: null, amount: null, number: 104, provisionalNumber: "P-D1-1" });
    await renderAt(`/weighbridge/tickets/${masked.id}`, fakeApi({ permissions: reader, sites: [nord], tickets: [masked] }));

    expect(await screen.findByRole("heading", { level: 1, name: "Ticket No. 104" })).toBeInTheDocument();
    expect(screen.getByText("Issued offline as P-D1-1.")).toBeInTheDocument();
    expect(screen.getByText("Hidden for your role")).toBeInTheDocument();
  });

  it("says when a ticket is not on the person's sites", async () => {
    await renderAt("/weighbridge/tickets/0192f0c1-0000-7000-8000-00000000a999", setup());

    expect(await screen.findByText("This page does not exist.")).toBeInTheDocument();
  });
});

describe("the day's close in the portal (P3.6 slice 9d, ADR-0051 §6)", () => {
  const totals = { tickets: 1, reversed: 0, netKg: 24000, products: [], customers: [] };
  const close = { id: "0192f0c1-0000-7000-8000-00000000c105", closedAt: "2026-12-03T17:00:00Z", weighmaster: "w1", totals, totalsHash: "sha256:abc" };
  const late = scaleTicket({ id: "0192f0c1-0000-7000-8000-00000000a009", number: 109, issuedAt: "2026-12-03T10:00:00Z", flags: ["AFTER_CLOSE"] });
  const closedDay = () => fakeApi({
    permissions: reader, sites: [nord], customers: [customer(), other], products: [product()], trucks: [truck()],
    tickets: [late, ...tickets], closes: [{ siteId: nord.id, day: "2026-12-03", close }],
  });

  it("shows a closed day's signed totals, the tickets that came after, and prints its PDF", async () => {
    const api = closedDay();
    await renderAt("/weighbridge", api);
    await day("2026-12-03");

    const card = await screen.findByRole("region", { name: "Daily close" });
    expect(card).toHaveTextContent("Signed totals: 1 ticket, 24.000 t");
    expect(await within(card).findByRole("link", { name: "109" })).toBeInTheDocument();
    expect(within(card).queryByRole("link", { name: "103" })).not.toBeInTheDocument();
    fireEvent.click(within(card).getByRole("button", { name: "Close PDF (A5)" }));
    expect(await screen.findByText("The daily close was downloaded.")).toBeInTheDocument();
    const results = await axe.run(card, { rules: { "color-contrast": { enabled: false } } });
    expect(results.violations).toEqual([]);
  });

  it("shows nothing for a day still open", async () => {
    await renderAt("/weighbridge", closedDay());
    await day("2026-12-02");

    expect(await screen.findByRole("link", { name: "101" })).toBeInTheDocument();
    expect(screen.queryByRole("region", { name: "Daily close" })).not.toBeInTheDocument();
  });
});

describe("the accounting export (US-P3-WB-06)", () => {
  it("downloads the chosen period of the site", async () => {
    URL.createObjectURL = vi.fn(() => "blob:export");
    URL.revokeObjectURL = vi.fn();
    const api = setup();
    await renderAt("/weighbridge", api);

    const card = await screen.findByRole("region", { name: "Export for accounting" });
    fireEvent.change(within(card).getByLabelText("First day"), { target: { value: "2026-12-01" } });
    const results = await axe.run(card, { rules: { "color-contrast": { enabled: false } } });
    expect(results.violations).toEqual([]);
    fireEvent.click(await within(card).findByRole("button", { name: "Download Excel" }));

    expect(await screen.findByText("The export was downloaded.")).toBeInTheDocument();
    expect(api.sent.some((call) => call.path === "/api/v1/weighbridge/tickets/export")).toBe(true);
  });
});
