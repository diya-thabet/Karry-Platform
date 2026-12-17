import { createMemoryHistory } from "@tanstack/react-router";
import { fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import axe from "axe-core";
import { signedInAuth } from "@karry/auth/testing";
import { createI18n } from "@karry/i18n";
import { App } from "../App";
import { fakeApi, libraryPart, part } from "../testing/fakeApi";

const planner = ["maintenance.catalog.read", "maintenance.catalog.manage", "assets.registry.read"];
const mechanic = ["maintenance.catalog.read", "assets.registry.read"];
const filter = part();

async function renderAt(path: string, api: ReturnType<typeof fakeApi>) {
  const i18n = await createI18n({ language: "en", pseudo: false });
  const auth = await signedInAuth({ stepUp: true });
  render(<App i18n={i18n} auth={auth} api={api.client} history={createMemoryHistory({ initialEntries: [path] })} />);
}

async function choose(label: RegExp, option: string) {
  fireEvent.click(await screen.findByRole("combobox", { name: label }));
  fireEvent.click(await screen.findByRole("option", { name: option }));
}

const type = (label: RegExp, value: string) => { fireEvent.change(screen.getByRole("textbox", { name: label }), { target: { value } }); };

const sentTo = (api: ReturnType<typeof fakeApi>, method: string, path: string) => api.sent.find((call) => call.method === method && call.path === path)?.body;

describe("wear parts (US-P4-MNT-01)", () => {
  it("lists the parts from the sidebar, and someone who cannot change them reads a summary", async () => {
    await renderAt("/", fakeApi({ permissions: mechanic, parts: [filter] }));

    fireEvent.click(await screen.findByRole("link", { name: "Maintenance" }));
    const row = (await screen.findByRole("link", { name: "Oil filter" })).closest("tr") as HTMLElement;
    expect(within(row).getByText("250 h")).toBeInTheDocument();
    expect(within(row).getByText("Excavator")).toBeInTheDocument();
    expect(screen.queryByRole("link", { name: "New part" })).not.toBeInTheDocument();

    fireEvent.click(within(row).getByRole("link", { name: "Oil filter" }));
    expect(await screen.findByRole("region", { name: "Part details" })).toHaveTextContent("1R-0750");
    expect(screen.queryByRole("textbox")).not.toBeInTheDocument();
    expect((await axe.run(document.body, { rules: { "color-contrast": { enabled: false } } })).violations).toEqual([]);
  });

  it("adds a part with its lives and part numbers, a decimal comma included", async () => {
    const api = fakeApi({ permissions: planner });
    await renderAt("/maintenance/parts/new", api);

    await screen.findByRole("textbox", { name: /^Name/ });
    type(/^Name/, "Bucket teeth");
    await choose(/^Kind of part/, "Wear part");
    fireEvent.click(await screen.findByRole("checkbox", { name: "Excavator" }));
    type(/^Life in hours/, "450,5");
    type(/^Lead time/, "21");
    type(/^Maker’s part numbers/, "V39SD; V39TL");
    type(/^Other part numbers/, "X-1");
    fireEvent.click(screen.getByRole("button", { name: "Add the part" }));

    await waitFor(() => { expect(sentTo(api, "POST", "/api/v1/maintenance/component-types")).toBeDefined(); });
    expect(sentTo(api, "POST", "/api/v1/maintenance/component-types")).toEqual({
      name: "Bucket teeth", category: "wear-part", assetTypes: ["excavator"], lives: [{ unit: "hours", amount: "450.5" }], criticality: "B",
      supplier: null, leadTimeDays: 21, abrasionSensitive: false,
      partNumbers: [{ number: "V39SD", original: true }, { number: "V39TL", original: true }, { number: "X-1", original: false }],
    });
  });

  it("takes a part from the library as a draft that saving confirms", async () => {
    const api = fakeApi({ permissions: planner, library: [libraryPart()] });
    await renderAt("/maintenance/parts/library", api);

    fireEvent.click(await screen.findByRole("button", { name: "Add Jaw plates" }));

    expect(await screen.findByText("These figures are Karry’s drafts. Check them, then save to confirm.")).toBeInTheDocument();
    expect(sentTo(api, "POST", "/api/v1/maintenance/component-library/jaw-plates")).toEqual({ name: "Jaw plates" });
    fireEvent.click(screen.getByRole("button", { name: "Save the part" }));
    await waitFor(() => { expect(screen.queryByText(/Karry’s drafts/)).not.toBeInTheDocument(); });
  });

  it("says a library part is already in the catalogue instead of offering it again", async () => {
    await renderAt("/maintenance/parts/library", fakeApi({ permissions: planner, library: [libraryPart()], parts: [part({ name: "Mâchoires" }, { libraryKey: "jaw-plates" })] }));

    const row = (await screen.findByText("Jaw plates")).closest("tr") as HTMLElement;
    expect(await within(row).findByText("In your catalogue")).toBeInTheDocument();
    expect(within(row).queryByRole("button")).not.toBeInTheDocument();
  });

  it("archives a part, and shows it again only on request", async () => {
    const api = fakeApi({ permissions: planner, parts: [filter] });
    await renderAt(`/maintenance/parts/${filter.id}`, api);

    fireEvent.click(await screen.findByRole("button", { name: "Archive" }));

    expect(await screen.findByRole("button", { name: "Restore" })).toBeInTheDocument();
    expect(screen.getByRole("region", { name: "Part details" })).toBeInTheDocument();
  });

  it("shows the company's own figures and takes one request for the upgrade (TC-P4-GRW-001)", async () => {
    const api = fakeApi({ permissions: [...planner, "maintenance.installations.read", "billing.upgrade.request"], features: ["field-operations"] });
    await renderAt("/maintenance/parts", api);

    expect(await screen.findByText("Machines: 34. Verified operating hours this month: 1,240.")).toBeInTheDocument();
    const ask = screen.getByRole("button", { name: "Request upgrade" });
    await waitFor(() => { expect(ask).toBeEnabled(); });
    fireEvent.click(ask);

    expect(await screen.findByRole("status")).toHaveTextContent(/Upgrade requested on/);
    expect(sentTo(api, "POST", "/api/v1/billing/upgrade-requests")).toEqual({ feature: "maintenance" });
    expect(screen.queryByRole("button", { name: "Request upgrade" })).not.toBeInTheDocument();
  });

  it("tells someone who cannot ask to go to their administrator", async () => {
    await renderAt("/maintenance/parts", fakeApi({ permissions: planner, features: ["field-operations"] }));

    expect(await screen.findByText("Ask your company administrator to request the upgrade.")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Request upgrade" })).not.toBeInTheDocument();
  });

  it("offers the upgrade instead of the parts when the plan has no maintenance", async () => {
    await renderAt("/maintenance/parts", fakeApi({ permissions: planner, parts: [filter], features: ["field-operations"] }));

    expect(await screen.findByText(/Maintenance is not in your plan|not included/i)).toBeInTheDocument();
    expect(screen.queryByRole("link", { name: "Oil filter" })).not.toBeInTheDocument();
  });
});
