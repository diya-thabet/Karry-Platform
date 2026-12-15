import { portal, signIn } from "./fieldTablet";
import { expect, test } from "./guard";
import { secondFactor } from "./totp";

const tenantAdmin = "tenant-admin@demo-carriere-b.karry.test";

/** A moment some days ahead, as a datetime-local field takes it. */
const inDays = (days: number, hour: string) => `${new Date(Date.now() + days * 86_400_000).toISOString().slice(0, 10)}T${hour}`;

test.describe("work orders (P4.5, US-P4-MNT-08)", () => {
  test("the company administrator asks for work on the excavator and takes it from request to closing", async ({ page }) => {
    const stamp = String(Date.now());
    await page.goto(`${portal("demo-carriere-b")}/maintenance/work-orders/new`);
    await signIn(page, tenantAdmin);
    await secondFactor(page, tenantAdmin);
    await page.getByRole("combobox", { name: /^Engin/ }).click();
    await page.getByRole("option", { name: /Pelle Komatsu PC350/ }).click();
    await page.getByRole("textbox", { name: /^Ce qui est à faire/ }).fill(`Fuite hydraulique ${stamp}`);
    await page.getByRole("button", { name: "Demander le travail" }).click();
    await expect(page.getByRole("heading", { level: 1, name: /^OT-/ })).toBeVisible();

    await page.getByRole("button", { name: "Approuver" }).click();
    await expect(page.getByText("Approuvé", { exact: true })).toBeVisible();

    await page.getByRole("button", { name: "Planifier" }).click();
    const dialog = page.getByRole("dialog");
    await dialog.getByLabel(/^Début/).fill(inDays(2, "08:00"));
    await dialog.getByLabel(/^Fin/).fill(inDays(2, "12:00"));
    await dialog.getByRole("checkbox").first().check();
    await dialog.getByRole("button", { name: "Planifier" }).click();
    await expect(page.getByText("Planifié", { exact: true })).toBeVisible();

    for (const [step, state] of [["Démarrer le travail", "En cours"], ["Terminer", "Terminé"], ["Vérifier", "Vérifié"], ["Clore", "Clos"]] as const) {
      await page.getByRole("button", { name: step, exact: true }).click();
      await expect(page.getByText(state, { exact: true })).toBeVisible();
    }

    await page.goto(`${portal("demo-carriere-b")}/maintenance/work-orders`);
    await expect(page.getByRole("row", { name: new RegExp(`Fuite hydraulique ${stamp}`) })).toContainText("Clos");
  });
});
