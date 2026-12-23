import {
  Button,
  SearchBox,
  Table,
  TableBody,
  TableCell,
  TableHeader,
  TableHeaderCell,
  TableRow,
  makeStyles,
  mergeClasses,
  tokens,
} from "@fluentui/react-components";
import { ChevronLeft16Regular, ChevronRight16Regular } from "@fluentui/react-icons";
import { Fragment, useMemo, useState, type ReactNode } from "react";
import { useI18n } from "../i18n";

export type Column<T> = {
  key: string;
  header: ReactNode;
  cell(row: T): ReactNode;
  /** The value to sort by; a column without it is not sortable. */
  sort?(row: T): string | number | null | undefined;
  /** CSS width, e.g. "8rem" or "30%". */
  width?: string;
  align?: "start" | "end";
  /** Hidden below 720 px wide. */
  minor?: boolean;
  /** Let the cell's text wrap (descriptions, reasons); other cells stay on one line. */
  wrap?: boolean;
};

type Sort = { key: string; dir: "ascending" | "descending" };

const useStyles = makeStyles({
  wrap: { display: "grid", gap: tokens.spacingVerticalS, minWidth: 0 },
  bar: { display: "flex", alignItems: "center", gap: tokens.spacingHorizontalS, flexWrap: "wrap" },
  search: { minWidth: "16rem", flex: "0 1 22rem" },
  grow: { flexGrow: 1 },
  count: { color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200, fontVariantNumeric: "tabular-nums" },
  frame: {
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusLarge,
    overflowX: "auto",
    backgroundColor: tokens.colorNeutralBackground1,
  },
  group: { backgroundColor: tokens.colorNeutralBackground2 },
  groupCell: { fontWeight: tokens.fontWeightSemibold, color: tokens.colorNeutralForeground1 },
  end: { textAlign: "end", justifyContent: "flex-end" },
  nowrap: { whiteSpace: "nowrap" },
  minor: { "@media (max-width: 720px)": { display: "none" } },
  pager: { display: "flex", alignItems: "center", justifyContent: "flex-end", gap: tokens.spacingHorizontalS },
  none: { padding: `${tokens.spacingVerticalL} ${tokens.spacingHorizontalL}`, color: tokens.colorNeutralForeground3, margin: 0 },
});

/**
 * The product's list: compact rows in a framed table, sortable columns, an optional search and filters above it, and
 * pages of `pageSize` rows. Filtering and sorting happen on the rows already loaded; lists the Api pages are loaded with
 * their own "Load more" below.
 */
export function DataTable<T>({
  rows,
  columns,
  rowKey,
  label,
  search,
  searchLabel,
  filters,
  actions,
  pageSize = 25,
  initialSort,
  empty,
  footer,
  className,
  groupBy,
}: {
  rows: T[];
  columns: Column<T>[];
  rowKey(row: T): string;
  label: string;
  /** Text a row is found by; shows the search box. */
  search?(row: T): string;
  searchLabel?: string;
  filters?: ReactNode;
  actions?: ReactNode;
  pageSize?: number;
  initialSort?: Sort;
  /** Shown instead of the table when there are no rows at all. */
  empty?: ReactNode;
  footer?: ReactNode;
  className?: string;
  /** Rows under a heading per group, in this order; one group alone gets no heading. Sorting stays inside a group. */
  groupBy?: { of(row: T): string; order: readonly string[]; label(group: string, count: number): ReactNode };
}) {
  const styles = useStyles();
  const { t } = useI18n();
  const [query, setQuery] = useState("");
  const [sort, setSort] = useState<Sort | undefined>(initialSort);
  const [page, setPage] = useState(0);

  const filtered = useMemo(() => {
    const q = query.trim().toLocaleLowerCase();
    return q && search ? rows.filter((r) => search(r).toLocaleLowerCase().includes(q)) : rows;
  }, [rows, query, search]);

  const sorted = useMemo(() => {
    const column = sort && columns.find((c) => c.key === sort.key);
    if (!column?.sort) return filtered;
    const by = column.sort;
    const factor = sort!.dir === "ascending" ? 1 : -1;
    return [...filtered].sort((a, b) => {
      const x = by(a);
      const y = by(b);
      if (x == null && y == null) return 0;
      if (x == null) return 1;
      if (y == null) return -1;
      return (typeof x === "number" && typeof y === "number" ? x - y : String(x).localeCompare(String(y), undefined, { numeric: true })) * factor;
    });
  }, [filtered, sort, columns]);

  const groups = groupBy ? [...new Set(sorted.map(groupBy.of))].sort((a, b) => groupBy.order.indexOf(a) - groupBy.order.indexOf(b)) : [];
  const ordered = groupBy && groups.length > 1 ? groups.flatMap((g) => sorted.filter((r) => groupBy.of(r) === g)) : sorted;

  const pages = Math.max(1, Math.ceil(sorted.length / pageSize));
  const current = Math.min(page, pages - 1);
  const visible = ordered.slice(current * pageSize, (current + 1) * pageSize);

  const toggle = (key: string) => {
    setPage(0);
    setSort((s) => (s?.key === key ? { key, dir: s.dir === "ascending" ? "descending" : "ascending" } : { key, dir: "ascending" }));
  };

  if (rows.length === 0 && empty) return <>{empty}</>;

  return (
    <div className={mergeClasses(styles.wrap, className)}>
      {(search || filters || actions) && (
        <div className={styles.bar}>
          {search && (
            <SearchBox
              className={styles.search}
              size="small"
              value={query}
              onChange={(_, d) => {
                setQuery(d.value);
                setPage(0);
              }}
              placeholder={searchLabel ?? t("common.search")}
              aria-label={searchLabel ?? t("common.search")}
            />
          )}
          {filters}
          <span className={styles.grow} />
          <span className={styles.count} aria-live="polite">
            {filtered.length === rows.length ? (rows.length === 1 ? t("table.countOne") : t("table.count", { count: rows.length })) : t("table.countFiltered", { count: filtered.length, total: rows.length })}
          </span>
          {actions}
        </div>
      )}
      <div className={mergeClasses("sentinel-table-frame", styles.frame)}>
        <Table aria-label={label} size="small">
          <TableHeader>
            <TableRow>
              {columns.map((c) => (
                <TableHeaderCell
                  key={c.key}
                  className={mergeClasses(c.align === "end" && "sentinel-end", c.align === "end" && styles.end, c.minor && styles.minor)}
                  style={c.width ? { width: c.width } : undefined}
                  {...(c.sort ? { sortable: true, sortDirection: sort?.key === c.key ? sort.dir : undefined, onClick: () => toggle(c.key) } : {})}
                >
                  {c.header}
                </TableHeaderCell>
              ))}
            </TableRow>
          </TableHeader>
          <TableBody>
            {visible.map((row, n) => (
              <Fragment key={rowKey(row)}>
              {groupBy && groups.length > 1 && (n === 0 || groupBy.of(visible[n - 1]!) !== groupBy.of(row)) && (
                <TableRow className={styles.group}>
                  <TableCell colSpan={columns.length} className={styles.groupCell}>
                    {groupBy.label(groupBy.of(row), sorted.filter((r) => groupBy.of(r) === groupBy.of(row)).length)}
                  </TableCell>
                </TableRow>
              )}
              <TableRow>
                {columns.map((c) => (
                  <TableCell key={c.key} className={mergeClasses(c.align === "end" && styles.end, c.minor && styles.minor, !c.wrap && styles.nowrap)}>
                    {c.cell(row)}
                  </TableCell>
                ))}
              </TableRow>
              </Fragment>
            ))}
          </TableBody>
        </Table>
        {visible.length === 0 && <p className={styles.none}>{t("table.noMatch")}</p>}
      </div>
      {(pages > 1 || footer) && (
        <div className={styles.pager}>
          {footer}
          <span className={styles.grow} />
          {pages > 1 && (
            <>
              <span className={styles.count}>
                {t("table.range", { from: current * pageSize + 1, to: Math.min((current + 1) * pageSize, sorted.length), total: sorted.length })}
              </span>
              <Button
                size="small"
                appearance="subtle"
                icon={<ChevronLeft16Regular />}
                aria-label={t("table.previous")}
                disabled={current === 0}
                onClick={() => setPage(current - 1)}
              />
              <Button
                size="small"
                appearance="subtle"
                icon={<ChevronRight16Regular />}
                aria-label={t("table.next")}
                disabled={current >= pages - 1}
                onClick={() => setPage(current + 1)}
              />
            </>
          )}
        </div>
      )}
    </div>
  );
}
