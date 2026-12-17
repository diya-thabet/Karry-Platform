import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { Button } from "@karry/ui";
import { useApi } from "../app/api";
import { LabelPrintDialog } from "../app/LabelPrintDialog";
import type { Item } from "./api";

/** Prints the QR labels of these items, one each, in the order given. */
export function PrintLabelsButton({ items }: { items: Item[] }) {
  const { t } = useTranslation();
  const api = useApi();
  const [open, setOpen] = useState(false);
  return (
    <>
      <Button type="button" variant="secondary" disabled={items.length === 0} onClick={() => { setOpen(true); }}>
        {t("portal.assets.printLabels")}
      </Button>
      <LabelPrintDialog
        open={open}
        onOpenChange={setOpen}
        count={items.length}
        fileName="karry-item-labels.pdf"
        make={async (skip) => (await api.POST("/api/v1/inventory/items/labels/sheet", { body: { itemIds: items.map((item) => item.id), skip }, parseAs: "blob" })).data}
      />
    </>
  );
}
