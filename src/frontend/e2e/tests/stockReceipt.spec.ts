import { portal, signIn } from "./fieldTablet";
import { expect, test } from "./guard";
import { receiveNewItem } from "./stockSteps";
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
    await receiveNewItem(page, { stamp, code, store });

    await expect(page.getByRole("heading", { level: 1, name: `Stock de ${store}` })).toBeVisible();
    const row = page.getByRole("row", { name: new RegExp(code) });
    await expect(row).toContainText(/5\s+pièces/u);
    await expect(row).toContainText(/12,5/u);
  });
});
