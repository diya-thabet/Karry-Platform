import { createMemoryHistory } from "@tanstack/react-router";
import { fireEvent, render, screen, within } from "@testing-library/react";
import axe from "axe-core";
import { signedInAuth } from "@karry/auth/testing";
import { createI18n } from "@karry/i18n";
import { vi } from "vitest";
import { App } from "../App";
import { customer, fakeApi, product, salesOrder, site } from "../testing/fakeApi";
import { progressPercent, quantityText } from "./orders";

const reader = ["sales.orders.read", "sales.customers.read", "sales.products.read", "organization.sites.read"];
const manager = [...reader, "sales.orders.manage"];
const nord = site();
const past = salesOrder({ id: "0192f0c1-0000-7000-8000-00000000c002", reference: "BC-120", delivered: 112.5, tickets: 5, overTolerance: true });
const done = salesOrder({ id: "0192f0c1-0000-7000-8000-00000000c003", reference: "BC-090", status: "fulfilled", delivered: 100 });

async function renderAt(path: string, api: ReturnType<typeof fakeApi>) {
  const i18n = await createI18n({ language: "en", pseudo: false });
  render(<App i18n={i18n} auth={await signedInAuth()} api={api.client} history={createMemoryHistory({ initialEntries: [path] })} />);
}

const setup = (permissions = manager) =>
  fakeApi({ permissions, sites: [nord], customers: [customer()], products: [product()], orders: [salesOrder(), past, done] });

async function choose(label: string, option: RegExp) {
  fireEvent.click(await screen.findByRole("combobox", { name: label }));
  fireEvent.click(await screen.findByRole("option", { name: option }));
}

const row = async (reference: string) => within(await screen.findByRole("table", { name: "Orders" })).findByRole("row", { name: new RegExp(`^${reference} `, "u") });

describe("an order's numbers", () => {
  it("reads a typed quantity to the kilogram, and shows what is delivered in percent", () => {
    expect(quantityText("40,5")).toBe("40.5");
    expect(quantityText("0.0001")).toBeNull();
    expect(quantityText("0")).toBeNull();
    expect(progressPercent({ quantity: 100, delivered: "112.5" })).toBe(113);
    expect(progressPercent({ quantity: 0, delivered: 3 })).toBe(0);
  });
});

describe("sales orders in the portal (P3.6 slice 7b)", () => {
  it("lists the open orders from the sidebar with their progress, and warns past the tolerance", async () => {
    await renderAt("/", setup(reader));

    fireEvent.click(await screen.findByRole("link", { name: "Orders" }));

    const open = await row("BC-118");
    expect(open).toHaveTextContent(/CLI-0042.*100\.000 t.*24\.000 t \(24 %\).*In progress/u);
    expect(await row("BC-120")).toHaveTextContent("Past the tolerance");
    expect(screen.queryByRole("row", { name: /^BC-090 / })).not.toBeInTheDocument();
    expect(within(open).queryByRole("button")).not.toBeInTheDocument();
    expect(screen.queryByRole("heading", { name: "New order" })).not.toBeInTheDocument();
    expect(screen.getByRole("textbox", { name: "Tolerance (%)" })).toHaveAttribute("readonly");
    const results = await axe.run(await screen.findByRole("table", { name: "Orders" }), { rules: { "color-contrast": { enabled: false } } });
    expect(results.violations).toEqual([]);

    await choose("Status", /^Fulfilled$/);
    expect(await row("BC-090")).toHaveTextContent("Fulfilled");
  });

  it("writes a new order for a customer, a site and a product", async () => {
    const api = setup();
    await renderAt("/sales/orders", api);

    fireEvent.click(await screen.findByRole("button", { name: "Create the order" }));
    expect(await screen.findByText("Choose the customer, the site and the product.")).toBeInTheDocument();
    await choose("Customer", /^CLI-0042/);
    await choose("Site", /Carrière Nord/);
    await choose("Product", /^G-8\/16/);
    fireEvent.change(screen.getByRole("textbox", { name: /^Quantity/ }), { target: { value: "40,5" } });
    fireEvent.change(screen.getByRole("textbox", { name: "Customer's reference" }), { target: { value: " BC-200 " } });
    fireEvent.click(screen.getByRole("button", { name: "Create the order" }));

    expect(await screen.findByText("Order created.")).toBeInTheDocument();
    const created = api.sent.find((call) => call.method === "POST" && call.path === "/api/v1/sales/orders");
    expect(created?.body).toMatchObject({ customerId: customer().id, siteId: nord.id, productId: product().id, quantity: "40.5", reference: "BC-200" });
    expect(await row("BC-200")).toHaveTextContent("Open");
  });

  it("changes an order on the version read, and cancels one only with a reason", async () => {
    const api = setup();
    await renderAt("/sales/orders", api);

    fireEvent.click(within(await row("BC-118")).getByRole("button", { name: "Change" }));
    const change = await screen.findByRole("dialog", { name: "Change order BC-118" });
    fireEvent.change(within(change).getByRole("textbox", { name: /^Quantity/ }), { target: { value: "150" } });
    fireEvent.click(within(change).getByRole("button", { name: "Save" }));
    expect(await screen.findByText("Order changed.")).toBeInTheDocument();
    expect(api.sent.find((call) => call.method === "PUT")?.body).toMatchObject({ quantity: "150", productId: product().id });
    expect(await row("BC-118")).toHaveTextContent("150.000 t");

    fireEvent.click(within(await row("BC-120")).getByRole("button", { name: "Cancel the order" }));
    const cancel = await screen.findByRole("dialog", { name: "Cancel order BC-120?" });
    const confirm = within(cancel).getByRole("button", { name: "Cancel the order" });
    expect(confirm).toBeDisabled();
    fireEvent.change(within(cancel).getByRole("textbox", { name: "Why it is cancelled" }), { target: { value: "Site closed" } });
    fireEvent.click(confirm);

    expect(await screen.findByText("Order cancelled.")).toBeInTheDocument();
    expect(api.sent.find((call) => call.path.endsWith("/cancel"))?.body).toEqual({ reason: "Site closed" });
  });

  it("marks an order fulfilled, and saves the company's tolerance", async () => {
    const api = setup();
    await renderAt("/sales/orders", api);

    fireEvent.click(within(await row("BC-118")).getByRole("button", { name: "Mark fulfilled" }));
    fireEvent.click(within(await screen.findByRole("dialog", { name: "Mark order BC-118 fulfilled?" })).getByRole("button", { name: "Mark fulfilled" }));
    expect(await screen.findByText("Order marked fulfilled.")).toBeInTheDocument();

    const tolerance = await screen.findByRole("textbox", { name: "Tolerance (%)" });
    expect(tolerance).toHaveValue("10");
    fireEvent.change(tolerance, { target: { value: "12.55" } });
    expect(await screen.findByText("A percent from 0 to 100, one decimal at most.")).toBeInTheDocument();
    fireEvent.change(tolerance, { target: { value: "12,5" } });
    fireEvent.click(screen.getByRole("button", { name: "Save the tolerance" }));

    expect(await screen.findByText("Tolerance saved.")).toBeInTheDocument();
    expect(api.sent.find((call) => call.path === "/api/v1/sales/settings/order-tolerance")?.body).toEqual({ orderTolerancePercent: "12.5" });
  });
});

describe("an order's delivery note of a day (P3.6 slice 10a)", () => {
  const printer = [...reader, "documents.scale-tickets.read"];

  it("downloads the chosen day's note, also for a fulfilled order", async () => {
    URL.createObjectURL = vi.fn(() => "blob:note");
    URL.revokeObjectURL = vi.fn();
    const api = setup(printer);
    await renderAt("/sales/orders", api);
    await choose("Status", /^Fulfilled$/);

    fireEvent.click(within(await row("BC-090")).getByRole("button", { name: "Delivery note" }));
    const dialog = await screen.findByRole("dialog", { name: "Delivery note of order BC-090" });
    fireEvent.change(within(dialog).getByLabelText("Day of delivery"), { target: { value: "2026-03-02" } });
    const results = await axe.run(dialog, { rules: { "color-contrast": { enabled: false } } });
    expect(results.violations).toEqual([]);
    fireEvent.click(within(dialog).getByRole("button", { name: "Note PDF (80 mm)" }));

    expect(await screen.findByText("The delivery note was downloaded.")).toBeInTheDocument();
    const sent = api.sent.find((call) => call.path === `/api/v1/documents/delivery-notes/orders/${done.id}`);
    expect(sent).toBeDefined();
  });

  it("offers no note without the permission to print", async () => {
    await renderAt("/sales/orders", setup(reader));

    expect(within(await row("BC-118")).queryByRole("button")).not.toBeInTheDocument();
  });
});
