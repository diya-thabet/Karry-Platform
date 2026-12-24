import { portal, signIn } from "./fieldTablet";
import { expect, test } from "./guard";
import { receiveNewItem } from "./stockSteps";
import { secondFactor } from "./totp";

const tenantAdmin = "tenant-admin@demo-carriere-b.karry.test";

test.describe("parts issued to a work order (P5.3, US-P5-INV-05)", () => {
  test("the company administrator issues two filters to a work order, which then shows what they cost", async ({ page }) => {
    const stamp = String(Date.now());
    const code = `E2E-I-${stamp}`;
    const store = `Magasin des sorties ${stamp}`;
    await page.goto(`${portal("demo-carriere-b")}/maintenance/work-orders/new`);
    await signIn(page, tenantAdmin);
    await secondFactor(page, tenantAdmin);
    await page.getByRole("combobox", { name: /^Engin/ }).click();
    await page.getByRole("option", { name: /Pelle Komatsu PC350/ }).click();
    await page.getByRole("textbox", { name: /^Ce qui est à faire/ }).fill(`Changer les filtres ${stamp}`);
    await page.getByRole("button", { name: "Demander le travail" }).click();
    await expect(page.getByRole("heading", { level: 1, name: /^OT-/ })).toBeVisible();
    await page.getByRole("button", { name: "Approuver" }).click();
    await expect(page.getByText("Approuvé", { exact: true })).toBeVisible();
    const order = page.url();

    await page.goto(`${portal("demo-carriere-b")}/stock/items/new`);
    await receiveNewItem(page, { stamp, code, store });
    await page.getByRole("link", { name: "Sortir des pièces" }).click();
    await page.getByRole("combobox", { name: "Ordre de travail" }).click();
    await page.getByRole("option", { name: new RegExp(`Changer les filtres ${stamp}`) }).click();
    await page.getByRole("combobox", { name: /^Article de la ligne 1/ }).click();
    await page.getByRole("option", { name: new RegExp(code) }).click();
    await page.getByRole("textbox", { name: /^Quantité de la ligne 1/ }).fill("2");
    await page.getByRole("button", { name: "Valider la sortie" }).click();
    await expect(page.getByRole("heading", { level: 1, name: `Pièces sorties de ${store}` })).toBeVisible();
    await expect(page.getByText(new RegExp(`${code}: 2`))).toBeVisible();

    // The cost reaches the work order by an event, a moment later.
    await expect(async () => {
      await page.goto(order);
      await expect(page.getByText(/^Pièces sorties des magasins\s: 25\b/u)).toBeVisible({ timeout: 5_000 });
    }).toPass({ timeout: 60_000 });
  });
});
