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
    await expect(page.getByRole("table", { name: "Jaugeages" })).toBeVisible();
  });
});
