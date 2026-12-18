import { portal, signIn } from "./fieldTablet";
import { expect, test } from "./guard";
import { secondFactor } from "./totp";

const tenantAdmin = "tenant-admin@demo-carriere-b.karry.test";

test.describe("goods received (P5.2, US-P5-INV-04, US-P5-INV-08)", () => {
  test("the company administrator receives an item into a new store and sees it in the stock at its cost", async ({ page }) => {
    const stamp = String(Date.now());
    const code = `E2E-R-${stamp}`;
    const store = `Magasin d’essai ${stamp}`;
    await page.goto(`${portal("demo-carriere-b")}/stock/items/new`);
    await signIn(page, tenantAdmin);
    await secondFactor(page, tenantAdmin);
    await page.getByRole("textbox", { name: "Code", exact: true }).fill(code);
    await page.getByRole("textbox", { name: "Nom", exact: true }).fill(`Filtre reçu ${stamp}`);
    await page.getByRole("button", { name: "Ajouter l’article" }).click();
    await expect(page.getByRole("heading", { level: 1, name: `Filtre reçu ${stamp}` })).toBeVisible();

    await page.goto(`${portal("demo-carriere-b")}/stock/stores/new`);
    await page.getByRole("textbox", { name: "Nom", exact: true }).fill(store);
    await page.getByRole("combobox", { name: "Site" }).click();
    await page.getByRole("option").first().click();
    await page.getByRole("button", { name: "Ajouter le magasin" }).click();
    await expect(page.getByRole("heading", { level: 1, name: store })).toBeVisible();

    await page.getByRole("link", { name: "Voir le stock" }).click();
    await expect(page.getByRole("heading", { level: 1, name: `Stock de ${store}` })).toBeVisible();
    await page.getByRole("link", { name: "Réceptionner des marchandises" }).click();
    await page.getByRole("textbox", { name: "Fournisseur" }).fill("Comptoir du Sud");
    await page.getByRole("textbox", { name: /^Bon de livraison/ }).fill(`BL-${stamp}`);
    await page.getByRole("combobox", { name: /^Article de la ligne 1/ }).click();
    await page.getByRole("option", { name: new RegExp(code) }).click();
    await page.getByRole("textbox", { name: /^Quantité de la ligne 1/ }).fill("5");
    await page.getByRole("textbox", { name: /^Prix unitaire de la ligne 1/ }).fill("12,5");
    await page.getByRole("button", { name: "Valider la réception" }).click();

    await expect(page.getByRole("heading", { level: 1, name: `Stock de ${store}` })).toBeVisible();
    const row = page.getByRole("row", { name: new RegExp(code) });
    await expect(row).toContainText(/5\s+pièces/u);
    await expect(row).toContainText(/12,5/u);
  });
});
