import { useEffect, useState, type ReactNode } from "react";
import { CircleCheck, FilePen, Lock, PackageMinus, PackagePlus, type LucideIcon } from "lucide-react";
import { useTranslation } from "@karry/i18n";
import { Button, LanguageSwitcher, ThemeSwitcher } from "@karry/ui";
import { goodsForm } from "./goodsDraft";
import { GoodsReceiving } from "./GoodsReceiving";
import { issueForm } from "./issueDraft";
import { PartsIssue } from "./PartsIssue";
import type { FormEnvironment } from "./StartShift";
import { leftUnsigned } from "./storeDraft";

type FormName = "issue" | "goods";

interface FormTexts { open: string; resume: string; draft: string; saved: string; icon: LucideIcon }

const forms: Record<FormName, FormTexts> = {
  issue: { open: "field.store.issue", resume: "field.store.continue", draft: "field.store.draft", saved: "field.store.saved", icon: PackageMinus },
  goods: { open: "field.store.receive.open", resume: "field.store.receive.continue", draft: "field.store.receive.draft", saved: "field.store.receive.saved", icon: PackagePlus },
};

/** Which forms this storekeeper left unsigned, read again each time the home shows. */
function useDrafts({ db, session }: FormEnvironment, atHome: boolean): Record<FormName, boolean> {
  const [drafts, setDrafts] = useState<Record<FormName, boolean>>({ issue: false, goods: false });
  useEffect(() => {
    if (atHome) {
      const now = new Date();
      void Promise.all([leftUnsigned(db, session.userId, issueForm, now), leftUnsigned(db, session.userId, goodsForm, now)]).then(([issue, goods]) => { setDrafts({ issue, goods }); });
    }
  }, [db, session.userId, atHome]);
  return drafts;
}

/** The way into a form, and that one was begun and not signed. */
function FormButton({ texts, draft, onOpen }: { texts: FormTexts; draft: boolean; onOpen: () => void }) {
  const { t } = useTranslation();
  const { icon: Icon } = texts;
  return (
    <>
      {draft && (
        <p role="note" className="flex items-center gap-3 rounded-xl border-[length:var(--karry-border-width)] border-warning bg-warning-soft p-4 font-medium">
          <FilePen aria-hidden className="size-6" />
          {t(texts.draft)}
        </p>
      )}
      <Button block onClick={onOpen} className="min-h-20 text-xl">
        <Icon aria-hidden className="size-8" />
        {t(draft ? texts.resume : texts.open)}
      </Button>
    </>
  );
}

/** The home of a tablet enrolled for a store (ADR-0059 §9, §11): hand parts over, receive goods, and the tablet's state. */
export function StoreHome({ environment, lock, status }: {
  environment: FormEnvironment;
  lock: () => void;
  /** The tablet's state: updates, storage, reference data and outbox. */
  status: ReactNode;
}) {
  const { t } = useTranslation();
  const { session } = environment;
  const [open, setOpen] = useState<FormName | null>(null);
  const [saved, setSaved] = useState<FormName | null>(null);
  const drafts = useDrafts(environment, open === null);

  if (open !== null) {
    const Form = open === "issue" ? PartsIssue : GoodsReceiving;
    return <Form environment={environment} onDone={() => { setSaved(open); setOpen(null); }} onBack={() => { setOpen(null); }} />;
  }

  const enter = (name: FormName) => { setSaved(null); setOpen(name); };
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
      {saved !== null && (
        <p role="status" className="flex items-center gap-2 rounded-xl bg-success-soft p-4 font-medium">
          <CircleCheck aria-hidden className="size-6 text-success" />
          {t(forms[saved].saved)}
        </p>
      )}
      <main className="flex flex-col gap-4">
        <FormButton texts={forms.issue} draft={drafts.issue} onOpen={() => { enter("issue"); }} />
        <FormButton texts={forms.goods} draft={drafts.goods} onOpen={() => { enter("goods"); }} />
      </main>
      {status}
      <footer className="mt-auto grid gap-4 sm:grid-cols-2">
        <LanguageSwitcher />
        <ThemeSwitcher />
      </footer>
    </div>
  );
}
