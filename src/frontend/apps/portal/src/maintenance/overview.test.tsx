import { createMemoryHistory } from "@tanstack/react-router";
import { fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import axe from "axe-core";
import { signedInAuth } from "@karry/auth/testing";
import { createI18n } from "@karry/i18n";
import { App } from "../App";
import { asset, fakeApi } from "../testing/fakeApi";
import { downtimeEvent } from "../testing/fake/factories";
import { along } from "./outlook";

const all = ["maintenance.installations.read", "maintenance.installations.manage", "maintenance.workorders.read", "maintenance.alerts.read", "assets.registry.read"];
const machine = asset();

const kpis = {
  formulaVersion: "kpi-1", from: "2026-11-16T00:00:00Z", to: "2026-12-16T00:00:00Z",
  machines: [{ assetId: machine.id, assetCode: machine.code, siteId: machine.siteId, figures: { periodHours: 720, plannedHours: 10, unplannedHours: 10, failures: 2, operatingHours: 400, availability: 97.22, mttr: 5, mtbf: 200, mtbfUnknown: null } }],
  total: { periodHours: 720, plannedHours: 10, unplannedHours: 10, failures: 2, operatingHours: 400, availability: 97.22, mttr: 5, mtbf: null, mtbfUnknown: "no_failure" as const },
};

async function renderAt(api: ReturnType<typeof fakeApi>, path: string) {
  const i18n = await createI18n({ language: "en", pseudo: false });
  const auth = await signedInAuth({ stepUp: true });
  return render(<App i18n={i18n} auth={auth} api={api.client} history={createMemoryHistory({ initialEntries: [path] })} />);
}

describe("the maintenance overview (US-P4-ANA-02)", () => {
  it("shows the figures of the type, why one is not defined, and each machine's own", async () => {
    const api = fakeApi({ permissions: all, assets: [machine], kpis });
    const { container } = await renderAt(api, "/maintenance/overview");

    expect(await screen.findByRole("heading", { level: 1, name: "Maintenance overview" })).toBeInTheDocument();
    expect(await screen.findByText("Not defined: no failure")).toBeInTheDocument();
    const row = await screen.findByRole("row", { name: new RegExp(machine.code) });
    expect(within(row).getByText("97.22 %")).toBeInTheDocument();
    expect(within(row).getByText("200 h")).toBeInTheDocument();
    expect((await axe.run(container, { rules: { "color-contrast": { enabled: false } } })).violations).toEqual([]);
  });

  it("lays the next 90 days' replacements on a line of time, planned ones marked, and says how many have no date", async () => {
    const replacement = { installationId: "i-1", assetId: machine.id, assetCode: machine.code, partName: "Jaw plate", position: "left", date: "2027-01-20", scheduled: true, workOrderId: null, orderBy: "2027-01-13" };
    await renderAt(fakeApi({ permissions: all, assets: [machine], kpis, replacements: [replacement] }), "/maintenance/overview");

    const list = await screen.findByRole("list", { name: "Replacements in the next 90 days" });

    expect(within(list).getByRole("listitem")).toHaveTextContent(/Jaw plate.*Scheduled on.*Order by/);
    expect(screen.getByText("Parts without a date, not shown: 1")).toBeInTheDocument();
    expect(along("2027-01-10", "2027-02-24")).toBe(0.5);
    expect(along("2027-01-10", "2026-12-01")).toBe(0);
  });

  it("shows the work waiting as the server counts it, and nothing of it to someone who may not read it", async () => {
    await renderAt(fakeApi({ permissions: all, assets: [machine], kpis, backlog: { week: 3, month: 2, older: 1 } }), "/maintenance/overview");
    const waiting = await screen.findByRole("region", { name: "Waiting" });
    expect(await within(waiting).findByText("3")).toBeInTheDocument();
  });

  it("hides the waiting work from someone without those permissions", async () => {
    await renderAt(fakeApi({ permissions: ["maintenance.installations.read", "assets.registry.read"], assets: [machine], kpis }), "/maintenance/overview");
    await screen.findByRole("heading", { level: 1, name: "Maintenance overview" });

    expect(screen.queryByRole("region", { name: "Waiting" })).not.toBeInTheDocument();
  });
});

describe("a machine's downtime (US-P4-MNT-11)", () => {
  it("lists the stops with where each was known from, and lets a person correct the cause of one they can", async () => {
    const api = fakeApi({
      permissions: all, assets: [machine],
      downtime: [downtimeEvent({ assetId: machine.id }), downtimeEvent({ id: "0192f0c1-0000-7000-8000-00000000d002", assetId: machine.id, source: "shift_stoppage", placed: true, cause: "weather" })],
    });
    await renderAt(api, `/assets/${machine.id}`);

    const region = await screen.findByRole("region", { name: "Downtime" });

    expect(await within(region).findByText("Shift stop (estimate)")).toBeInTheDocument();
    expect(within(region).getByText("Weather")).toBeInTheDocument();
    fireEvent.click(within(region).getByRole("combobox", { name: /^Cause/ }));
    fireEvent.click(await screen.findByRole("option", { name: "Electrical" }));
    await waitFor(() => { expect(api.sent.find((call) => call.method === "PUT")?.body).toEqual({ cause: "electrical" }); });
  });

  it("records a stop by hand", async () => {
    const api = fakeApi({ permissions: all, assets: [machine] });
    await renderAt(api, `/assets/${machine.id}`);
    const region = await screen.findByRole("region", { name: "Downtime" });

    fireEvent.click(within(region).getByRole("button", { name: "Record a stop" }));
    const form = within(region).getByRole("form", { name: "Record a stop" });
    fireEvent.change(within(form).getByLabelText(/^From/), { target: { value: "2026-12-10T08:00" } });
    fireEvent.click(within(form).getByRole("button", { name: "Save the stop" }));

    await waitFor(() => { expect(api.sent.find((call) => call.method === "POST")?.body).toMatchObject({ assetId: machine.id, cause: "mechanical", endedAt: null }); });
  });

  it("ends a stop recorded as still down, once the machine ran again after it stopped", async () => {
    const open = { assetId: machine.id, startedAt: "2026-12-10T08:00:00Z", endedAt: null };
    const api = fakeApi({
      permissions: all, assets: [machine],
      downtime: [downtimeEvent(open), downtimeEvent({ ...open, id: "0192f0c1-0000-7000-8000-00000000d002", source: "work_order" })],
    });
    await renderAt(api, `/assets/${machine.id}`);
    const region = await screen.findByRole("region", { name: "Downtime" });

    // One button for two open stops: a work order ends its own.
    fireEvent.click(await within(region).findByRole("button", { name: "End the stop" }));
    const form = within(region).getByRole("form", { name: "End the stop" });
    const ranAgain = within(form).getByLabelText(/^Ran again at/);
    const end = within(form).getByRole("button", { name: "End the stop" });
    fireEvent.change(ranAgain, { target: { value: "2026-12-09T08:00" } });
    expect(end).toBeDisabled();
    fireEvent.change(ranAgain, { target: { value: "2026-12-11T10:00" } });
    fireEvent.click(end);

    await waitFor(() => { expect(within(region).queryByRole("form", { name: "End the stop" })).not.toBeInTheDocument(); });
    expect(api.sent.find((call) => call.method === "PUT")?.body).toEqual({ endedAt: new Date("2026-12-11T10:00").toISOString() });
    expect(within(region).queryByRole("button", { name: "End the stop" })).not.toBeInTheDocument();
  });

  it("is not shown to someone who may not see the parts", async () => {
    await renderAt(fakeApi({ permissions: ["assets.registry.read"], assets: [machine] }), `/assets/${machine.id}`);
    await screen.findByRole("heading", { level: 1 });

    expect(screen.queryByRole("region", { name: "Downtime" })).not.toBeInTheDocument();
  });
});
