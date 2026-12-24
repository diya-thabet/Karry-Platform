import type { Page } from "@playwright/test";
import { portal } from "./fieldTablet";
import { expect } from "./guard";

/** From the form of a new item: adds the item and a new store (of the first site, or of `site`), and receives five of it at 12.5 each. Ends on the store's stock. */
export async function receiveNewItem(page: Page, { stamp, code, store, site }: { stamp: string; code: string; store: string; site?: RegExp }) {
  await page.getByRole("textbox", { name: "Code", exact: true }).fill(code);
  await page.getByRole("textbox", { name: "Nom", exact: true }).fill(`Filtre reçu ${stamp}`);
  await page.getByRole("button", { name: "Ajouter l’article" }).click();
  await expect(page.getByRole("heading", { level: 1, name: `Filtre reçu ${stamp}` })).toBeVisible();

  await page.goto(`${portal("demo-carriere-b")}/stock/stores/new`);
  await page.getByRole("textbox", { name: "Nom", exact: true }).fill(store);
  await page.getByRole("combobox", { name: "Site" }).click();
  await page.getByRole("option", site === undefined ? {} : { name: site }).first().click();
  await page.getByRole("button", { name: "Ajouter le magasin" }).click();
  await expect(page.getByRole("heading", { level: 1, name: store })).toBeVisible();

  await page.getByRole("link", { name: "Voir le stock" }).click();
  await expect(page.getByRole("heading", { level: 1, name: `Stock de ${store}` })).toBeVisible();
  await receiveFive(page, { code, store, reference: `BL-${stamp}` });
}

/** From a store's stock: receives five of the item at 12.5 each, and ends there again. */
export async function receiveFive(page: Page, { code, store, reference }: { code: string; store: string; reference: string }) {
  await page.getByRole("link", { name: "Réceptionner des marchandises" }).click();
  await page.getByRole("textbox", { name: "Fournisseur" }).fill("Comptoir du Sud");
  await page.getByRole("textbox", { name: /^Bon de livraison/ }).fill(reference);
  await page.getByRole("combobox", { name: /^Article de la ligne 1/ }).click();
  await page.getByRole("option", { name: new RegExp(code) }).click();
  await page.getByRole("textbox", { name: /^Quantité de la ligne 1/ }).fill("5");
  await page.getByRole("textbox", { name: /^Prix unitaire de la ligne 1/ }).fill("12,5");
  await page.getByRole("button", { name: "Valider la réception" }).click();
  await expect(page.getByRole("heading", { level: 1, name: `Stock de ${store}` })).toBeVisible();
}
