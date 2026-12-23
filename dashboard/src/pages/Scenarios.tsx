import { makeStyles, tokens } from "@fluentui/react-components";
import { useQuery } from "@tanstack/react-query";
import { Link, useParams } from "react-router";
import { hasProject, unwrap, useClient, useMe, type Schemas } from "../api";
import { useI18n } from "../i18n";
import type { MessageKey } from "../messages";
import { Chip, DataTable, EmptyState, ErrorMessage, LoadingState, PageHeader, Section, useFormat, type Column, type Tone } from "../ui";

type Summary = Schemas["ScenarioSummaryDto"];

const useStyles = makeStyles({
  sub: { color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200 },
  title: { display: "inline-flex", alignItems: "center", gap: tokens.spacingHorizontalS, flexWrap: "wrap" },
  cell: { display: "grid", gap: "2px" },
  under: { color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200, overflowWrap: "anywhere" },
});

const knownLabels = new Set(["ai-generated-draft", "draft", "in-review", "approved", "approved-newer-draft", "rejected", "deprecated", "superseded"]);

const labelTone: Record<string, Tone> = {
  approved: "good",
  "approved-newer-draft": "good",
  "ai-generated-draft": "warn",
  "in-review": "info",
  rejected: "bad",
  deprecated: "bad",
  draft: "neutral",
  superseded: "neutral",
};

/** The status label of DOMAIN-MODEL §5 as a chip; AI-generated drafts stand out in every view (invariant 5). */
export function StatusBadge({ label }: { label: string }) {
  const { t } = useI18n();
  return <Chip tone={labelTone[label] ?? "info"}>{knownLabels.has(label) ? t(`label.${label}` as MessageKey) : label}</Chip>;
}

function useScenarios(projectKey: string) {
  const client = useClient();
  return useQuery({
    queryKey: ["scenarios", projectKey],
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/scenarios", { params: { path: { projectKey } } })),
  });
}

const scenarioHref = (projectKey: string, key: string) => `/projects/${encodeURIComponent(projectKey)}/scenarios/${encodeURIComponent(key)}`;

/**
 * Five columns that answer what a person looks for: which test, what kind, where it stands, which version, who changed
 * it last. The key, the server, the approved version and the author sit under the value they belong to; tags are
 * found by the search and their filter (nine columns were "too crowded").
 */
function useColumns(projectKey: string): Column<Summary>[] {
  const { t, formatDateTime } = useI18n();
  const f = useFormat();
  const styles = useStyles();
  const kind = (s: Summary) => t(s.category === "agentic" ? "tests.kind.assistant" : s.category === "protocol" ? "tests.kind.protocol" : "tests.kind.tool");
  const typeWord = (s: Summary) => {
    const key = `scenario.type.${s.type}`;
    const text = t(key as MessageKey);
    return text === key ? s.type : text;
  };
  return [
    {
      key: "title",
      header: t("scenarios.titleColumn"),
      sort: (s) => s.title,
      wrap: true,
      cell: (s) => (
        <span className={styles.cell}>
          <span className={styles.title}>
            <Link to={scenarioHref(projectKey, s.key)}>{s.title}</Link>
            {s.changesRequested && <Chip tone="warn">{t("work.changes")}</Chip>}
          </span>
          <span className={styles.under}>
            {s.server} · {s.key}
          </span>
        </span>
      ),
    },
    {
      key: "kind",
      header: t("scenarios.kind"),
      sort: (s) => `${s.category}/${s.type}`,
      cell: (s) => (
        <span className={styles.cell}>
          <span>{kind(s)}</span>
          <span className={styles.under}>{typeWord(s)}</span>
        </span>
      ),
    },
    { key: "status", header: t("scenarios.status"), sort: (s) => s.label, cell: (s) => <StatusBadge label={s.label} /> },
    {
      key: "version",
      header: t("scenarios.version"),
      sort: (s) => s.currentVersion,
      cell: (s) => (
        <span className={styles.cell}>
          <span>{t("scenario.versionNumber", { number: s.currentVersion })}</span>
          {s.approvedVersion != null && s.approvedVersion !== s.currentVersion && (
            <span className={styles.under}>{t("scenarios.approvedIs", { version: t("scenario.versionNumber", { number: s.approvedVersion }) })}</span>
          )}
        </span>
      ),
    },
    {
      key: "updated",
      header: t("scenarios.updated"),
      sort: (s) => s.currentCreatedUtc,
      cell: (s) => (
        <span className={styles.cell}>
          <span title={s.currentCreatedUtc ? formatDateTime(s.currentCreatedUtc) : undefined}>{s.currentCreatedUtc ? f.relative(s.currentCreatedUtc) : "—"}</span>
          {s.author?.displayName && <span className={styles.under}>{s.author.displayName}</span>}
        </span>
      ),
    },
  ];
}

function WorkSection({ title, hint, rows, projectKey, first }: { title: string; hint?: string; rows: Summary[]; projectKey: string; first?: boolean }) {
  const { t } = useI18n();
  const columns = useColumns(projectKey);
  return (
    <Section first={first} title={title} description={hint} actions={<Chip tone={rows.length ? "info" : "neutral"}>{t("work.count", { count: rows.length })}</Chip>}>
      <DataTable rows={rows} columns={columns} rowKey={(s) => s.key} label={title} pageSize={10} empty={<EmptyState compact title={t("work.empty")} />} />
    </Section>
  );
}

/** The tests waiting for this person, by what they wait for; undefined until they are loaded. */
function useMyWork(projectKey: string) {
  const me = useMe().data;
  const scenarios = useScenarios(projectKey);
  if (!scenarios.data) return undefined;
  const mine = (s: Summary) => s.author?.id === me?.userId || s.lastEditedBy?.id === me?.userId;
  const newestFirst = (a: Summary, b: Summary) => (b.currentCreatedUtc ?? "").localeCompare(a.currentCreatedUtc ?? "");
  const all = scenarios.data.filter((s) => s.status === "active");
  const pick = (match: (s: Summary) => boolean) => all.filter(match).sort(newestFirst);
  const review = hasProject(me, projectKey, "scenarios.approve") ? pick((s) => s.currentState === "in-review" && !mine(s)) : [];
  const changes = pick((s) => !!s.changesRequested && mine(s));
  const generated = pick((s) => s.label === "ai-generated-draft" && mine(s) && !s.changesRequested);
  const drafts = pick((s) => s.currentState === "draft" && mine(s) && !s.changesRequested && s.label !== "ai-generated-draft");
  return { review, changes, generated, drafts, total: review.length + changes.length + generated.length + drafts.length };
}

/**
 * My Work (USER-WORKFLOWS §3.1): what waits for me. The review queue leaves out versions I wrote or last edited — the
 * platform would refuse my decision on them anyway (four-eyes).
 */
export function MyWorkPage() {
  const { projectKey = "" } = useParams();
  const { t } = useI18n();
  const scenarios = useScenarios(projectKey);
  const work = useMyWork(projectKey);
  const header = <PageHeader title={t("work.title")} intro={t("work.pageIntro")} />;
  if (scenarios.isPending)
    return (
      <>
        {header}
        <LoadingState rows={6} />
      </>
    );
  if (scenarios.isError)
    return (
      <>
        {header}
        <ErrorMessage error={scenarios.error} />
      </>
    );

  const w = work!;
  // Only what is waiting: four empty boxes under each other said nothing.
  const parts = ([
    ["work.review", "work.reviewHint", w.review],
    ["work.changes", "work.changesHint", w.changes],
    ["work.generated", "work.generatedHint", w.generated],
    ["work.drafts", "work.draftsHint", w.drafts],
  ] as [MessageKey, MessageKey, Summary[]][]).filter(([, , rows]) => rows.length > 0);
  return (
    <>
      {header}
      {parts.length === 0 && <EmptyState title={t("work.nothing")}>{t("work.nothingText")}</EmptyState>}
      {parts.map(([title, hint, rows], n) => (
        <WorkSection key={title} first={n === 0} title={t(title)} hint={t(hint)} rows={rows} projectKey={projectKey} />
      ))}
    </>
  );
}
