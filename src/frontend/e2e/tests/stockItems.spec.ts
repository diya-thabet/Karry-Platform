import { portal, signIn } from "./fieldTablet";
import { expect, test } from "./guard";
import { secondFactor } from "./totp";

const tenantAdmin = "tenant-admin@demo-carriere-b.karry.test";

test.describe("stock items (P5.1, US-P5-INV-02)", () => {
  test("the company administrator adds an item, finds it by its part number and archives it", async ({ page }) => {
    const stamp = String(Date.now());
    const code = `E2E-${stamp}`;
    const name = `Filtre d’essai ${stamp}`;
    await page.goto(`${portal("demo-carriere-b")}/stock/items/new`);
    await signIn(page, tenantAdmin);
    await secondFactor(page, tenantAdmin);
    await page.getByRole("textbox", { name: "Code", exact: true }).fill(code);
    await page.getByRole("textbox", { name: "Nom", exact: true }).fill(name);
    await page.getByRole("button", { name: "Ajouter une référence" }).click();
    await page.getByRole("textbox", { name: "Référence 1" }).fill(`REF-${stamp}`);
    await page.getByRole("button", { name: "Ajouter un conditionnement" }).click();
    await page.getByRole("textbox", { name: "Conditionnement 1", exact: true }).fill("Carton");
    await page.getByRole("textbox", { name: "pièces dans un conditionnement 1" }).fill("12");
    await page.getByRole("button", { name: "Ajouter l’article" }).click();
    await expect(page.getByRole("heading", { level: 1, name })).toBeVisible();

    await page.getByRole("link", { name: "Articles" }).first().click();
    await page.getByRole("searchbox", { name: "Code, nom ou référence" }).fill(`REF-${stamp}`);
    await page.getByRole("link", { name: code }).click();
    await page.getByRole("button", { name: "Archiver l’article" }).click();
    await expect(page.getByRole("button", { name: "Restaurer l’article" })).toBeVisible();
  });
});
