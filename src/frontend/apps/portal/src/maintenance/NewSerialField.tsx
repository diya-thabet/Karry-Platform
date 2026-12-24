import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { SelectField, TextField } from "@karry/ui";
import { useIssuedPieces } from "./issuedPieces";

const other = "other";

/** The stock keeps a serial number in capitals and without blanks around it: compared so, two spellings are one number. */
const tidy = (serial: string) => serial.trim().toUpperCase();

interface SerialProps {
  workOrderId: string;
  value: string;
  onChange: (serial: string) => void;
}

/**
 * The serial number of the part put on (US-P4-MNT-09, ADR-0058 §11): one of the pieces issued to the work order, or
 * another one, typed. One that was not issued is accepted and said so: a part can come from elsewhere than a store.
 */
export function NewSerialField({ workOrderId, value, onChange }: SerialProps) {
  const { t } = useTranslation();
  const pieces = useIssuedPieces(workOrderId).data ?? [];
  const [chosen, setChosen] = useState("");
  const typed = pieces.length === 0 || chosen === other;
  const stranger = pieces.length > 0 && value.trim() !== "" && !pieces.some((piece) => piece.serial === tidy(value));
  return (
    <>
      {pieces.length > 0 && (
        <SelectField label={t("portal.workOrders.issuedSerial")} value={chosen}
          onValueChange={(serial) => { setChosen(serial); onChange(serial === other ? "" : serial); }}
          options={[...pieces.map((piece) => ({ value: piece.serial, label: `${piece.itemCode} — ${piece.serial}` })), { value: other, label: t("portal.workOrders.otherSerial") }]} />
      )}
      {typed && (
        // Typing is choosing another number: one typed before the pieces came stays in sight, so what is sent is what is shown.
        <TextField label={t("portal.workOrders.newSerial")} maxLength={60} value={value} onChange={(event) => { setChosen(other); onChange(event.currentTarget.value); }}
          description={stranger ? t("portal.workOrders.serialNotIssued") : undefined} />
      )}
    </>
  );
}
