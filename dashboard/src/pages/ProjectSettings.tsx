import { Button, Checkbox, Field, Input, Select, makeStyles, tokens } from "@fluentui/react-components";
import { Delete16Regular, People20Regular, PersonDelete16Regular } from "@fluentui/react-icons";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useNavigate, useParams } from "react-router";
import { hasProject, unwrap, useClient, useMe, type Schemas } from "../api";
import { useI18n } from "../i18n";
import {
  Chip,
  classifications,
  ConfirmDialog,
  DataTable,
  EmptyState,
  ErrorMessage,
  Facts,
  LoadingState,
  PageHeader,
  Panel,
  Reveal,
  Section,
  useClassification,
  useFormat,
  useNotify,
  type Column,
} from "../ui";

const useStyles = makeStyles({
  fields: {
    display: "grid",
    gap: `${tokens.spacingVerticalS} ${tokens.spacingHorizontalL}`,
    gridTemplateColumns: "repeat(auto-fill, minmax(min(16rem, 100%), 1fr))",
    alignItems: "start",
  },
  form: { display: "grid", gap: tokens.spacingVerticalS },
  panelTitle: { margin: 0 },
  buttons: { display: "flex", gap: tokens.spacingHorizontalS, alignItems: "center", flexWrap: "wrap" },
  note: { margin: 0, color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200 },
  sub: { color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200 },
  danger: { border: `1px solid ${tokens.colorPaletteRedBorder1}` },
  dangerRow: { display: "flex", alignItems: "center", justifyContent: "space-between", gap: tokens.spacingHorizontalL, flexWrap: "wrap" },
  dangerText: { display: "grid", gap: "2px", minWidth: 0, flex: "1 1 24rem" },
  principal: { display: "inline-flex", alignItems: "center", gap: tokens.spacingHorizontalS },
  models: { listStyle: "none", margin: 0, padding: 0, display: "grid", gap: tokens.spacingVerticalXS },
  model: { display: "flex", gap: tokens.spacingHorizontalM, alignItems: "baseline", flexWrap: "wrap" },
});

/** A project's settings: who may work in it, what a run may spend and keep, and archiving it. */
export function ProjectSettingsPage() {
  const { projectKey = "" } = useParams();
  const client = useClient();
  const { t } = useI18n();
  const project = useQuery({ queryKey: ["project", projectKey], queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}", { params: { path: { projectKey } } })) });
  return (
    <>
      <PageHeader title={t("settings.title")} intro={t("settings.intro")} />
      {project.isPending && <LoadingState rows={6} />}
      {project.isError && <ErrorMessage error={project.error} />}
      {project.data && (
        <>
          <General project={project.data} />
          <Models project={project.data} />
          <Members projectKey={project.data.key} />
          <ExecutionPolicies projectKey={project.data.key} />
          <DeleteProject project={project.data} />
        </>
      )}
    </>
  );
}

const slug = (text: string) => text.toLowerCase().replace(/[^a-z0-9]+/g, "-").replace(/^-+|-+$/g, "").slice(0, 40);

/**
 * The AI models the project's tests may use (to write tests and to run assistant tests): chosen from the models an
 * administrator allowed for the platform. Until this section existed a model could only be set by calling the Api.
 */
function Models({ project }: { project: Schemas["ProjectDto"] }) {
  const styles = useStyles();
  const client = useClient();
  const { t } = useI18n();
  const me = useMe().data;
  const notify = useNotify();
  const queryClient = useQueryClient();
  const projectKey = project.key;
  const manage = hasProject(me, projectKey, "project.manage") && project.status !== "archived";
  const configured = useQuery({
    queryKey: ["model-configurations", projectKey],
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/model-configurations", { params: { path: { projectKey } } })),
  });
  const allowed = useQuery({ queryKey: ["allowed-models"], enabled: manage, queryFn: () => unwrap(client.GET("/api/v1/allowed-models")) });
  const choices = (allowed.data ?? []).filter((m) => m.enabled);
  const [modelId, setModelId] = useState("");
  const [key, setKey] = useState("");
  const [reasoning, setReasoning] = useState("default");
  const chosen = choices.find((m) => m.id === modelId) ?? choices[0];
  const name = key.trim() || (chosen ? slug(chosen.modelId) : "");
  const add = useMutation({
    mutationFn: () =>
      unwrap(client.POST("/api/v1/projects/{projectKey}/model-configurations", {
        params: { path: { projectKey } },
        body: { key: name, allowedModelId: chosen!.id, parameters: { temperature: 0, ...(reasoning === "default" ? {} : { reasoning }) } as never },
      })),
    onSuccess: () => {
      setKey("");
      notify(t("models.added"));
      return queryClient.invalidateQueries({ queryKey: ["model-configurations", projectKey] });
    },
  });
  const rows = configured.data ?? [];
  return (
    <Section title={t("models.title")} description={t("models.intro")} id="models">
      {configured.isPending ? <LoadingState rows={2} /> : configured.isError ? <ErrorMessage error={configured.error} /> : rows.length === 0 ? (
        <EmptyState compact title={t("models.none")} />
      ) : (
        <ul aria-label={t("models.title")} className={styles.models}>
          {rows.map((m) => {
            const current = m.versions.find((v) => v.version === m.currentVersion) ?? m.versions[0];
            return (
              <li key={m.key} className={styles.model}>
                <strong>{m.key}</strong>
                <span className={styles.sub}>{current ? `${current.providerKey} / ${current.modelId}` : ""}</span>
                {m.status !== "active" && <Chip tone="neutral">{m.status}</Chip>}
              </li>
            );
          })}
        </ul>
      )}
      {manage && allowed.data && choices.length === 0 && <p className={styles.note}>{t("models.noneAllowed")}</p>}
      {manage && chosen && (
        <Reveal label={t("models.new")} open={configured.isSuccess && rows.length === 0}>
          <Panel labelledBy="models-add-title">
            <h3 id="models-add-title" className={styles.panelTitle}>{t("models.addTitle")}</h3>
            <form className={styles.form} aria-label={t("models.addTitle")} onSubmit={(e) => { e.preventDefault(); add.mutate(); }}>
              <div className={styles.fields}>
                <Field label={t("models.model")} hint={t("models.modelHint")}>
                  <Select value={chosen.id} onChange={(_, d) => setModelId(d.value)}>
                    {choices.map((m) => <option key={m.id} value={m.id}>{m.providerKey} / {m.modelId}</option>)}
                  </Select>
                </Field>
                <Field label={t("models.name")} hint={t("models.nameHint")}>
                  <Input value={key} placeholder={slug(chosen.modelId)} onChange={(_, d) => setKey(d.value)} />
                </Field>
                <Field label={t("models.reasoning")} hint={t("models.reasoningHint")}>
                  <Select value={reasoning} onChange={(_, d) => setReasoning(d.value)}>
                    <option value="default">{t("models.reasoning.default")}</option>
                    <option value="off">{t("models.reasoning.off")}</option>
                    <option value="on">{t("models.reasoning.on")}</option>
                  </Select>
                </Field>
              </div>
              <div className={styles.buttons}>
                <Button type="submit" appearance="primary" disabled={add.isPending || !name}>{t("models.add")}</Button>
              </div>
              {add.isError && <ErrorMessage error={add.error} />}
            </form>
          </Panel>
        </Reveal>
      )}
    </Section>
  );
}

/** The project's name, data class and owning team (a team can be deleted once no project belongs to it). */
function General({ project }: { project: Schemas["ProjectDto"] }) {
  const styles = useStyles();
  const client = useClient();
  const { t } = useI18n();
  const me = useMe().data;
  const queryClient = useQueryClient();
  const classificationName = useClassification();
  const [name, setName] = useState(project.name);
  const [classification, setClassification] = useState(project.dataClassification);
  const [team, setTeam] = useState(project.teamKey);
  const manage = hasProject(me, project.key, "project.manage");
  const teams = useQuery({
    queryKey: ["member-candidates", project.key, ""],
    enabled: manage,
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/member-candidates", { params: { path: { projectKey: project.key }, query: { search: "" } } })),
  });
  const save = useMutation({
    mutationFn: () =>
      unwrap(client.PUT("/api/v1/projects/{projectKey}", {
        params: { path: { projectKey: project.key } }, headers: { "If-Match": project.etag },
        body: { name: name.trim(), dataClassification: classification, teamKey: team === project.teamKey ? null : team },
      })),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: ["project", project.key] }),
  });
  if (!manage || project.status === "archived") return null;
  const teamKeys = [...new Set([project.teamKey, ...(teams.data?.teams ?? [])])].sort();
  return (
    <Section first id="general">
      <Panel label={t("settings.general")}>
        <form className={styles.form} aria-label={t("settings.general")} onSubmit={(e) => { e.preventDefault(); save.mutate(); }}>
          <div className={styles.fields}>
            <Field label={t("settings.projectName")} required>
              <Input value={name} onChange={(_, d) => setName(d.value)} />
            </Field>
            <Field label={t("settings.dataClassification")}>
              <Select value={classification} onChange={(_, d) => setClassification(d.value)}>
                {classifications.map((c) => <option key={c} value={c}>{classificationName(c)}</option>)}
              </Select>
            </Field>
            <Field label={t("settings.team")} hint={t("settings.teamHint")}>
              <Select value={team} onChange={(_, d) => setTeam(d.value)}>
                {teamKeys.map((k) => <option key={k} value={k}>{k}</option>)}
              </Select>
            </Field>
          </div>
          <div className={styles.buttons}>
            <Button type="submit" appearance="primary" disabled={save.isPending || !name.trim()}>{t("settings.saveGeneral")}</Button>
            {save.isSuccess && <span className={styles.note}>{t("settings.saved")}</span>}
          </div>
          {save.isError && <ErrorMessage error={save.error} />}
        </form>
      </Panel>
    </Section>
  );
}

/**
 * Who may do what in this project: people and teams with a project role. Adding needs members.manage and never grants
 * more than one's own role (the Api refuses that). Removing someone asks first.
 */
function Members({ projectKey }: { projectKey: string }) {
  const client = useClient();
  const { t } = useI18n();
  const f = useFormat();
  const { formatDateTime } = useI18n();
  const styles = useStyles();
  const notify = useNotify();
  const me = useMe().data;
  const queryClient = useQueryClient();
  const path = { projectKey };
  const manage = hasProject(me, projectKey, "members.manage");
  const members = useQuery({ queryKey: ["members", projectKey], queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/members", { params: { path } })) });
  const roles = useQuery({ queryKey: ["roles"], queryFn: () => unwrap(client.GET("/api/v1/roles")) });
  const [search, setSearch] = useState("");
  const [who, setWho] = useState("");
  const [role, setRole] = useState("viewer");
  const [removing, setRemoving] = useState<Schemas["RoleAssignmentDto"] | null>(null);
  const candidates = useQuery({
    queryKey: ["member-candidates", projectKey, search],
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/member-candidates", { params: { path, query: { search } } })),
    enabled: manage,
  });
  const grant = useMutation({
    mutationFn: () =>
      unwrap(client.POST("/api/v1/projects/{projectKey}/members", {
        params: { path },
        body: who.startsWith("team:") ? { role, userId: null, teamKey: who.slice(5) } : { role, userId: who.slice(5), teamKey: null },
      })),
    onSuccess: async () => {
      setWho("");
      notify(t("a.settings.memberAdded"));
      await queryClient.invalidateQueries({ queryKey: ["members", projectKey] });
    },
  });
  const revoke = useMutation({
    mutationFn: (assignmentId: string) => unwrap(client.DELETE("/api/v1/projects/{projectKey}/members/{assignmentId}", { params: { path: { projectKey, assignmentId } } })),
    onSuccess: async () => {
      setRemoving(null);
      await queryClient.invalidateQueries({ queryKey: ["members", projectKey] });
    },
  });
  const projectRoles = roles.data?.filter((r) => r.scope === "project") ?? [];
  const roleName = (key: string) => roles.data?.find((r) => r.key === key)?.name ?? key;
  const whoOf = (m: Schemas["RoleAssignmentDto"]) => m.userName ?? m.teamKey ?? "";

  const columns: Column<Schemas["RoleAssignmentDto"]>[] = [
    {
      key: "principal",
      header: t("project.principal"),
      sort: (m) => whoOf(m),
      cell: (m) =>
        m.userName ? (
          m.userName
        ) : (
          <span className={styles.principal}>
            <Chip tone="neutral">{t("project.team")}</Chip>
            {m.teamKey}
          </span>
        ),
    },
    { key: "role", header: t("project.role"), sort: (m) => roleName(m.role), cell: (m) => roleName(m.role) },
    {
      key: "granted",
      header: t("a.settings.granted"),
      sort: (m) => m.grantedUtc,
      cell: (m) => <span title={formatDateTime(m.grantedUtc)}>{f.relative(m.grantedUtc)}</span>,
      minor: true,
    },
    ...(manage
      ? [
          {
            key: "actions",
            header: t("workers.actions"),
            align: "end" as const,
            cell: (m: Schemas["RoleAssignmentDto"]) => (
              <Button size="small" appearance="subtle" icon={<PersonDelete16Regular />} onClick={() => setRemoving(m)} aria-label={t("project.removeMember", { who: whoOf(m) })}>
                {t("project.remove")}
              </Button>
            ),
          },
        ]
      : []),
  ];

  return (
    <Section title={t("project.members")} description={t("project.membersIntro")} id="members">
      {members.isPending && <LoadingState rows={3} />}
      {members.isError && <ErrorMessage error={members.error} />}
      {members.data && (
        <DataTable
          rows={members.data}
          columns={columns}
          rowKey={(m) => m.id}
          label={t("project.members")}
          search={members.data.length > 8 ? (m) => `${whoOf(m)} ${roleName(m.role)}` : undefined}
          searchLabel={t("a.settings.searchMembers")}
          initialSort={{ key: "principal", dir: "ascending" }}
          empty={
            <EmptyState compact icon={<People20Regular />} title={t("a.settings.noMembers")}>
              {t("a.settings.noMembersText")}
            </EmptyState>
          }
        />
      )}
      {revoke.isError && <ErrorMessage error={revoke.error} />}
      {manage && (
        <Reveal label={t("project.newMember")}>
          <Panel labelledBy="member-add-title">
            <h3 id="member-add-title" className={styles.panelTitle}>
              {t("project.addMember")}
            </h3>
            <form
              className={styles.form}
              aria-label={t("project.addMember")}
              onSubmit={(e) => {
                e.preventDefault();
                grant.mutate();
              }}
            >
              <div className={styles.fields}>
                <Field label={t("project.searchPeople")} hint={t("project.searchHint")}>
                  <Input value={search} onChange={(_, d) => setSearch(d.value)} />
                </Field>
                <Field label={t("project.personOrTeam")}>
                  <Select value={who} onChange={(_, d) => setWho(d.value)}>
                    <option value="">{t("project.choose")}</option>
                    {candidates.data?.users.map((u) => (
                      <option key={u.id} value={`user:${u.id}`}>
                        {u.displayName}
                        {u.email ? ` (${u.email})` : ""}
                      </option>
                    ))}
                    {candidates.data?.teams.map((team) => (
                      <option key={team} value={`team:${team}`}>
                        {t("project.team")}: {team}
                      </option>
                    ))}
                  </Select>
                </Field>
                <Field label={t("project.role")}>
                  <Select value={role} onChange={(_, d) => setRole(d.value)}>
                    {projectRoles.map((r) => (
                      <option key={r.key} value={r.key}>
                        {r.name}
                      </option>
                    ))}
                  </Select>
                </Field>
              </div>
              <p className={styles.note}>{t("project.notListed")}</p>
              {grant.isError && <ErrorMessage error={grant.error} />}
              <div className={styles.buttons}>
                <Button type="submit" appearance="primary" disabled={!who || grant.isPending}>
                  {t("project.addMember")}
                </Button>
              </div>
            </form>
          </Panel>
        </Reveal>
      )}
      <ConfirmDialog
        open={removing !== null}
        title={t("a.settings.removeTitle", { who: removing ? whoOf(removing) : "" })}
        confirmLabel={t("project.remove")}
        busy={revoke.isPending}
        onConfirm={() => removing && revoke.mutate(removing.id)}
        onCancel={() => {
          setRemoving(null);
          revoke.reset();
        }}
      >
        {t("a.settings.removeText", { role: removing ? roleName(removing.role) : "" })}
      </ConfirmDialog>
    </Section>
  );
}

/**
 * Deleting takes the project away for good, after its key is typed again; needs project.manage. There is no archiving
 * here.
 */
function DeleteProject({ project }: { project: Schemas["ProjectDto"] }) {
  const client = useClient();
  const { t } = useI18n();
  const styles = useStyles();
  const me = useMe().data;
  const navigate = useNavigate();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [deleting, setDeleting] = useState(false);
  const [typed, setTyped] = useState("");
  const remove = useMutation({
    mutationFn: () => unwrap(client.DELETE("/api/v1/projects/{projectKey}", { params: { path: { projectKey: project.key }, query: { confirm: typed.trim() } } })),
    onSuccess: async () => {
      setDeleting(false);
      notify(t("project.deleted", { name: project.name }));
      await queryClient.invalidateQueries({ queryKey: ["projects"] });
      await queryClient.invalidateQueries({ queryKey: ["me"] });
      navigate("/");
    },
  });
  if (!hasProject(me, project.key, "project.manage")) return null;
  return (
    <Section title={t("a.settings.dangerZone")} id="delete">
      <Panel className={styles.danger} labelledBy="delete-title">
        <div className={styles.dangerRow}>
          <div className={styles.dangerText}>
            <h3 id="delete-title" className={styles.panelTitle}>
              {t("project.deleteTitle")}
            </h3>
            <p className={styles.note}>{t("project.deleteIntro")}</p>
          </div>
          <Button icon={<Delete16Regular />} onClick={() => { setTyped(""); setDeleting(true); }}>
            {t("project.delete")}
          </Button>
        </div>
      </Panel>
      <ConfirmDialog
        open={deleting}
        title={t("project.deleteConfirmTitle", { name: project.name })}
        confirmLabel={t("project.deleteNow")}
        busy={remove.isPending || typed.trim() !== project.key}
        onConfirm={() => remove.mutate()}
        onCancel={() => {
          setDeleting(false);
          remove.reset();
        }}
      >
        <p>{t("project.deleteConfirm")}</p>
        <Field label={t("project.deleteType", { key: project.key })}>
          <Input value={typed} onChange={(_, d) => setTyped(d.value)} autoComplete="off" />
        </Field>
        {remove.isError && <ErrorMessage error={remove.error} />}
      </ConfirmDialog>
    </Section>
  );
}

/** The currencies AI services bill in; a code stored before the list existed is kept as an option. */
const currencies = ["TRY", "USD", "EUR", "GBP", "CHF", "JPY", "CNY", "CAD", "AUD", "SEK", "NOK", "DKK", "PLN", "AED", "SAR", "QAR", "INR", "KRW"];

/**
 * Execution policies (OQ-13, DATABASE-DESIGN §9): raw capture share and budgets. Everyone who may read the project sees
 * them — they shape every run — and project.manage changes them.
 */
function ExecutionPolicies({ projectKey }: { projectKey: string }) {
  const { t, locale } = useI18n();
  const styles = useStyles();
  const notify = useNotify();
  const client = useClient();
  const queryClient = useQueryClient();
  const me = useMe().data;
  const editable = hasProject(me, projectKey, "project.manage");
  // Chosen from a list, not typed; names in the reader's language: "Türk lirası (TRY)".
  const currencyName = (code: string) => new Intl.DisplayNames(locale === "tr" ? "tr-TR" : "en-GB", { type: "currency" }).of(code) ?? code;
  const settings = useQuery({
    queryKey: ["project-settings", projectKey],
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/settings", { params: { path: { projectKey } } })),
  });
  const [form, setForm] = useState<{ percent: string; tokens: string; cost: string; currency: string; instructions: boolean } | null>(null);
  const save = useMutation({
    mutationFn: (body: Schemas["ProjectSettingsDto"]) => unwrap(client.PUT("/api/v1/projects/{projectKey}/settings", { params: { path: { projectKey } }, body })),
    onSuccess: (saved) => {
      queryClient.setQueryData(["project-settings", projectKey], saved);
      setForm(null);
      notify(t("a.settings.policiesSaved"));
    },
  });
  const s = settings.data;
  const told = (s?.serverInstructions ?? "prepend") !== "ignore";
  const current = s && (form ?? { percent: String(s.rawCapturePercent), tokens: s.tokenBudgetPerExecution?.toString() ?? "", cost: s.costBudgetPerExecution?.toString() ?? "", currency: s.currency, instructions: told });
  // The section appears with its values, not empty while they load.
  if (settings.isPending) return <LoadingState rows={2} />;
  return (
    <Section title={t("policies.title")} description={t("a.settings.policiesIntro")} id="policies">
      {settings.isError && <ErrorMessage error={settings.error} />}
      {s && !editable && (
        <Facts
          items={[
            [t("policies.captureField"), t("policies.capture", { percent: s.rawCapturePercent })],
            [t("policies.tokenField"), s.tokenBudgetPerExecution == null ? t("policies.noTokenBudget") : t("policies.tokenBudget", { tokens: s.tokenBudgetPerExecution })],
            [t("policies.costField"), s.costBudgetPerExecution == null ? t("policies.noCostBudget") : t("policies.costBudget", { cost: s.costBudgetPerExecution, currency: s.currency })],
            [t("policies.instructionsField"), told ? t("common.yes") : t("common.no")],
          ]}
        />
      )}
      {s && current && editable && (
        <Panel as="div">
          <form
            className={styles.form}
            aria-label={t("policies.title")}
            onSubmit={(e) => {
              e.preventDefault();
              save.mutate({
                rawCapturePercent: Number(current.percent),
                tokenBudgetPerExecution: current.tokens.trim() ? Number(current.tokens) : null,
                costBudgetPerExecution: current.cost.trim() ? Number(current.cost) : null,
                currency: current.currency,
                serverInstructions: current.instructions ? "prepend" : "ignore",
              });
            }}
          >
            <div className={styles.fields}>
              <Field label={t("policies.captureField")} hint={t("policies.captureHint")}>
                <Input type="number" min={0} max={100} value={current.percent} contentAfter={<span className={styles.sub}>%</span>} onChange={(_, d) => setForm({ ...current, percent: d.value })} />
              </Field>
              <Field label={t("policies.tokenField")} hint={t("policies.emptyNoLimit")}>
                <Input type="number" min={1} value={current.tokens} onChange={(_, d) => setForm({ ...current, tokens: d.value })} />
              </Field>
              <Field label={t("policies.costField")} hint={t("policies.emptyNoLimit")}>
                <Input type="number" min={0} step={0.01} value={current.cost} onChange={(_, d) => setForm({ ...current, cost: d.value })} />
              </Field>
              <Field label={t("policies.instructionsField")} hint={t("policies.instructionsHint")}>
                <Checkbox checked={current.instructions} label={t("policies.instructionsLabel")} onChange={(_, d) => setForm({ ...current, instructions: !!d.checked })} />
              </Field>
              <Field label={t("policies.currency")}>
                <Select value={current.currency} onChange={(_, d) => setForm({ ...current, currency: d.value })}>
                  {[...new Set([...currencies, current.currency])].map((code) => (
                    <option key={code} value={code}>
                      {currencyName(code)} ({code})
                    </option>
                  ))}
                </Select>
              </Field>
            </div>
            {save.isError && <ErrorMessage error={save.error} />}
            <div className={styles.buttons}>
              <Button type="submit" appearance="primary" disabled={form === null || save.isPending}>
                {t("policies.save")}
              </Button>
              {form !== null && <Button onClick={() => setForm(null)}>{t("common.cancel")}</Button>}
            </div>
          </form>
        </Panel>
      )}
    </Section>
  );
}
