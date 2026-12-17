import { createMemoryHistory } from "@tanstack/react-router";
import { fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import axe from "axe-core";
import { signedInAuth } from "@karry/auth/testing";
import { createI18n } from "@karry/i18n";
import { App } from "../App";
import { fakeApi, site } from "../testing/fakeApi";
import type { Store } from "./api";

const manager = ["inventory.stores.read", "inventory.stores.manage", "organization.sites.read"];
const reader = ["inventory.stores.read", "organization.sites.read"];
const north = site();
const store: Store = { id: "0192f0c1-0000-7000-8000-000000000501", siteId: north.id, name: "Magasin Nord", kind: "site", status: "active", changedAt: "2026-12-17T09:00:00Z", version: "\"1\"" };
const awa = { userId: "0192f0c1-0000-7000-8000-000000000701", name: "Awa Traoré" };
const onDuty = { id: "0192f0c1-0000-7000-8000-000000000601", userId: awa.userId, name: awa.name, from: "2026-01-01", to: null };

function world(permissions: string[]) {
  return fakeApi({ permissions, features: ["inventory"], sites: [north], stores: [store], keepers: { [store.id]: [onDuty] }, keeperCandidates: [awa] });
}

async function renderAt(path: string, api: ReturnType<typeof fakeApi>) {
  const i18n = await createI18n({ language: "en", pseudo: false });
  const auth = await signedInAuth({ stepUp: true });
  return render(<App i18n={i18n} auth={auth} api={api.client} history={createMemoryHistory({ initialEntries: [path] })} />);
}

describe("stores (US-P5-INV-01)", () => {
  it("lists the stores with their kind and site, reachable from the menu", async () => {
    await renderAt("/", world(reader));

    fireEvent.click(await screen.findByRole("link", { name: "Stores" }));

    const row = (await screen.findByRole("link", { name: "Magasin Nord" })).closest("tr") as HTMLElement;
    expect(within(row).getByText("Site store")).toBeInTheDocument();
    expect(await within(row).findByText(north.name)).toBeInTheDocument();
    expect(screen.queryByRole("link", { name: "New store" })).not.toBeInTheDocument();
  });

  it("renames a store and takes it out of use", async () => {
    await renderAt(`/stock/stores/${store.id}`, world(manager));

    fireEvent.change(await screen.findByRole("textbox", { name: /Name/ }), { target: { value: "Magasin Central" } });
    fireEvent.click(screen.getByRole("button", { name: "Save" }));
    await screen.findByRole("heading", { name: "Magasin Central" });
    fireEvent.click(screen.getByRole("button", { name: "Archive the store" }));

    await screen.findByRole("button", { name: "Restore the store" });
    expect(screen.queryByRole("button", { name: "Save" })).not.toBeInTheDocument();
  });

  it("ends a duty, keeping it in the list", async () => {
    const { container } = await renderAt(`/stock/stores/${store.id}`, world(manager));

    fireEvent.click(await screen.findByRole("button", { name: "End duty of Awa Traoré" }));

    await waitFor(() => { expect(screen.queryByRole("button", { name: "End duty of Awa Traoré" })).not.toBeInTheDocument(); });
    expect(screen.getAllByText("Awa Traoré").length).toBeGreaterThan(0);
    const form = screen.getByRole("form", { name: "Name a keeper" });
    expect(within(form).getByRole("button", { name: "Name a keeper" })).toBeDisabled();
    const results = await axe.run(container, { rules: { "color-contrast": { enabled: false } } });
    expect(results.violations).toEqual([]);
  });

  it("shows a reader who keeps the store without the means to change it", async () => {
    await renderAt(`/stock/stores/${store.id}`, world(reader));

    expect(await screen.findByText("Awa Traoré")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Save" })).not.toBeInTheDocument();
    expect(screen.queryByRole("form", { name: "Name a keeper" })).not.toBeInTheDocument();
  });
});
