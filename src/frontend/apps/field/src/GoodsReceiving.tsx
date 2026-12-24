import { useCallback, useState } from "react";
import { useTranslation } from "@karry/i18n";
import type { StockItemRow, StoreRow } from "@karry/offline";
import { Button, TextField } from "@karry/ui";
import { FuelHeader } from "./FuelParts";
import { goodsForm, signGoods, type GoodsDraft } from "./goodsDraft";
import { GoodsLineEditor } from "./GoodsLineEditor";
import { goodsLimits, goodsRecord } from "./goodsRecord";
import { ItemFinder } from "./ItemFinder";
import type { FormEnvironment } from "./StartShift";
import { useStoreDraft, type Catalogue } from "./storeDraft";
import { SignedLines, StoreStep, TypedLines } from "./StoreParts";

type Step = "form" | "item" | "line" | "review";

interface Arrival { draft: GoodsDraft; store: StoreRow; catalogue: Catalogue }

type SetGoods = (next: Partial<GoodsDraft>) => void;

/** The delivery so far: the store, the supplier, the paper and the goods, and what can still be changed. */
function FormStep({ arrival, set, onStep, onDiscard }: { arrival: Arrival; set: SetGoods; onStep: (step: Step) => void; onDiscard: () => void }) {
  const { t } = useTranslation();
  const { draft, store, catalogue } = arrival;
  const ready = "record" in goodsRecord({ ...draft, warehouseId: store.id }, new Date());
  return (
    <>
      <p className="text-lg">{t("field.store.receive.into")}: <span className="font-semibold">{store.name}</span></p>
      {catalogue.stores.length > 1 && <Button variant="secondary" onClick={() => { set({ warehouseId: null, lines: [] }); }}>{t("field.store.changeStore")}</Button>}
      <TextField label={t("field.store.receive.supplier")} value={draft.supplier} maxLength={goodsLimits.supplier} required autoComplete="off" onChange={(e) => { set({ supplier: e.target.value }); }} />
      <TextField label={t("field.store.receive.reference")} value={draft.reference} maxLength={goodsLimits.reference} required autoComplete="off" autoCapitalize="characters" onChange={(e) => { set({ reference: e.target.value }); }} />
      <TextField label={t("field.store.receive.note")} value={draft.note} maxLength={goodsLimits.note} autoComplete="off" onChange={(e) => { set({ note: e.target.value }); }} />
      <TypedLines named={{ lines: draft.lines, items: catalogue.items, store }} onChange={(lines) => { set({ lines }); }} onAdd={() => { onStep("item"); }} />
      <Button block disabled={!ready} onClick={() => { onStep("review"); }} className="min-h-16 text-xl">{t("field.store.review")}</Button>
      <Button variant="secondary" onClick={onDiscard}>{t("field.store.receive.discard")}</Button>
    </>
  );
}

/** What the storekeeper signs for: the store, the supplier, the paper and each line. */
function Summary({ arrival }: { arrival: Arrival }) {
  const { t } = useTranslation();
  const { draft, store, catalogue } = arrival;
  const note = draft.note.trim();
  return (
    <section aria-label={t("field.store.receive.summary")} className="flex flex-col gap-3 rounded-xl bg-surface-muted p-4">
      <dl className="grid grid-cols-[auto_1fr] gap-x-4 gap-y-1 text-lg">
        <dt>{t("field.store.receive.into")}</dt><dd className="font-semibold">{store.name}</dd>
        <dt>{t("field.store.receive.supplier")}</dt><dd className="font-semibold">{draft.supplier.trim()}</dd>
        <dt>{t("field.store.receive.reference")}</dt><dd className="font-semibold">{draft.reference.trim()}</dd>
        {note !== "" && <><dt>{t("field.store.receive.note")}</dt><dd className="font-semibold">{note}</dd></>}
      </dl>
      <SignedLines lines={draft.lines} items={catalogue.items} store={store} />
    </section>
  );
}

function ReviewStep({ environment, arrival, onDone, onBack }: { environment: FormEnvironment; arrival: Arrival; onDone: () => void; onBack: () => void }) {
  const { t } = useTranslation();
  const [state, setState] = useState({ signing: false, failed: false });
  const sign = async () => {
    setState({ signing: true, failed: false });
    if (await signGoods(environment, arrival.draft)) {
      onDone();
    } else {
      setState({ signing: false, failed: true });
    }
  };

  return (
    <>
      <Summary arrival={arrival} />
      <p>{t("field.fuel.signer", { name: environment.session.name, at: (environment.now ?? (() => new Date()))() })}</p>
      {state.failed && <p role="alert" className="font-medium text-danger">{t("field.store.receive.failed")}</p>}
      <Button block disabled={state.signing} onClick={() => { void sign(); }} className="min-h-16 text-xl">{t("field.store.receive.sign")}</Button>
      <Button variant="secondary" disabled={state.signing} onClick={onBack}>{t("field.fuel.back")}</Button>
    </>
  );
}

/** Once the store is known: the paper and the goods, then the signature. */
function Steps({ environment, arrival, set, onDone, onDiscard }: { environment: FormEnvironment; arrival: Arrival; set: SetGoods; onDone: () => void; onDiscard: () => void }) {
  const [step, setStep] = useState<Step>("form");
  const [item, setItem] = useState<StockItemRow | null>(null);
  const choose = useCallback((chosen: StockItemRow) => { setItem(chosen); setStep("line"); }, []);
  const { draft, store } = arrival;
  if (step === "item") {
    return <ItemFinder environment={environment} held={null} onChoose={choose} onBack={() => { setStep("form"); }} />;
  }

  if (step === "line" && item !== null) {
    return (
      <GoodsLineEditor item={item} store={store} others={draft.lines} onBack={() => { setStep("item"); }}
        onAdd={(line) => { set({ lines: [...draft.lines, line] }); setStep("form"); }} />
    );
  }

  return step === "review"
    ? <ReviewStep environment={environment} arrival={arrival} onDone={onDone} onBack={() => { setStep("form"); }} />
    : <FormStep arrival={arrival} set={set} onStep={setStep} onDiscard={onDiscard} />;
}

/**
 * Goods that arrive at the store (US-P5-INV-04; ADR-0059 §11): the supplier, the paper and the goods, signed for by the
 * storekeeper with no network. No price is asked: the goods count in the stock once the office has priced them.
 */
export function GoodsReceiving({ environment, onDone, onBack }: { environment: FormEnvironment; onDone: () => void; onBack: () => void }) {
  const { t } = useTranslation();
  const { state, set, discard } = useStoreDraft(environment, goodsForm);
  if (state === null) {
    return null;
  }

  const { draft, catalogue } = state;
  const store = catalogue.stores.find((one) => one.id === draft.warehouseId);
  return (
    <div className="mx-auto flex min-h-screen max-w-3xl flex-col gap-5 p-4">
      <FuelHeader title={t("field.store.receive.open")} session={environment.session} back={{ label: t("field.machines.back"), onBack }} />
      {store === undefined
        ? <StoreStep title={t("field.store.receive.choose")} stores={catalogue.stores} onChoose={(chosen) => { set({ warehouseId: chosen.id, lines: [] }); }} />
        : <Steps environment={environment} arrival={{ draft, store, catalogue }} set={set} onDone={onDone} onDiscard={() => { void discard().then(onBack); }} />}
    </div>
  );
}
