import { createMemoryHistory } from "@tanstack/react-router";
import { fireEvent, render, screen, within } from "@testing-library/react";
import axe from "axe-core";
import { signedInAuth } from "@karry/auth/testing";
import { createI18n } from "@karry/i18n";
import { App } from "../App";
import { fakeApi, site } from "../testing/fakeApi";
import type { Delivery, Dip, Dispense, OtherUse, Storage } from "./api";

const reader = ["fuel.storages.read", "organization.sites.read"];
const manager = [...reader, "fuel.other-use.approve"];
const tank: Storage = {
  id: "0192f0c1-0000-7000-8000-00000000f001", siteId: site().id, code: "T-01", kind: "tank", product: "diesel", name: "Cuve atelier",
  capacityLitres: 20000, meterSerial: null, status: "active", version: '"1"',
};
const user = "0192f0c1-0000-7000-8000-000000000501";
const machine = "0192f0c1-0000-7000-8000-000000007001";

const dips: Dip[] = [
  { id: "d1", at: "2026-12-09T07:15:00Z", dipCm: 42.5, litres: 425, calibrationNumber: 1, flags: [], signerId: user },
  { id: "d2", at: "2026-12-09T08:15:00Z", dipCm: 150, litres: null, calibrationNumber: null, flags: ["DIP_OUT_OF_RANGE"], signerId: user },
];
const deliveries: Delivery[] = [
  { id: "v1", at: "2026-12-08T09:00:00Z", supplier: "Agil", noteNumber: "BL-2041", orderedLitres: 5000, deliveredLitres: 4800.5, measuredLitres: 4790, calibrationNumber: 1, flags: [], signerId: user },
];
const dispenses: Dispense[] = [
  { id: "x1", at: "2026-12-09T09:30:00Z", assetId: machine, litres: 120.25, totalizerBefore: 5000, totalizerAfter: 5120.25, flags: ["LITRES_OVER_TANK"], signerId: user, receiverId: user },
];
const sale = (id: string, extra: Partial<OtherUse> = {}): OtherUse => ({
  id, at: "2026-12-09T10:00:00Z", kind: "sale", counterparty: "Entreprise Ben Ali", litres: 40, reason: "Dépannage d’un voisin en panne sèche", flags: [], signerId: user, ...extra,
});

async function renderAt(api: ReturnType<typeof fakeApi>) {
  const i18n = await createI18n({ language: "en", pseudo: false });
  const auth = await signedInAuth({ stepUp: true });
  render(<App i18n={i18n} auth={auth} api={api.client} history={createMemoryHistory({ initialEntries: [`/settings/fuel-storages/${tank.id}`] })} />);
}

const setup = (permissions: string[], uses: OtherUse[] = []) => fakeApi({ permissions, sites: [site()], storages: [tank], dips, deliveries, dispenses, otherUses: uses });

describe("what the tablets signed on a storage (US-P3-FUEL-01 to 05)", () => {
  it("lists the dips, deliveries and refuels, with their flags and a link to the machine", async () => {
    await renderAt(setup(reader));

    const dipTable = await screen.findByRole("table", { name: "Dip readings" });
    expect(await within(dipTable).findByText("Dip off the table")).toBeInTheDocument();
    expect(within(dipTable).getByText("425")).toBeInTheDocument();
    const deliveryTable = screen.getByRole("table", { name: "Deliveries" });
    expect(await within(deliveryTable).findByText("Agil · BL-2041")).toBeInTheDocument();
    expect(within(deliveryTable).getByText("4,800.5")).toBeInTheDocument();
    expect(within(deliveryTable).getByText("4,790")).toBeInTheDocument();
    const refuels = screen.getByRole("table", { name: "Refuels" });
    expect(await within(refuels).findByText("More than the machine's tank")).toBeInTheDocument();
    expect(within(refuels).getByRole("link", { name: "Open the machine" })).toHaveAttribute("href", `/assets/${machine}`);
  });

  it("shows an other use waiting, without a decision control to someone who cannot decide", async () => {
    await renderAt(setup(reader, [sale("u1")]));

    const table = await screen.findByRole("table", { name: "Fuel for something else" });
    expect(await within(table).findByText("Sale · Entreprise Ben Ali")).toBeInTheDocument();
    expect(within(table).getByText("Waiting for a site manager")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Approve" })).not.toBeInTheDocument();
  });

  it("lets a site manager approve with no note, and shows the decision", async () => {
    const api = setup(manager, [sale("u1")]);
    await renderAt(api);

    fireEvent.click(await screen.findByRole("button", { name: "Approve" }));

    expect(await screen.findByText("Approved", { selector: "span" })).toBeInTheDocument();
    expect(api.writes().at(-1)).toMatchObject({ method: "POST", path: "/api/v1/fuel/other-uses/u1/decision", body: { decision: "approve", note: null } });
    expect(screen.queryByRole("button", { name: "Approve" })).not.toBeInTheDocument();
  });

  it("asks for a reason of ten characters to decline, then shows it", async () => {
    const api = setup(manager, [sale("u1")]);
    await renderAt(api);

    const decline = await screen.findByRole("button", { name: "Decline" });
    expect(decline).toBeDisabled();
    fireEvent.change(screen.getByRole("textbox", { name: /Note/ }), { target: { value: "trop court" } });
    expect(screen.getByRole("button", { name: "Decline" })).toBeEnabled();
    fireEvent.change(screen.getByRole("textbox", { name: /Note/ }), { target: { value: "court" } });
    expect(screen.getByRole("button", { name: "Decline" })).toBeDisabled();
    expect(screen.getByRole("button", { name: "Approve" })).toBeDisabled();
    fireEvent.change(screen.getByRole("textbox", { name: /Note/ }), { target: { value: "Pas de bon de sortie" } });
    fireEvent.click(screen.getByRole("button", { name: "Decline" }));

    expect(await screen.findByText("Declined", { selector: "span" })).toBeInTheDocument();
    expect(screen.getByText("Pas de bon de sortie")).toBeInTheDocument();
    expect(api.writes().at(-1)).toMatchObject({ body: { decision: "decline", note: "Pas de bon de sortie" } });
  });

  it("has no serious accessibility violation with a decision to take", async () => {
    await renderAt(setup(manager, [sale("u1"), sale("u2", { decision: { verdict: "approved", note: null, decidedBy: "m", decidedAt: "2026-12-09T11:00:00Z" } })]));

    await screen.findByRole("button", { name: "Approve" });
    expect((await axe.run(document.body, { rules: { "color-contrast": { enabled: false } } })).violations).toEqual([]);
  });
});
