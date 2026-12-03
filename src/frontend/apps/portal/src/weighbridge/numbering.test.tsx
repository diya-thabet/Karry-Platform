import { createMemoryHistory } from "@tanstack/react-router";
import { fireEvent, render, screen, within } from "@testing-library/react";
import axe from "axe-core";
import { signedInAuth } from "@karry/auth/testing";
import { createI18n } from "@karry/i18n";
import { App } from "../App";
import { device, fakeApi, site, type NumberBlock } from "../testing/fakeApi";
import { numberingChanges } from "./numbering";

const admin = ["weighbridge.numbering.manage", "identity.devices.manage", "organization.sites.read"];
const desk = device({ id: "0192f0c1-0000-7000-8000-00000000d002", name: "Pont-bascule 1", role: "weighbridge" });

const block = (overrides: Partial<NumberBlock>): NumberBlock => ({
  id: "0192f0c1-0000-7000-8000-00000000b001", siteId: site().id, deviceId: desk.id, first: 101, last: 150, next: 112, status: "open",
  reservedAt: "2026-12-03T06:00:00Z", closedAt: null, ...overrides,
});
const blocks = [
  block({}),
  block({ id: "0192f0c1-0000-7000-8000-00000000b000", first: 51, last: 100, next: 101, status: "used", reservedAt: "2026-12-01T06:00:00Z", closedAt: "2026-12-03T06:00:00Z" }),
];

async function renderAt(path: string, api: ReturnType<typeof fakeApi>) {
  const i18n = await createI18n({ language: "en", pseudo: false });
  const auth = await signedInAuth({ stepUp: true });
  render(<App i18n={i18n} auth={auth} api={api.client} history={createMemoryHistory({ initialEntries: [path] })} />);
  return auth;
}

const setup = (more: Partial<Parameters<typeof fakeApi>[0]> = {}) =>
  fakeApi({ permissions: admin, sites: [site()], devices: [desk], numberBlocks: blocks, ...more });

describe("the company's ticket numbering (ADR-0043, P3.3)", () => {
  it("changes only what the form changed", () => {
    const held = { policy: "online_only", storedTareAllowed: false, version: '"1"' };
    expect(numberingChanges(held, { policy: "online_only", storedTareAllowed: false })).toEqual({ policy: null, storedTare: null });
    expect(numberingChanges(held, { policy: "provisional_allowed", storedTareAllowed: true })).toEqual({ policy: "provisional_allowed", storedTare: true });
  });

  it("is reached from settings by the company's administrator, and saves the policy then the stored tare on the newer version", async () => {
    const api = setup();
    await renderAt("/settings", api);

    fireEvent.click(await screen.findByRole("link", { name: "Ticket numbering" }));

    const form = await screen.findByRole("form", { name: "Desks without a number" });
    expect(within(form).getByRole("combobox", { name: /^When a desk has no number left/ })).toHaveTextContent("It waits for the network: no ticket without its number");
    const save = within(form).getByRole("button", { name: "Save" });
    expect(save).toBeDisabled();
    fireEvent.click(within(form).getByRole("combobox", { name: /^When a desk has no number left/ }));
    fireEvent.click(await screen.findByRole("option", { name: "It gives a provisional number, replaced by the next number once online" }));
    fireEvent.click(within(form).getByRole("checkbox", { name: /single pass with the truck’s registered tare/ }));
    fireEvent.click(save);

    expect(await screen.findByText("Numbering saved")).toBeInTheDocument();
    expect(api.writes()).toEqual([
      { method: "PUT", path: "/api/v1/weighbridge/numbering", body: { policy: "provisional_allowed" } },
      { method: "PUT", path: "/api/v1/weighbridge/numbering/stored-tare", body: { allowed: true } },
    ]);
    // The form is filled again from the saved version.
    const saved = await screen.findByRole("form", { name: "Desks without a number" });
    expect(within(saved).getByRole("checkbox", { name: /single pass/ })).toBeChecked();
    const results = await axe.run(saved, { rules: { "color-contrast": { enabled: false } } });
    expect(results.violations).toEqual([]);
  });

  it("asks for a recent sign-in before the change, then makes it", async () => {
    let refused = false;
    const api = setup({ needsStepUp: () => (refused ? false : (refused = true)) });
    const auth = await renderAt("/settings/numbering", api);

    const form = await screen.findByRole("form", { name: "Desks without a number" });
    fireEvent.click(within(form).getByRole("checkbox", { name: /single pass with the truck’s registered tare/ }));
    fireEvent.click(within(form).getByRole("button", { name: "Save" }));

    expect(await screen.findByText("Numbering saved")).toBeInTheDocument();
    expect(auth.stepUps).toBe(1);
  });

  it("lists the open blocks with their site and desk, and the used ones on request", async () => {
    await renderAt("/settings/numbering", setup());

    const table = await screen.findByRole("table", { name: "Blocks of numbers" });
    expect(await within(table).findByRole("row", { name: /CAR-NORD Pont-bascule 1 101 to 150 112 Open/ })).toBeInTheDocument();
    expect(within(table).queryByText("51 to 100")).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole("checkbox", { name: "Show used and voided blocks" }));

    expect(await within(table).findByRole("row", { name: /51 to 100 — Used/ })).toBeInTheDocument();
  });

  it("voids what an open block has left, with the reason, and the desk never issues those numbers", async () => {
    const api = setup();
    await renderAt("/settings/numbering", api);

    fireEvent.click(await screen.findByRole("button", { name: "Void numbers 112 to 150" }));
    const dialog = await screen.findByRole("dialog", { name: "Void numbers 112 to 150?" });
    const confirm = within(dialog).getByRole("button", { name: "Void the numbers" });
    expect(confirm).toBeDisabled();
    fireEvent.change(within(dialog).getByRole("textbox", { name: "Why" }), { target: { value: "Desk stolen" } });
    fireEvent.click(confirm);

    expect(await screen.findByText("Numbers voided")).toBeInTheDocument();
    expect(api.writes()).toEqual([{ method: "POST", path: `/api/v1/weighbridge/number-blocks/${blocks[0]?.id ?? ""}/void`, body: { reason: "Desk stolen" } }]);
    expect(await screen.findByText("No block of numbers.")).toBeInTheDocument();
  });

  it("is not offered without the permission", async () => {
    await renderAt("/settings", fakeApi({ permissions: ["identity.devices.manage"] }));

    expect(await screen.findByRole("link", { name: "Site tablets" })).toBeInTheDocument();
    expect(screen.queryByRole("link", { name: "Ticket numbering" })).not.toBeInTheDocument();
  });
});
