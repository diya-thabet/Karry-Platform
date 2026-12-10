import { expect, test } from "./guard";
import { portal, signIn } from "./fieldTablet";

test.describe("the fuel dashboard on the demo company (P3.12, US-P3-FUEL-08)", () => {
  test("the site manager goes from the storages to the dashboard of the tank's site, and from a tank month to the tank", async ({ page }) => {
    await page.goto(`${portal("demo-carriere-b")}/settings/fuel-storages`);
    await signIn(page, "site-manager@demo-carriere-b.karry.test");
    await page.getByRole("link", { name: "Tableau carburant" }).click();

    await expect(page.getByRole("heading", { level: 1, name: "Tableau carburant" })).toBeVisible();
    // The demo has a tank and no history of refuels: its months are listed, measured or not.
    const tanks = page.getByRole("table", { name: "Écarts de cuve" });
    await tanks.getByRole("link", { name: "CUV-01" }).first().click();
    // The tank's page. Its dips card is checked by its heading: with no dip yet there is no table, only while it loads.
    await expect(page).toHaveURL(/\/settings\/fuel-storages\/[0-9a-f-]{36}$/);
    await expect(page.getByRole("heading", { name: "Jaugeages" })).toBeVisible();
  });
});
