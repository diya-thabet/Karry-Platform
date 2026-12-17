import { useApi } from "../app/api";
import { LabelPrintDialog } from "../app/LabelPrintDialog";
import type { Asset } from "./api";

/** Prints the labels of these machines, in the order given. */
export function AssetLabelDialog({ open, onOpenChange, assets }: { open: boolean; onOpenChange: (open: boolean) => void; assets: Asset[] }) {
  const api = useApi();
  return (
    <LabelPrintDialog
      open={open}
      onOpenChange={onOpenChange}
      count={assets.length}
      fileName="karry-labels.pdf"
      make={async (skip) => (await api.POST("/api/v1/assets/labels/sheet", { body: { assetIds: assets.map((asset) => asset.id), skip }, parseAs: "blob" })).data}
    />
  );
}
