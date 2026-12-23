import {
  Button,
  Checkbox,
  Field,
  Input,
  MessageBar,
  MessageBarBody,
  SearchBox,
  Select,
  makeStyles,
  mergeClasses,
  tokens,
} from "@fluentui/react-components";
import {
  Add16Regular,
  ArrowSync16Regular,
  Delete16Regular,
  Edit16Regular,
  LinkDismiss16Regular,
  Play16Regular,
  PlugConnected16Regular,
  Rename16Regular,
  Server20Regular,
  Wrench20Regular,
} from "@fluentui/react-icons";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useRef, useState, type FormEvent, type ReactNode } from "react";
import { Link, useParams, useSearchParams } from "react-router";
import { ApiError, hasGlobal, hasProject, unwrap, useClient, useMe, type Client, type Schemas } from "../api";
import { allowMcpHost, allowMcpUrl } from "../admin/allowHost";
import { useI18n } from "../i18n";
import { keyFromTitle } from "./gatePolicy";
import { HEALTH_REFRESH_MS, isDown } from "./ServerHealth";
import { TryTool, mayTryTools } from "./TryTool";
import type { MessageKey } from "../messages";
import {
  Chip,
  Code,
  ConfirmDialog,
  EmptyState,
  ErrorMessage,
  Facts,
  LoadingState,
  PageHeader,
  Panel,
  Section,
  StatusDot,
  classifications,
  useClassification,
  useFormat,
  useNotify,
  type Tone,
} from "../ui";
import { WorkerWait } from "../WorkerWait";

/** Below this width the tool rows stack and every control shows its own label; above it the column headers name them. */
const WIDE = "@media (min-width: 1000px)";
const visuallyHidden = {
  position: "absolute",
  width: "1px",
  height: "1px",
  padding: 0,
  margin: "-1px",
  overflow: "hidden",
  clip: "rect(0, 0, 0, 0)",
  whiteSpace: "nowrap",
  border: 0,
} as const;

const useStyles = makeStyles({
  toggle: { fontSize: "inherit", fontWeight: "inherit", padding: 0, minWidth: 0 },
  connFailed: { display: "grid", gap: "2px", maxWidth: "70ch" },
  connDetail: { color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200, overflowWrap: "anywhere" },
  stack: { display: "grid", gap: tokens.spacingVerticalL },
  fields: {
    display: "grid",
    gap: `${tokens.spacingVerticalS} ${tokens.spacingHorizontalL}`,
    gridTemplateColumns: "repeat(auto-fill, minmax(min(16rem, 100%), 1fr))",
    alignItems: "start",
  },
  wideField: { gridColumn: "1 / -1" },
  form: { display: "grid", gap: tokens.spacingVerticalM },
  buttons: { display: "flex", gap: tokens.spacingHorizontalS, alignItems: "center", flexWrap: "wrap" },
  muted: { color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200 },
  note: { margin: 0, color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200 },

  // One server: a card with a header bar and its environments below, separated by hairlines.
  card: { padding: 0, gap: 0, overflow: "hidden" },
  cardHead: {
    display: "flex",
    alignItems: "center",
    gap: tokens.spacingHorizontalM,
    flexWrap: "wrap",
    padding: `${tokens.spacingVerticalS} ${tokens.spacingHorizontalL}`,
    borderBottom: `1px solid ${tokens.colorNeutralStroke2}`,
    backgroundColor: tokens.colorNeutralBackground2,
  },
  cardTitle: {
    margin: 0,
    fontSize: tokens.fontSizeBase400,
    lineHeight: tokens.lineHeightBase400,
    fontWeight: tokens.fontWeightSemibold,
    display: "flex",
    alignItems: "center",
    gap: tokens.spacingHorizontalS,
    flexWrap: "wrap",
    minWidth: 0,
    scrollMarginTop: "64px",
  },
  cardIcon: { color: tokens.colorNeutralForeground3, flexShrink: 0 },
  cardMeta: { display: "flex", alignItems: "center", gap: tokens.spacingHorizontalM, flexWrap: "wrap", flexGrow: 1, fontSize: tokens.fontSizeBase200, color: tokens.colorNeutralForeground3 },
  actions: { display: "flex", gap: tokens.spacingHorizontalXS, alignItems: "center", flexWrap: "wrap" },
  // Fields with and without a hint line side by side: aligned at their labels; the buttons line up with the boxes.
  rename: { flexBasis: "100%", display: "flex", gap: tokens.spacingHorizontalS, alignItems: "start", flexWrap: "wrap", paddingBlock: tokens.spacingVerticalXS, "& > button": { marginBlockStart: "22px" } },
  renameField: { minWidth: "16rem", flex: "0 1 28rem" },

  // One environment of a server.
  env: {
    display: "grid",
    gap: tokens.spacingVerticalM,
    padding: `${tokens.spacingVerticalM} ${tokens.spacingHorizontalL}`,
    borderTop: `1px solid ${tokens.colorNeutralStroke2}`,
    ":first-of-type": { borderTop: "none" },
    minWidth: 0,
  },
  envHead: { display: "flex", alignItems: "baseline", gap: tokens.spacingHorizontalS, flexWrap: "wrap" },
  envTitle: { margin: 0, fontSize: tokens.fontSizeBase300, fontWeight: tokens.fontWeightSemibold },
  grow: { flexGrow: 1 },
  envBody: {
    display: "grid",
    gap: `${tokens.spacingVerticalM} ${tokens.spacingHorizontalXXL}`,
    gridTemplateColumns: "minmax(0, 1fr) minmax(0, 1fr)",
    alignItems: "start",
    "@media (max-width: 900px)": { gridTemplateColumns: "minmax(0, 1fr)" },
  },
  column: { display: "grid", gap: tokens.spacingVerticalS, alignContent: "start", minWidth: 0 },
  subTitle: {
    margin: 0,
    fontSize: tokens.fontSizeBase200,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground3,
    textTransform: "uppercase",
    letterSpacing: "0.04em",
  },
  editor: {
    display: "grid",
    gap: tokens.spacingVerticalM,
    padding: tokens.spacingHorizontalL,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusLarge,
    backgroundColor: tokens.colorNeutralBackground2,
  },
  group: { display: "grid", gap: tokens.spacingVerticalS },
  groupDivider: { borderTop: `1px solid ${tokens.colorNeutralStroke2}`, paddingBlockStart: tokens.spacingVerticalM },
  groupTitle: { margin: 0, fontSize: tokens.fontSizeBase300, fontWeight: tokens.fontWeightSemibold },

  // Secret bindings.
  bindings: { listStyleType: "none", margin: 0, padding: 0, display: "grid" },
  binding: {
    display: "flex",
    alignItems: "center",
    gap: tokens.spacingHorizontalS,
    paddingBlock: "4px",
    borderTop: `1px solid ${tokens.colorNeutralStroke2}`,
    ":first-child": { borderTop: "none" },
    minWidth: 0,
  },
  bindRow: { display: "flex", gap: tokens.spacingHorizontalS, alignItems: "end", flexWrap: "wrap" },
  bindField: { minWidth: "12rem", flex: "0 1 18rem" },

  // Tools: a header with counts and discovery, then one compact row per tool.
  toolsHead: { display: "flex", alignItems: "center", gap: tokens.spacingHorizontalM, flexWrap: "wrap" },
  discovery: { display: "flex", alignItems: "center", gap: tokens.spacingHorizontalS, flexWrap: "wrap", fontSize: tokens.fontSizeBase200, margin: 0, maxWidth: "none" },
  toolBar: { display: "flex", alignItems: "center", gap: tokens.spacingHorizontalS, flexWrap: "wrap" },
  search: { minWidth: "14rem", flex: "0 1 20rem" },
  guide: {
    minWidth: 0,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusMedium,
    padding: `${tokens.spacingVerticalXS} ${tokens.spacingHorizontalM}`,
    fontSize: tokens.fontSizeBase200,
    backgroundColor: tokens.colorNeutralBackground2,
  },
  table: {
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusLarge,
    backgroundColor: tokens.colorNeutralBackground1,
    overflow: "hidden",
  },
  tableHead: {
    display: "none",
    [WIDE]: {
      display: "grid",
      gridTemplateColumns: "minmax(0, 1fr) 13rem 8.5rem 10rem",
      gap: tokens.spacingHorizontalM,
      padding: `6px ${tokens.spacingHorizontalM}`,
      backgroundColor: tokens.colorNeutralBackground3,
      borderBottom: `1px solid ${tokens.colorNeutralStroke2}`,
      color: tokens.colorNeutralForeground3,
      fontSize: tokens.fontSizeBase200,
      fontWeight: tokens.fontWeightMedium,
    },
  },
  tool: {
    display: "grid",
    gap: tokens.spacingVerticalS,
    // Each tool stands apart from the next (the rows ran into each other): a thick rule, room
    // above and below, and every other tool on a tinted background.
    padding: `${tokens.spacingVerticalL} ${tokens.spacingHorizontalM}`,
    borderTop: `3px solid ${tokens.colorNeutralStroke1}`,
    ":first-of-type": { borderTop: "none" },
    ":nth-of-type(even)": { backgroundColor: tokens.colorNeutralBackground2 },
    alignItems: "start",
    minWidth: 0,
    [WIDE]: { gridTemplateColumns: "minmax(0, 1fr) 13rem 8.5rem 10rem", gap: tokens.spacingHorizontalM },
  },
  toolMain: { display: "grid", gap: tokens.spacingVerticalXS, minWidth: 0 },
  toolName: {
    margin: 0,
    fontSize: tokens.fontSizeBase300,
    fontWeight: tokens.fontWeightSemibold,
    display: "flex",
    alignItems: "center",
    gap: tokens.spacingHorizontalS,
    flexWrap: "wrap",
  },
  disagree: {
    margin: 0, padding: `${tokens.spacingVerticalXS} ${tokens.spacingHorizontalS}`, borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorPaletteYellowBackground1, border: `1px solid ${tokens.colorPaletteYellowBorder1}`, fontSize: tokens.fontSizeBase200,
    display: "flex", alignItems: "center", gap: tokens.spacingHorizontalS, flexWrap: "wrap",
  },
  guideCards: { display: "grid", gap: tokens.spacingHorizontalM, gridTemplateColumns: "repeat(auto-fit, minmax(16rem, 1fr))", marginBlock: tokens.spacingVerticalS },
  guideCard: {
    border: `1px solid ${tokens.colorNeutralStroke2}`, borderRadius: tokens.borderRadiusMedium, backgroundColor: tokens.colorNeutralBackground1,
    padding: `${tokens.spacingVerticalS} ${tokens.spacingHorizontalM}`, display: "grid", gap: tokens.spacingVerticalXS, alignContent: "start",
  },
  guideTitle: { margin: 0, fontSize: tokens.fontSizeBase300, fontWeight: tokens.fontWeightSemibold },
  guideLead: { margin: 0, color: tokens.colorNeutralForeground2 },
  guideList: { margin: 0, display: "grid", gap: tokens.spacingVerticalXS, "& dt": { fontWeight: tokens.fontWeightSemibold }, "& dd": { margin: 0, color: tokens.colorNeutralForeground2 } },
  guideTip: { margin: 0, fontWeight: tokens.fontWeightSemibold },
  aiReview: { display: "grid", gap: tokens.spacingVerticalXS },
  offerings: { display: "grid", gap: tokens.spacingVerticalM, marginBlockStart: tokens.spacingVerticalS, minWidth: 0, "& > section": { minWidth: 0 } },
  instructions: {
    margin: 0, padding: `${tokens.spacingVerticalS} ${tokens.spacingHorizontalM}`, whiteSpace: "pre-wrap", overflowWrap: "anywhere",
    borderLeftWidth: "3px", borderLeftStyle: "solid", borderLeftColor: tokens.colorBrandStroke1, backgroundColor: tokens.colorNeutralBackground1,
  },
  chips: { margin: 0, display: "flex", gap: tokens.spacingHorizontalXS, flexWrap: "wrap" },
  toolCode: {
    fontFamily: tokens.fontFamilyMonospace, fontSize: tokens.fontSizeBase400, fontWeight: tokens.fontWeightBold, overflowWrap: "anywhere",
    color: tokens.colorBrandForeground1, backgroundColor: tokens.colorBrandBackground2, borderRadius: tokens.borderRadiusMedium,
    padding: `2px ${tokens.spacingHorizontalS}`,
  },
  toolText: { margin: 0, color: tokens.colorNeutralForeground2, fontSize: tokens.fontSizeBase200, maxWidth: "90ch", overflowWrap: "anywhere" },
  params: { margin: 0, cursor: "pointer", color: tokens.colorNeutralForeground2, fontSize: tokens.fontSizeBase200, overflowWrap: "anywhere" },
  // The parameters in a box of their own, with a tinted head, so they read as part of the tool above them.
  fullRow: { gridColumn: "1 / -1" },
  paramTable: {
    borderCollapse: "separate", borderSpacing: 0, width: "100%", fontSize: tokens.fontSizeBase200, marginBlockStart: tokens.spacingVerticalS,
    border: `1px solid ${tokens.colorNeutralStroke1}`, borderRadius: tokens.borderRadiusMedium, overflow: "hidden",
    backgroundColor: tokens.colorNeutralBackground1,
    "& th": {
      textAlign: "start", fontWeight: tokens.fontWeightSemibold, color: tokens.colorNeutralForeground1, backgroundColor: tokens.colorNeutralBackground3,
      padding: `${tokens.spacingVerticalXS} ${tokens.spacingHorizontalS}`, borderBottom: `1px solid ${tokens.colorNeutralStroke1}`,
    },
    "& td": { padding: `${tokens.spacingVerticalXS} ${tokens.spacingHorizontalS}`, verticalAlign: "top", borderBottom: `1px solid ${tokens.colorNeutralStroke3}` },
    "& tr:last-child td": { borderBottom: "none" },
    "& td:first-child": { fontWeight: tokens.fontWeightSemibold },
    // Name, type and "required" stay on one line ("string" was broken into "strin g"); only the description wraps.
    "& td:nth-child(-n+3), & th": { whiteSpace: "nowrap" },
    "& td:last-child": { overflowWrap: "anywhere", width: "100%", minWidth: "16rem" },
    "& td:first-child, & th:first-child": { whiteSpace: "nowrap" },
  },
  address: { margin: 0, overflowWrap: "anywhere" },
  wide: { gridColumn: "1 / -1", maxWidth: "46rem" },
  moreSummary: { cursor: "pointer", color: tokens.colorNeutralForeground2, marginBlockStart: tokens.spacingVerticalS },
  moreFields: { marginBlockStart: tokens.spacingVerticalM },
  // What the server offers (resources, templates, prompts): long addresses and descriptions wrap inside the card instead
  // of widening it (the card ran off the page and cut "Connect and fetch tools" in half).
  offerTable: {
    borderCollapse: "separate", borderSpacing: 0, width: "100%", tableLayout: "fixed", fontSize: tokens.fontSizeBase200, marginBlockStart: tokens.spacingVerticalS,
    border: `1px solid ${tokens.colorNeutralStroke1}`, borderRadius: tokens.borderRadiusMedium, overflow: "hidden",
    backgroundColor: tokens.colorNeutralBackground1,
    "& th": {
      textAlign: "start", fontWeight: tokens.fontWeightSemibold, color: tokens.colorNeutralForeground1, backgroundColor: tokens.colorNeutralBackground3,
      padding: `${tokens.spacingVerticalXS} ${tokens.spacingHorizontalS}`, borderBottom: `1px solid ${tokens.colorNeutralStroke1}`,
    },
    "& td": {
      padding: `${tokens.spacingVerticalXS} ${tokens.spacingHorizontalS}`, verticalAlign: "top", borderBottom: `1px solid ${tokens.colorNeutralStroke3}`,
      overflowWrap: "anywhere",
    },
    "& tr:last-child td": { borderBottom: "none" },
    "& td:first-child": { fontWeight: tokens.fontWeightSemibold },
    "& code": { wordBreak: "break-all" },
  },
  suggestion: { margin: 0, display: "flex", alignItems: "center", gap: tokens.spacingHorizontalS, flexWrap: "wrap", fontSize: tokens.fontSizeBase200, color: tokens.colorNeutralForeground2 },
  control: { minWidth: 0 },
  hiddenWide: { [WIDE]: visuallyHidden },
  none: { padding: `${tokens.spacingVerticalM} ${tokens.spacingHorizontalM}`, margin: 0, color: tokens.colorNeutralForeground3 },

  // Archived servers: one line each.
  archivedList: { listStyleType: "none", margin: 0, padding: 0, display: "grid" },
  archivedRow: {
    display: "flex",
    alignItems: "center",
    gap: tokens.spacingHorizontalS,
    flexWrap: "wrap",
    padding: `${tokens.spacingVerticalS} ${tokens.spacingHorizontalM}`,
    borderTop: `1px solid ${tokens.colorNeutralStroke2}`,
    ":first-child": { borderTop: "none" },
  },
});

/** A server with dozens of tools made the page many screens long; the rest is one click (or a search) away. */
const TOOLS_SHOWN = 10;

type Auth = "none" | "bearer" | "header" | "oauth";
const ref = (name: string) => `\${secret:${name}}`;
const refName = (value: unknown) => (typeof value === "string" ? /^\$\{secret:([A-Za-z0-9_]+)\}$/.exec(value)?.[1] ?? "" : "");
const actionTone: Record<string, Tone> = { allow: "good", stub: "info", block: "neutral" };

/** The server was registered but its connection was not saved: the card is there to finish it. */
class ConnectionNotSaved extends Error {
  constructor(cause: unknown) {
    super("connection-not-saved", { cause });
  }
}

/** Typed in the connection form: a new secret is stored under this name and its value never kept in the page. */
const NEW_SECRET = "__new__";

/** How a server is reached, as the person types it: the same fields when adding a server and when changing a connection. */
type ConnectionDraft = { transport: string; url: string; authType: Auth; secret: string; newSecretName: string; newSecretValue: string; header: string; scopes: string };

/**
 * A secret name the platform takes (letters, digits and '_'), made from the server's key: "github-mcp" → GITHUB_MCP_TOKEN.
 * One the project already has gets a number: storing under a taken name would replace a secret other servers may use.
 */
function secretNameFor(serverKey: string, taken: Schemas["SecretDto"][]) {
  const name = `${serverKey.toUpperCase().replace(/[^A-Z0-9_]/g, "_") || "SERVER"}_TOKEN`;
  const used = new Set(taken.map((x) => x.name));
  let free = name;
  for (let i = 2; used.has(free); i++) free = `${name}_${i}`;
  return free;
}

/**
 * Saves a connection the way a person means it, in one go: a secret typed here is stored, the
 * connection saved, the secret bound to it, and the tools fetched.
 */
async function saveConnection(
  client: Client,
  path: EnvPath,
  draft: ConnectionDraft,
  rules: { dataClassification: string; defaultToolAction: string; maxParallelItems: number; workerPool: string | null },
  etag: string | undefined,
  may: { bind: boolean; discover: boolean; network: boolean },
): Promise<{ secret: string | null; discovery: boolean }> {
  const usesSecret = draft.authType === "bearer" || draft.authType === "header";
  let secret = usesSecret ? draft.secret : "";
  if (usesSecret && draft.secret === NEW_SECRET) {
    secret = draft.newSecretName;
    await unwrap(client.PUT("/api/v1/projects/{projectKey}/secrets/{name}", {
      params: { path: { projectKey: path.projectKey, name: secret } },
      body: { value: draft.newSecretValue, description: null },
    }));
  }
  const authBody: Record<string, unknown> = { type: draft.authType };
  if (draft.authType === "bearer") authBody.token = ref(secret);
  if (draft.authType === "header") Object.assign(authBody, { header: draft.header, value: ref(secret) });
  if (draft.authType === "oauth") {
    const list = draft.scopes.split(/[\s,]+/).filter(Boolean);
    if (list.length > 0) authBody.scopes = list;
    if (draft.secret && draft.secret !== NEW_SECRET) authBody.refreshToken = ref(draft.secret);
  }
  const connection = draft.authType === "none" ? { transport: draft.transport, url: draft.url } : { transport: draft.transport, url: draft.url, auth: authBody };
  await unwrap(client.PUT("/api/v1/projects/{projectKey}/servers/{serverKey}/environments/{environmentKey}", {
    params: { path },
    headers: etag ? { "If-Match": etag } : undefined,
    body: { connection: connection as unknown as Schemas["JsonObject"], ...rules },
  }));
  // The connection is saved. What follows is a convenience: when it fails, the card says what is missing and offers it.
  let bound: string | null = null;
  if (may.bind && secret) {
    try {
      const bindings = await unwrap(client.GET("/api/v1/projects/{projectKey}/servers/{serverKey}/environments/{environmentKey}/secret-bindings", { params: { path } }));
      if (!bindings.some((b) => b.secretName === secret && !b.invalidatedUtc))
        await unwrap(client.POST("/api/v1/projects/{projectKey}/servers/{serverKey}/environments/{environmentKey}/secret-bindings", { params: { path }, body: { secretName: secret } }));
      bound = secret;
    } catch {
      // Not bound: said beside the connection.
    }
  }
  // The workers may reach the address from now on; who may not manage network rules reads what to ask for on the card.
  if (may.network) {
    try {
      await allowMcpUrl(client, rules.workerPool, draft.url);
    } catch {
      // Not allowed: said on the card, with the button that allows it.
    }
  }
  // An OAuth server needs its sign-in first: fetching its tools before that only fails with 401.
  let discover = may.discover && draft.authType !== "oauth" && (!usesSecret || !!bound);
  if (discover) {
    try {
      await unwrap(client.POST("/api/v1/projects/{projectKey}/servers/{serverKey}/environments/{environmentKey}/discoveries", { params: { path } }));
    } catch {
      discover = false;
    }
  }
  return { secret: bound, discovery: discover };
}

/** The connection fields: address, how to sign in, and the secret, chosen from the project's or typed here. */
function ConnectionFields({ draft, set, secrets, canAddSecret, secretsPage, defaultSecretName, more }: {
  /** Further settings for the folded part: most servers need none of them. */
  more?: ReactNode;
  /** The name a new secret gets when the person leaves its name empty. */
  defaultSecretName: string;
  draft: ConnectionDraft;
  set: (next: Partial<ConnectionDraft>) => void;
  secrets: Schemas["SecretDto"][];
  canAddSecret: boolean;
  secretsPage: string;
}) {
  const { t } = useI18n();
  const styles = useStyles();
  const usesSecret = draft.authType === "bearer" || draft.authType === "header";
  return (
    <>
      <div className={styles.group}>
        <div className={styles.fields}>
          <Field label={t("servers.url")} required className={styles.wide}>
            <Input type="url" value={draft.url} placeholder="https://mcp.example.com/mcp" onChange={(_, d) => set({ url: d.value })} />
          </Field>
        </div>
        <div className={styles.fields}>
          <Field label={t("servers.authType")} hint={t(`servers.authHelp.${draft.authType}` as MessageKey)}>
            <Select value={draft.authType} onChange={(_, d) => set({ authType: d.value as Auth })}>
              {(["none", "bearer", "header", "oauth"] as const).map((a) => (
                <option key={a} value={a}>
                  {t(`servers.auth.${a}` as MessageKey)}
                </option>
              ))}
            </Select>
          </Field>
          {draft.authType === "header" && (
            <Field label={t("servers.header")} required hint={t("servers.headerHint")}>
              <Input value={draft.header} placeholder="X-Api-Key" onChange={(_, d) => set({ header: d.value })} />
            </Field>
          )}
          {usesSecret && (
            <Field label={t("servers.secret")} required hint={t("servers.secretHintInline")}>
              <Select value={draft.secret} onChange={(_, d) => set({ secret: d.value })}>
                <option value="">{t("servers.chooseSecret")}</option>
                {canAddSecret && <option value={NEW_SECRET}>{t("servers.newSecret")}</option>}
                {secrets.map((s) => (
                  <option key={s.name} value={s.name}>
                    {s.name}
                  </option>
                ))}
              </Select>
            </Field>
          )}
          {usesSecret && draft.secret === NEW_SECRET && (
            <>
              <Field label={t("servers.newSecretValue")} required hint={t("servers.newSecretValueHint")}>
                <Input type="password" autoComplete="off" value={draft.newSecretValue} onChange={(_, d) => set({ newSecretValue: d.value })} />
              </Field>
              <Field label={t("servers.newSecretName")} hint={t("servers.newSecretNameHint")}
                validationMessage={secrets.some((x) => x.name === draft.newSecretName) ? t("servers.newSecretTaken") : undefined}>
                <Input value={draft.newSecretName} placeholder={defaultSecretName} onChange={(_, d) => set({ newSecretName: d.value.toUpperCase().replace(/[^A-Z0-9_]/g, "_") })} />
              </Field>
            </>
          )}
          {draft.authType === "oauth" && (
            <Field label={t("servers.scopes")} hint={t("servers.scopesHint")}>
              <Input value={draft.scopes} onChange={(_, d) => set({ scopes: d.value })} />
            </Field>
          )}
        </div>
        {draft.authType === "oauth" && (
          <MessageBar intent="info" layout="multiline">
            <MessageBarBody>
              {t("servers.oauthHelp")} {t("servers.oauthAfterSave")}
            </MessageBarBody>
          </MessageBar>
        )}
        {usesSecret && !canAddSecret && secrets.length === 0 && (
          <p className={styles.note}>
            {t("servers.noSecretsYet")} <Link to={secretsPage}>{t("projectNav.secrets")}</Link>
          </p>
        )}
        <details>
          <summary className={styles.moreSummary}>{t("common.moreSettings")}</summary>
          <div className={mergeClasses(styles.fields, styles.moreFields)}>
            {more}
            <Field label={t("servers.transport")} hint={t("servers.transportHint")}>
              <Select value={draft.transport} onChange={(_, d) => set({ transport: d.value })}>
                <option value="streamable-http">streamable-http</option>
                <option value="legacy-sse">legacy-sse</option>
              </Select>
            </Field>
          </div>
        </details>
      </div>
    </>
  );
}

/** Whether the connection form has what it needs. */
const connectionReady = (d: ConnectionDraft, secrets: Schemas["SecretDto"][]) =>
  !!d.url.trim() &&
  (d.authType !== "header" || !!d.header.trim()) &&
  (!(d.authType === "bearer" || d.authType === "header") || (d.secret === NEW_SECRET ? !!d.newSecretValue && d.newSecretName.length <= 128 && !secrets.some((x) => x.name === d.newSecretName) : !!d.secret));

/**
 * The project's MCP servers (ARCHITECTURE §6): register a server, configure its connection per project environment
 * (transport, URL, authentication — bearer, header or a delegated OAuth sign-in, ADR-022 — classification, default tool
 * action, worker pool), bind secrets to an environment, start a discovery and classify the tools it found
 * (unclassified tools are blocked, decision D2). The secrets themselves have their own page.
 */
export function ServersPage() {
  const { projectKey = "" } = useParams();
  const [params] = useSearchParams();
  const wanted = params.get("server");   // a link from another page to one server: its card opens
  const client = useClient();
  const { t } = useI18n();
  const me = useMe().data;
  const styles = useStyles();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const path = { projectKey };
  const project = useQuery({ queryKey: ["project", projectKey], queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}", { params: { path } })) });
  // Asked again and again: whether each server answers changes without anybody doing something here.
  const servers = useQuery({ queryKey: ["servers", projectKey], refetchInterval: HEALTH_REFRESH_MS, queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/servers", { params: { path } })) });
  const secrets = useQuery({ queryKey: ["secrets", projectKey], queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/secrets", { params: { path } })) });
  const [adding, setAdding] = useState(false);
  const [query, setQuery] = useState("");
  // A person's choice per server; without one, a lone server is open and several are closed.
  const [opened, setOpened] = useState<Record<string, boolean>>({});
  const [typedKey, setKey] = useState<string | null>(null);
  const [name, setName] = useState("");
  const key = typedKey ?? keyFromTitle(name);
  const [environmentKey, setEnvironmentKey] = useState("");
  const blank: ConnectionDraft = { transport: "streamable-http", url: "", authType: "none", secret: "", newSecretName: "", newSecretValue: "", header: "", scopes: "" };
  const [draft, setDraft] = useState<ConnectionDraft>(blank);
  const bind = hasProject(me, projectKey, "secrets.bind");
  const discover = hasProject(me, projectKey, "discovery.run");
  const network = hasGlobal(me ?? undefined, "network.manage");
  // Adding a server is one step: its address, sign-in and secret are entered here, saved with
  // it, and its tools fetched at once. Only a project without an environment takes the name alone: a connection belongs to one.
  const register = useMutation({
    mutationFn: async () => {
      await unwrap(client.POST("/api/v1/projects/{projectKey}/servers", { params: { path }, body: { key, name } }));
      const env = environmentKey || project.data?.environments[0]?.key;
      if (!env) return null;
      try {
        return await saveConnection(client, { projectKey, serverKey: key, environmentKey: env }, { ...draft, newSecretName: draft.newSecretName || secretNameFor(key, secrets.data ?? []) },
          { dataClassification: "internal", defaultToolAction: "block", maxParallelItems: 4, workerPool: null }, undefined, { bind, discover, network });
      } catch (error) {
        // The server is registered; only its connection is not. Say so instead of leaving the form as if nothing happened.
        throw new ConnectionNotSaved(error);
      }
    },
    onSuccess: async (done) => {
      notify(t("a.servers.registered", { name }));
      if (done?.discovery) notify(t("a.servers.fetching"));
      setOpened((o) => ({ ...o, [key]: true }));
      setKey(null);
      setName("");
      setDraft(blank);
      setAdding(false);
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ["servers", projectKey] }),
        queryClient.invalidateQueries({ queryKey: ["secrets", projectKey] }),
      ]);
    },
    onError: async (error) => {
      if (!(error instanceof ConnectionNotSaved)) return;
      setAdding(false);
      setOpened((o) => ({ ...o, [key]: true }));
      await queryClient.invalidateQueries({ queryKey: ["servers", projectKey] });
    },
  });
  const manage = hasProject(me, projectKey, "servers.manage");
  const list = servers.data ?? [];
  const showForm = manage && servers.isSuccess && (adding || list.length === 0);
  const needle = query.trim().toLowerCase();
  const matches = (s: Schemas["ServerDto"]) => !needle || s.name.toLowerCase().includes(needle) || s.key.toLowerCase().includes(needle)
    || s.environments.some((e) => String((e.connection as { url?: string }).url ?? "").toLowerCase().includes(needle));
  const allActive = list.filter((s) => s.status !== "archived");
  const active = allActive.filter(matches);
  // One server: open. Several: folded, so the list stays short; a click opens one.
  const isOpen = (key: string) => opened[key] ?? (key === wanted || allActive.length === 1);
  const toggle = (key: string) => setOpened((o) => ({ ...o, [key]: !(o[key] ?? (key === wanted || allActive.length === 1)) }));
  const archived = list.filter((s) => s.status === "archived");
  const environments = project.data?.environments ?? [];
  const submit = (e: FormEvent) => {
    e.preventDefault();
    register.mutate();
  };

  return (
    <>
      <PageHeader
        title={t("servers.title")}
        intro={t("servers.intro")}
        action={
          manage &&
          !showForm &&
          servers.isSuccess && (
            <Button appearance="primary" icon={<Add16Regular />} onClick={() => setAdding(true)}>
              {t("servers.add")}
            </Button>
          )
        }
      />
      {(project.isPending || servers.isPending) && <LoadingState rows={6} />}
      {project.isError && <ErrorMessage error={project.error} />}
      {servers.isError && <ErrorMessage error={servers.error} />}
      {project.data && servers.data && (
        <div className={styles.stack}>
          {showForm && (
            <Section first title={t("servers.register")} description={t("servers.registerIntro")} id="server-add">
              <Panel as="div">
                <form className={styles.form} onSubmit={submit} aria-label={t("servers.register")}>
                  <div className={styles.fields}>
                    <Field label={t("servers.name")} required hint={key ? t("home.keyIs", { key }) : t("servers.nameHint")}>
                      <Input value={name} onChange={(_, d) => setName(d.value)} />
                    </Field>
                  </div>
                  {environments.length > 0 && (
                    <ConnectionFields draft={draft} set={(next) => setDraft((d) => ({ ...d, ...next }))} secrets={secrets.data ?? []} canAddSecret={bind}
                      secretsPage={`/projects/${encodeURIComponent(projectKey)}/secrets`} defaultSecretName={secretNameFor(key, secrets.data ?? [])}
                      more={
                        <>
                          <Field label={t("servers.key")} hint={t("servers.keyHint")}>
                            <Input value={key} onChange={(_, d) => setKey(d.value)} />
                          </Field>
                          {(project.data?.environments.length ?? 0) > 1 && (
                            <Field label={t("servers.registerEnvironment")} hint={t("servers.registerEnvironmentHint")}>
                              <Select value={environmentKey || project.data?.environments[0]?.key} onChange={(_, d) => setEnvironmentKey(d.value)}>
                                {project.data?.environments.map((e) => (
                                  <option key={e.key} value={e.key}>
                                    {e.key}
                                  </option>
                                ))}
                              </Select>
                            </Field>
                          )}
                        </>
                      } />
                  )}
                  {register.isError && !(register.error instanceof ConnectionNotSaved) && <ErrorMessage error={register.error} />}
                  <div className={styles.buttons}>
                    <Button type="submit" appearance="primary" disabled={register.isPending || !key || !name || (environments.length > 0 && !connectionReady(draft, secrets.data ?? []))}>
                      {environments.length > 0 && discover && draft.authType !== "oauth" ? t("servers.registerAndFetch") : t("servers.registerNow")}
                    </Button>
                    {list.length > 0 && <Button onClick={() => setAdding(false)}>{t("servers.cancel")}</Button>}
                  </div>
                </form>
              </Panel>
            </Section>
          )}
          {register.error instanceof ConnectionNotSaved && (
            <MessageBar intent="warning" layout="multiline">
              <MessageBarBody>
                {t("servers.connectionNotSaved")} <ErrorMessage error={register.error.cause} />
              </MessageBarBody>
            </MessageBar>
          )}
          {list.length === 0 && !showForm && (
            <EmptyState icon={<Server20Regular />} title={t("servers.none")}>
              {t("a.servers.noneText")}
            </EmptyState>
          )}
          {allActive.length > 3 && (
            <Field label={t("servers.search")}>
              <Input type="search" value={query} placeholder={t("servers.searchPlaceholder")} onChange={(_, d) => setQuery(d.value)} />
            </Field>
          )}
          {needle && active.length === 0 && <p>{t("servers.noMatch")}</p>}
          {active.map((server) => (
            <ServerCard key={server.key} projectKey={projectKey} server={server} environments={environments} secrets={secrets.data ?? []} manage={manage}
              open={isOpen(server.key)} onToggle={() => toggle(server.key)} />
          ))}
          {archived.length > 0 && (
            <Section title={t("servers.archivedTitle", { count: archived.length })} description={t("servers.archivedIntro")} id="servers-archived">
              <Panel as="div" flush>
                <ul className={styles.archivedList}>
                  {archived.map((server) => (
                    <li key={server.key} className={styles.archivedRow}>
                      <strong>{server.name}</strong>
                      <Code>{server.key}</Code>
                      <Chip tone="warn">{t("servers.archived")}</Chip>
                      <span className={styles.grow} />
                      {manage && <ServerActions projectKey={projectKey} server={server} />}
                    </li>
                  ))}
                </ul>
              </Panel>
            </Section>
          )}
        </div>
      )}
    </>
  );
}

/** One active server: its name and key, how many environments are connected, its actions, then each environment. */
function ServerCard({
  projectKey,
  server,
  environments,
  secrets,
  manage,
  open,
  onToggle,
}: {
  projectKey: string;
  server: Schemas["ServerDto"];
  environments: Schemas["EnvironmentDto"][];
  secrets: Schemas["SecretDto"][];
  manage: boolean;
  open: boolean;
  onToggle: () => void;
}) {
  const { t } = useI18n();
  const styles = useStyles();
  // Connected means a discovery reached the server, not only that an address was entered.
  const latest = useLatestDiscoveries(projectKey, server.key);
  // An environment without an address is not a failure: it is said on its own line, not held against the server.
  const used = server.environments.map((e) => {
    const last = latest.get(e.environment);
    return answersNow(e, last) ? "completed" : last?.status;
  });
  const [tone, state]: [Tone, MessageKey] = used.length === 0 ? ["neutral", "servers.conn.notSet"]
    : server.environments.some(isDown) ? ["bad", "health.downShort"]
    : used.includes("failed") ? ["bad", "servers.card.failed"]
      : used.some((x) => x === "pending" || x === "running") ? ["info", "servers.conn.trying"]
        : used.every((x) => x === "completed") ? ["good", "servers.connected"] : ["neutral", "servers.conn.untried"];
  return (
    <Panel className={styles.card} labelledBy={`server-${server.key}`}>
      <div className={styles.cardHead}>
        <h2 id={`server-${server.key}`} className={styles.cardTitle}>
          <Button appearance="transparent" aria-expanded={open} aria-controls={`server-body-${server.key}`} className={styles.toggle}
            icon={<span aria-hidden="true">{open ? "▾" : "▸"}</span>} onClick={onToggle}>
            {server.name}
          </Button>{" "}
          <Code>{server.key}</Code>
        </h2>
        <span className={styles.cardMeta}>
          <StatusDot tone={tone}>{t(state)}</StatusDot>
        </span>
        {manage && <ServerActions projectKey={projectKey} server={server} />}
      </div>
      {open && (
        <div id={`server-body-${server.key}`}>
          {environments.map((environment) => (
            <EnvironmentPanel
              key={environment.key}
              projectKey={projectKey}
              server={server}
              environment={environment}
              configured={server.environments.find((e) => e.environment === environment.key)}
              latest={latest.get(environment.key)}
              secrets={secrets}
            />
          ))}
        </div>
      )}
    </Panel>
  );
}

/**
 * Rename or delete; deleting asks first and takes everything about the server. There is no archiving: a server is either
 * in use or deleted. One archived earlier, or through the Api, is listed and can be deleted.
 */
function ServerActions({ projectKey, server }: { projectKey: string; server: Schemas["ServerDto"] }) {
  const client = useClient();
  const { t } = useI18n();
  const styles = useStyles();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [asking, setAsking] = useState(false);
  const path = { projectKey, serverKey: server.key };
  const refresh = () => queryClient.invalidateQueries({ queryKey: ["servers", projectKey] });
  const remove = useMutation({
    mutationFn: () => unwrap(client.DELETE("/api/v1/projects/{projectKey}/servers/{serverKey}", { params: { path } })),
    onSuccess: async () => {
      setAsking(false);
      notify(t("a.servers.deleted", { name: server.name }));
      await refresh();
    },
  });
  const [renaming, setRenaming] = useState<string | null>(null);
  const [newKey, setNewKey] = useState(server.key);
  const rename = useMutation({
    mutationFn: (name: string) =>
      unwrap(client.PUT("/api/v1/projects/{projectKey}/servers/{serverKey}", {
        params: { path }, headers: { "If-Match": server.etag }, body: { name, key: newKey.trim() === server.key ? null : newKey.trim() },
      })),
    onSuccess: async (_, name) => {
      setRenaming(null);
      notify(t("a.servers.renamed", { name }));
      await refresh();
    },
  });
  const isArchived = server.status === "archived";
  const cancel = () => {
    setAsking(false);
    remove.reset();
  };
  return (
    <>
      {renaming === null && (
        <div className={styles.actions}>
          {!isArchived && (
            <Button size="small" appearance="subtle" icon={<Rename16Regular />} onClick={() => { setRenaming(server.name); setNewKey(server.key); }}>
              {t("servers.rename")}
            </Button>
          )}
          <Button size="small" appearance="subtle" icon={<Delete16Regular />} onClick={() => setAsking(true)}>
            {t("servers.delete")}
          </Button>
        </div>
      )}
      {renaming !== null && (
        <form
          className={styles.rename}
          aria-label={t("servers.renameTitle", { key: server.key })}
          onSubmit={(e) => {
            e.preventDefault();
            rename.mutate(renaming.trim());
          }}
        >
          <Field label={t("servers.name")} className={styles.renameField}>
            <Input value={renaming} onChange={(_, d) => setRenaming(d.value)} />
          </Field>
          <Field label={t("servers.key")} hint={t("servers.renameHint", { key: server.key })} className={styles.renameField}>
            <Input value={newKey} onChange={(_, d) => setNewKey(d.value)} />
          </Field>
          <Button type="submit" appearance="primary" disabled={!renaming.trim() || rename.isPending}>
            {t("servers.saveName")}
          </Button>
          <Button onClick={() => setRenaming(null)}>{t("servers.cancel")}</Button>
          {rename.isError && <ErrorMessage error={rename.error} />}
        </form>
      )}
      <ConfirmDialog
        open={asking}
        title={t("servers.deleteConfirmTitle", { name: server.name })}
        confirmLabel={t("servers.deleteNow")}
        busy={remove.isPending}
        onConfirm={() => remove.mutate()}
        onCancel={cancel}
      >
        <p>{t("servers.deleteConfirm")}</p>
        {remove.isError && <ErrorMessage error={remove.error} />}
      </ConfirmDialog>
    </>
  );
}

function EnvironmentPanel({
  projectKey,
  server,
  environment,
  configured,
  latest,
  secrets,
}: {
  projectKey: string;
  server: Schemas["ServerDto"];
  environment: Schemas["EnvironmentDto"];
  configured: Schemas["ServerEnvironmentDto"] | undefined;
  latest: Schemas["DiscoveryDto"] | undefined;
  secrets: Schemas["SecretDto"][];
}) {
  const client = useClient();
  const { t } = useI18n();
  const me = useMe().data;
  const styles = useStyles();
  const notify = useNotify();
  const classificationName = useClassification();
  const queryClient = useQueryClient();
  const path = { projectKey, serverKey: server.key, environmentKey: environment.key };
  const auth = (configured?.connection as { auth?: Record<string, unknown> } | undefined)?.auth ?? {};
  const [draft, setDraft] = useState<ConnectionDraft>({
    transport: configured?.transport ?? "streamable-http",
    url: String((configured?.connection as { url?: string } | undefined)?.url ?? ""),
    authType: (auth.type as Auth | undefined) ?? "none",
    secret: refName(auth.token ?? auth.value ?? auth.refreshToken),
    newSecretName: "",
    newSecretValue: "",
    header: String(auth.header ?? ""),
    scopes: Array.isArray(auth.scopes) ? (auth.scopes as string[]).join(" ") : "",
  });
  const [classification, setClassification] = useState(configured?.dataClassification ?? "internal");
  const [defaultAction, setDefaultAction] = useState(configured?.defaultToolAction ?? "block");
  const [pool, setPool] = useState(configured?.workerPool ?? "");
  const [editing, setEditing] = useState(false);
  const manage = hasProject(me, projectKey, "servers.manage");
  const bind = hasProject(me, projectKey, "secrets.bind");
  const discover = hasProject(me, projectKey, "discovery.run");
  const secretsPage = `/projects/${encodeURIComponent(projectKey)}/secrets`;

  const save = useMutation({
    mutationFn: () =>
      saveConnection(client, path, { ...draft, newSecretName: draft.newSecretName || secretNameFor(server.key, secrets) }, { dataClassification: classification, defaultToolAction: defaultAction, maxParallelItems: configured?.maxParallelItems ?? 4, workerPool: pool || null },
        configured?.etag, { bind, discover, network: hasGlobal(me ?? undefined, "network.manage") }),
    onSuccess: async (done) => {
      setEditing(false);
      setDraft((d) => ({ ...d, secret: done.secret ?? (d.secret === NEW_SECRET ? "" : d.secret), newSecretValue: "" }));
      notify(t("a.servers.connectionSaved", { server: server.name, environment: environment.key }));
      if (done.secret) notify(t("a.servers.bound", { secret: done.secret, environment: environment.key }));
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ["servers", projectKey] }),
        queryClient.invalidateQueries({ queryKey: ["secrets", projectKey] }),
        queryClient.invalidateQueries({ queryKey: ["bindings", projectKey, path.serverKey, path.environmentKey] }),
        queryClient.invalidateQueries({ queryKey: ["discoveries", projectKey, path.serverKey] }),
      ]);
    },
  });
  const submit = (e: FormEvent) => {
    e.preventDefault();
    if (connectionReady(draft, secrets)) save.mutate();
  };
  const savedAuth = (auth.type as Auth | undefined) ?? "none";
  const signIn = t(`servers.auth.${savedAuth}` as MessageKey) + (savedAuth === "header" && auth.header ? ` (${String(auth.header)})` : "");
  const titleId = `env-${server.key}-${environment.key}`;
  const needed = savedAuth === "bearer" || savedAuth === "header" ? [refName(auth.token ?? auth.value)].filter(Boolean) : [];

  return (
    <section className={styles.env} aria-labelledby={titleId}>
      <div className={styles.envHead}>
        <h3 id={titleId} className={styles.envTitle}>
          {t("servers.environment", { environment: environment.key })}
        </h3>
        {environment.isProductionLike && <Chip tone="warn">{t("servers.productionLike")}</Chip>}
        <ConnectionState configured={configured} latest={latest} path={path} />
        <span className={styles.grow} />
        {manage && !editing && (
          <Button size="small" appearance={configured ? "secondary" : "primary"} icon={configured ? <Edit16Regular /> : <PlugConnected16Regular />} onClick={() => setEditing(true)}>
            {configured ? t("servers.edit") : t("servers.configure")}
          </Button>
        )}
      </div>

      {!editing && configured && (
        <>
          <p className={styles.address}>
            <Code plain>{String((configured.connection as { url?: string }).url ?? configured.endpointHost)}</Code> <span className={styles.muted}>· {signIn}</span>
          </p>
          {savedAuth === "oauth" && <OAuthSignIn projectKey={projectKey} path={path} secretName={refName(auth.refreshToken)} canSignIn={bind} />}
          <Bindings part="missing" projectKey={projectKey} path={path} secrets={secrets} canBind={bind} needed={needed} />
          <details className={styles.guide}>
            <summary>{t("servers.connectionDetails")}</summary>
            <div className={mergeClasses(styles.envBody, styles.moreFields)}>
              <div className={styles.column}>
                <Facts
                  items={[
                    [t("servers.fact.transport"), <Code plain>{configured.transport}</Code>],
                    [t("servers.fact.classification"), classificationName(configured.dataClassification)],
                    [t("servers.fact.unlisted"), <StatusDot tone={actionTone[configured.defaultToolAction] ?? "neutral"}>{t(`servers.action.${configured.defaultToolAction}` as MessageKey)}</StatusDot>],
                    [t("servers.fact.pool"), configured.workerPool ? <Code plain>{configured.workerPool}</Code> : t("servers.anyPool")],
                  ]}
                />
              </div>
              <Bindings part="list" projectKey={projectKey} path={path} secrets={secrets} canBind={bind} needed={needed} />
            </div>
          </details>
        </>
      )}

      {manage && editing && (
        <form className={styles.editor} onSubmit={submit} aria-label={t("servers.connectionFor", { server: server.key, environment: environment.key })}>
          <ConnectionFields draft={draft} set={(next) => setDraft((d) => ({ ...d, ...next }))} secrets={secrets} canAddSecret={bind} secretsPage={secretsPage}
            defaultSecretName={secretNameFor(server.key, secrets)} />
          <div className={mergeClasses(styles.group, styles.groupDivider)}>
            <h4 className={styles.groupTitle}>{t("a.servers.group.rules")}</h4>
            <div className={styles.fields}>
              <Field label={t("servers.classification")} hint={t("servers.classificationHint")}>
                <Select value={classification} onChange={(_, d) => setClassification(d.value)}>
                  {classifications.map((c) => (
                    <option key={c} value={c}>
                      {classificationName(c)}
                    </option>
                  ))}
                </Select>
              </Field>
              <Field label={t("servers.defaultAction")} hint={t("servers.defaultActionHint")}>
                <Select value={defaultAction} onChange={(_, d) => setDefaultAction(d.value)}>
                  {["block", "stub", "allow"].map((a) => (
                    <option key={a} value={a}>
                      {t(`servers.action.${a}` as MessageKey)}
                    </option>
                  ))}
                </Select>
              </Field>
              <Field label={t("servers.pool")} hint={t("servers.poolHint")}>
                <Input value={pool} onChange={(_, d) => setPool(d.value)} />
              </Field>
            </div>
          </div>
          {save.isError && <ErrorMessage error={save.error} />}
          <div className={mergeClasses(styles.buttons, styles.groupDivider)}>
            <Button type="submit" appearance="primary" disabled={save.isPending || !connectionReady(draft, secrets)}>
              {discover && draft.authType !== "oauth" ? t("servers.saveAndFetch") : t("servers.save")}
            </Button>
            <Button onClick={() => setEditing(false)}>{t("servers.cancel")}</Button>
          </div>
        </form>
      )}

      {configured && latest?.status === "completed" && <ServerOfferings discovery={latest} />}
      {configured && <ToolPolicies projectKey={projectKey} path={path} latest={latest} />}
    </section>
  );
}

type EnvPath = { projectKey: string; serverKey: string; environmentKey: string };

/**
 * "Sign in to the server" (ADR-022): the platform prepares the server's own sign-in page on a worker, the browser goes
 * there and comes back to the dashboard (OAuthReturnPage), which stores the sign-in as the environment's secret.
 */
function OAuthSignIn({ projectKey, path, secretName, canSignIn }: { projectKey: string; path: EnvPath; secretName: string; canSignIn: boolean }) {
  const client = useClient();
  const { t } = useI18n();
  const styles = useStyles();
  const [preparing, setPreparing] = useState<string | null>(null);
  const bindings = useQuery({
    queryKey: ["bindings", projectKey, path.serverKey, path.environmentKey],
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/servers/{serverKey}/environments/{environmentKey}/secret-bindings", { params: { path } })),
  });
  const start = useMutation({
    mutationFn: () => unwrap(client.POST("/api/v1/projects/{projectKey}/servers/{serverKey}/environments/{environmentKey}/oauth-sign-ins", { params: { path } })),
    onSuccess: (signIn) => setPreparing(signIn.id),
  });
  // A worker prepares the sign-in page; once it is ready the browser goes there (and comes back to the dashboard).
  const status = useQuery({
    queryKey: ["oauth-sign-in", projectKey, preparing],
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/oauth-sign-ins/{signInId}", { params: { path: { projectKey, signInId: preparing! } } })),
    enabled: preparing !== null,
    refetchInterval: (q) => (q.state.data && ["awaiting-user", "failed"].includes(q.state.data.status) ? false : 1000),
  });
  useEffect(() => {
    if (status.data?.status === "awaiting-user" && status.data.authorizationUrl) window.location.assign(status.data.authorizationUrl);
  }, [status.data]);
  const signedIn = (bindings.data ?? []).some((b) => b.secretName === secretName && !b.invalidatedUtc);
  const failed = status.data?.status === "failed" ? status.data.error : null;
  const busy = start.isPending || (preparing !== null && !failed);
  const waitingForWorker = preparing !== null && status.data?.status === "preparing";
  return (
    <div className={styles.column}>
      <h4 className={styles.subTitle}>{t("a.servers.oauthTitle")}</h4>
      {bindings.isPending && <LoadingState rows={1} />}
      {bindings.isError && <ErrorMessage error={bindings.error} />}
      {bindings.isSuccess && (
        <MessageBar intent={signedIn ? "success" : "warning"} layout="multiline">
          <MessageBarBody>{signedIn ? t("servers.oauthSignedIn", { secret: secretName }) : t("servers.oauthNotSignedIn")}</MessageBarBody>
        </MessageBar>
      )}
      {canSignIn && bindings.isSuccess && (
        <div>
          <Button size="small" appearance={signedIn ? "secondary" : "primary"} onClick={() => { setPreparing(null); start.mutate(); }} disabled={busy}>
            {busy ? t("servers.oauthPreparing") : signedIn ? t("servers.oauthSignInAgain") : t("servers.oauthSignIn")}
          </Button>
        </div>
      )}
      <WorkerWait waiting={waitingForWorker} onGiveUp={() => setPreparing(null)} environment={path} />
      {failed && <ErrorMessage error={new Error(t("servers.oauthFailed", { error: failed }))} />}
      {start.isError && <ErrorMessage error={start.error} />}
    </div>
  );
}

/** Where the browser lands after the server's sign-in page: the person confirms, a worker stores the sign-in. */
export function OAuthReturnPage() {
  const { projectKey = "", signInId = "" } = useParams();
  const client = useClient();
  const { t } = useI18n();
  const path = { projectKey, signInId };
  const confirm = useMutation({
    mutationFn: () => unwrap(client.POST("/api/v1/projects/{projectKey}/oauth-sign-ins/{signInId}/confirm", { params: { path } })),
  });
  const confirmed = useRef(false);
  useEffect(() => {
    if (!confirmed.current && signInId) {
      confirmed.current = true;
      confirm.mutate();
    }
  }, [confirm, signInId]);
  const status = useQuery({
    queryKey: ["oauth-sign-in", projectKey, signInId],
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/oauth-sign-ins/{signInId}", { params: { path } })),
    enabled: confirm.isSuccess,
    refetchInterval: (q) => (q.state.data && ["completed", "failed"].includes(q.state.data.status) ? false : 1000),
  });
  const data = status.data ?? confirm.data;
  const notYours = confirm.error instanceof ApiError && confirm.error.status === 403;
  return (
    <>
      <PageHeader
        title={t("oauthReturn.title")}
        intro={t("servers.oauthHelp")}
        back={{ to: `/projects/${encodeURIComponent(projectKey)}/servers`, label: t("oauthReturn.back") }}
      />
      <Panel>
        {notYours ? (
          <MessageBar intent="warning" layout="multiline">
            <MessageBarBody>{t("oauthReturn.notYours")}</MessageBarBody>
          </MessageBar>
        ) : confirm.isError ? (
          <ErrorMessage error={confirm.error} />
        ) : data?.status === "completed" ? (
          <MessageBar intent="success">
            <MessageBarBody>{t("oauthReturn.done", { server: data.server, environment: data.environment })}</MessageBarBody>
          </MessageBar>
        ) : data?.status === "failed" ? (
          <ErrorMessage error={new Error(t("oauthReturn.failed", { error: data.error ?? "" }))} />
        ) : (
          <>
            <span aria-hidden="true">
              <StatusDot tone="info">{t("oauthReturn.working")}</StatusDot>
            </span>
            <LoadingState rows={1} label={t("oauthReturn.working")} />
          </>
        )}
      </Panel>
    </>
  );
}

/** The secrets bound to this environment's host. Unbinding asks first: tests lose the secret until it is bound again. */
/** `needed`: the secrets the saved connection refers to; one that is not bound here is said, with the way to bind it. */
/** `part`: what is missing is said beside the address; the list is with the connection's details. */
function Bindings({ part, projectKey, path, secrets, canBind, needed = [] }: { part: "missing" | "list"; projectKey: string; path: EnvPath; secrets: Schemas["SecretDto"][]; canBind: boolean; needed?: string[] }) {
  const client = useClient();
  const { t } = useI18n();
  const styles = useStyles();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const queryKey = ["bindings", projectKey, path.serverKey, path.environmentKey];
  const bindings = useQuery({
    queryKey,
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/servers/{serverKey}/environments/{environmentKey}/secret-bindings", { params: { path } })),
  });
  const [secret, setSecret] = useState("");
  const [unbinding, setUnbinding] = useState<string | null>(null);
  const add = useMutation({
    mutationFn: (named?: string) =>
      unwrap(client.POST("/api/v1/projects/{projectKey}/servers/{serverKey}/environments/{environmentKey}/secret-bindings", { params: { path }, body: { secretName: named ?? secret } })),
    onSuccess: async (b) => {
      notify(t("a.servers.bound", { secret: b.secretName, environment: path.environmentKey }));
      setSecret("");
      await queryClient.invalidateQueries({ queryKey });
    },
  });
  const remove = useMutation({
    mutationFn: (secretName: string) =>
      unwrap(client.DELETE("/api/v1/projects/{projectKey}/servers/{serverKey}/environments/{environmentKey}/secret-bindings/{secretName}", { params: { path: { ...path, secretName } } })),
    onSuccess: async () => {
      setUnbinding(null);
      await queryClient.invalidateQueries({ queryKey });
    },
  });
  const active = bindings.data?.filter((b) => !b.invalidatedUtc) ?? [];
  const missing = bindings.data ? needed.filter((name) => !active.some((b) => b.secretName === name)) : [];
  if (part === "missing")
    return missing.length === 0 ? null : (
      <>
        {missing.map((name) => (
          <MessageBar key={name} intent="warning" layout="multiline">
            <MessageBarBody>
              {secrets.some((s) => s.name === name) ? t("servers.notBound", { secret: name }) : t("servers.secretMissing", { secret: name })}{" "}
              {canBind && secrets.some((s) => s.name === name) && (
                <Button size="small" appearance="primary" disabled={add.isPending} onClick={() => add.mutate(name)}>
                  {t("servers.bindNamed", { secret: name })}
                </Button>
              )}
            </MessageBarBody>
          </MessageBar>
        ))}
        {add.isError && <ErrorMessage error={add.error} />}
      </>
    );
  return (
    <div className={styles.column}>
      <h4 className={styles.subTitle}>{t("servers.bindings")}</h4>
      {bindings.isPending ? (
        <LoadingState rows={1} />
      ) : bindings.isError ? (
        <ErrorMessage error={bindings.error} />
      ) : active.length === 0 ? (
        <p className={styles.note}>{t("servers.noBindings")}</p>
      ) : (
        <ul className={styles.bindings}>
          {active.map((b) => (
            <li key={b.secretName} className={styles.binding}>
              <span>
                <Code>{b.secretName}</Code> <span className={styles.muted}>→ {b.boundHost}</span>
              </span>
              <span className={styles.grow} />
              {canBind && (
                <Button size="small" appearance="subtle" icon={<LinkDismiss16Regular />} onClick={() => setUnbinding(b.secretName)} aria-label={t("servers.unbindNamed", { secret: b.secretName })}>
                  {t("servers.unbind")}
                </Button>
              )}
            </li>
          ))}
        </ul>
      )}
      {/* Only secrets not bound here yet are offered (binding the same one again ended in an error). */}
      {canBind && secrets.every((s) => active.some((b) => b.secretName === s.name)) && secrets.length > 0 && (
        <p className={styles.note}>{t("servers.allBound")}</p>
      )}
      {canBind && secrets.some((s) => !active.some((b) => b.secretName === s.name)) && (
        <div className={styles.bindRow}>
          <Field label={t("servers.bindSecret")} size="small" className={styles.bindField}>
            <Select size="small" value={secret} onChange={(_, d) => setSecret(d.value)}>
              <option value="">{t("servers.chooseSecret")}</option>
              {secrets.filter((s) => !active.some((b) => b.secretName === s.name)).map((s) => (
                <option key={s.name} value={s.name}>
                  {s.name}
                </option>
              ))}
            </Select>
          </Field>
          <Button size="small" disabled={!secret || add.isPending} onClick={() => add.mutate(undefined)}>
            {t("servers.bind")}
          </Button>
        </div>
      )}
      {add.isError && <ErrorMessage error={add.error} />}
      <ConfirmDialog
        open={unbinding !== null}
        title={t("a.servers.unbindTitle", { secret: unbinding ?? "" })}
        confirmLabel={t("servers.unbind")}
        busy={remove.isPending}
        onConfirm={() => unbinding && remove.mutate(unbinding)}
        onCancel={() => {
          setUnbinding(null);
          remove.reset();
        }}
      >
        <p>{t("a.servers.unbindText", { secret: unbinding ?? "", environment: path.environmentKey })}</p>
        {remove.isError && <ErrorMessage error={remove.error} />}
      </ConfirmDialog>
    </div>
  );
}

/** The latest discovery of each environment of a server: whether, when and why a connection worked or not. */
function useLatestDiscoveries(projectKey: string, serverKey: string) {
  const client = useClient();
  const discoveries = useQuery({
    queryKey: ["discoveries", projectKey, serverKey],
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/servers/{serverKey}/discoveries", { params: { path: { projectKey, serverKey }, query: { limit: 20 } } })),
    refetchInterval: (q) => ((q.state.data ?? []).some((d) => d.status === "pending" || d.status === "running") ? 3000 : false),
  });
  const latest = new Map<string, Schemas["DiscoveryDto"]>();
  for (const d of [...(discoveries.data ?? [])].sort((a, b) => b.createdUtc.localeCompare(a.createdUtc)))
    if (!latest.has(d.environment)) latest.set(d.environment, d);
  return latest;
}

type Offerings = {
  capabilities?: Record<string, unknown>;
  instructions?: string;
  resources?: { uri?: string; name?: string; title?: string; mimeType?: string; description?: string; read?: { ok: boolean; characters?: number; bytes?: number; mimeType?: string; error?: string } }[];
  resourceTemplates?: { uriTemplate?: string; name?: string; title?: string; description?: string }[];
  prompts?: { name?: string; title?: string; description?: string; arguments?: { name?: string; required?: boolean; description?: string }[] }[];
  resourcesMore?: boolean;
  resourceTemplatesMore?: boolean;
  promptsMore?: boolean;
  resourcesError?: string;
  resourceTemplatesError?: string;
  promptsError?: string;
};

/**
 * What the server offers besides its tools: its instructions to
 * the model, its capabilities, and the resources, resource templates and prompts of the last "connect and fetch tools".
 * Lists only: nothing of them is read or run.
 */
function ServerOfferings({ discovery }: { discovery: Schemas["DiscoveryDto"] }) {
  const { t } = useI18n();
  const styles = useStyles();
  const o = (discovery.findings as { offerings?: Offerings } | null)?.offerings;
  if (!o) return <p className={styles.note}>{t("servers.offer.refetch")}</p>;
  const resources = o.resources ?? [];
  const templates = o.resourceTemplates ?? [];
  const prompts = o.prompts ?? [];
  const capabilities = Object.keys(o.capabilities ?? {}).sort();
  const more = (flag?: boolean) => (flag ? ` ${t("servers.offer.more")}` : "");
  const size = (characters: number, bytes: number) => {
    const n = Math.max(characters, bytes);
    return n >= 1024 ? `${(n / 1024).toFixed(1)} KB` : `${n} B`;
  };
  return (
    <details className={styles.guide}>
      <summary>{t("servers.offer.title", { resources: String(resources.length + templates.length), prompts: String(prompts.length) })}</summary>
      <div className={styles.offerings}>
        <section aria-labelledby="offer-instructions">
          <h4 id="offer-instructions" className={styles.guideTitle}>{t("servers.offer.instructions")}</h4>
          {o.instructions ? <blockquote className={styles.instructions}>{o.instructions}</blockquote> : <p className={styles.note}>{t("servers.offer.noInstructions")}</p>}
        </section>
        <section aria-labelledby="offer-capabilities">
          <h4 id="offer-capabilities" className={styles.guideTitle}>{t("servers.offer.capabilities")}</h4>
          <p className={styles.chips}>
            {capabilities.length === 0 ? t("servers.offer.none") : capabilities.map((c) => <Chip key={c} tone="neutral">{c}</Chip>)}
          </p>
        </section>
        <section aria-labelledby="offer-resources">
          <h4 id="offer-resources" className={styles.guideTitle}>{t("servers.offer.resources", { count: String(resources.length) })}{more(o.resourcesMore)}</h4>
          <p className={styles.note}>{t("servers.offer.resourcesHint")}</p>
          {o.resourcesError && <p className={styles.note}>{o.resourcesError}</p>}
          {resources.length > 0 && (
            <table className={styles.offerTable} aria-label={t("servers.offer.resources", { count: String(resources.length) })}>
              <thead><tr><th scope="col">{t("servers.offer.name")}</th><th scope="col">{t("servers.offer.address")}</th><th scope="col">{t("servers.param.type")}</th><th scope="col">{t("servers.offer.read")}</th><th scope="col">{t("servers.param.description")}</th></tr></thead>
              <tbody>
                {resources.map((r, i) => (
                  <tr key={`${r.uri}-${i}`}>
                    <td>{r.title ?? r.name ?? ""}</td><td><code>{r.uri}</code></td><td>{r.mimeType ?? "—"}</td>
                    <td>{!r.read ? "—" : r.read.ok ? t("servers.offer.readOk", { size: size(r.read.characters ?? 0, r.read.bytes ?? 0) }) : t("servers.offer.readFailed", { error: r.read.error ?? "" })}</td>
                    <td>{r.description ?? ""}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
        </section>
        <section aria-labelledby="offer-templates">
          <h4 id="offer-templates" className={styles.guideTitle}>{t("servers.offer.templates", { count: String(templates.length) })}{more(o.resourceTemplatesMore)}</h4>
          {o.resourceTemplatesError && <p className={styles.note}>{o.resourceTemplatesError}</p>}
          {templates.length > 0 && (
            <table className={styles.offerTable} aria-label={t("servers.offer.templates", { count: String(templates.length) })}>
              <thead><tr><th scope="col">{t("servers.offer.name")}</th><th scope="col">{t("servers.offer.addressTemplate")}</th><th scope="col">{t("servers.param.description")}</th></tr></thead>
              <tbody>
                {templates.map((r, i) => (
                  <tr key={`${r.uriTemplate}-${i}`}><td>{r.title ?? r.name ?? ""}</td><td><code>{r.uriTemplate}</code></td><td>{r.description ?? ""}</td></tr>
                ))}
              </tbody>
            </table>
          )}
        </section>
        <section aria-labelledby="offer-prompts">
          <h4 id="offer-prompts" className={styles.guideTitle}>{t("servers.offer.prompts", { count: String(prompts.length) })}{more(o.promptsMore)}</h4>
          <p className={styles.note}>{t("servers.offer.promptsHint")}</p>
          {o.promptsError && <p className={styles.note}>{o.promptsError}</p>}
          {prompts.length > 0 && (
            <table className={styles.offerTable} aria-label={t("servers.offer.prompts", { count: String(prompts.length) })}>
              <thead><tr><th scope="col">{t("servers.offer.name")}</th><th scope="col">{t("servers.param.description")}</th><th scope="col">{t("servers.parameters")}</th></tr></thead>
              <tbody>
                {prompts.map((p, i) => (
                  <tr key={`${p.name}-${i}`}>
                    <td>{p.title ?? p.name ?? ""}</td>
                    <td>{p.description ?? ""}</td>
                    <td>{(p.arguments ?? []).map((a) => `${a.name}${a.required ? " *" : ""}`).join(", ") || "—"}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
        </section>
      </div>
    </details>
  );
}

/** Why a connection failed, in words, from what the worker reported; null when the message says nothing recognisable. */
export function connectionWhy(error: string): MessageKey | null {
  if (/\b40[13]\b|unauthori[sz]ed|forbidden|oauth-protected-resource|credentials/i.test(error)) return "servers.why.auth";
  if (/egress|network rule|not allowed to reach|platform network/i.test(error)) return "servers.why.network";
  if (/timed? ?out|timeout/i.test(error)) return "servers.why.timeout";
  if (/certificate|\bssl\b|\btls\b/i.test(error)) return "servers.why.tls";
  if (/name or service not known|nodename|no such host|could not resolve|\bdns\b/i.test(error)) return "servers.why.dns";
  if (/refused|no connection could be made|unreachable|connection reset/i.test(error)) return "servers.why.refused";
  if (/\b404\b|not found/i.test(error)) return "servers.why.path";
  if (/no (live )?worker|worker pool/i.test(error)) return "servers.why.worker";
  return null;
}

/** The address the worker was not allowed to reach, from its refusal; null when that is not why it failed. */
function blockedAddress(error: string): { host: string; port: string } | null {
  const m = /no mcp network rule allows ([^\s:]+):(\d+)/i.exec(error);
  return m ? { host: m[1]!, port: m[2]! } : null;
}

/** The workers reach this server now, and no newer fetch says otherwise: what an older, failed fetch said is over. */
function answersNow(environment: Schemas["ServerEnvironmentDto"], latest: Schemas["DiscoveryDto"] | undefined): boolean {
  const health = environment.health;
  if (health?.status !== "up" || !health.checkedUtc) return false;
  if (!latest) return true;
  return latest.status === "failed" && Date.parse(health.checkedUtc) > Date.parse(latest.completedUtc ?? latest.createdUtc);
}

function ConnectionState({ configured, latest, path }: { configured: Schemas["ServerEnvironmentDto"] | undefined; latest: Schemas["DiscoveryDto"] | undefined; path: EnvPath }) {
  const { t } = useI18n();
  const f = useFormat();
  const styles = useStyles();
  if (!configured) return <StatusDot tone="neutral">{t("servers.conn.notSet")}</StatusDot>;
  const trying = latest?.status === "pending" || latest?.status === "running";
  const health = configured.health;
  // What the workers see now goes before what the last fetch said: a server that stopped answering is not "connected".
  if (health?.status === "down" && !trying) {
    const reason = discoveryError(health.error ?? "", t);
    const cause = connectionWhy(health.error ?? "");
    const closed = blockedAddress(health.error ?? "");
    return (
      <span className={styles.connFailed}>
        <StatusDot tone="bad">{t("health.down", { when: health.sinceUtc ? f.relative(health.sinceUtc) : "—" })}</StatusDot>
        {closed ? <AllowAddress configured={configured} blocked={closed} path={path} /> : cause && <span>{t(cause)}</span>}
        {reason && !closed && <span className={styles.connDetail}>{t("servers.conn.detail", { error: reason })}</span>}
      </span>
    );
  }
  if (answersNow(configured, latest)) return <StatusDot tone="good">{t("health.up", { when: f.relative(health!.checkedUtc!) })}</StatusDot>;
  if (!latest) return <StatusDot tone="neutral">{t("servers.conn.untried")}</StatusDot>;
  if (latest.status === "pending" || latest.status === "running") return <StatusDot tone="info">{t("servers.conn.trying")}</StatusDot>;
  const when = f.relative(latest.completedUtc ?? latest.createdUtc);
  if (latest.status === "completed")
    return (
      <StatusDot tone="good">
        {health?.status === "up" && health.checkedUtc ? `${t("health.up", { when: f.relative(health.checkedUtc) })} · ` : ""}
        {t("servers.conn.ok", { tools: latest.snapshot?.toolCount ?? 0, when })}
      </StatusDot>
    );
  const error = discoveryError(latest.error ?? "", t);
  const why = connectionWhy(latest.error ?? "");
  const blocked = blockedAddress(latest.error ?? "");
  return (
    <span className={styles.connFailed}>
      <StatusDot tone="bad">{t("servers.conn.failed", { when })}</StatusDot>
      {blocked ? <AllowAddress configured={configured} blocked={blocked} path={path} /> : why && <span>{t(why)}</span>}
      {error && !blocked && <span className={styles.connDetail}>{t("servers.conn.detail", { error })}</span>}
    </span>
  );
}

/**
 * Workers reach only the addresses a network rule allows. Adding a server used to end here, with a pointer to another
 * page and seven fields (2026-12-22); who may manage network rules can allow exactly this address on the spot, anyone
 * else reads what to ask an administrator for.
 */
function AllowAddress({ configured, blocked, path }: { configured: Schemas["ServerEnvironmentDto"]; blocked: { host: string; port: string }; path: EnvPath }) {
  const { t } = useI18n();
  const client = useClient();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const me = useMe().data ?? undefined;
  const target = `${blocked.host}:${blocked.port}`;
  const pool = configured.workerPool ?? null;
  const allow = useMutation({
    mutationFn: async () => {
      await allowMcpHost(client, pool, blocked.host, blocked.port, String((configured.connection as { url?: string }).url ?? "").startsWith("http:"));
      if (hasProject(me, path.projectKey, "discovery.run"))
        await unwrap(client.POST("/api/v1/projects/{projectKey}/servers/{serverKey}/environments/{environmentKey}/discoveries", { params: { path } }));
    },
    onSuccess: async () => {
      notify(t("servers.allowed", { target }));
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ["discoveries", path.projectKey, path.serverKey] }),
        queryClient.invalidateQueries({ queryKey: ["servers", path.projectKey] }),
      ]);
    },
  });
  if (!hasGlobal(me, "network.manage")) return <span>{t("servers.blockedAsk", { target, pool: pool ?? "—" })}</span>;
  return (
    <>
      <span>{t("servers.blockedHere", { target })}</span>
      <span>
        <Button size="small" appearance="primary" disabled={allow.isPending} onClick={() => allow.mutate()}>{t("servers.allowAddress", { target })}</Button>
      </span>
      {allow.isError && <ErrorMessage error={allow.error} />}
    </>
  );
}

function Discovery({ projectKey, path, latest }: { projectKey: string; path: EnvPath; latest: Schemas["DiscoveryDto"] | undefined }) {
  const client = useClient();
  const { t } = useI18n();
  const styles = useStyles();
  const me = useMe().data;
  const queryClient = useQueryClient();
  const [id, setId] = useState<string | null>(null);
  const start = useMutation({
    mutationFn: () => unwrap(client.POST("/api/v1/projects/{projectKey}/servers/{serverKey}/environments/{environmentKey}/discoveries", { params: { path } })),
    onSuccess: (d) => {
      setId(d.id);
      void queryClient.invalidateQueries({ queryKey: ["discoveries", projectKey, path.serverKey] });
    },
  });
  // One started elsewhere (saving the connection fetches the tools at once) is followed here the same way.
  const following = id ?? (latest && (latest.status === "pending" || latest.status === "running") ? latest.id : null);
  const discovery = useQuery({
    queryKey: ["discovery", projectKey, following],
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/discoveries/{discoveryId}", { params: { path: { projectKey, discoveryId: following! } } })),
    enabled: !!following,
    refetchInterval: (q) => (q.state.data && ["completed", "failed"].includes(q.state.data.status) ? false : 1500),
  });
  const done = discovery.data && ["completed", "failed"].includes(discovery.data.status);
  const completed = discovery.data?.status === "completed";
  // Once, when the discovery completes (not on every render after it).
  const finished = discovery.data?.status === "completed" || discovery.data?.status === "failed";
  useEffect(() => {
    if (!finished) return;
    void queryClient.invalidateQueries({ queryKey: ["discoveries", projectKey, path.serverKey] });
    void queryClient.invalidateQueries({ queryKey: ["servers", projectKey] });   // it answered: known at once
  }, [finished, queryClient, projectKey, path.serverKey]);
  // The tools belong to the latest completed fetch, whoever started it: a short one ends before this page follows it, and
  // the list then said "no tool known" beside "5 tools fetched" until a reload.
  const latestDone = completed ? discovery.data?.id : latest?.status === "completed" ? latest.id : undefined;
  useEffect(() => {
    if (!latestDone) return;
    void queryClient.invalidateQueries({ queryKey: ["policies", projectKey, path.serverKey, path.environmentKey] });
    void queryClient.invalidateQueries({ queryKey: ["catalog", projectKey, path.serverKey, path.environmentKey] });
  }, [latestDone, queryClient, projectKey, path.serverKey, path.environmentKey]);
  if (!hasProject(me, projectKey, "discovery.run")) return null;
  const d = discovery.data;
  return (
    <div className={styles.discovery}>
      <span role="status">
        {d &&
          (d.status === "completed" ? (
            <StatusDot tone="good">{t("servers.discoveryDone", { tools: d.snapshot?.toolCount ?? 0 })}</StatusDot>
          ) : d.status === "failed" ? (
            <StatusDot tone="bad">
              {t("servers.discoveryFailed", { error: discoveryError(d.error ?? "", t) }) +
                (/\b401\b|unauthori[sz]ed|oauth-protected-resource/i.test(d.error ?? "") ? " " + t("servers.discoveryNeedsSignIn") : "")}
            </StatusDot>
          ) : (
            <StatusDot tone="info">{t("servers.discoveryRunning")}</StatusDot>
          ))}
      </span>
      <Button size="small" icon={<ArrowSync16Regular />} title={t("servers.discoverMeans")} onClick={() => start.mutate()} disabled={start.isPending || (!!following && !done)}>
        {t("servers.discover")}
      </Button>
      {start.isError && <ErrorMessage error={start.error} />}
      <WorkerWait waiting={!!following && d?.status === "pending"} onGiveUp={() => setId(null)} environment={path} />
    </div>
  );
}

/** A tool as discovery saw it: name, description and the parameters of its input schema. */
type ParameterSchema = { type?: string | string[]; description?: string; enum?: unknown[]; format?: string; items?: { type?: string } };
type CatalogTool = { name: string; description?: string; inputSchema?: { properties?: Record<string, ParameterSchema>; required?: string[] }; _meta?: Record<string, unknown> };

/** The screen part (an MCP App / widget resource) a tool's result is shown with, from the tool's _meta. */
function widgetOf(tool: CatalogTool | undefined): string | null {
  const meta = tool?._meta ?? {};
  const ui = meta.ui as { resourceUri?: unknown } | undefined;
  const uri = ui?.resourceUri ?? meta["ui/resourceUri"] ?? meta["openai/outputTemplate"];
  return typeof uri === "string" && uri.length > 0 ? uri : null;
}

/** "string", "date (string)", "list of string", "one of: a, b": what a value of the parameter looks like. */
function parameterType(schema: ParameterSchema): string {
  const type = Array.isArray(schema.type) ? schema.type.filter((x) => x !== "null").join(" | ") : (schema.type ?? "");
  if (type === "array" && schema.items?.type) return `${type}<${schema.items.type}>`;
  return schema.format ? `${type} (${schema.format})` : type || "—";
}

/**
 * "Ask AI what each tool does": a model of the project reads each tool's name, description and parameter names and proposes what
 * the tool does, with a sentence why. It calls no tool and decides nothing: the suggestions appear next to the tools,
 * where a person uses them or not.
 */
function SuggestWithAi({ projectKey, path }: { projectKey: string; path: EnvPath }) {
  const client = useClient();
  const { t, locale } = useI18n();
  const styles = useStyles();
  const queryClient = useQueryClient();
  const models = useQuery({
    queryKey: ["model-configurations", projectKey],
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/model-configurations", { params: { path: { projectKey } } })),
  });
  const active = (models.data ?? []).filter((m) => m.status === "active");
  const [model, setModel] = useState("");
  const [id, setId] = useState<string | null>(null);
  const chosen = active.some((m) => m.key === model) ? model : (active[0]?.key ?? "");
  const start = useMutation({
    mutationFn: () =>
      unwrap(client.POST("/api/v1/projects/{projectKey}/servers/{serverKey}/environments/{environmentKey}/tool-classification-suggestions", {
        params: { path }, body: { model: chosen, language: locale },
      })),
    onSuccess: (g) => setId(g.id),
  });
  const request = useQuery({
    queryKey: ["generation", projectKey, id],
    enabled: id !== null,
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/generation-requests/{id}", { params: { path: { projectKey, id: id! } } })),
    refetchInterval: (q) => (q.state.status === "error" || (q.state.data && ["completed", "failed"].includes(q.state.data.status)) ? false : 1500),
  });
  const status = id === null ? undefined : request.data?.status;
  const done = status === "completed";
  useEffect(() => {
    if (done) void queryClient.invalidateQueries({ queryKey: ["policies", projectKey, path.serverKey, path.environmentKey] });
  }, [done, queryClient, projectKey, path.serverKey, path.environmentKey]);
  const running = start.isPending || (id !== null && !request.isError && status !== "completed" && status !== "failed");
  if (models.isSuccess && active.length === 0)
    return (
      <p className={styles.note}>
        {t("servers.suggestAiNoModel")} <Link to={`/projects/${encodeURIComponent(projectKey)}/settings#models`}>{t("tests.toModelSettings")}</Link>
      </p>
    );
  return (
    <div>
      <div className={styles.toolBar}>
        {active.length > 1 && (
          <Select size="small" aria-label={t("servers.suggestAiModel")} value={chosen} onChange={(_, d) => setModel(d.value)}>
            {active.map((m) => <option key={m.key} value={m.key}>{m.key}</option>)}
          </Select>
        )}
        <Button size="small" onClick={() => { setId(null); start.mutate(); }} disabled={running || !chosen}>
          {running ? t("servers.suggestAiRunning") : t("servers.suggestAi")}
        </Button>
        <span className={styles.muted}>{t("servers.suggestAiHint")}</span>
      </div>
      <span role="status">{done && t("servers.suggestAiDone", { count: String(request.data?.result?.draftsCreated ?? 0) })}</span>
      <WorkerWait waiting={id !== null && status === "pending"} onGiveUp={() => setId(null)} environment={path} />
      {start.isError && <ErrorMessage error={start.error} />}
      {id !== null && request.isError && <ErrorMessage error={request.error} />}
      {status === "failed" && <ErrorMessage error={new Error(t("servers.suggestAiFailed", { error: request.data?.error ?? "" }))} />}
    </div>
  );
}

/** Above this many tools the list gets a search box. */
/** What the worker reports as "platform: <code>" is a refusal of the platform: said with the words the dashboard has for that code. */
export function discoveryError(error: string, t: (key: MessageKey) => string): string {
  const code = /^platform: ([a-z0-9-]+)$/.exec(error.trim())?.[1];
  if (!code) return error;
  const known = t(`problem.${code}` as MessageKey);
  return known === `problem.${code}` ? error : known;
}

const SEARCH_FROM = 8;

function ToolPolicies({ projectKey, path, latest }: { projectKey: string; path: EnvPath; latest: Schemas["DiscoveryDto"] | undefined }) {
  const client = useClient();
  const { t } = useI18n();
  const me = useMe().data;
  const queryClient = useQueryClient();
  const queryKey = ["policies", projectKey, path.serverKey, path.environmentKey];
  const policies = useQuery({
    queryKey,
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/servers/{serverKey}/environments/{environmentKey}/tool-policies", { params: { path } })),
  });
  // The tools themselves (descriptions, parameters) come from this environment's latest completed discovery.
  const catalog = useQuery({
    queryKey: ["catalog", projectKey, path.serverKey, path.environmentKey],
    queryFn: async () => {
      const discoveries = await unwrap(client.GET("/api/v1/projects/{projectKey}/servers/{serverKey}/discoveries", {
        params: { path: { projectKey, serverKey: path.serverKey }, query: { limit: 20 } },
      }));
      const latest = discoveries.find((d) => d.environment === path.environmentKey && d.status === "completed" && d.snapshot);
      if (!latest?.snapshot) return null;
      const snapshot = await unwrap(client.GET("/api/v1/projects/{projectKey}/servers/{serverKey}/catalog-snapshots/{snapshotId}", {
        params: { path: { projectKey, serverKey: path.serverKey, snapshotId: latest.snapshot.id } },
      }));
      const offered = (latest.findings as { offerings?: { resources?: { uri?: string }[] } } | null)?.offerings;
      const resources = offered ? new Set((offered.resources ?? []).map((r) => r.uri ?? "")) : null;
      return { when: latest.completedUtc, tools: snapshot.tools as unknown as CatalogTool[], resources };
    },
  });
  const change = useMutation({
    mutationFn: (p: Schemas["ToolPolicyDto"]) =>
      unwrap(
        client.PUT("/api/v1/projects/{projectKey}/servers/{serverKey}/environments/{environmentKey}/tool-policies/{toolName}", {
          params: { path: { ...path, toolName: p.toolName } },
          body: { classification: p.classification, action: p.action, blockInvalidArguments: p.blockInvalidArguments },
        }),
      ),
    // The list shows the change at once, so a second change to the same tool (say, what it does, then what happens in
    // tests) is built on the first one. Without this the second request sent the old value back and undid the first.
    onMutate: async (p) => {
      await queryClient.cancelQueries({ queryKey });
      queryClient.setQueryData<Schemas["ToolPolicyDto"][]>(queryKey, (old) => old?.map((x) => (x.toolName === p.toolName ? { ...x, ...p } : x)));
    },
    onSettled: () => queryClient.invalidateQueries({ queryKey }),
  });
  const styles = useStyles();
  const [query, setQuery] = useState("");
  const manage = hasProject(me, projectKey, "toolpolicy.manage");
  const described = (name: string) => catalog.data?.tools.find((tool) => tool.name === name);
  const all = policies.data ?? [];
  const unclassified = all.filter((p) => p.classification === "unknown").length;
  // Unclassified tools that have a suggestion (the server's own hint or an AI model's): one click takes them all over.
  const suggested = all.filter((p) => p.classification === "unknown" && p.suggestedClassification);
  const useAll = useMutation({
    mutationFn: async () => {
      for (const p of suggested) await change.mutateAsync({ ...p, classification: p.suggestedClassification! });
    },
  });
  // Deciding what a tool does is not allowing it (30 tools classified, every one still
  // blocked, and no test could give a result). Said where the decision is made, with the safe ones one click away.
  const noneCalled = all.length > 0 && all.every((p) => p.action === "block");
  const readOnlyBlocked = all.filter((p) => p.classification === "read-only" && p.action === "block");
  const [allowing, setAllowing] = useState(false);
  const [everyTool, setEveryTool] = useState(false);
  const allowReadOnly = useMutation({
    mutationFn: async () => {
      for (const p of readOnlyBlocked) await change.mutateAsync({ ...p, action: "allow" });
    },
    onSettled: () => setAllowing(false),
  });
  const q = query.trim().toLocaleLowerCase();
  // A tool the server no longer offers keeps its settings (it may come back); it goes to the end of the list and says so.
  const gone = (name: string) => !!catalog.data && !described(name);
  const matched = q ? all.filter((p) => `${p.toolName} ${described(p.toolName)?.description ?? ""}`.toLocaleLowerCase().includes(q)) : all;
  const shown = [...matched.filter((p) => !gone(p.toolName)), ...matched.filter((p) => gone(p.toolName))];
  const titleId = `tools-${path.serverKey}-${path.environmentKey}`;

  return (
    <div className={styles.column}>
      <div className={styles.toolsHead}>
        <h4 id={titleId} className={styles.groupTitle}>
          {t("servers.tools")}
        </h4>
        {all.length > 0 && (
          <span className={styles.muted}>
            {t("a.servers.toolCount", { count: all.length })}
            {unclassified > 0 && (
              <>
                {" · "}
                <Chip tone="warn">{t("a.servers.toClassify", { count: unclassified })}</Chip>
              </>
            )}
          </span>
        )}
        <span className={styles.grow} />
        {all.length > 0 && <Link to={`/projects/${encodeURIComponent(projectKey)}/catalog-impact?server=${encodeURIComponent(path.serverKey)}`}>{t("servers.listChanges")}</Link>}
        <Discovery projectKey={projectKey} path={path} latest={latest} />
      </div>
      {policies.isPending && <LoadingState rows={2} />}
      {policies.isError && <ErrorMessage error={policies.error} />}
      {policies.isSuccess && all.length === 0 && (
        <EmptyState compact icon={<Wrench20Regular />} title={t("tools.empty")}>
          {t("servers.noTools")}
        </EmptyState>
      )}
      {all.length > 0 && (
        <>
          {(noneCalled || readOnlyBlocked.length > 0) && (
            <MessageBar intent="warning" layout="multiline">
              <MessageBarBody>
                {noneCalled ? t("tools.noneCalled", { count: all.length }) : t("tools.readOnlyBlocked", { count: readOnlyBlocked.length })} {t("tools.classifyIsNotAllow")}
              </MessageBarBody>
            </MessageBar>
          )}
          {manage && readOnlyBlocked.length > 0 && (
            <div className={styles.toolBar}>
              <Button size="small" disabled={allowReadOnly.isPending} onClick={() => setAllowing(true)}>
                {t("tools.allowReadOnly", { count: readOnlyBlocked.length })}
              </Button>
            </div>
          )}
          {allowReadOnly.isError && <ErrorMessage error={allowReadOnly.error} />}
          <ConfirmDialog
            open={allowing}
            danger={false}
            busy={allowReadOnly.isPending}
            title={t("tools.allowReadOnly.title", { count: readOnlyBlocked.length })}
            confirmLabel={t("tools.allowReadOnly.confirm")}
            onConfirm={() => allowReadOnly.mutate()}
            onCancel={() => setAllowing(false)}
          >
            <p className={styles.note}>{t("tools.allowReadOnly.text")}</p>
            <ul>
              {readOnlyBlocked.slice(0, 12).map((p) => (
                <li key={p.toolName}>{p.toolName}</li>
              ))}
              {readOnlyBlocked.length > 12 && <li>{t("runCheck.more", { count: readOnlyBlocked.length - 12 })}</li>}
            </ul>
          </ConfirmDialog>
          <ToolGuide />
          {manage && <SuggestWithAi projectKey={projectKey} path={path} />}
          <AiReview policies={all} manage={manage} onUse={(p) => change.mutate({ ...p, classification: p.suggestedClassification! })} />
          {manage && suggested.length > 0 && (
            <div className={styles.toolBar}>
              <Button size="small" disabled={useAll.isPending} onClick={() => useAll.mutate()}>
                {t("servers.useAllSuggestions", { count: String(suggested.length) })}
              </Button>
              <span className={styles.muted}>{t("servers.useAllHint")}</span>
            </div>
          )}
          {useAll.isError && <ErrorMessage error={useAll.error} />}
          {all.length > SEARCH_FROM && (
            <div className={styles.toolBar}>
              <SearchBox
                size="small"
                className={styles.search}
                value={query}
                onChange={(_, d) => setQuery(d.value)}
                placeholder={t("tools.search")}
                aria-label={t("a.servers.searchTools", { server: path.serverKey, environment: path.environmentKey })}
              />
              <span className={styles.muted} aria-live="polite">
                {shown.length === all.length ? t("table.count", { count: all.length }) : t("table.countFiltered", { count: shown.length, total: all.length })}
              </span>
            </div>
          )}
          <div className={styles.table}>
            <div className={styles.tableHead} aria-hidden="true">
              <span>{t("servers.tool")}</span>
              <span>{t("servers.whatItDoes")}</span>
              <span>{t("servers.duringTests")}</span>
              <span>{t("tools.col.schema")}</span>
            </div>
            <div aria-label={t("servers.toolsFor", { server: path.serverKey, environment: path.environmentKey })} role="list">
              {(everyTool || q ? shown : shown.slice(0, TOOLS_SHOWN)).map((p) => (
                <ToolCard key={p.toolName} projectKey={projectKey} path={path} mayTry={mayTryTools(me, projectKey)} policy={p} tool={described(p.toolName)} gone={gone(p.toolName)} resources={catalog.data?.resources ?? null} manage={manage} onChange={(next) => change.mutate(next)} />
              ))}
            </div>
            {shown.length === 0 && <p className={styles.none}>{t("table.noMatch")}</p>}
          </div>
          {!everyTool && !q && shown.length > TOOLS_SHOWN && (
            <div><Button onClick={() => setEveryTool(true)}>{t("servers.showAllTools", { count: shown.length - TOOLS_SHOWN })}</Button></div>
          )}
        </>
      )}
      {change.isError && <ErrorMessage error={change.error} />}
    </div>
  );
}

/** What classification, action and the schema check mean, in plain words; folded away once read. */
/**
 * What the AI said about the tools, against what was decided: how many it agrees with, the ones it suggests for undecided tools, and every tool where it
 * thinks otherwise, with its reason and the way to take its view. Stays visible after a reload.
 */
function AiReview({ policies, manage, onUse }: { policies: Schemas["ToolPolicyDto"][]; manage: boolean; onUse: (p: Schemas["ToolPolicyDto"]) => void }) {
  const { t } = useI18n();
  const styles = useStyles();
  const read = policies.filter((p) => p.suggestionSource?.startsWith("model") && p.suggestedClassification);
  if (read.length === 0) return null;
  const agree = read.filter((p) => p.suggestedClassification === p.classification).length;
  const open = read.filter((p) => p.classification === "unknown").length;
  const differ = read.filter((p) => p.classification !== "unknown" && p.suggestedClassification !== p.classification);
  return (
    <MessageBar intent={differ.length > 0 ? "warning" : "success"} layout="multiline">
      <MessageBarBody className={styles.aiReview}>
        <strong>{t("servers.aiReview.title")}</strong>
        <span>{t("servers.aiReview.summary", { read: String(read.length), agree: String(agree) })}{open > 0 ? ` ${t("servers.aiReview.open", { count: String(open) })}` : ""}</span>
        {differ.length === 0 ? (
          <span>{t("servers.aiReview.noDiffer")}</span>
        ) : (
          <>
            <span>{t("servers.aiReview.differ", { count: String(differ.length) })}</span>
            <ul aria-label={t("servers.aiReview.differList")}>
              {differ.map((p) => (
                <li key={p.toolName}>
                  <code>{p.toolName}</code>:{" "}
                  {t("servers.aiDisagrees", { suggested: t(`servers.class.${p.suggestedClassification}` as MessageKey), decided: t(`servers.class.${p.classification}` as MessageKey) })}
                  {p.suggestionReason && <> — {p.suggestionReason}</>}{" "}
                  {manage && (
                    <Button size="small" appearance="secondary" onClick={() => onUse(p)}>
                      {t("servers.useSuggestion")}
                    </Button>
                  )}
                </li>
              ))}
            </ul>
          </>
        )}
      </MessageBarBody>
    </MessageBar>
  );
}

function ToolGuide() {
  const { t } = useI18n();
  const styles = useStyles();
  return (
    // Three short cards, one per column of the list below (the long text was hard to read).
    <details className={styles.guide}>
      <summary>{t("servers.guide.title")}</summary>
      <div className={styles.guideCards}>
        <section className={styles.guideCard} aria-labelledby="guide-what">
          <h4 id="guide-what" className={styles.guideTitle}>{t("servers.whatItDoes")}</h4>
          <p className={styles.guideLead}>{t("servers.guide.classIntro")}</p>
          <dl className={styles.guideList}>
            {(["read-only", "mutating", "external", "destructive", "unknown"] as const).map((c) => (
              <div key={c}>
                <dt>{t(`servers.class.${c}` as MessageKey)}</dt>
                <dd>{t(`servers.guide.class.${c}` as MessageKey)}</dd>
              </div>
            ))}
          </dl>
        </section>
        <section className={styles.guideCard} aria-labelledby="guide-tests">
          <h4 id="guide-tests" className={styles.guideTitle}>{t("servers.duringTests")}</h4>
          <p className={styles.guideLead}>{t("servers.guide.actionIntro")}</p>
          <dl className={styles.guideList}>
            {(["allow", "stub", "block"] as const).map((a) => (
              <div key={a}>
                <dt>{t(`servers.action.${a}` as MessageKey)}</dt>
                <dd>{t(`servers.guide.action.${a}` as MessageKey)}</dd>
              </div>
            ))}
          </dl>
        </section>
        <section className={styles.guideCard} aria-labelledby="guide-invalid">
          <h4 id="guide-invalid" className={styles.guideTitle}>{t("tools.col.schema")}</h4>
          <p className={styles.guideLead}>{t("servers.guide.invalid")}</p>
        </section>
      </div>
      <p className={styles.guideTip}>{t("servers.guide.tip")}</p>
    </details>
  );
}

/** Descriptions longer than this are folded to about two lines. */
const FOLD_AT = 140;

/** One tool in one row: what it is (description folded after a few lines), its parameters, and the decisions about it. */
function ToolCard({ projectKey, path, mayTry, policy: p, tool, gone, resources, manage, onChange }: {
  projectKey: string;
  path: EnvPath;
  /** The person may call a tool from here and read what it answers. */
  mayTry: boolean;
  policy: Schemas["ToolPolicyDto"];
  tool: CatalogTool | undefined;
  /** The server's last tool list did not have it: it was offered once, and its settings stay in case it comes back. */
  gone: boolean;
  /** The addresses of the server's resources, when the last fetch listed them: a widget not among them is said. */
  resources: Set<string> | null;
  manage: boolean;
  onChange: (next: Schemas["ToolPolicyDto"]) => void;
}) {
  const { t } = useI18n();
  const styles = useStyles();
  const [open, setOpen] = useState(false);
  const [trying, setTrying] = useState(false);
  const description = tool?.description?.trim() ?? "";
  const long = description.length > FOLD_AT;
  const params = Object.entries(tool?.inputSchema?.properties ?? {});
  const id = `tool-${p.toolName}`;
  const widget = widgetOf(tool);
  const widgetMissing = !!widget && !!resources && !resources.has(widget);
  return (
    <article className={styles.tool} aria-labelledby={id} role="listitem">
      <div className={styles.toolMain}>
        <h5 id={id} className={styles.toolName}>
          <code className={styles.toolCode}>{p.toolName}</code>
        </h5>
        {mayTry && tool && !gone && (
          <div>
            <Button size="small" icon={<Play16Regular />} aria-expanded={trying} aria-label={t("try.buttonOf", { tool: p.toolName })} onClick={() => setTrying(!trying)}>
              {t("try.button")}
            </Button>
          </div>
        )}
        {gone && <p className={styles.muted}>{t("servers.toolGone")}</p>}
        {description && (
          <p className={styles.toolText}>
            {long && !open ? `${description.slice(0, FOLD_AT).trimEnd()}…` : description}{" "}
            {long && (
              <Button appearance="transparent" size="small" onClick={() => setOpen(!open)}>
                {open ? t("servers.showLess") : t("servers.showMore")}
              </Button>
            )}
          </p>
        )}
        {widget && (
          <p className={widgetMissing ? styles.disagree : styles.params}>
            {t("servers.widget", { uri: widget })}
            {widgetMissing && <> — {t("servers.widgetMissing")}</>}
          </p>
        )}
        {p.suggestedClassification && p.classification !== "unknown" && p.suggestedClassification !== p.classification && p.suggestionSource?.startsWith("model") && (
          <p className={styles.disagree}>
            {t("servers.aiDisagrees", { suggested: t(`servers.class.${p.suggestedClassification}` as MessageKey), decided: t(`servers.class.${p.classification}` as MessageKey) })}
            {p.suggestionReason && <span> — {p.suggestionReason}</span>}
            {manage && (
              <Button size="small" appearance="secondary" onClick={() => onChange({ ...p, classification: p.suggestedClassification! })}>
                {t("servers.useSuggestion")}
              </Button>
            )}
          </p>
        )}
        {p.suggestedClassification && p.classification === "unknown" && (
          <p className={styles.suggestion}>
            {t(p.suggestionSource?.startsWith("model") ? "servers.suggestedByModel" : "servers.suggested", { classification: t(`servers.class.${p.suggestedClassification}` as MessageKey) })}
            {p.suggestionReason && <span> — {p.suggestionReason}</span>}
            {manage && (
              <Button size="small" appearance="secondary" onClick={() => onChange({ ...p, classification: p.suggestedClassification! })}>
                {t("servers.useSuggestion")}
              </Button>
            )}
          </p>
        )}
      </div>
      <Field label={{ children: t("servers.whatItDoes"), className: styles.hiddenWide }} size="small" className={styles.control}>
        <Select size="small" aria-label={t("servers.classificationOf", { tool: p.toolName })} value={p.classification} disabled={!manage}
          onChange={(_, d) => onChange({ ...p, classification: d.value })}>
          {["unknown", "read-only", "mutating", "external", "destructive"].map((c) => (
            <option key={c} value={c}>
              {t(`servers.class.${c}` as MessageKey)}
            </option>
          ))}
        </Select>
      </Field>
      <Field label={{ children: t("servers.duringTests"), className: styles.hiddenWide }} size="small" className={styles.control}>
        <Select size="small" aria-label={t("servers.actionOf", { tool: p.toolName })} value={p.action} disabled={!manage} onChange={(_, d) => onChange({ ...p, action: d.value })}>
          {["allow", "stub", "block"].map((a) => (
            <option key={a} value={a}>
              {t(`servers.action.${a}` as MessageKey)}
            </option>
          ))}
        </Select>
      </Field>
      <Checkbox
        className={styles.control}
        label={{ children: t("servers.blockInvalidLabel"), className: styles.hiddenWide }}
        aria-label={t("servers.blockInvalidOf", { tool: p.toolName })}
        checked={p.blockInvalidArguments}
        disabled={!manage}
        onChange={(_, d) => onChange({ ...p, blockInvalidArguments: !!d.checked })}
      />
      {/* One row per parameter, across the whole card under the choices (in the narrow first
          column the descriptions broke after every word). */}
      {params.length > 0 && (
        <details className={styles.fullRow}>
          <summary className={styles.params}>{t("servers.paramCount", { count: params.length })}</summary>
          <table className={styles.paramTable} aria-label={t("servers.parametersOf", { tool: p.toolName })}>
            <thead>
              <tr>
                <th scope="col">{t("servers.param.name")}</th>
                <th scope="col">{t("servers.param.type")}</th>
                <th scope="col">{t("servers.param.required")}</th>
                <th scope="col">{t("servers.param.description")}</th>
              </tr>
            </thead>
            <tbody>
              {params.map(([name, schema]) => (
                <tr key={name}>
                  <td><code>{name}</code></td>
                  <td>{parameterType(schema)}</td>
                  <td>{tool?.inputSchema?.required?.includes(name) ? t("common.yes") : t("common.no")}</td>
                  <td>{[schema.description, schema.enum?.length ? t("servers.param.oneOf", { values: schema.enum.map(String).join(", ") }) : ""].filter(Boolean).join(" ")}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </details>
      )}
      {trying && tool && (
        <TryTool projectKey={projectKey} serverKey={path.serverKey} environmentKey={path.environmentKey} policy={p} inputSchema={tool.inputSchema} onClose={() => setTrying(false)} />
      )}
    </article>
  );
}
