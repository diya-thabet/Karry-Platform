import { createMemoryHistory } from "@tanstack/react-router";
import { fireEvent, render, screen, within } from "@testing-library/react";
import axe from "axe-core";
import { signedInAuth } from "@karry/auth/testing";
import { createI18n } from "@karry/i18n";
import { App } from "../App";
import { fakeApi } from "../testing/fakeApi";
import type { Item } from "./api";

const manager = ["inventory.items.read", "inventory.items.manage", "imports.files.manage"];
const reader = ["inventory.items.read"];
const filter: Item = {
  id: "0192f0c1-0000-7000-8000-000000000701",
  sheet: { code: "FLT-001", name: "Filtre à huile", category: "filter", unit: "pcs", tracking: "none", criticality: "B", partNumbers: [{ number: "600-211", original: true }], packs: [{ name: "Carton", quantity: 12 }] },
  archived: false,
  changedAt: "2026-12-17T09:00:00Z",
  version: "\"1\"",
};
const grease: Item = { ...filter, id: "0192f0c1-0000-7000-8000-000000000702", sheet: { ...filter.sheet, code: "GRS-002", name: "Graisse", category: "lubricant", unit: "kg", partNumbers: [], packs: [] } };

const world = (permissions: string[]) => fakeApi({ permissions, features: ["inventory"], items: [filter, grease] });

async function renderAt(path: string, api: ReturnType<typeof fakeApi>) {
  const i18n = await createI18n({ language: "en", pseudo: false });
  const auth = await signedInAuth({ stepUp: true });
  return render(<App i18n={i18n} auth={auth} api={api.client} history={createMemoryHistory({ initialEntries: [path] })} />);
}

const type = (name: RegExp, value: string) => { fireEvent.change(screen.getByRole("textbox", { name }), { target: { value } }); };

describe("items (US-P5-INV-02)", () => {
  it("lists the items from the menu and finds one by its part number", async () => {
    await renderAt("/", world(reader));

    fireEvent.click(await screen.findByRole("link", { name: "Stock items" }));
    await screen.findByRole("link", { name: "GRS-002" });
    fireEvent.change(screen.getByRole("searchbox", { name: "Code, name or part number" }), { target: { value: "600-21" } });

    expect(screen.getByRole("link", { name: "FLT-001" })).toBeInTheDocument();
    expect(screen.queryByRole("link", { name: "GRS-002" })).not.toBeInTheDocument();
    expect(screen.queryByRole("link", { name: "New item" })).not.toBeInTheDocument();
  });

  it("adds an item with a part number and a pack, a decimal comma kept exact", async () => {
    const api = world(manager);
    const { container } = await renderAt("/stock/items/new", api);

    await screen.findByRole("heading", { name: "New item" });
    type(/^Code/, "hyd-9");
    type(/^Name/, "Huile hydraulique");
    fireEvent.click(screen.getByRole("button", { name: "Add a part number" }));
    type(/^Part number 1/, "HV46");
    fireEvent.click(screen.getByRole("button", { name: "Add a pack" }));
    type(/^Pack 1/, "Fût");
    type(/in one pack 1/, "208,5");
    const results = await axe.run(container, { rules: { "color-contrast": { enabled: false } } });
    expect(results.violations).toEqual([]);
    fireEvent.click(screen.getByRole("button", { name: "Add the item" }));

    await screen.findByRole("heading", { name: "Huile hydraulique" });
    expect(screen.getByRole("textbox", { name: /in one pack 1/ })).toHaveValue("208.5");
    expect(screen.getByRole("textbox", { name: /^Code/ })).toHaveValue("HYD-9");
  });

  it("makes the label sheet of the items shown", async () => {
    await renderAt("/stock/items", world(manager));

    await screen.findByRole("link", { name: "GRS-002" });
    fireEvent.click(screen.getByRole("button", { name: "Print labels" }));
    const dialog = await screen.findByRole("dialog", { name: "Print labels" });
    expect(within(dialog).getByText(/2 labels on A4 sheets/)).toBeInTheDocument();
    fireEvent.click(within(dialog).getByRole("button", { name: "Make the PDF" }));

    expect(await within(dialog).findByRole("status")).toHaveTextContent("The labels are ready");
  });

  it("says why a taken code is refused", async () => {
    await renderAt("/stock/items/new", world(manager));

    await screen.findByRole("heading", { name: "New item" });
    type(/^Code/, "grs-002");
    type(/^Name/, "Autre");
    fireEvent.click(screen.getByRole("button", { name: "Add the item" }));

    const dialog = await screen.findByRole("dialog", { name: "Something went wrong" });
    expect(within(dialog).getByText("Another item already has this code.")).toBeInTheDocument();
  });

  it("changes an item, then takes it out of use", async () => {
    await renderAt(`/stock/items/${filter.id}`, world(manager));

    await screen.findByRole("heading", { name: "Filtre à huile" });
    type(/^Name/, "Filtre à huile moteur");
    fireEvent.click(screen.getByRole("button", { name: "Remove pack 1" }));
    fireEvent.click(screen.getByRole("button", { name: "Save" }));
    await screen.findByRole("heading", { name: "Filtre à huile moteur" });
    fireEvent.click(screen.getByRole("button", { name: "Archive the item" }));

    await screen.findByRole("button", { name: "Restore the item" });
    expect(screen.queryByRole("button", { name: "Save" })).not.toBeInTheDocument();
  });
});
