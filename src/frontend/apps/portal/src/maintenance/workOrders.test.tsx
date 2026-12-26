import { createMemoryHistory } from "@tanstack/react-router";
import { fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import axe from "axe-core";
import { signedInAuth } from "@karry/auth/testing";
import { createI18n } from "@karry/i18n";
import { App } from "../App";
import { asset, fakeApi } from "../testing/fakeApi";
import { meterOf, workOrder } from "../testing/fake/factories";
import { plannedInstant } from "./workOrders";

const all = [
  "maintenance.workorders.read", "maintenance.workorders.request", "maintenance.workorders.manage", "maintenance.workorders.work", "maintenance.workorders.verify",
];
const reader = ["maintenance.workorders.read"];
const order = workOrder();
const detail = `/maintenance/work-orders/${order.id}`;

async function renderAt(api: ReturnType<typeof fakeApi>, path: string) {
  const i18n = await createI18n({ language: "en", pseudo: false });
  const auth = await signedInAuth({ stepUp: true });
  return render(<App i18n={i18n} auth={auth} api={api.client} history={createMemoryHistory({ initialEntries: [path] })} />);
}

const heading = async (name: string) => await screen.findByRole("heading", { level: 1, name });

const posted = (api: ReturnType<typeof fakeApi>) => api.sent.filter((call) => call.method === "POST").map((call) => call.body);

describe("work orders (US-P4-MNT-08)", () => {
  it("lists the work orders with their number, machine, state and priority", async () => {
    await renderAt(fakeApi({ permissions: reader, workOrders: [order] }), "/maintenance/work-orders");
    await heading("Work orders");

    const row = await screen.findByRole("row", { name: /OT-2026-0001/ });

    expect(within(row).getByText("PEL-01")).toBeInTheDocument();
    expect(within(row).getByText("Requested")).toBeInTheDocument();
    expect(within(row).getByText("High")).toBeInTheDocument();
    expect(screen.queryByRole("link", { name: "New work order" })).not.toBeInTheDocument();
  });

  it("says when the list leaves older work orders out", async () => {
    await renderAt(fakeApi({ permissions: reader, workOrders: [order], moreWorkOrders: true }), "/maintenance/work-orders");

    expect(await screen.findByText("Only the 1 newest are shown: choose a state to narrow the list.")).toBeInTheDocument();
  });

  it("asks for work: the machine, what to do, one task a line", async () => {
    const machine = asset();
    const api = fakeApi({ permissions: all, assets: [machine] });
    await renderAt(api, "/maintenance/work-orders/new");
    await heading("New work order");

    fireEvent.click(await screen.findByRole("combobox", { name: /^Machine/ }));
    fireEvent.click(await screen.findByRole("option", { name: new RegExp(machine.code) }));
    fireEvent.change(screen.getByRole("textbox", { name: /^What is to be done/ }), { target: { value: " Hydraulic leak " } });
    fireEvent.change(screen.getByRole("textbox", { name: /^Tasks/ }), { target: { value: "Replace the hose\n\n Test the circuit " } });
    fireEvent.click(screen.getByRole("button", { name: "Ask for the work" }));

    await waitFor(() => { expect(posted(api)).toHaveLength(1); });
    expect(posted(api)[0]).toMatchObject({
      assetId: machine.id, type: "corrective", priority: "normal", description: "Hydraulic leak", downtimeRequired: false, tasks: ["Replace the hose", "Test the circuit"],
    });
    expect(await heading("OT-2026-0001")).toBeInTheDocument();
  });

  it("is approved, then scheduled with its time and mechanics", async () => {
    const api = fakeApi({ permissions: all, workOrders: [order] });
    await renderAt(api, detail);
    await heading("OT-2026-0001");

    fireEvent.click(await screen.findByRole("button", { name: "Approve" }));
    await waitFor(() => { expect(screen.getByText("Approved")).toBeInTheDocument(); });
    fireEvent.click(await screen.findByRole("button", { name: "Schedule" }));
    const dialog = await screen.findByRole("dialog");
    expect(within(dialog).getByRole("button", { name: "Schedule" })).toBeDisabled();
    fireEvent.change(within(dialog).getByLabelText(/^Start/), { target: { value: "2026-12-20T08:00" } });
    fireEvent.change(within(dialog).getByLabelText(/^End/), { target: { value: "2026-12-20T12:00" } });
    fireEvent.click(await within(dialog).findByRole("checkbox", { name: "Mourad Mécano" }));
    fireEvent.click(within(dialog).getByRole("button", { name: "Schedule" }));

    await waitFor(() => { expect(screen.getByText("Scheduled")).toBeInTheDocument(); });
    expect(posted(api).at(-1)).toMatchObject({
      action: "schedule", plan: { start: plannedInstant("2026-12-20T08:00"), end: plannedInstant("2026-12-20T12:00"), mechanics: ["mechanic-1"] },
    });
    expect(await screen.findByText("Mourad Mécano")).toBeInTheDocument();
  });

  it("plans again without a mechanic who may no longer do the work, who is not carried along unseen", async () => {
    const gone = { start: "2026-12-20T08:00:00Z", end: "2026-12-20T12:00:00Z", mechanics: ["mechanic-1", "left-the-company"] };
    const api = fakeApi({ permissions: all, workOrders: [workOrder({ status: "scheduled", plan: gone })] });
    await renderAt(api, detail);
    await heading("OT-2026-0001");

    fireEvent.click(await screen.findByRole("button", { name: "Schedule" }));
    const dialog = await screen.findByRole("dialog");
    await within(dialog).findByRole("checkbox", { name: "Mourad Mécano" });
    fireEvent.change(within(dialog).getByLabelText(/^Start/), { target: { value: "2026-12-21T08:00" } });
    fireEvent.change(within(dialog).getByLabelText(/^End/), { target: { value: "2026-12-21T12:00" } });
    fireEvent.click(within(dialog).getByRole("button", { name: "Schedule" }));

    await waitFor(() => { expect(posted(api).at(-1)).toMatchObject({ action: "schedule", plan: { mechanics: ["mechanic-1"] } }); });
  });

  it("is cancelled only with a reason", async () => {
    const api = fakeApi({ permissions: all, workOrders: [order] });
    await renderAt(api, detail);
    await heading("OT-2026-0001");

    fireEvent.click(await screen.findByRole("button", { name: "Cancel the work order" }));
    const dialog = await screen.findByRole("dialog");
    fireEvent.click(within(dialog).getByRole("button", { name: "Cancel the work order" }));
    expect(await within(dialog).findByText("This is needed.")).toBeInTheDocument();
    expect(posted(api)).toHaveLength(0);

    fireEvent.change(within(dialog).getByRole("textbox", { name: /^Reason/ }), { target: { value: "Not needed any more" } });
    fireEvent.click(within(dialog).getByRole("button", { name: "Cancel the work order" }));

    await waitFor(() => { expect(screen.getByText("Cancelled")).toBeInTheDocument(); });
    expect(posted(api)[0]).toMatchObject({ action: "cancel", reason: "Not needed any more" });
  });

  it("reports the work in progress: tasks done, hours of a planned mechanic, parts used", async () => {
    const api = fakeApi({
      permissions: all,
      workOrders: [workOrder({ status: "in_progress", plan: { start: "2026-12-20T08:00:00Z", end: "2026-12-20T12:00:00Z", mechanics: ["mechanic-1"] } })],
    });
    await renderAt(api, detail);
    await heading("OT-2026-0001");

    const form = await screen.findByRole("form", { name: "What was done" });
    fireEvent.click(within(form).getByRole("checkbox", { name: "Replace the hose" }));
    fireEvent.click(within(form).getByRole("button", { name: "Add hours" }));
    const save = within(form).getByRole("button", { name: "Save the report" });
    expect(save).toBeDisabled();
    fireEvent.change(within(form).getByRole("textbox", { name: /^Hours/ }), { target: { value: "3,5" } });
    fireEvent.click(within(form).getByRole("button", { name: "Add a part" }));
    fireEvent.change(within(form).getByRole("textbox", { name: /^Part/ }), { target: { value: "Hose 1/2" } });
    fireEvent.click(save);

    await waitFor(() => { expect(api.sent.filter((c) => c.method === "PUT")).toHaveLength(1); });
    expect(api.sent.find((c) => c.method === "PUT")?.body).toEqual({
      doneTasks: [0], labour: [{ mechanic: "mechanic-1", hours: 3.5 }], parts: [{ name: "Hose 1/2", quantity: 1 }],
    });
  });

  it("does not save a report over what the mechanic sent meanwhile, and shows it when asked", async () => {
    const underWay = workOrder({ status: "in_progress", tasks: [{ title: "Replace the hose", done: false }, { title: "Test the circuit", done: false }] });
    const api = fakeApi({ permissions: all, workOrders: [underWay] });
    await renderAt(api, detail);
    const form = await screen.findByRole("form", { name: "What was done" });
    fireEvent.click(within(form).getByRole("checkbox", { name: "Replace the hose" }));
    api.elsewhere.workOrders(underWay.id, { tasks: [{ title: "Replace the hose", done: false }, { title: "Test the circuit", done: true }] });
    fireEvent.click(within(form).getByRole("button", { name: "Save the report" }));

    fireEvent.click(await within(form).findByRole("button", { name: "Show their version instead" }));

    await waitFor(() => { expect(within(form).getByRole("checkbox", { name: "Test the circuit" })).toBeChecked(); });
    expect(within(form).getByRole("checkbox", { name: "Replace the hose" })).not.toBeChecked();
    expect(within(form).queryByRole("alert")).not.toBeInTheDocument();
  });

  it("saves the costs after the report without a conflict with oneself", async () => {
    const api = fakeApi({ permissions: all, workOrders: [workOrder({ status: "in_progress", priceable: true })] });
    await renderAt(api, detail);
    const report = await screen.findByRole("form", { name: "What was done" });
    fireEvent.click(within(report).getByRole("checkbox", { name: "Replace the hose" }));
    fireEvent.click(within(report).getByRole("button", { name: "Save the report" }));
    expect(await screen.findByText("Report saved")).toBeInTheDocument();
    const costs = screen.getByRole("form", { name: "Enter the cost" });
    fireEvent.change(within(costs).getByRole("textbox", { name: /^Hourly rate/ }), { target: { value: "40" } });
    fireEvent.click(within(costs).getByRole("button", { name: "Save the cost" }));

    expect(await screen.findByText("Total")).toBeInTheDocument();
    expect(screen.queryByText("Someone else saved a change here while you were editing.")).not.toBeInTheDocument();
  });

  it("enters the cost for those who may, and shows the figures", async () => {
    const api = fakeApi({ permissions: all, workOrders: [workOrder({ status: "completed", priceable: true, labourHours: 2 })] });
    await renderAt(api, detail);
    await heading("OT-2026-0001");

    const form = await screen.findByRole("form", { name: "Enter the cost" });
    fireEvent.change(within(form).getByRole("textbox", { name: /^Hourly rate/ }), { target: { value: "40" } });
    fireEvent.change(within(form).getByRole("textbox", { name: /^Parts \(/ }), { target: { value: "120,5" } });
    fireEvent.click(within(form).getByRole("button", { name: "Save the cost" }));

    await waitFor(() => { expect(api.sent.find((c) => c.method === "PUT")?.body).toMatchObject({ labourRate: 40, partsCost: 120.5, externalCost: 0 }); });
    expect(await screen.findByText("Total")).toBeInTheDocument();
  });

  it("shows what parts issued from stores cost, apart from the total and in their own currency", async () => {
    const issued = workOrder({ status: "in_progress", issuedParts: [{ currency: "MAD", amount: 25 }, { currency: "EUR", amount: 7 }] });
    await renderAt(fakeApi({ permissions: reader, workOrders: [issued] }), detail);

    expect(await screen.findByText(/^Parts issued from stores: MAD\s25\.00 \+ €7\.00, not counted in the total$/)).toBeInTheDocument();
  });

  it("draws no cost, not even a zero, when the server sends none", async () => {
    await renderAt(fakeApi({ permissions: reader, workOrders: [workOrder({ status: "completed", priceable: false })] }), detail);
    await heading("OT-2026-0001");

    expect(screen.queryByRole("heading", { name: "Cost" })).not.toBeInTheDocument();
    expect(screen.queryByRole("form", { name: "Enter the cost" })).not.toBeInTheDocument();
  });

  it("offers a reader no step, and has no accessibility violation", async () => {
    const { container } = await renderAt(fakeApi({ permissions: reader, workOrders: [workOrder({ status: "completed" })] }), detail);
    await heading("OT-2026-0001");

    expect(screen.queryByRole("button", { name: /Verify|Approve|Schedule|Send back/ })).not.toBeInTheDocument();
    expect(screen.getByText("Replace the hose")).toBeInTheDocument();
    expect((await axe.run(container, { rules: { "color-contrast": { enabled: false } } })).violations).toEqual([]);
  });

  it("verifies a replacement with the meters read, why the part came off and the new serial number", async () => {
    const replacement = workOrder({
      status: "completed", type: "replacement", replacement: { installationId: "0192f0c1-0000-7000-8000-00000000f001", componentTypeId: "0192f0c1-0000-7000-8000-00000000f002" },
    });
    const machine = asset({ id: replacement.assetId });
    const api = fakeApi({ permissions: all, workOrders: [replacement], assets: [machine], meters: { [machine.id]: [meterOf()] } });
    await renderAt(api, detail);
    await heading("OT-2026-0001");

    fireEvent.click(await screen.findByRole("button", { name: "Verify" }));
    const dialog = await screen.findByRole("dialog");
    fireEvent.change(await within(dialog).findByRole("textbox", { name: /^Meter reading/ }), { target: { value: "4300,5" } });
    fireEvent.click(within(dialog).getByRole("combobox", { name: /^Reason/ }));
    fireEvent.click(await screen.findByRole("option", { name: "Failure" }));
    fireEvent.change(within(dialog).getByRole("textbox", { name: /^Serial number of the new part/ }), { target: { value: " SN-9 " } });
    fireEvent.click(within(dialog).getByRole("button", { name: "Verify" }));

    await waitFor(() => { expect(posted(api)).toHaveLength(1); });
    expect(posted(api)[0]).toMatchObject({
      action: "verify", replacement: { reason: "failure", serialNumber: "SN-9", readings: [{ value: "4300.5" }] },
    });
  });

  it("offers the pieces issued to it, and accepts another number while saying it was not issued", async () => {
    const replacement = workOrder({
      status: "completed", type: "replacement", replacement: { installationId: "0192f0c1-0000-7000-8000-00000000f001", componentTypeId: "0192f0c1-0000-7000-8000-00000000f002" },
    });
    const api = fakeApi({ permissions: all, workOrders: [replacement], assets: [asset({ id: replacement.assetId })], issuedPieces: [{ itemCode: "INJ-01", serial: "SN-2" }] });
    await renderAt(api, detail);
    await heading("OT-2026-0001");
    fireEvent.click(await screen.findByRole("button", { name: "Verify" }));
    const dialog = await screen.findByRole("dialog");
    const number = { name: /^Serial number of the new part/ };
    const type = (value: string) => { fireEvent.change(within(dialog).getByRole("textbox", number), { target: { value } }); };
    const pick = async (option: string) => {
      fireEvent.click(await within(dialog).findByRole("combobox", { name: "Piece issued for this work" }));
      fireEvent.click(await screen.findByRole("option", { name: option }));
    };
    const notIssued = /^This number was not issued from a store/;

    await pick("another number");
    type("sn-7");
    expect(within(dialog).getByText(notIssued)).toBeInTheDocument();
    type(" sn-2 ");
    expect(within(dialog).queryByText(notIssued)).not.toBeInTheDocument();
    await pick("INJ-01 — SN-2");
    expect(within(dialog).queryByRole("textbox", number)).not.toBeInTheDocument();
    fireEvent.click(within(dialog).getByRole("button", { name: "Verify" }));

    await waitFor(() => { expect(posted(api)).toHaveLength(1); });
    expect(posted(api)[0]).toMatchObject({ action: "verify", replacement: { serialNumber: "SN-2" } });
  });

  it("verifies any other work order at once, with no question", async () => {
    const api = fakeApi({ permissions: all, workOrders: [workOrder({ status: "completed" })] });
    await renderAt(api, detail);
    await heading("OT-2026-0001");

    fireEvent.click(await screen.findByRole("button", { name: "Verify" }));

    await waitFor(() => { expect(posted(api)).toHaveLength(1); });
    expect(posted(api)[0]).toMatchObject({ action: "verify" });
    expect(screen.queryByRole("dialog")).not.toBeInTheDocument();
  });
});
