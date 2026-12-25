import { Suspense, useCallback, useEffect, useMemo, useState, type ReactNode } from "react";
import { CircleCheck, Download, Droplets, FilePen, HardDriveDownload, History as HistoryIcon, Lock, Play, ScanLine, Square, Wrench } from "lucide-react";
import { I18nProvider, useTranslation, type I18n } from "@karry/i18n";
import type { DeviceRecord, KarryOfflineDb, SettingsRecord } from "@karry/offline";
import { Button, LanguageDirection, LanguageSwitcher, ThemeProvider, ThemeSwitcher } from "@karry/ui";
import { Enroll } from "./Enroll";
import { MachineFinder } from "./MachineFinder";
import type { Camera, Photo } from "./camera";
import { findMachine, type QrScanner } from "./machines";
import { OutboxStatus } from "./OutboxStatus";
import { ReferenceStatus } from "./ReferenceStatus";
import type { Position } from "./signShiftEntry";
import { findActiveShift, type ActiveShift } from "./activeShift";
import { EndShift } from "./EndShift";
import { History } from "./History";
import { Notices } from "./Notices";
import { PushAlerts } from "./PushAlerts";
import type { TabletPush } from "./push";
import { FuelHub } from "./FuelHub";
import { MaintenanceHub } from "./MaintenanceHub";
import { StartShift, type FormEnvironment } from "./StartShift";
import type { PullOutcome } from "./sync";
import type { EnrollFailure, EnrollInput } from "./tablet";
import { useAutoLock } from "./autoLock";
import { purgeDrafts, readDraft } from "./drafts";
import { Desk, preloadParts, StoreHome } from "./lazyParts";
import { PartBoundary } from "./PartBoundary";
import { Unlock } from "./UnlockScreen";
import type { Session, UnlockFailure } from "./unlock";
import { useUpdateAvailable, type AppUpdates } from "./updates";

/** Where the app runs and what it can do there; built by main.tsx, replaced by fakes in tests. */
export interface FieldEnvironment {
  db: KarryOfflineDb;
  updates: AppUpdates;
  /** Whether the browser keeps the tablet's data under storage pressure (US-P1-OFF-01 AC3); null while unknown. */
  persisted: Promise<boolean>;
  /** The company named by the address, null on a bare local address. */
  company: string | null;
  /** The enrollment code of the opened link, if any. */
  code: string | null;
  enroll: (input: EnrollInput) => Promise<DeviceRecord | EnrollFailure>;
  /** Refreshes the reference data (a delta, or a snapshot when one is due). */
  pull: () => Promise<PullOutcome>;
  /** Checks a field user's employee ID and PIN, online when it can, else on the tablet. */
  unlock: (employeeId: string, pin: string) => Promise<Session | UnlockFailure>;
  /** The camera's QR reader, null where the browser or the tablet has none (typed codes only). */
  scanner: QrScanner | null;
  /** The back camera for evidence photos (P2.5), null where the browser has none. */
  camera: Camera | null;
  /** Takes the photo of the camera's frame with this tablet's capture record. */
  take: (video: HTMLVideoElement, deviceId: string) => Promise<Photo>;
  /** The position for a signature envelope, null when the browser gives none in time. */
  position: () => Promise<Position | null>;
  appVersion: string;
  /** Push alerts of this tablet (ADR-0039 §5), null where the browser has none. */
  push?: TabletPush | null;
}

/** A new version, offered only here on the home screen, never during a form (US-P1-OFF-01 AC2). */
function UpdateOffer({ updates }: { updates: AppUpdates }) {
  const { t } = useTranslation();
  const [applying, setApplying] = useState(false);
  if (!useUpdateAvailable(updates)) {
    return null;
  }

  return (
    <section aria-label={t("field.update.label")} className="flex flex-wrap items-center gap-3 rounded-xl border-[length:var(--karry-border-width)] border-primary bg-surface p-4">
      <Download aria-hidden className="size-8 text-primary" />
      <p className="flex-1 font-medium">{t("field.update.ready")}</p>
      <Button disabled={applying} onClick={() => { setApplying(true); void updates.apply(); }}>{t("field.update.install")}</Button>
    </section>
  );
}

function StorageWarning({ persisted }: { persisted: Promise<boolean> }) {
  const { t } = useTranslation();
  const [kept, setKept] = useState(true);
  useEffect(() => { void persisted.then(setKept); }, [persisted]);
  if (kept) {
    return null;
  }

  return (
    <section role="alert" className="flex items-start gap-3 rounded-xl border-[length:var(--karry-border-width)] border-warning bg-warning-soft p-4">
      <HardDriveDownload aria-hidden className="size-8 shrink-0 text-warning" />
      <div>
        <h2 className="font-semibold">{t("field.storage.title")}</h2>
        <p>{t("field.storage.body")}</p>
      </div>
    </section>
  );
}

/** The home screen's title, who is signed in, and the lock button. */
function HomeHeader({ who, lock }: { who: string; lock: () => void }) {
  const { t } = useTranslation();
  return (
    <header className="flex flex-wrap items-start justify-between gap-3">
      <div className="flex flex-col gap-1">
        <h1 className="text-3xl font-bold">{t("field.title")}</h1>
        <p className="text-text-muted">{t("field.subtitle")}</p>
      </div>
      <div className="flex items-center gap-3">
        <p className="font-semibold">{who}</p>
        <Button variant="secondary" onClick={lock}>
          <Lock aria-hidden className="size-5" />
          {t("field.unlock.lock")}
        </Button>
      </div>
    </header>
  );
}

/** What the last form saved: a start or an end. */
const savedTexts = { started: "field.start.saved", ended: "field.end.saved", dip: "field.fuel.dip.saved", delivery: "field.fuel.delivery.saved", dispense: "field.fuel.dispense.saved", otherUse: "field.fuel.otherUse.saved", breakdown: "field.maintenance.breakdown.saved", workReport: "field.maintenance.report.saved" } as const;

function SavedNotice({ saved }: { saved: keyof typeof savedTexts }) {
  const { t } = useTranslation();
  return (
    <p role="status" className="flex items-center gap-2 rounded-xl bg-success-soft p-4 font-medium">
      <CircleCheck aria-hidden className="size-6 text-success" />
      {t(savedTexts[saved])}
    </p>
  );
}

/**
 * The operator's shift actions: a start left unsigned (offered here, not only in the history), the running segment
 * and its end, or a new start; and the history.
 */
function ShiftActions({ active, draft, open }: { active: ActiveShift | null; draft: boolean; open: (form: "start" | "end" | "history") => void }) {
  const { t } = useTranslation();
  return (
    <>
      {!active && draft && (
        <section aria-label={t("field.history.draft")} className="flex flex-wrap items-center gap-3 rounded-xl border-[length:var(--karry-border-width)] border-warning bg-warning-soft p-4">
          <FilePen aria-hidden className="size-6" />
          <p className="flex-1 font-medium">{t("field.history.draft")}</p>
          <Button onClick={() => { open("start"); }}>{t("field.history.continue")}</Button>
        </section>
      )}
      {active
        ? (
            <section aria-label={t("field.active.label")} className="flex flex-col gap-3 rounded-xl border-[length:var(--karry-border-width)] border-primary bg-surface p-4">
              <h2 className="text-xl font-semibold">{t("field.active.label")}</h2>
              <p><span className="font-mono font-bold">{active.machine.code}</span> {active.machine.name}</p>
              <p>{t("field.end.started", { value: active.open.startValue, unit: active.unit, at: new Date(active.open.startedAt) })}</p>
              <Button block onClick={() => { open("end"); }} className="min-h-20 text-xl">
                <Square aria-hidden className="size-8" />
                {t("field.end.open")}
              </Button>
            </section>
          )
        : (
            <Button block onClick={() => { open("start"); }} className="min-h-20 text-xl">
              <Play aria-hidden className="size-8" />
              {t("field.start.open")}
            </Button>
          )}
      <Button block variant="secondary" onClick={() => { open("history"); }} className="min-h-16 text-xl">
        <HistoryIcon aria-hidden className="size-7" />
        {t("field.history.open")}
      </Button>
    </>
  );
}

type FormName = "start" | "end" | "history" | "fuel" | "maintenance";

/** What a form screen needs from the home: the forms' environment, who has the tablet, the running shift, and how to leave or say what was saved. */
interface FormScreenProps {
  form: FormName;
  forms: FormEnvironment;
  active: ActiveShift | null;
  leave: (saved?: keyof typeof savedTexts) => void;
  open: (form: FormName) => void;
}

/** The screen of the form the home has opened: a shift's start or end, its history, the fuel hub or the maintenance hub. */
function FormScreen({ form, forms, active, leave, open }: FormScreenProps) {
  const back = () => { leave(); };
  switch (form) {
    case "start": return <StartShift environment={forms} onDone={() => { leave("started"); }} onCancel={back} />;
    case "fuel": return <FuelHub environment={forms} onDone={leave} onBack={back} />;
    case "maintenance": return <MaintenanceHub environment={forms} onDone={leave} onBack={back} />;
    case "history": return <History db={forms.db} session={forms.session} now={() => new Date()} onBack={back} onStart={() => { open("start"); }} />;
    case "end": return active ? <EndShift environment={forms} active={active} onDone={() => { leave("ended"); }} onCancel={back} /> : null;
  }
}

/** What the forms need, from the app's environment, the tablet and who unlocked it. */
function formsOf(environment: FieldEnvironment, device: DeviceRecord, session: Session): FormEnvironment {
  return {
    db: environment.db, device, session, scanner: environment.scanner, camera: environment.camera, appVersion: environment.appVersion,
    take: (video) => environment.take(video, device.deviceId), position: environment.position,
  };
}

/**
 * Field home (US-P1-OFF-01 shell): who has the tablet and a button to lock it, large actions for gloves, the state of
 * the tablet's offline data. It locks itself after the server's idle time (US-P1-OFF-04 AC3).
 */
function Home({ environment, device, session, autoLockMinutes, lock }: {
  environment: FieldEnvironment; device: DeviceRecord; session: Session; autoLockMinutes: number; lock: () => void;
}) {
  const { t } = useTranslation();
  const [finding, setFinding] = useState(false);
  const [form, setForm] = useState<FormName | null>(null);
  const [saved, setSaved] = useState<keyof typeof savedTexts | null>(null);
  // The operator's running segment, looked up again whenever a form closes (US-P2-FO-04 AC1 "My active shift").
  const [active, setActive] = useState<ActiveShift | null>(null);
  const find = useCallback((text: string) => findMachine(environment.db, text), [environment.db]);
  useAutoLock(autoLockMinutes, lock);
  const who = t("field.unlock.user", { name: session.name, employeeId: session.employeeId });
  // The camera and the pad are fetched while the tablet is (likely) online, before any form needs them offline.
  useEffect(() => { preloadParts(); }, []);
  // A start left unsigned (the tablet locked, the app closed): offered here, not only in the history.
  const [draft, setDraft] = useState(false);
  useEffect(() => {
    if (form === null) {
      void findActiveShift(environment.db, session.userId).then(setActive);
      void readDraft(environment.db, session.userId, "start", new Date()).then((left) => { setDraft(left !== null); });
    }
  }, [environment.db, session.userId, form]);

  if (finding) {
    return <MachineFinder find={find} scanner={environment.scanner} onBack={() => { setFinding(false); }} who={who} />;
  }

  const forms = formsOf(environment, device, session);
  if (form !== null) {
    return <FormScreen form={form} forms={forms} active={active} open={setForm} leave={(done) => { setForm(null); setSaved(done ?? null); }} />;
  }

  return (
    <div className="mx-auto flex min-h-screen max-w-3xl flex-col gap-6 p-4">
      <HomeHeader who={who} lock={lock} />
      <UpdateOffer updates={environment.updates} />
      <StorageWarning persisted={environment.persisted} />
      <ReferenceStatus db={environment.db} device={device} pull={environment.pull} />
      <OutboxStatus db={environment.db} />
      {saved && <SavedNotice saved={saved} />}
      <Notices db={environment.db} userId={session.userId} />
      <PushAlerts push={environment.push ?? null} />
      <main className="flex flex-col gap-6">
        <ShiftActions active={active} draft={draft} open={(next) => { setSaved(null); setForm(next); }} />
        <Button block variant="secondary" onClick={() => { setFinding(true); }} className="min-h-20 text-xl">
          <ScanLine aria-hidden className="size-8" />
          {t("field.machines.open")}
        </Button>
        <Button block onClick={() => { setSaved(null); setForm("fuel"); }} className="min-h-20 text-xl">
          <Droplets aria-hidden className="size-8" />
          {t("field.action.fuel")}
        </Button>
        <Button block variant="secondary" onClick={() => { setSaved(null); setForm("maintenance"); }} className="min-h-20 text-xl">
          <Wrench aria-hidden className="size-8" />
          {t("field.action.maintenance")}
        </Button>
      </main>
      <footer className="mt-auto grid gap-4 sm:grid-cols-2">
        <LanguageSwitcher />
        <ThemeSwitcher />
      </footer>
    </div>
  );
}

interface RoleHomeProps { environment: FieldEnvironment; device: DeviceRecord; session: Session; autoLockMinutes: number; lock: () => void }

/** The tablet's state, on the home of a tablet with a role of its own. */
function TabletState({ environment, device }: Pick<RoleHomeProps, "environment" | "device">) {
  return (
    <>
      <UpdateOffer updates={environment.updates} />
      <StorageWarning persisted={environment.persisted} />
      <ReferenceStatus db={environment.db} device={device} pull={environment.pull} />
      <OutboxStatus db={environment.db} />
    </>
  );
}

/** The screens of one role, loaded once the tablet is unlocked; they say so when they could not be. */
function RoleScreens({ children }: { children: ReactNode }) {
  const { t } = useTranslation();
  useEffect(() => { preloadParts(); }, []);
  return (
    <PartBoundary fallback={<p role="alert" className="p-4 font-medium text-danger">{t("field.start.partMissing")}</p>}>
      <Suspense fallback={<p className="p-4">{t("field.start.loading")}</p>}>{children}</Suspense>
    </PartBoundary>
  );
}

/** The home of a tablet enrolled for a store (ADR-0059 §9), with the tablet's state below it. */
function StoreTabletHome({ environment, device, session, autoLockMinutes, lock }: RoleHomeProps) {
  useAutoLock(autoLockMinutes, lock);
  const forms = useMemo(() => formsOf(environment, device, session), [environment, device, session]);
  return <RoleScreens><StoreHome environment={forms} lock={lock} status={<TabletState environment={environment} device={device} />} /></RoleScreens>;
}

/** The home of a device enrolled as a weighbridge desk (ADR-0045 §1): the desk, with the tablet's state beside it. */
function DeskHome({ environment, device, session, autoLockMinutes, lock }: RoleHomeProps) {
  const { t } = useTranslation();
  useAutoLock(autoLockMinutes, lock);
  const who = t("field.unlock.user", { name: session.name, employeeId: session.employeeId });
  const desk = useMemo(() => ({
    db: environment.db, camera: environment.camera, take: (video: HTMLVideoElement) => environment.take(video, device.deviceId), userId: session.userId,
    appVersion: environment.appVersion, weighmaster: who,
  }), [environment, device.deviceId, session, who]);
  return <RoleScreens><Desk who={who} lock={lock} environment={desk} status={<TabletState environment={environment} device={device} />} /></RoleScreens>;
}

/** Enrolment until this tablet has a device key, then the lock screen until someone unlocks it, then the home screen. */
function Tablet({ environment }: { environment: FieldEnvironment }) {
  const [device, setDevice] = useState<DeviceRecord | null | undefined>(undefined);
  const [settings, setSettings] = useState<SettingsRecord | undefined>(undefined);
  // Who has the tablet: in memory only, so closing the app locks it too.
  const [session, setSession] = useState<Session | null>(null);
  const lock = useCallback(() => { setSession(null); }, []);
  useEffect(() => {
    void environment.db.device.get("this").then((found) => { setDevice(found ?? null); });
    void environment.db.settings.get("this").then(setSettings);
  }, [environment.db]);

  if (device === undefined) {
    return null;
  }

  if (device === null) {
    return (
      <Enroll company={environment.company} code={environment.code} enroll={async (input) => {
        const result = await environment.enroll(input);
        if (typeof result !== "string") {
          setSettings(await environment.db.settings.get("this"));
          setDevice(result);
        }

        return result;
      }} />
    );
  }

  if (session === null) {
    return <Unlock unlock={environment.unlock} onUnlocked={(unlocked) => { void purgeDrafts(environment.db, new Date()); setSession(unlocked); }} />;
  }

  const home = { environment, device, session, autoLockMinutes: settings?.autoLockMinutes ?? 5, lock };
  switch (device.role) {
    case "weighbridge": return <DeskHome {...home} />;
    case "store": return <StoreTabletHome {...home} />;
    default: return <Home {...home} />;
  }
}

/** Field app: outdoor high-contrast theme by default, field density (≥ 48 px targets, ≥ 16 px text). */
export function App({ i18n, environment }: { i18n: I18n; environment: FieldEnvironment }) {
  return (
    <I18nProvider i18n={i18n}>
      <ThemeProvider defaultTheme="outdoor" density="field">
        <LanguageDirection>
          <Tablet environment={environment} />
        </LanguageDirection>
      </ThemeProvider>
    </I18nProvider>
  );
}
