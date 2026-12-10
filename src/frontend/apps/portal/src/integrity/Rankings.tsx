import { useTranslation } from "@karry/i18n";
import { DataTable, EmptyState, ErrorState } from "@karry/ui";
import { useSiteNames } from "../assets/api";
import { useLeaderboards, type DashboardDays, type Leaderboard } from "./dashboardApi";

type Row = Leaderboard["rows"][number];

const boards = ["sites", "weighmasters", "controllers"] as const;
type Board = (typeof boards)[number];

/** Who and where stands out (US-P3-INT-01 AC2): one table per ranking the server sends. */
export function Rankings({ days }: { days: DashboardDays }) {
  const ranked = useLeaderboards(days);

  if (ranked.isError) {
    return <ErrorState onRetry={() => void ranked.refetch()} />;
  }

  return (
    <>
      {boards.map((board) => (
        <Ranking key={board} board={board} rows={ranked.data?.find((found) => found.board === board)?.rows ?? []} loading={ranked.isPending} />
      ))}
    </>
  );
}

function Ranking({ board, rows, loading }: { board: Board; rows: Row[]; loading: boolean }) {
  const { t } = useTranslation();
  const { name } = useSiteNames();
  const number = (value: number | string) => t("portal.integrity.dashboard.number", { value: Number(value) });
  const heading = `integrity-board-${board}`;

  return (
    <section aria-labelledby={heading} className="flex max-w-3xl flex-col gap-3">
      <h2 id={heading} className="text-base font-semibold">{t(`portal.integrity.dashboard.board.${board}`)}</h2>
      <DataTable<Row>
        caption={t(`portal.integrity.dashboard.board.${board}`)}
        rows={rows}
        rowKey={(row) => row.key}
        loading={loading}
        empty={<EmptyState title={t("portal.integrity.dashboard.board.empty")} />}
        columns={[
          { key: "who", header: t(`portal.integrity.dashboard.board.${board}.who`), cell: (row) => <span translate="no">{board === "sites" ? name(row.key) : (row.name ?? row.key)}</span> },
          { key: "flagged", header: t(`portal.integrity.dashboard.board.${board}.flagged`), cell: (row) => number(row.flagged) },
          { key: "total", header: t(`portal.integrity.dashboard.board.${board}.total`), cell: (row) => number(row.total) },
        ]}
      />
    </section>
  );
}
