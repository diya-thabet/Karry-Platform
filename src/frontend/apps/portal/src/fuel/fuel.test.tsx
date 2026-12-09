import { createMemoryHistory } from "@tanstack/react-router";
import { fireEvent, render, screen, within } from "@testing-library/react";
import axe from "axe-core";
import { signedInAuth } from "@karry/auth/testing";
import { createI18n } from "@karry/i18n";
import { App } from "../App";
import { fakeApi, site } from "../testing/fakeApi";
import type { Storage } from "./api";
import { typedNumber } from "./format";

const admin = ["fuel.storages.read", "fuel.storages.manage", "fuel.calibrations.manage", "fuel.stock.open", "organization.sites.read"];
const tank: Storage = {
  id: "0192f0c1-0000-7000-8000-00000000f001", siteId: site().id, code: "T-01", kind: "tank", product: "diesel", name: "Cuve atelier",
  capacityLitres: 20000, meterSerial: null, status: "active", version: '"1"',
};

async function renderAt(path: string, api: ReturnType<typeof fakeApi>) {
  const i18n = await createI18n({ language: "en", pseudo: false });
  const auth = await signedInAuth({ stepUp: true });
  render(<App i18n={i18n} auth={auth} api={api.client} history={createMemoryHistory({ initialEntries: [path] })} />);
}

const setup = (more: Partial<Parameters<typeof fakeApi>[0]> = {}) => fakeApi({ permissions: admin, sites: [site()], storages: [tank], ...more });

const accessible = async (element: Element) => {
  expect((await axe.run(element, { rules: { "color-contrast": { enabled: false } } })).violations).toEqual([]);
};

describe("fuel storages (US-P3-FUEL-01, ADR-0046)", () => {
  it("reads a number typed with a dot or a decimal comma, and nothing else", () => {
    expect(typedNumber("12,5")).toBe(12.5);
    expect(typedNumber("20 000.50")).toBe(20000.5);
    expect(typedNumber("-1")).toBeNull();
    expect(typedNumber("")).toBeNull();
  });

  it("are reached from settings, listed, and a new one registered", async () => {
    const api = setup();
    await renderAt("/settings", api);

    fireEvent.click(await screen.findByRole("link", { name: "Fuel storages" }));
    expect(await screen.findByRole("link", { name: "T-01" })).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "New storage" }));
    const dialog = await screen.findByRole("dialog");
    fireEvent.click(within(dialog).getByRole("combobox", { name: /^Site/ }));
    fireEvent.click(await screen.findByRole("option", { name: new RegExp(site().code) }));
    fireEvent.change(within(dialog).getByRole("textbox", { name: "Code" }), { target: { value: "B-01" } });
    fireEvent.change(within(dialog).getByRole("textbox", { name: "Name" }), { target: { value: "Citerne" } });
    fireEvent.change(within(dialog).getByRole("textbox", { name: "Capacity (L)" }), { target: { value: "3000,5" } });
    await accessible(dialog);
    fireEvent.click(within(dialog).getByRole("button", { name: "Save" }));

    expect(await screen.findByRole("link", { name: "B-01" })).toBeInTheDocument();
    expect(api.writes()).toEqual([{
      method: "POST", path: "/api/v1/fuel/storages",
      body: { siteId: site().id, code: "B-01", kind: "tank", product: "diesel", name: "Citerne", capacityLitres: 3000.5, meterSerial: null },
    }]);
  });

  it("imports a calibration table, declares the opening stock and corrects it with a reason", async () => {
    const api = setup();
    await renderAt(`/settings/fuel-storages/${tank.id}`, api);

    const table = await screen.findByRole("form", { name: "New calibration table" });
    const csv = within(table).getByRole("textbox", { name: /^Points/ });
    fireEvent.change(within(table).getByLabelText("CSV file"), { target: { files: [new File(["0;0\n100;1000"], "t.csv")] } });
    await vi.waitFor(() => { expect(csv).toHaveValue("0;0\n100;1000"); });
    fireEvent.click(within(table).getByRole("button", { name: "Import" }));
    expect(await screen.findByText("In force")).toBeInTheDocument();

    const first = await screen.findByRole("form", { name: "Declare the opening stock" });
    fireEvent.change(within(first).getByRole("textbox", { name: /^Dip \(cm\)/ }), { target: { value: "42,5" } });
    fireEvent.click(within(first).getByRole("button", { name: "Declare the opening stock" }));

    const again = await screen.findByRole("form", { name: "Correct the opening stock" });
    const correct = within(again).getByRole("button", { name: "Correct the opening stock" });
    fireEvent.change(within(again).getByRole("textbox", { name: /^Dip \(cm\)/ }), { target: { value: "43" } });
    expect(correct).toBeDisabled();
    fireEvent.change(within(again).getByRole("textbox", { name: "Reason" }), { target: { value: "Dip stick misread" } });
    expect(correct).toBeEnabled();
    await accessible(again);
    expect(api.writes().map((w) => w.body)).toEqual([{ csv: "0;0\n100;1000", effectiveFrom: null }, { dipCm: 42.5, on: null, reason: null }]);
  });

  it("changes the details on the version read, then archives", async () => {
    await renderAt(`/settings/fuel-storages/${tank.id}`, setup());

    const form = await screen.findByRole("form", { name: "Details" });
    fireEvent.change(within(form).getByRole("textbox", { name: "Name" }), { target: { value: "Cuve nord" } });
    fireEvent.click(within(form).getByRole("button", { name: "Save" }));
    expect(await screen.findByRole("heading", { name: "T-01 · Cuve nord" })).toBeInTheDocument();
    fireEvent.click(await screen.findByRole("button", { name: "Archive" }));
    expect(await screen.findByRole("button", { name: "Restore" })).toBeInTheDocument();
    expect(screen.queryByRole("form", { name: "New calibration table" })).not.toBeInTheDocument();
  });

  it("shows no change to a person who may only read", async () => {
    await renderAt(`/settings/fuel-storages/${tank.id}`, setup({ permissions: ["fuel.storages.read"] }));

    expect(await screen.findByRole("form", { name: "Details" })).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Save" })).not.toBeInTheDocument();
    expect(screen.queryByRole("form", { name: "New calibration table" })).not.toBeInTheDocument();
    expect(screen.queryByRole("form", { name: "Declare the opening stock" })).not.toBeInTheDocument();
  });
});
