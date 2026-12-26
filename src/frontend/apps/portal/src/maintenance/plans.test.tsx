import { createMemoryHistory } from "@tanstack/react-router";
import { fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import axe from "axe-core";
import { signedInAuth } from "@karry/auth/testing";
import { createI18n } from "@karry/i18n";
import { App } from "../App";
import { asset, fakeApi } from "../testing/fakeApi";
import { dueItem, servicePlan } from "../testing/fake/factories";
import { inputOf, isValid, kitLine, emptyTask } from "./planDrafts";

const manage = ["maintenance.workorders.read", "maintenance.plans.manage", "maintenance.settings.manage", "assets.registry.read"];
const reader = ["maintenance.workorders.read"];

async function renderAt(api: ReturnType<typeof fakeApi>, path: string) {
  const i18n = await createI18n({ language: "en", pseudo: false });
  const auth = await signedInAuth({ stepUp: true });
  return render(<App i18n={i18n} auth={auth} api={api.client} history={createMemoryHistory({ initialEntries: [path] })} />);
}

const heading = async (name: string) => await screen.findByRole("heading", { level: 1, name });

const sent = (api: ReturnType<typeof fakeApi>, method: string) => api.sent.filter((call) => call.method === method).map((call) => call.body);

describe("service plans (US-P4-MNT-07)", () => {
  it("lists what is due, the most urgent state in words, and the plans", async () => {
    const api = fakeApi({ permissions: reader, plans: [servicePlan()], due: [dueItem({ state: "overdue", useLeft: -12 }), dueItem({ assetCode: "CAM-01", taskId: "t2", state: "ok", useLeft: 200 })] });
    const view = await renderAt(api, "/maintenance/plans");
    await heading("Service plans");

    const row = await screen.findByRole("row", { name: /PEL-01/ });

    expect(within(row).getByText("Overdue")).toBeInTheDocument();
    expect(screen.getByRole("row", { name: /CAM-01/ })).toHaveTextContent("Up to date");
    expect(screen.getByRole("link", { name: "Excavators" })).toBeInTheDocument();
    expect(screen.queryByRole("link", { name: "New plan" })).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Last done on…" })).not.toBeInTheDocument();
    const found = await axe.run(view.container);
    expect(found.violations).toEqual([]);
  });

  it("links a task that has a work order open to it", async () => {
    await renderAt(fakeApi({ permissions: reader, due: [dueItem({ openWorkOrderId: "0192f0c1-0000-7000-8000-00000000e001" })] }), "/maintenance/plans");
    await heading("Service plans");

    expect(await screen.findByRole("link", { name: "Open the work order" })).toHaveAttribute("href", "/maintenance/work-orders/0192f0c1-0000-7000-8000-00000000e001");
  });

  it("makes a plan for a machine type: a task every 250 hours, its checklist and its kit", async () => {
    const api = fakeApi({ permissions: manage, assets: [asset()] });
    await renderAt(api, "/maintenance/plans/new");
    await heading("New plan");

    fireEvent.change(screen.getByRole("textbox", { name: /^Name/ }), { target: { value: " Excavators " } });
    fireEvent.click(await screen.findByRole("combobox", { name: /^Type of machine/ }));
    fireEvent.click(await screen.findByRole("option", { name: "excavator" }));
    fireEvent.change(screen.getByRole("textbox", { name: /^Task name/ }), { target: { value: "250 h service" } });
    fireEvent.change(screen.getByRole("textbox", { name: /^Every \(hours or km of use\)/ }), { target: { value: "250" } });
    fireEvent.change(screen.getByRole("textbox", { name: /^Checklist/ }), { target: { value: "Change the oil\n\nGrease the boom" } });
    fireEvent.change(screen.getByRole("textbox", { name: /^Parts kit/ }), { target: { value: "Oil filter x2" } });
    fireEvent.click(screen.getByRole("button", { name: "Save" }));

    await waitFor(() => { expect(sent(api, "POST")).toHaveLength(1); });
    expect(sent(api, "POST")[0]).toMatchObject({
      name: "Excavators", assetType: "excavator", assetId: null,
      tasks: [{ name: "250 h service", interval: { use: 250, unit: "hours", days: null }, checklist: ["Change the oil", "Grease the boom"], kit: [{ name: "Oil filter", quantity: 2 }] }],
    });
  });

  it("keeps Save off until a task has a name and an interval", async () => {
    await renderAt(fakeApi({ permissions: manage }), "/maintenance/plans/new");
    await heading("New plan");

    fireEvent.change(screen.getByRole("textbox", { name: /^Name/ }), { target: { value: "Plan" } });

    expect(screen.getByRole("button", { name: "Save" })).toBeDisabled();
  });

  it("opens a plan, changes its tasks and archives it", async () => {
    const plan = servicePlan();
    const api = fakeApi({ permissions: manage, plans: [plan] });
    await renderAt(api, `/maintenance/plans/${plan.id}`);
    await heading("Plan");

    const name = await screen.findByRole("textbox", { name: /^Task name/ });
    expect(name).toHaveValue("250 h service");
    fireEvent.change(screen.getByRole("textbox", { name: /^Minutes it takes/ }), { target: { value: "90" } });
    fireEvent.click(screen.getByRole("button", { name: "Save" }));

    await waitFor(() => { expect(sent(api, "PUT")).toHaveLength(1); });
    expect(sent(api, "PUT")[0]).toMatchObject({ assetType: "excavator", tasks: [{ id: plan.tasks[0]?.id, estimatedMinutes: 90 }] });
  });

  it("asks before saving a plan over a task someone added meanwhile", async () => {
    const plan = servicePlan();
    const api = fakeApi({ permissions: manage, plans: [plan] });
    await renderAt(api, `/maintenance/plans/${plan.id}`);
    const name = await screen.findByRole("textbox", { name: /^Task name/ });
    fireEvent.change(name, { target: { value: "300 h service" } });
    const [task] = plan.tasks;
    api.elsewhere.plans(plan.id, { tasks: task ? [task, { ...task, id: "0192f0c1-0000-7000-8000-00000000f102", name: "Greasing" }] : [] });
    fireEvent.click(screen.getByRole("button", { name: "Save" }));

    fireEvent.click(await screen.findByRole("button", { name: "Show their version instead" }));

    await waitFor(() => { expect(screen.getAllByRole("textbox", { name: /^Task name/ }).map((box) => (box as HTMLInputElement).value)).toEqual(["250 h service", "Greasing"]); });
  });

  it("says when a task was last done on a machine", async () => {
    const api = fakeApi({ permissions: manage, due: [dueItem({ since: null })] });
    await renderAt(api, "/maintenance/plans");
    await heading("Service plans");

    fireEvent.click(await screen.findByRole("button", { name: "Last done on…" }));
    fireEvent.change(await screen.findByLabelText("Day"), { target: { value: "2026-10-01" } });
    fireEvent.click(screen.getByRole("button", { name: "Save" }));

    await waitFor(() => { expect(sent(api, "PUT")).toHaveLength(1); });
    expect(sent(api, "PUT")[0]).toMatchObject({ since: "2026-10-01", assetId: dueItem().assetId });
  });

  it("changes the due-soon window only for who may, and only with whole numbers", async () => {
    const api = fakeApi({ permissions: manage });
    await renderAt(api, "/maintenance/plans");
    await heading("Service plans");

    const days = await screen.findByRole("textbox", { name: /^Days before the date/ });
    fireEvent.change(days, { target: { value: "x" } });
    expect(screen.getByRole("button", { name: "Save the window" })).toBeDisabled();
    fireEvent.change(days, { target: { value: "14" } });
    fireEvent.click(screen.getByRole("button", { name: "Save the window" }));

    await waitFor(() => { expect(sent(api, "PUT")).toHaveLength(1); });
    expect(sent(api, "PUT")[0]).toEqual({ days: 14, sharePercent: 10 });
  });

  it("shows the window as a sentence to who may not change it", async () => {
    await renderAt(fakeApi({ permissions: reader }), "/maintenance/plans");
    await heading("Service plans");

    expect(await screen.findByText(/Due soon: 7 days before the date, or 10 % of the interval/)).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Save the window" })).not.toBeInTheDocument();
  });
});

describe("what is typed for a plan", () => {
  it("reads a kit line with or without a quantity", () => {
    expect(kitLine("Oil filter x2")).toEqual({ name: "Oil filter", quantity: 2 });
    expect(kitLine("Grease")).toEqual({ name: "Grease", quantity: 1 });
    expect(kitLine("Seal 1,5")).toEqual({ name: "Seal 1,5", quantity: 1 });
    expect(kitLine("Rope × 2,5")).toEqual({ name: "Rope", quantity: 2.5 });
  });

  it("needs a name and an interval in use or in days, never a wrong number", () => {
    const named = { ...emptyTask, name: "Service" };
    expect(isValid(named)).toBe(false);
    expect(isValid({ ...named, use: "250" })).toBe(true);
    expect(isValid({ ...named, days: "90" })).toBe(true);
    expect(isValid({ ...named, use: "0" })).toBe(false);
    expect(isValid({ ...named, use: "250", minutes: "x" })).toBe(false);
  });

  it("sends the unit only when there is a use interval", () => {
    expect(inputOf({ ...emptyTask, name: "S", days: "90" }).interval).toEqual({ use: null, unit: null, days: 90 });
    expect(inputOf({ ...emptyTask, name: "S", use: "5000", unit: "km" }).interval).toEqual({ use: 5000, unit: "km", days: null });
  });
});
