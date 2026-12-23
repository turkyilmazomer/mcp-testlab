import {
  Button,
  Field,
  Input,
  MessageBar,
  MessageBarBody,
  Select,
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
import { ChevronDown12Regular, ChevronRight12Regular, History20Regular, ShieldCheckmark20Regular } from "@fluentui/react-icons";
import { useInfiniteQuery, useMutation, useQuery } from "@tanstack/react-query";
import { useState, type FormEvent, type ReactNode } from "react";
import { useSearchParams } from "react-router";
import { unwrap, useClient, type Schemas } from "../api";
import { useI18n } from "../i18n";
import type { MessageKey } from "../messages";
import { EmptyState, ErrorMessage, Facts, LoadingState, PageHeader, Panel, Section, StatusDot } from "../ui";

const useStyles = makeStyles({
  integrity: { display: "flex", alignItems: "center", gap: tokens.spacingHorizontalL, flexWrap: "wrap" },
  integrityIcon: { color: tokens.colorNeutralForeground3, flexShrink: 0 },
  integrityText: { display: "grid", gap: "2px", flex: "1 1 24rem", minWidth: 0 },
  integrityTitle: { margin: 0, fontSize: tokens.fontSizeBase300, fontWeight: tokens.fontWeightSemibold },
  integrityIntro: { margin: 0, color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200 },
  filters: { display: "flex", gap: tokens.spacingHorizontalS, alignItems: "flex-end", flexWrap: "wrap" },
  actor: { width: "14rem" },
  select: { minWidth: "10rem" },
  date: { width: "9.5rem" },
  frame: { border: `1px solid ${tokens.colorNeutralStroke2}`, borderRadius: tokens.borderRadiusLarge, overflowX: "auto", backgroundColor: tokens.colorNeutralBackground1 },
  table: { minWidth: "52rem" },
  when: { whiteSpace: "nowrap", fontVariantNumeric: "tabular-nums", color: tokens.colorNeutralForeground2 },
  nowrap: { whiteSpace: "nowrap" },
  what: { display: "grid", lineHeight: tokens.lineHeightBase200 },
  action: { fontFamily: tokens.fontFamilyMonospace, fontSize: tokens.fontSizeBase100, color: tokens.colorNeutralForeground3 },
  mono: { fontFamily: tokens.fontFamilyMonospace, fontSize: tokens.fontSizeBase200 },
  muted: { color: tokens.colorNeutralForeground3 },
  toggle: { minWidth: 0, fontVariantNumeric: "tabular-nums" },
  seq: { marginInlineStart: "4px", fontFamily: tokens.fontFamilyMonospace, fontSize: tokens.fontSizeBase200, color: tokens.colorNeutralForeground3 },
  openRow: { backgroundColor: tokens.colorNeutralBackground2 },
  details: {
    display: "grid",
    gap: tokens.spacingVerticalS,
    gridTemplateColumns: "minmax(16rem, 1fr) minmax(0, 2fr)",
    paddingBlock: tokens.spacingVerticalS,
    "@media (max-width: 900px)": { gridTemplateColumns: "minmax(0, 1fr)" },
  },
  facts: { fontSize: tokens.fontSizeBase200, alignContent: "start" },
  changesTitle: { margin: `0 0 ${tokens.spacingVerticalXS}`, fontSize: tokens.fontSizeBase200, color: tokens.colorNeutralForeground3, fontWeight: tokens.fontWeightMedium },
  changes: {
    whiteSpace: "pre-wrap",
    overflowWrap: "anywhere",
    fontFamily: tokens.fontFamilyMonospace,
    fontSize: tokens.fontSizeBase200,
    margin: 0,
    maxHeight: "24rem",
    overflowY: "auto",
  },
  footer: { display: "flex", alignItems: "center", gap: tokens.spacingHorizontalM, flexWrap: "wrap" },
  count: { color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200, fontVariantNumeric: "tabular-nums" },
  stack: { display: "grid", gap: tokens.spacingVerticalM },
});

/** The kinds of record people filter by (entity types of audit events). */
const entityTypes = ["project", "server", "server-environment", "scenario", "dataset", "execution", "secret", "role", "team", "user", "worker", "worker-pool", "network-rule", "provider", "endpoint", "token"];

const noFilters = { actor: "", project: "", entityType: "", action: "", from: "", to: "" };

/**
 * The audit log (SECURITY §9): who did what, when, in order, filtered and paged (newest first, 50 at a time). Each event
 * is described in words; its recorded changes open on request. Verifying the hash chain proves nothing was altered.
 * `?project=` (the project page's "Audit log" link) opens the log filtered to that project.
 */
export function AuditPage() {
  const client = useClient();
  const { t, formatDateTime } = useI18n();
  const styles = useStyles();
  const [params] = useSearchParams();
  const projects = useQuery({ queryKey: ["projects"], queryFn: () => unwrap(client.GET("/api/v1/projects")) });
  const [draft, setDraft] = useState(() => ({ ...noFilters, project: params.get("project") ?? "" }));
  const [filters, setFilters] = useState(draft);
  const [open, setOpen] = useState<number | null>(null);
  const events = useInfiniteQuery({
    queryKey: ["audit", filters],
    initialPageParam: undefined as number | undefined,
    queryFn: ({ pageParam }) =>
      unwrap(client.GET("/api/v1/audit-events", {
        params: {
          query: {
            limit: 50, before: pageParam, actor: filters.actor || undefined, project: filters.project || undefined, entityType: filters.entityType || undefined,
            action: filters.action || undefined, from: filters.from ? new Date(filters.from).toISOString() : undefined,
            to: filters.to ? new Date(`${filters.to}T23:59:59`).toISOString() : undefined,
          },
        },
      })),
    getNextPageParam: (last) => last.nextBefore ?? undefined,
  });
  const verify = useMutation({ mutationFn: () => unwrap(client.POST("/api/v1/audit-events/verify")) });
  const items = events.data?.pages.flatMap((p) => p.items) ?? [];
  const submit = (e: FormEvent) => {
    e.preventDefault();
    setFilters(draft);
  };
  const set = (key: keyof typeof draft) => (_: unknown, d: { value: string }) => setDraft((f) => ({ ...f, [key]: d.value }));
  const filtered = Object.values(filters).some(Boolean);

  return (
    <>
      <PageHeader title={t("audit.title")} intro={t("audit.intro")} />

      <Panel labelledBy="integrity-title">
        <div className={styles.integrity}>
          <ShieldCheckmark20Regular className={styles.integrityIcon} aria-hidden="true" />
          <div className={styles.integrityText}>
            <h2 id="integrity-title" className={styles.integrityTitle}>
              {t("audit.integrity")}
            </h2>
            <p className={styles.integrityIntro}>{t("audit.integrityIntro")}</p>
          </div>
          <Button size="small" onClick={() => verify.mutate()} disabled={verify.isPending}>
            {t("audit.verify")}
          </Button>
        </div>
        {verify.isError && <ErrorMessage error={verify.error} />}
        {verify.data && (
          <MessageBar intent={verify.data.valid ? "success" : "error"}>
            <MessageBarBody>
              {verify.data.valid
                ? t("audit.valid", { count: verify.data.eventsChecked, head: verify.data.headHash?.slice(0, 16) ?? "—" })
                : t("audit.invalid", { sequence: verify.data.brokenAtSequence ?? "?", problem: verify.data.problem ?? "" })}
            </MessageBarBody>
          </MessageBar>
        )}
      </Panel>

      <Section title={t("audit.records")} id="records">
        <form className={styles.filters} onSubmit={submit} aria-label={t("audit.filter")}>
          <Field label={t("audit.actor")} size="small">
            <Input className={styles.actor} size="small" value={draft.actor} onChange={set("actor")} placeholder={t("audit.actorHint")} title={t("audit.actorHint")} />
          </Field>
          <Field label={t("audit.project")} size="small">
            <Select className={styles.select} size="small" value={draft.project} onChange={set("project")}>
              <option value="">{t("audit.all")}</option>
              {projects.data?.map((p) => (
                <option key={p.key} value={p.key}>
                  {p.name}
                </option>
              ))}
              {draft.project && projects.data && !projects.data.some((p) => p.key === draft.project) && <option value={draft.project}>{draft.project}</option>}
            </Select>
          </Field>
          <Field label={t("audit.kind")} size="small">
            <Select className={styles.select} size="small" value={draft.entityType} onChange={set("entityType")}>
              <option value="">{t("audit.all")}</option>
              {entityTypes.map((e) => (
                <option key={e} value={e}>
                  {t(`audit.entity.${e}` as MessageKey)}
                </option>
              ))}
            </Select>
          </Field>
          <Field label={t("audit.fromDate")} size="small">
            <Input className={styles.date} size="small" type="date" value={draft.from} onChange={set("from")} />
          </Field>
          <Field label={t("audit.toDate")} size="small">
            <Input className={styles.date} size="small" type="date" value={draft.to} onChange={set("to")} />
          </Field>
          <Button type="submit" size="small" appearance="primary">
            {t("audit.apply")}
          </Button>
          <Button
            size="small"
            appearance="subtle"
            disabled={!filtered && !Object.values(draft).some(Boolean)}
            onClick={() => {
              setDraft(noFilters);
              setFilters(noFilters);
            }}
          >
            {t("audit.clear")}
          </Button>
        </form>

        {events.isError && <ErrorMessage error={events.error} />}
        {events.isPending && <LoadingState rows={8} />}
        {events.isSuccess && items.length === 0 && (
          <EmptyState icon={<History20Regular />} title={t("audit.none")}>
            {filtered ? t("audit.noneFiltered") : t("audit.noneText")}
          </EmptyState>
        )}
        {items.length > 0 && (
          <div className={styles.stack}>
            <div className={mergeClasses("sentinel-table-frame", styles.frame)}>
              <Table aria-label={t("audit.title")} size="extra-small" className={styles.table}>
                <TableHeader>
                  <TableRow>
                    <TableHeaderCell style={{ width: "11rem" }}>{t("audit.when")}</TableHeaderCell>
                    <TableHeaderCell style={{ width: "14rem" }}>{t("audit.actor")}</TableHeaderCell>
                    <TableHeaderCell>{t("audit.what")}</TableHeaderCell>
                    <TableHeaderCell style={{ width: "9rem" }}>{t("audit.project")}</TableHeaderCell>
                    <TableHeaderCell style={{ width: "7rem" }}>{t("audit.outcome")}</TableHeaderCell>
                    <TableHeaderCell style={{ width: "8rem" }}>{t("audit.details")}</TableHeaderCell>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {items.map((e) => (
                    <Row key={e.sequence} event={e} open={open === e.sequence} onToggle={() => setOpen(open === e.sequence ? null : e.sequence)} when={formatDateTime(e.occurredUtc)} />
                  ))}
                </TableBody>
              </Table>
            </div>
            <div className={styles.footer}>
              <span className={styles.count} aria-live="polite">
                {t("audit.loaded", { count: items.length })}
              </span>
              {events.hasNextPage && (
                <Button size="small" onClick={() => void events.fetchNextPage()} disabled={events.isFetchingNextPage}>
                  {t("audit.older")}
                </Button>
              )}
            </div>
          </div>
        )}
      </Section>
    </>
  );
}

function Row({ event: e, open, onToggle, when }: { event: Schemas["AuditEventDto"]; open: boolean; onToggle: () => void; when: string }) {
  const { t } = useI18n();
  const styles = useStyles();
  const detailsId = `audit-details-${e.sequence}`;
  const mono = (text: string) => <span className={styles.mono}>{text}</span>;
  const facts: [ReactNode, ReactNode][] = [
    [t("audit.record"), mono(`#${e.sequence}`)],
    [t("audit.action"), mono(e.action)],
    [t("audit.target"), mono(`${e.entityType}${e.entityId ? ` ${e.entityId}` : ""}`)],
    [t("audit.actorId"), mono(`${e.actorType} ${e.actorId}`)],
  ];
  if (e.onBehalfOfUserId) facts.push([t("audit.onBehalfOf"), mono(e.onBehalfOfUserId)]);
  if (e.sourceAddress) facts.push([t("audit.address"), mono(e.sourceAddress)]);
  if (e.correlationId) facts.push([t("audit.correlation"), mono(e.correlationId)]);
  facts.push([t("audit.hash"), mono(e.hash)]);
  return (
    <>
      <TableRow className={open ? styles.openRow : undefined}>
        <TableCell className={styles.when}>{when}</TableCell>
        <TableCell className={styles.nowrap}>{e.actorDisplay}</TableCell>
        <TableCell>
          <span className={styles.what}>
            <span>{describe(e.action, t)}</span>
            <span className={styles.action}>{e.action}</span>
          </span>
        </TableCell>
        <TableCell>{e.projectKey ? <span className={styles.mono}>{e.projectKey}</span> : <span className={styles.muted}>—</span>}</TableCell>
        <TableCell className={styles.nowrap}>
          <StatusDot tone={e.outcome === "success" ? "good" : "bad"}>{e.outcome === "success" ? t("audit.ok") : t("audit.refused")}</StatusDot>
        </TableCell>
        <TableCell>
          <Button
            size="small"
            appearance="subtle"
            className={styles.toggle}
            icon={open ? <ChevronDown12Regular /> : <ChevronRight12Regular />}
            aria-expanded={open}
            aria-controls={open ? detailsId : undefined}
            onClick={onToggle}
          >
            {open ? t("audit.hide") : t("audit.show")} <span className={styles.seq}>#{e.sequence}</span>
          </Button>
        </TableCell>
      </TableRow>
      {open && (
        <TableRow className={styles.openRow}>
          <TableCell colSpan={6} id={detailsId}>
            <div className={styles.details}>
              <Facts className={styles.facts} items={facts} />
              <div>
                <p className={styles.changesTitle}>{t("audit.changes")}</p>
                {e.changes ? <pre className={styles.changes}>{JSON.stringify(e.changes, null, 2)}</pre> : <span className={styles.muted}>{t("audit.noChanges")}</span>}
              </div>
            </div>
          </TableCell>
        </TableRow>
      )}
    </>
  );
}

/** "scenario.created" → "Scenario created": the kind of record and what happened to it, in words; unknown parts stay raw. */
export function describe(action: string, t: (key: MessageKey, values?: Record<string, string | number>) => string): string {
  const at = action.indexOf(".");
  const entity = at < 0 ? action : action.slice(0, at);
  const verb = at < 0 ? "" : action.slice(at + 1);
  const known = (key: string) => {
    const text = t(key as MessageKey);
    return text === key ? null : text;
  };
  const noun = known(`audit.entity.${entity}`) ?? entity;
  const done = known(`audit.verb.${verb}`) ?? verb;
  return `${noun}: ${done}`;
}
