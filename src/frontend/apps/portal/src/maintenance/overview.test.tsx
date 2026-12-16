import { createMemoryHistory } from "@tanstack/react-router";
import { fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import axe from "axe-core";
import { signedInAuth } from "@karry/auth/testing";
import { createI18n } from "@karry/i18n";
import { App } from "../App";
import { asset, fakeApi } from "../testing/fakeApi";
import { downtimeEvent } from "../testing/fake/factories";
import { backlogByAge } from "./backlog";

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

  it("counts the work still open by how long ago it was asked", () => {
    const now = new Date("2026-12-16T00:00:00Z");
    const of = (status: string, requestedAt: string) => ({ status, requestedAt });

    expect(backlogByAge([
      of("requested", "2026-12-14T00:00:00Z"), of("scheduled", "2026-12-01T00:00:00Z"), of("in_progress", "2026-10-01T00:00:00Z"), of("closed", "2026-10-01T00:00:00Z"),
    ], now)).toEqual({ week: 1, month: 1, older: 1 });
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

  it("is not shown to someone who may not see the parts", async () => {
    await renderAt(fakeApi({ permissions: ["assets.registry.read"], assets: [machine] }), `/assets/${machine.id}`);
    await screen.findByRole("heading", { level: 1 });

    expect(screen.queryByRole("region", { name: "Downtime" })).not.toBeInTheDocument();
  });
});
