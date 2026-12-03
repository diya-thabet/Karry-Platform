import { Suspense, useState } from "react";
import { CircleCheck, PenLine } from "lucide-react";
import { useTranslation } from "@karry/i18n";
import { sha256Hex } from "@karry/offline";
import { Button } from "@karry/ui";
import { SignStep } from "./lazyParts";
import type { CustomerSignature } from "./signTicket";

/** Who signs and what, as the pad shows them: the driver (or the customer), the truck and the net. */
export interface SignedFor { name: string | null; plate: string; net: string | null }

function Signed({ onRemove }: { onRemove: () => void }) {
  const { t } = useTranslation();
  return (
    <div className="flex flex-wrap items-center gap-3">
      <p role="status" className="flex items-center gap-2 font-medium">
        <CircleCheck aria-hidden className="size-5 text-success" />
        {t("field.desk.customerSigned")}
      </p>
      <Button variant="secondary" onClick={onRemove}>{t("field.desk.customerSignRemove")}</Button>
    </div>
  );
}

function Pad({ signedFor, onSigned }: { signedFor: SignedFor; onSigned: (signature: CustomerSignature) => void }) {
  const { t } = useTranslation();
  const signer = signedFor.name === null ? t("field.desk.customerSignerUnnamed") : t("field.desk.customerSigner", { name: signedFor.name });
  const summary = t("field.desk.customerSignSummary", { plate: signedFor.plate, value: signedFor.net ?? "—" });
  const confirm = async ({ png }: { png: Uint8Array }) => { onSigned({ png, sha256: await sha256Hex(png) }); };
  return (
    <Suspense fallback={<p>{t("field.start.loading")}</p>}>
      <SignStep signer={signer} summary={summary} onConfirm={confirm} disabled={false} />
    </Suspense>
  );
}

/** Where the signature stands: given, being drawn, or offered. */
function stepOf(signature: CustomerSignature | null, signing: boolean): "signed" | "pad" | "offer" {
  if (signature) {
    return "signed";
  }

  return signing ? "pad" : "offer";
}

/**
 * The customer's or driver's signature (P3.5 slice 8, US-P3-WB-03 AC2, ADR-0045 §14), optional, given before the
 * weighmaster signs: its hash is in the record the weighmaster signs, its PNG goes with the ticket as evidence.
 */
export function CustomerSigning({ signedFor, signature, onChange }: {
  signedFor: SignedFor;
  signature: CustomerSignature | null;
  onChange: (signature: CustomerSignature | null) => void;
}) {
  const { t } = useTranslation();
  const [signing, setSigning] = useState(false);
  const signed = (given: CustomerSignature) => { setSigning(false); onChange(given); };
  const step = stepOf(signature, signing);

  return (
    <section aria-label={t("field.desk.customerSignature")} className="flex flex-col gap-3">
      <h3 className="text-lg font-semibold">{t("field.desk.customerSignature")}</h3>
      {step === "signed" && <Signed onRemove={() => { onChange(null); }} />}
      {step === "pad" && <Pad signedFor={signedFor} onSigned={signed} />}
      {step === "offer" && (
        <Button variant="secondary" onClick={() => { setSigning(true); }}>
          <PenLine aria-hidden className="size-5" />
          {t("field.desk.customerSign")}
        </Button>
      )}
    </section>
  );
}
