import { useCallback, useState, type ReactNode } from "react";
import { Plus, Trash2, Warehouse } from "lucide-react";
import { useTranslation } from "@karry/i18n";
import type { StockItemRow, StoreRow } from "@karry/offline";
import { Button, TextField } from "@karry/ui";
import { FuelHeader } from "./FuelParts";
import { IssueLineEditor } from "./IssueLineEditor";
import { issueLimits, issueRecord, type IssueLine, type IssueTarget } from "./issueRecord";
import { IssueTargetStep, TargetMachine } from "./IssueTargetStep";
import { ItemFinder } from "./ItemFinder";
import { signIssue, useHeld, useIssue, type Catalogue, type IssueDraft } from "./issueDraft";
import { ReceiverStep } from "./ReceiverStep";
import type { FormEnvironment } from "./StartShift";
import { nothingHeld } from "./storeStock";

type Step = "lines" | "item" | "line" | "review" | "receiver";

function StoreStep({ stores, onChoose }: { stores: readonly StoreRow[]; onChoose: (store: StoreRow) => void }) {
  const { t } = useTranslation();
  if (stores.length === 0) {
    return <p role="note" className="rounded-xl bg-surface-muted p-4 text-lg font-medium">{t("field.store.none")}</p>;
  }

  return (
    <>
      <h2 className="text-2xl font-semibold">{t("field.store.choose")}</h2>
      {stores.map((store) => (
        <Button key={store.id} block variant="secondary" onClick={() => { onChoose(store); }} className="min-h-20 justify-start text-xl">
          <Warehouse aria-hidden className="size-8" />
          {store.name}
        </Button>
      ))}
    </>
  );
}

/** A line in words: how many of what, the lot or the pieces, and the bin. */
function LineText({ line, item, store }: { line: IssueLine; item: StockItemRow | undefined; store: StoreRow }) {
  const { t } = useTranslation();
  const bin = store.bins.find((one) => one.id === line.binId)?.code;
  const details = [line.lot, line.serials.join(", "), bin].filter(Boolean).join(" · ");
  return (
    <span className="flex flex-1 flex-col">
      <span className="text-lg font-semibold">{line.quantity.trim()} {line.pack ?? (item && t(`portal.items.unit.${item.unit}`))} · <span className="font-mono">{item?.code}</span> {item?.name}</span>
      {details !== "" && <span>{details}</span>}
    </span>
  );
}

interface Chosen { draft: IssueDraft; target: IssueTarget; store: StoreRow; items: Catalogue["items"] }

/** What both people sign for: the store, what the parts are for, and each line. */
function Summary({ issue }: { issue: Chosen }) {
  const { t } = useTranslation();
  const { draft, target, store, items } = issue;
  return (
    <section aria-label={t("field.store.summary")} className="flex flex-col gap-3 rounded-xl bg-surface-muted p-4">
      <dl className="grid grid-cols-[auto_1fr] gap-x-4 gap-y-1 text-lg">
        <dt>{t("field.store.from")}</dt><dd className="font-semibold">{store.name}</dd>
        <dt>{t("field.store.for")}</dt><dd className="font-semibold">{target.label}</dd>
        {target.kind === "machine" && <><dt>{t("field.store.reason")}</dt><dd className="font-semibold">{draft.reason.trim()}</dd></>}
      </dl>
      <ul className="flex flex-col gap-2">{draft.lines.map((line, at) => <li key={at} className="flex"><LineText line={line} item={items.get(line.itemId)} store={store} /></li>)}</ul>
    </section>
  );
}

interface LinesStepProps { issue: Chosen; manyStores: boolean; ready: boolean; set: (next: Partial<IssueDraft>) => void; onStep: (step: Step) => void; onDiscard: () => void }

/** The issue so far: where from, what for, its lines, and what can still be changed. */
function LinesStep({ issue, manyStores, ready, set, onStep, onDiscard }: LinesStepProps) {
  const { t } = useTranslation();
  const { draft, target, store, items } = issue;
  return (
    <>
      <p className="text-lg">{t("field.store.from")}: <span className="font-semibold">{store.name}</span></p>
      <p className="text-lg">{t("field.store.for")}: <span className="font-semibold">{target.label}</span></p>
      <div className="flex flex-wrap gap-3">
        <Button variant="secondary" onClick={() => { set({ target: null, reason: "" }); }}>{t("field.store.changeTarget")}</Button>
        {manyStores && <Button variant="secondary" onClick={() => { set({ warehouseId: null, lines: [] }); }}>{t("field.store.changeStore")}</Button>}
      </div>
      {target.kind === "machine" && <TextField label={t("field.store.reason")} description={t("field.store.reasonHelp")} value={draft.reason} maxLength={issueLimits.maxReason} autoComplete="off" onChange={(e) => { set({ reason: e.target.value }); }} />}
      <h2 className="text-2xl font-semibold">{t("field.store.lines")}</h2>
      {draft.lines.length === 0 && <p>{t("field.store.noLines")}</p>}
      <ul className="flex flex-col gap-2">
        {draft.lines.map((line, at) => (
          <li key={at} className="flex items-center gap-3 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-3">
            <LineText line={line} item={items.get(line.itemId)} store={store} />
            <Button variant="secondary" aria-label={t("field.store.removeLine", { item: items.get(line.itemId)?.code ?? "" })} onClick={() => { set({ lines: draft.lines.filter((_, other) => other !== at) }); }}>
              <Trash2 aria-hidden className="size-5" />
            </Button>
          </li>
        ))}
      </ul>
      <Button block variant="secondary" disabled={draft.lines.length >= issueLimits.maxLines} onClick={() => { onStep("item"); }} className="min-h-16 text-xl">
        <Plus aria-hidden className="size-6" />
        {t("field.store.addPart")}
      </Button>
      <Button block disabled={!ready} onClick={() => { onStep("review"); }} className="min-h-16 text-xl">{t("field.store.review")}</Button>
      <Button variant="secondary" onClick={onDiscard}>{t("field.store.discard")}</Button>
    </>
  );
}

/** The storekeeper reads the issue and signs, then hands the tablet to the receiver. */
function ReviewStep({ signer, summary, onStep }: { signer: { name: string; at: Date }; summary: ReactNode; onStep: (step: Step) => void }) {
  const { t } = useTranslation();
  return (
    <>
      {summary}
      <p>{t("field.fuel.signer", { name: signer.name, at: signer.at })}</p>
      <Button block onClick={() => { onStep("receiver"); }} className="min-h-16 text-xl">{t("field.fuel.dispense.sign")}</Button>
      <Button variant="secondary" onClick={() => { onStep("lines"); }}>{t("field.fuel.back")}</Button>
    </>
  );
}

interface StepsProps { environment: FormEnvironment; issue: Chosen; catalogue: Catalogue; set: (next: Partial<IssueDraft>) => void; onDone: () => void; onDiscard: () => void }

/** Once the store and the target are known: the lines, then the two signatures. */
function Steps({ environment, issue, catalogue, set, onDone, onDiscard }: StepsProps) {
  const { t } = useTranslation();
  const [step, setStep] = useState<Step>("lines");
  const [item, setItem] = useState<StockItemRow | null>(null);
  const { draft, store, target } = issue;
  const held = useHeld(environment.db, { draft, catalogue });
  const choose = useCallback((chosen: StockItemRow) => { setItem(chosen); setStep("line"); }, []);
  const now = (environment.now ?? (() => new Date()))();
  const receive = async (receiver: { userId: string }) => {
    const saved = await signIssue(environment, draft, receiver.userId);
    if (saved) {
      onDone();
    }

    return saved;
  };

  if (step === "item") {
    return <ItemFinder environment={environment} held={held} onChoose={choose} onBack={() => { setStep("lines"); }} />;
  }

  if (step === "line" && item !== null) {
    return (
      <IssueLineEditor item={item} store={store} held={held.get(item.id) ?? nothingHeld} others={draft.lines} onBack={() => { setStep("item"); }}
        onAdd={(lines) => { set({ lines: [...draft.lines, ...lines] }); setStep("lines"); }} />
    );
  }

  if (step === "review") {
    return <ReviewStep signer={{ name: environment.session.name, at: now }} summary={<Summary issue={issue} />} onStep={setStep} />;
  }

  if (step === "receiver") {
    const texts = { intro: t("field.store.receiver.intro"), samePerson: t("field.store.receiver.samePerson"), failed: t("field.store.failed") };
    return <ReceiverStep environment={environment} texts={texts} summary={<Summary issue={issue} />} onReceiver={receive} onBack={() => { setStep("review"); }} />;
  }

  const ready = "record" in issueRecord({ ...draft, warehouseId: store.id, target }, now);
  return <LinesStep issue={issue} manyStores={catalogue.stores.length > 1} ready={ready} set={set} onStep={setStep} onDiscard={onDiscard} />;
}

/**
 * Parts handed over at the store (US-P5-INV-05 AC1, AC4; ADR-0059): the store, the work order or the machine with a
 * reason, the parts; the storekeeper signs, then the receiver with their own PIN on the same tablet. It needs no network,
 * and what is typed is kept until it is signed, even when the tablet locks.
 */
export function PartsIssue({ environment, onDone, onBack }: { environment: FormEnvironment; onDone: () => void; onBack: () => void }) {
  const { t } = useTranslation();
  const { state, set, discard } = useIssue(environment);
  const [finding, setFinding] = useState(false);
  if (state === null) {
    return null;
  }

  const { draft, catalogue } = state;
  const store = catalogue.stores.find((one) => one.id === draft.warehouseId);
  const { target } = draft;
  const aim = (chosen: IssueTarget) => { setFinding(false); set({ target: chosen }); };
  if (finding) {
    return <TargetMachine environment={environment} onChoose={aim} onBack={() => { setFinding(false); }} />;
  }

  const step = () => {
    if (store === undefined) {
      return <StoreStep stores={catalogue.stores} onChoose={(chosen) => { set({ warehouseId: chosen.id, lines: [] }); }} />;
    }

    return target === null
      ? <IssueTargetStep environment={environment} onChoose={aim} onMachine={() => { setFinding(true); }} />
      : <Steps environment={environment} issue={{ draft, target, store, items: catalogue.items }} catalogue={catalogue} set={set} onDone={onDone} onDiscard={() => { void discard().then(onBack); }} />;
  };

  return (
    <div className="mx-auto flex min-h-screen max-w-3xl flex-col gap-5 p-4">
      <FuelHeader title={t("field.store.issue")} session={environment.session} back={{ label: t("field.machines.back"), onBack }} />
      {step()}
    </div>
  );
}
