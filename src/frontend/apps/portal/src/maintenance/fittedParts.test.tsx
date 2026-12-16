import { createMemoryHistory } from "@tanstack/react-router";
import { fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import axe from "axe-core";
import { signedInAuth } from "@karry/auth/testing";
import { createI18n } from "@karry/i18n";
import { App } from "../App";
import { asset, fakeApi, meterOf, part } from "../testing/fakeApi";
import { fittedPart } from "../testing/fake/factories";

const planner = ["assets.registry.read", "maintenance.catalog.read", "maintenance.installations.read", "maintenance.installations.manage"];
const mechanic = ["assets.registry.read", "maintenance.catalog.read", "maintenance.installations.read"];
const machine = asset();
const teeth = part({ name: "Bucket teeth", category: "wear-part" });
const machinePath = `/assets/${machine.id}`;

async function renderAt(api: ReturnType<typeof fakeApi>) {
  const i18n = await createI18n({ language: "en", pseudo: false });
  const auth = await signedInAuth({ stepUp: true });
  render(<App i18n={i18n} auth={auth} api={api.client} history={createMemoryHistory({ initialEntries: [machinePath] })} />);
  return await screen.findByRole("region", { name: "Fitted parts" });
}

const type = (label: RegExp, value: string) => { fireEvent.change(screen.getByRole("textbox", { name: label }), { target: { value } }); };

const sentTo = (api: ReturnType<typeof fakeApi>, path: string) => api.sent.find((call) => call.method === "POST" && call.path === path)?.body;

const world = { assets: [machine], meters: { [machine.id]: [meterOf()] }, parts: [teeth] };

describe("parts on a machine (US-P4-MNT-02 and 03)", () => {
  it("fits a part with the meter's last reading and a cost in the company's currency", async () => {
    const api = fakeApi({ permissions: planner, ...world });
    const panel = await renderAt(api);

    fireEvent.click(await within(panel).findByRole("button", { name: "Fit a part" }));
    fireEvent.click(await screen.findByRole("combobox", { name: /^Part/ }));
    fireEvent.click(await screen.findByRole("option", { name: "Bucket teeth" }));
    type(/^Position/, " Bucket ");
    await waitFor(() => { expect(screen.getByRole("textbox", { name: /^Meter reading/ })).toHaveValue("4250.5"); });
    type(/^Cost/, "1250,500");
    fireEvent.click(screen.getByRole("button", { name: "Record the fitting" }));

    const path = `/api/v1/maintenance/assets/${machine.id}/components`;
    await waitFor(() => { expect(sentTo(api, path)).toBeDefined(); });
    expect(sentTo(api, path)).toMatchObject({
      componentTypeId: teeth.id, position: "Bucket", installedAt: null, costAmount: "1250.500", estimated: false,
      readings: [{ meterId: meterOf().id, value: "4250.5" }],
    });
    expect(await within(panel).findByRole("cell", { name: "Bucket teeth" })).toBeInTheDocument();
  });

  it("takes a part off and says how long it lasted against its rating", async () => {
    const api = fakeApi({ permissions: planner, ...world, fitted: [fittedPart()] });
    const panel = await renderAt(api);

    fireEvent.click(await within(panel).findByRole("button", { name: "Take off Bucket teeth (Bucket)" }));
    await waitFor(() => { expect(screen.getByRole("textbox", { name: /^Meter reading/ })).toHaveValue("4250.5"); });
    fireEvent.click(screen.getByRole("button", { name: "Record the removal" }));

    expect(await within(panel).findByText("120% of its rated life")).toBeInTheDocument();
    expect(sentTo(api, `/api/v1/maintenance/components/${fittedPart().id}/removal`)).toMatchObject({ reason: "worn", removedAt: null, wearMm: null });
    expect(within(panel).queryByRole("button", { name: /^Take off/ })).not.toBeInTheDocument();
    expect((await axe.run(document.body, { rules: { "color-contrast": { enabled: false } } })).violations).toEqual([]);
  });

  it("says how many days a part has left and shows what that came from", async () => {
    const hours = { input: { unit: "hours", rating: 250, used: 100, rate: { perDay: 10, days: 30 } }, severity: 1, days: 15 };
    const calendar = { input: { unit: "days", rating: 400 }, severity: 1, why: "no_reading" };
    const fitted = fittedPart({}, { remaining: { estimates: [hours, calendar], limiting: hours, formulaVersion: "rul-1" } });
    const panel = await renderAt(fakeApi({ permissions: mechanic, ...world, fitted: [fitted] }));

    expect(await within(panel).findAllByText("Days left: 15")).not.toHaveLength(0);
    fireEvent.click(within(panel).getByText("Show calculation"));

    expect(within(panel).getByText("100 of 250 h used · 10 h a day · Days left: 15")).toBeInTheDocument();
    expect(within(panel).getByText("no meter reading to count from")).toBeInTheDocument();
  });

  it("shows the parts without any way to change them, and no cost, to someone who may only read", async () => {
    const panel = await renderAt(fakeApi({ permissions: mechanic, ...world, fitted: [fittedPart()] }));

    expect(await within(panel).findByRole("cell", { name: "Bucket teeth" })).toBeInTheDocument();
    expect(within(panel).queryByRole("button", { name: /Fit|Take off/ })).not.toBeInTheDocument();
    expect(within(panel).queryByRole("columnheader", { name: "Cost" })).not.toBeInTheDocument();
  });

  it("offers no cost field to someone who may fit parts but not price them", async () => {
    const panel = await renderAt(fakeApi({ permissions: planner, ...world, priceable: false }));

    fireEvent.click(await within(panel).findByRole("button", { name: "Fit a part" }));

    expect(await screen.findByRole("textbox", { name: /^Position/ })).toBeInTheDocument();
    expect(screen.queryByRole("textbox", { name: /^Cost/ })).not.toBeInTheDocument();
  });
});
