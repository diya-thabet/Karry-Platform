import { Link } from "@tanstack/react-router";
import type { Store } from "./api";

/** Says that signed deliveries wait for their prices, with the way to them. */
export function WaitingDeliveries({ store, text, link }: { store: Store; text: string; link: string }) {
  return (
    <p role="note" className="flex flex-wrap items-center gap-3 rounded-xl bg-warning-soft p-3 font-medium">
      {text}
      <Link to="/stock/stores/$storeId/signed-deliveries" params={{ storeId: store.id }} className="underline">{link}</Link>
    </p>
  );
}
