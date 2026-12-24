import { useEffect, useState, type ReactNode } from "react";
import { CircleCheck, FilePen, Lock, PackageMinus } from "lucide-react";
import { useTranslation } from "@karry/i18n";
import { Button, LanguageSwitcher, ThemeSwitcher } from "@karry/ui";
import { leftUnsigned } from "./issueDraft";
import { PartsIssue } from "./PartsIssue";
import type { FormEnvironment } from "./StartShift";

/** The home of a tablet enrolled for a store (ADR-0059 §9): hand parts over, and the tablet's state. */
export function StoreHome({ environment, lock, status }: {
  environment: FormEnvironment;
  lock: () => void;
  /** The tablet's state: updates, storage, reference data and outbox. */
  status: ReactNode;
}) {
  const { t } = useTranslation();
  const { db, session } = environment;
  const [issuing, setIssuing] = useState(false);
  const [saved, setSaved] = useState(false);
  const [draft, setDraft] = useState(false);
  useEffect(() => {
    if (!issuing) {
      void leftUnsigned(db, session.userId, new Date()).then(setDraft);
    }
  }, [db, session.userId, issuing]);

  if (issuing) {
    return <PartsIssue environment={environment} onDone={() => { setSaved(true); setIssuing(false); }} onBack={() => { setIssuing(false); }} />;
  }

  return (
    <div className="mx-auto flex min-h-screen max-w-3xl flex-col gap-6 p-4">
      <header className="flex flex-wrap items-start justify-between gap-3">
        <div className="flex flex-col gap-1">
          <h1 className="text-3xl font-bold">{t("field.store.title")}</h1>
          <p className="text-text-muted">{t("field.store.subtitle")}</p>
        </div>
        <div className="flex items-center gap-3">
          <p className="font-semibold">{t("field.unlock.user", { name: session.name, employeeId: session.employeeId })}</p>
          <Button variant="secondary" onClick={lock}>
            <Lock aria-hidden className="size-5" />
            {t("field.unlock.lock")}
          </Button>
        </div>
      </header>
      {saved && (
        <p role="status" className="flex items-center gap-2 rounded-xl bg-success-soft p-4 font-medium">
          <CircleCheck aria-hidden className="size-6 text-success" />
          {t("field.store.saved")}
        </p>
      )}
      <main className="flex flex-col gap-4">
        {draft && (
          <p role="note" className="flex items-center gap-3 rounded-xl border-[length:var(--karry-border-width)] border-warning bg-warning-soft p-4 font-medium">
            <FilePen aria-hidden className="size-6" />
            {t("field.store.draft")}
          </p>
        )}
        <Button block onClick={() => { setSaved(false); setIssuing(true); }} className="min-h-20 text-xl">
          <PackageMinus aria-hidden className="size-8" />
          {t(draft ? "field.history.continue" : "field.store.issue")}
        </Button>
      </main>
      {status}
      <footer className="mt-auto grid gap-4 sm:grid-cols-2">
        <LanguageSwitcher />
        <ThemeSwitcher />
      </footer>
    </div>
  );
}
