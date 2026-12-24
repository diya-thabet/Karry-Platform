import { useState } from "react";
import { fireEvent, render, screen } from "@testing-library/react";
import { beforeEach, vi } from "vitest";
import { createI18n, I18nProvider } from "@karry/i18n";
import { NewSerialField } from "./NewSerialField";

const answered = vi.hoisted(() => ({ pieces: undefined as { itemCode: string; serial: string }[] | undefined }));
vi.mock("./issuedPieces", () => ({ useIssuedPieces: () => ({ data: answered.pieces }) }));

function Form({ onSerial }: { onSerial: (serial: string) => void }) {
  const [serial, setSerial] = useState("");
  return <NewSerialField workOrderId="wo-1" value={serial} onChange={(value) => { setSerial(value); onSerial(value); }} />;
}

describe("the serial number of the part put on (ADR-0058 §11)", () => {
  beforeEach(() => { answered.pieces = undefined; });

  it("keeps a number in sight that was typed before the issued pieces came", async () => {
    const i18n = await createI18n({ language: "en", pseudo: false });
    const seen = vi.fn();
    const form = () => <I18nProvider i18n={i18n}><Form onSerial={seen} /></I18nProvider>;
    const { rerender } = render(form());
    fireEvent.change(screen.getByRole("textbox"), { target: { value: "SN-7" } });

    answered.pieces = [{ itemCode: "INJ-01", serial: "SN-2" }];
    rerender(form());

    expect(screen.getByRole("combobox")).toHaveTextContent("another number");
    expect(screen.getByRole("textbox")).toHaveValue("SN-7");
    expect(screen.getByText(/^This number was not issued/)).toBeInTheDocument();
    fireEvent.change(screen.getByRole("textbox"), { target: { value: "" } });
    expect(screen.getByRole("textbox")).toBeInTheDocument();
    expect(seen).toHaveBeenLastCalledWith("");
  });
});
