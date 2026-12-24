import { useTranslation } from "@karry/i18n";
import { useMoney, useQuantity } from "./money";
import type { Transfer, TransferLine } from "./transferApi";

/** What was found of a line when it arrived, when that is not all of it in good condition. */
export function LineFindings({ line }: { line: TransferLine }) {
  const { t } = useTranslation();
  const quantity = useQuantity();
  const said = (["damaged", "missing", "open"] as const).filter((state) => Number(line[state] ?? 0) > 0);
  return said.length > 0 && <span className="text-text-muted"> — {said.map((state) => t(`portal.transfers.said.${state}`, { quantity: quantity(line[state] ?? 0) })).join(", ")}</span>;
}

/** What came on top, and how each difference was settled. */
export function TransferFindings({ transfer }: { transfer: Transfer }) {
  const { t } = useTranslation();
  const quantity = useQuantity();
  const money = useMoney();
  return (
    <>
      {transfer.extra.length > 0 && (
        <section className="flex flex-col gap-1">
          <h3 className="font-medium">{t("portal.transfers.extra.title")}</h3>
          <ul>{transfer.extra.map((one, at) => <li key={at} translate="no">{one.what}: {quantity(one.quantity ?? 0)}</li>)}</ul>
        </section>
      )}
      {transfer.settlements.length > 0 && (
        <section className="flex flex-col gap-1">
          <h3 className="font-medium">{t("portal.transfers.settle.past")}</h3>
          <ul>
            {transfer.settlements.map((one, at) => {
              const line = transfer.lines[Number(one.line ?? -1)];
              return (
                <li key={at}>
                  {t(`portal.transfers.outcome.${one.outcome}`)}
                  {line && <span translate="no">: {line.itemCode}, {quantity(one.quantity)} {t(`portal.items.unit.${line.unit}`)}, {money(one.value, transfer.currency)}</span>}
                  <span className="text-text-muted"> — {one.reason}</span>
                </li>
              );
            })}
          </ul>
        </section>
      )}
    </>
  );
}
