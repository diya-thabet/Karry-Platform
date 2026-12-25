import { useRef, type HTMLAttributes, type KeyboardEvent, type MouseEvent, type PointerEvent, type ReactNode, type RefObject } from "react";
import { useTranslation } from "@karry/i18n";
import { Skeleton } from "./Skeleton";

export interface Column<T> {
  key: string;
  header: ReactNode;
  cell: (row: T) => ReactNode;
  /** Numbers and quantities are right-aligned with tabular digits. */
  numeric?: boolean;
}

/** How far a finger must travel sideways for a swipe (px). */
const swipeDistance = 80;

export interface DataTableProps<T> {
  caption: string;
  columns: Column<T>[];
  rows: T[];
  rowKey: (row: T) => string;
  empty: ReactNode;
  selectedKey?: string | undefined;
  onSelect?: ((row: T) => void) | undefined;
  /** The first page of rows is on its way: skeleton rows instead of the empty state. */
  loading?: boolean | undefined;
  /**
   * A finger swiped a row sideways (touch only: at least 80 px, mostly horizontal): toward the end of the reading
   * direction (right in English, left in Arabic) or toward its start.
   */
  onSwipe?: ((row: T, direction: "end" | "start") => void) | undefined;
}

/**
 * Accessible data table: real <table>, caption for screen readers, row selection by keyboard. On a phone each row is a
 * card (first column as its title, the others as "label: value" lines); the explicit roles keep the table semantics
 * that some browsers drop when a table is not displayed as one. While the rows load, skeleton rows keep the table's
 * shape (UX-12): the empty state is only for a list that is really empty.
 */
export function DataTable<T>(props: DataTableProps<T>) {
  const swipe = useRef<SwipeStart | null>(null);
  const loading = props.loading === true && props.rows.length === 0;
  if (props.rows.length === 0 && !loading) {
    return <>{props.empty}</>;
  }

  return (
    <div className="overflow-x-auto rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface shadow-[var(--karry-card-shadow)] max-sm:overflow-visible max-sm:rounded-none max-sm:border-0 max-sm:bg-transparent max-sm:shadow-none">
      <table role="table" aria-busy={loading || undefined} className="w-full border-collapse text-start text-sm text-text max-sm:block">
        <caption className="sr-only">{props.caption}</caption>
        <thead role="rowgroup" className="bg-surface-muted max-sm:sr-only">
          <tr role="row">
            {props.columns.map((column) => (
              <th key={column.key} role="columnheader" scope="col" className={`whitespace-nowrap px-4 py-2.5 text-xs font-semibold uppercase tracking-wide text-text-muted ${column.numeric ? "text-end" : "text-start"}`}>{column.header}</th>
            ))}
          </tr>
        </thead>
        <tbody role="rowgroup" className="max-sm:flex max-sm:flex-col max-sm:gap-3">
          {loading && [0, 1, 2].map((index) => <LoadingRow key={`loading-${String(index)}`} columns={props.columns} first={index === 0} />)}
          {props.rows.map((row) => {
            const key = props.rowKey(row);
            return <DataRow key={key} id={key} row={row} table={props} swipe={swipe} />;
          })}
        </tbody>
      </table>
    </div>
  );
}

/** A row on its way: a grey bar per cell, as wide as that column's values usually are. */
function LoadingRow<T>({ columns, first }: { columns: Column<T>[]; first: boolean }) {
  const { t } = useTranslation();
  const width = (column: Column<T>, cell: number) => {
    if (column.numeric) return "ms-auto w-16";
    return cell === 0 ? "w-3/4" : "w-1/2";
  };

  return (
    <tr role="row" className="border-t-[length:var(--karry-border-width)] border-divider max-sm:block max-sm:rounded-xl max-sm:bg-surface max-sm:px-4 max-sm:py-3">
      {columns.map((column, cell) => (
        <td key={column.key} role="cell" className="px-4 py-3.5 max-sm:block max-sm:px-0 max-sm:py-1.5">
          {first && cell === 0 && <span className="sr-only">{t("common.loading")}</span>}
          <Skeleton className={`h-4 ${width(column, cell)}`} />
        </td>
      ))}
    </tr>
  );
}

function DataRow<T>({ id, row, table, swipe }: { id: string; row: T; table: DataTableProps<T>; swipe: RefObject<SwipeStart | null> }) {
  const { columns, onSelect, onSwipe } = table;
  const selected = id === table.selectedKey;
  const swiped = useSwipe(id, swipe, onSwipe && ((direction) => { onSwipe(row, direction); }));
  return (
    <tr
      role="row"
      aria-selected={onSelect ? selected : undefined}
      {...(onSelect && opening(() => { onSelect(row); }))}
      {...swiped}
      className={`border-t-[length:var(--karry-border-width)] border-divider transition-colors max-sm:block max-sm:rounded-xl max-sm:border-[length:var(--karry-border-width)] max-sm:bg-surface max-sm:px-4 max-sm:py-3 max-sm:shadow-[var(--karry-card-shadow)] ${onSelect ? "cursor-pointer hover:bg-surface-muted" : ""} ${selected ? "bg-primary-soft font-medium max-sm:bg-primary-soft" : ""}`}
    >
      {columns.map((column) => (
        <td
          key={column.key}
          role="cell"
          data-label={typeof column.header === "string" ? column.header : undefined}
          className={`px-4 py-3 align-middle ${column.numeric ? "text-end tabular-nums" : ""} ${phoneCell}`}
        >
          {column.cell(row)}
        </td>
      ))}
    </tr>
  );
}

type RowEvents = HTMLAttributes<HTMLTableRowElement>;

/** A row that opens: by a click anywhere outside its controls, or by Enter or Space while the row has the focus. */
function opening(open: () => void): RowEvents {
  return {
    tabIndex: 0,
    onClick: (event) => { if (!fromControl(event)) open(); },
    onKeyDown: (event) => {
      if (event.target === event.currentTarget && isOpenKey(event)) { event.preventDefault(); open(); }
    },
  };
}

const isOpenKey = (event: KeyboardEvent) => event.key === "Enter" || event.key === " ";

/** Where a finger went down, and on which row. */
interface SwipeStart {
  key: string;
  x: number;
  y: number;
}

/** Follows a finger over a row; `start` is shared by the table's rows, so a swipe that ends on another row is none. */
function useSwipe(key: string, start: RefObject<SwipeStart | null>, onSwipe: ((direction: "end" | "start") => void) | undefined): RowEvents {
  if (!onSwipe) {
    return {};
  }

  return {
    onPointerDown: (event) => { if (event.pointerType === "touch") start.current = { key, x: event.clientX, y: event.clientY }; },
    onPointerUp: (event) => {
      const from = start.current;
      start.current = null;
      const direction = from?.key === key ? swipeDirection(from, event) : null;
      if (direction) onSwipe(direction);
    },
  };
}

/** Toward the end or the start of the reading direction, or null when the finger did not move sideways enough. */
function swipeDirection(from: SwipeStart, event: PointerEvent<HTMLElement>): "end" | "start" | null {
  const dx = event.clientX - from.x;
  if (Math.abs(dx) < swipeDistance || Math.abs(dx) < 2 * Math.abs(event.clientY - from.y)) {
    return null;
  }

  const rtl = getComputedStyle(event.currentTarget).direction === "rtl";
  return (dx > 0) !== rtl ? "end" : "start";
}

/**
 * The click started on a control inside the row (a checkbox, a button, a link): it acts on its own and does not open
 * the row. Keys only open the row when the row itself has the focus, for the same reason.
 */
function fromControl(event: MouseEvent<HTMLElement>): boolean {
  const control = (event.target as Element).closest("a, button, input, label, select, textarea, [role=button]");
  return control !== null && event.currentTarget.contains(control);
}

/** On a phone: the first cell is the card's title, the others a line with the column's name before the value. */
const phoneCell =
  "max-sm:flex max-sm:items-center max-sm:justify-between max-sm:gap-4 max-sm:px-0 max-sm:py-1.5 max-sm:text-end " +
  "max-sm:before:text-start max-sm:before:text-xs max-sm:before:font-medium max-sm:before:uppercase max-sm:before:tracking-wide max-sm:before:text-text-muted max-sm:before:content-[attr(data-label)] " +
  "max-sm:first:mb-1 max-sm:first:block max-sm:first:border-b-[length:var(--karry-border-width)] max-sm:first:border-divider max-sm:first:pb-2.5 max-sm:first:text-start max-sm:first:text-base max-sm:first:font-semibold max-sm:first:before:content-none";
