import type { Page } from "@playwright/test";

/** Picks an event by its name in the audit log's filter and applies it (UI review W-10). */
export async function filterByEvent(page: Page, name: string) {
  await page.getByRole("combobox", { name: "Événement" }).click();
  await page.getByRole("option", { name, exact: true }).click();
  await page.getByRole("button", { name: "Appliquer les filtres" }).click();
}
