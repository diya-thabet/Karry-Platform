import { useMutation } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, Dialog, TextField } from "@karry/ui";
import { useApi } from "../app/api";
import { blobUrl, labelsPerSheet, type Asset } from "./api";

/** The sheet being made: how many labels to skip, and the PDF once the API has made it. */
function useLabelSheet(assets: Asset[]) {
  const api = useApi();
  const [skip, setSkip] = useState("0");
  const [file, setFile] = useState<string | null>(null);
  const skipValue = /^\d{1,2}$/.test(skip.trim()) && Number(skip) < labelsPerSheet ? Number(skip) : null;
  const print = useMutation({
    mutationFn: async () => (await api.POST("/api/v1/assets/labels/sheet", {
      body: { assetIds: assets.map((asset) => asset.id), skip: skipValue ?? 0 },
      parseAs: "blob",
    })).data,
    onSuccess: (pdf) => {
      setFile(pdf ? blobUrl(pdf) ?? null : null);
    },
  });
  const forget = () => {
    if (file) URL.revokeObjectURL(file);
    setFile(null);
    print.reset();
  };

  return { skip, setSkip, skipValue, file, print, forget };
}

/**
 * Prints labels as the API's A4 PDF (3 × 8). A sheet already partly used is reused by skipping its first labels; the
 * PDF opens as a download, since the browser's own viewer prints it at its true size.
 */
export function LabelPrintDialog({ open, onOpenChange, assets }: { open: boolean; onOpenChange: (open: boolean) => void; assets: Asset[] }) {
  const { t } = useTranslation();
  const sheet = useLabelSheet(assets);
  const close = (next: boolean) => {
    if (!next) {
      sheet.forget();
    }

    onOpenChange(next);
  };

  return (
    <Dialog
      open={open}
      onOpenChange={close}
      title={t("portal.assets.printLabels")}
      description={t("portal.assets.printHint", { count: assets.length })}
      closeLabel={t("common.close")}
      footer={<SheetAction sheet={sheet} empty={assets.length === 0} />}
    >
      <SheetBody sheet={sheet} />
    </Dialog>
  );
}

type Sheet = ReturnType<typeof useLabelSheet>;

function SheetAction({ sheet, empty }: { sheet: Sheet; empty: boolean }) {
  const { t } = useTranslation();
  if (sheet.print.isSuccess) {
    return sheet.file && <Button asChild><a href={sheet.file} download="karry-labels.pdf">{t("portal.assets.downloadLabels")}</a></Button>;
  }

  return <Button disabled={sheet.skipValue === null || empty} loading={sheet.print.isPending} onClick={() => { sheet.print.mutate(); }}>{t("portal.assets.makeLabels")}</Button>;
}

function SheetBody({ sheet }: { sheet: Sheet }) {
  const { t } = useTranslation();
  if (sheet.print.isSuccess) {
    return <p role="status">{t("portal.assets.labelsReady")}</p>;
  }

  return (
    <TextField
      label={t("portal.assets.skip")}
      description={t("portal.assets.skipHint")}
      inputMode="numeric"
      value={sheet.skip}
      error={sheet.skipValue === null ? t("portal.assets.skipInvalid") : undefined}
      onChange={(e) => { sheet.setSkip(e.target.value); }}
    />
  );
}
