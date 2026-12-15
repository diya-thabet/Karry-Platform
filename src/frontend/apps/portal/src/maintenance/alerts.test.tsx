import { createMemoryHistory } from "@tanstack/react-router";
import { fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import axe from "axe-core";
import { signedInAuth } from "@karry/auth/testing";
import { createI18n } from "@karry/i18n";
import { App } from "../App";
import { fakeApi } from "../testing/fakeApi";
import { procurementAlert } from "../testing/fake/factories";

const reader = ["maintenance.alerts.read"];
const planner = [...reader, "maintenance.alerts.manage", "maintenance.settings.manage"];
const teeth = procurementAlert();

async function renderAlerts(api: ReturnType<typeof fakeApi>) {
  const i18n = await createI18n({ language: "en", pseudo: false });
  const auth = await signedInAuth({ stepUp: true });
  const view = render(<App i18n={i18n} auth={auth} api={api.client} history={createMemoryHistory({ initialEntries: ["/maintenance/alerts"] })} />);
  await screen.findByRole("heading", { level: 1, name: "Parts to order" });
  return view;
}

const row = async () => await screen.findByRole("row", { name: /Bucket teeth/ });

const sent = (api: ReturnType<typeof fakeApi>, method: string) => api.sent.filter((call) => call.method === method).map((call) => call.body);

describe("parts to order (US-P4-MNT-12)", () => {
  it("says what to order, by when, from whom, and that it is late", async () => {
    await renderAlerts(fakeApi({ permissions: reader, alerts: [teeth] }));

    const line = await row();

    expect(within(line).getByText("Late")).toBeInTheDocument();
    expect(within(line).getByText("Days left: 16")).toBeInTheDocument();
    expect(within(line).getByText("Delivery: 30 days")).toBeInTheDocument();
    expect(within(line).getByText("Carrière Pièces")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: /Order/ })).not.toBeInTheDocument();
    expect(screen.getByText("Buffer: 7 days")).toBeInTheDocument();
  });

  it("records an order with its reference, which is required", async () => {
    const api = fakeApi({ permissions: planner, alerts: [teeth] });
    await renderAlerts(api);

    fireEvent.click(within(await row()).getByRole("button", { name: "Order Bucket teeth for PEL-01" }));
    const dialog = await screen.findByRole("dialog");
    fireEvent.click(within(dialog).getByRole("button", { name: "Order" }));
    expect(await within(dialog).findByText("This is needed.")).toBeInTheDocument();

    fireEvent.change(within(dialog).getByRole("textbox", { name: "Order reference" }), { target: { value: " PO-7 " } });
    fireEvent.click(within(dialog).getByRole("button", { name: "Order" }));

    await waitFor(async () => { expect(within(await row()).getByText("PO-7")).toBeInTheDocument(); });
    expect(sent(api, "POST")).toEqual([{ action: "order", reference: "PO-7", reason: null }]);
  });

  it("acknowledges at once and marks the part as in stock", async () => {
    const api = fakeApi({ permissions: planner, alerts: [teeth] });
    await renderAlerts(api);

    fireEvent.click(within(await row()).getByRole("button", { name: "Acknowledge Bucket teeth for PEL-01" }));
    await waitFor(async () => { expect(within(await row()).getByText("Seen")).toBeInTheDocument(); });
    fireEvent.click(within(await row()).getByRole("checkbox", { name: "In stock" }));

    await waitFor(() => { expect(sent(api, "PUT")).toEqual([{ inStock: true }]); });
    await waitFor(async () => { expect(within(await row()).queryByText("Late")).not.toBeInTheDocument(); });
  });

  it("asks for a purchase request with the chosen alerts only", async () => {
    const api = fakeApi({ permissions: reader, alerts: [teeth] });
    await renderAlerts(api);

    expect(screen.getByRole("button", { name: "Purchase request (0)" })).toBeDisabled();
    fireEvent.click(within(await row()).getByRole("checkbox", { name: "Choose Bucket teeth for PEL-01" }));
    fireEvent.click(screen.getByRole("button", { name: "Purchase request (1)" }));

    await waitFor(() => { expect(api.sent.map((call) => call.path)).toContain("/api/v1/maintenance/alerts/purchase-request"); });
  });

  it("changes the buffer, and has no accessibility violation", async () => {
    const api = fakeApi({ permissions: planner, alerts: [teeth] });
    const { container } = await renderAlerts(api);
    await row();

    fireEvent.change(await screen.findByRole("textbox", { name: /^Order earlier by/ }), { target: { value: "14" } });
    fireEvent.click(screen.getByRole("button", { name: "Save the buffer" }));

    await waitFor(() => { expect(sent(api, "PUT")).toEqual([{ bufferDays: 14 }]); });
    expect((await axe.run(container, { rules: { "color-contrast": { enabled: false } } })).violations).toEqual([]);
  });
});
