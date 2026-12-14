import { fireEvent, render, screen } from "@testing-library/react";
import { useState } from "react";
import { createI18n, I18nProvider } from "@karry/i18n";
import { FuelLevel } from "./FuelLevel";

function Gauge({ start }: { start: number }) {
  const [percent, setPercent] = useState(start);
  return <FuelLevel percent={percent} onChange={setPercent} />;
}

async function gauge(start = 50) {
  const i18n = await createI18n({ language: "en", pseudo: false });
  render(<I18nProvider i18n={i18n}><Gauge start={start} /></I18nProvider>);
  return screen.getByRole("group", { name: "Fuel level: " + String(start) + " %" });
}

const press = (name: string) => { fireEvent.click(screen.getByRole("button", { name })); };

describe("the fuel gauge of a shift (UI review W-12)", () => {
  it("is set with one large button for the usual levels, the one chosen being marked", async () => {
    const group = await gauge();

    for (const [button, percent] of [["Empty", 0], ["¼", 25], ["¾", 75], ["Full", 100], ["½", 50]] as const) {
      press(button);
      expect(group).toHaveAccessibleName(`Fuel level: ${String(percent)} %`);
      expect(screen.getByRole("button", { name: button })).toHaveAttribute("aria-pressed", "true");
    }
    expect(screen.queryByRole("slider")).not.toBeInTheDocument();
  });

  it("is adjusted by five with minus and plus, never below empty or above full", async () => {
    const group = await gauge(0);

    expect(screen.getByRole("button", { name: "Less fuel" })).toBeDisabled();
    press("More fuel");
    press("More fuel");
    expect(group).toHaveAccessibleName("Fuel level: 10 %");
    expect(screen.getByRole("button", { name: "Empty" })).toHaveAttribute("aria-pressed", "false");

    press("Full");
    expect(screen.getByRole("button", { name: "More fuel" })).toBeDisabled();
    press("Less fuel");
    expect(group).toHaveAccessibleName("Fuel level: 95 %");
  });
});
