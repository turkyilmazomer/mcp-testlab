import { Button, Field, Input, MessageBar, MessageBarBody, SearchBox, Select, makeStyles, tokens } from "@fluentui/react-components";
import { Dismiss12Regular, Person20Regular } from "@fluentui/react-icons";
import { keepPreviousData, useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState, type FormEvent } from "react";
import { unwrap, useClient, type Schemas } from "../api";
import { useI18n } from "../i18n";
import {
  Chip,
  ConfirmDialog,
  DataTable,
  EmptyState,
  ErrorMessage,
  LoadingState,
  PageHeader,
  Panel,
  Reveal,
  Section,
  StatusDot,
  useFormat,
  useNotify,
  type Column,
} from "../ui";

/** The Api returns at most this many people per request; the search finds the others. */
const LIMIT = 50;

const useStyles = makeStyles({
  formTitle: { margin: 0, fontSize: tokens.fontSizeBase300, fontWeight: tokens.fontWeightSemibold },
  formIntro: { margin: 0, color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200 },
  fields: {
    display: "grid",
    gap: `${tokens.spacingVerticalS} ${tokens.spacingHorizontalM}`,
    gridTemplateColumns: "repeat(3, minmax(0, 1fr)) auto",
    alignItems: "start",
    "@media (max-width: 900px)": { gridTemplateColumns: "minmax(0, 1fr)" },
  },
  submit: { marginBlockStart: "22px", justifySelf: "start" },
  secret: { fontFamily: tokens.fontFamilyMonospace, fontSize: tokens.fontSizeBase400 },
  search: { minWidth: "16rem", flex: "0 1 22rem" },
  person: { display: "grid", lineHeight: tokens.lineHeightBase200 },
  personName: { fontWeight: tokens.fontWeightMedium },
  sub: { color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200 },
  roles: { display: "flex", flexWrap: "wrap", alignItems: "center", gap: tokens.spacingHorizontalXS },
  role: { display: "inline-flex", alignItems: "center", gap: "2px" },
  roleSelect: { minWidth: "9rem" },
  rowActions: { display: "inline-flex", gap: tokens.spacingHorizontalXS, justifyContent: "flex-end" },
  stack: { display: "grid", gap: tokens.spacingVerticalM },
  block: { marginBlockStart: tokens.spacingVerticalL },
});

type Confirm = { kind: "disable"; user: Schemas["UserDto"] } | { kind: "role"; user: Schemas["UserDto"]; assignmentId: string; role: string };

/**
 * People (SECURITY §3): people from the identity provider appear after their first sign-in; built-in local accounts
 * (when enabled) are created here with a temporary password. Here people get platform-wide roles, are disabled (which
 * ends their sessions and tokens) or — local accounts — get a new temporary password. Project roles are given on the
 * project page.
 */
export function UsersPage() {
  const client = useClient();
  const { t, formatDateTime } = useI18n();
  const f = useFormat();
  const styles = useStyles();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [search, setSearch] = useState("");
  const [confirm, setConfirm] = useState<Confirm | null>(null);
  const fetchUsers = (term: string) => unwrap(client.GET("/api/v1/users", { params: { query: { search: term || undefined, limit: LIMIT } } }));
  const users = useQuery({ queryKey: ["users", search], queryFn: () => fetchUsers(search), placeholderData: keepPreviousData });
  const assignments = useQuery({ queryKey: ["role-assignments"], queryFn: () => unwrap(client.GET("/api/v1/role-assignments")) });
  const roles = useQuery({ queryKey: ["roles"], queryFn: () => unwrap(client.GET("/api/v1/roles")) });
  const refresh = () => queryClient.invalidateQueries({ queryKey: ["role-assignments"] });
  const toggle = useMutation({
    mutationFn: ({ id, enable }: { id: string; enable: boolean }) =>
      unwrap(client.POST(enable ? "/api/v1/users/{userId}/enable" : "/api/v1/users/{userId}/disable", { params: { path: { userId: id } } })),
    onSuccess: async () => {
      setConfirm(null);
      await queryClient.invalidateQueries({ queryKey: ["users"] });
    },
  });
  const grant = useMutation({
    mutationFn: ({ userId, role }: { userId: string; role: string }) => unwrap(client.POST("/api/v1/role-assignments", { body: { role, userId, teamKey: null } })),
    onSuccess: refresh,
  });
  const revoke = useMutation({
    mutationFn: (assignmentId: string) => unwrap(client.DELETE("/api/v1/role-assignments/{assignmentId}", { params: { path: { assignmentId } } })),
    onSuccess: async () => {
      setConfirm(null);
      await refresh();
    },
  });
  const globalRoles = roles.data?.filter((r) => r.scope === "global") ?? [];
  const roleName = (key: string) => roles.data?.find((r) => r.key === key)?.name ?? key;
  const of = (u: Schemas["UserDto"]) => assignments.data?.filter((a) => a.userId === u.id && !a.projectKey) ?? [];
  const options = useQuery({ queryKey: ["sign-in-options"], queryFn: () => unwrap(client.GET("/bff/sign-in-options")) });
  const local = options.data?.localAccounts ?? false;
  const [issued, setIssued] = useState<Schemas["TemporaryPassword"] | null>(null);
  const reset = useMutation({
    mutationFn: (userId: string) => unwrap(client.POST("/api/v1/users/{userId}/password-reset", { params: { path: { userId } } })),
    onSuccess: setIssued,
  });

  const columns: Column<Schemas["UserDto"]>[] = [
    {
      key: "name",
      header: t("projects.name"),
      sort: (u) => u.displayName,
      cell: (u) => (
        <span className={styles.person}>
          <span className={styles.personName}>{u.displayName}</span>
          {u.email && <span className={styles.sub}>{u.email}</span>}
        </span>
      ),
    },
    {
      key: "signIn",
      header: t("users.signIn"),
      sort: (u) => (u.userName ? `1${u.userName}` : "0"),
      cell: (u) => (u.userName ? t("users.localAccount", { user: u.userName }) : t("users.fromIdp")),
      minor: true,
    },
    {
      key: "status",
      header: t("users.status"),
      sort: (u) => u.status,
      cell: (u) => <StatusDot tone={u.status === "active" ? "good" : "neutral"}>{u.status === "active" ? t("users.active") : t("users.disabled")}</StatusDot>,
    },
    {
      key: "login",
      header: t("users.lastLogin"),
      sort: (u) => u.lastLoginUtc,
      cell: (u) => (u.lastLoginUtc ? <span title={formatDateTime(u.lastLoginUtc)}>{f.relative(u.lastLoginUtc)}</span> : <span className={styles.sub}>{t("users.never")}</span>),
      minor: true,
    },
    {
      key: "roles",
      header: t("users.platformRoles"),
      wrap: true,
      cell: (u) => {
        const held = of(u);
        const offered = globalRoles.filter((r) => !held.some((a) => a.role === r.key));
        return (
          <span className={styles.roles}>
            {held.map((a) => (
              <span key={a.id} className={styles.role}>
                <Chip tone="info">{roleName(a.role)}</Chip>
                <Button
                  size="small"
                  appearance="subtle"
                  icon={<Dismiss12Regular />}
                  aria-label={t("users.revokeRole", { role: roleName(a.role), name: u.displayName })}
                  title={t("users.revokeRole", { role: roleName(a.role), name: u.displayName })}
                  onClick={() => setConfirm({ kind: "role", user: u, assignmentId: a.id, role: roleName(a.role) })}
                />
              </span>
            ))}
            {offered.length > 0 && (
              <Select
                size="small"
                className={styles.roleSelect}
                aria-label={t("users.grantRole", { name: u.displayName })}
                value=""
                onChange={(_, d) => d.value && grant.mutate({ userId: u.id, role: d.value })}
              >
                <option value="">{t("users.addRole")}</option>
                {offered.map((r) => (
                  <option key={r.key} value={r.key}>
                    {r.name}
                  </option>
                ))}
              </Select>
            )}
          </span>
        );
      },
    },
    {
      key: "actions",
      header: t("workers.actions"),
      align: "end",
      cell: (u) => (
        <span className={styles.rowActions}>
          {local && u.userName && (
            <Button size="small" appearance="subtle" onClick={() => reset.mutate(u.id)} aria-label={t("users.resetFor", { name: u.displayName })}>
              {t("users.reset")}
            </Button>
          )}
          <Button
            size="small"
            appearance="subtle"
            aria-label={t(u.status === "active" ? "users.disableNamed" : "users.enableNamed", { name: u.displayName })}
            onClick={() => (u.status === "active" ? setConfirm({ kind: "disable", user: u }) : toggle.mutate({ id: u.id, enable: true }))}
          >
            {u.status === "active" ? t("users.disable") : t("users.enable")}
          </Button>
        </span>
      ),
    },
  ];

  return (
    <>
      <PageHeader title={t("users.title")} intro={t("users.intro")} />
      {!local && (
        <MessageBar intent="info" layout="multiline">
          <MessageBarBody>{t("users.howToAdd")}</MessageBarBody>
        </MessageBar>
      )}

      {local && (
        <Reveal label={t("users.newLocal")}>
          <CreateLocalUser onCreated={setIssued} />
        </Reveal>
      )}
      {issued && (
        <MessageBar intent="success" role="status" layout="multiline">
          <MessageBarBody>
            {t("users.temporaryPassword", { user: issued.userName })} <strong className={styles.secret}>{issued.password}</strong>
            <div>{t("users.temporaryPasswordHint")}</div>
          </MessageBarBody>
        </MessageBar>
      )}

      <Section title={t("users.people")} id="people">
        <div className={styles.stack}>
          {(users.isError || toggle.isError || grant.isError || revoke.isError || reset.isError) && (
            <ErrorMessage error={users.error ?? toggle.error ?? grant.error ?? revoke.error ?? reset.error} />
          )}
          {users.isPending ? (
            <LoadingState rows={4} />
          ) : (
            users.data && (
              <DataTable
                rows={users.data}
                columns={columns}
                rowKey={(u) => u.id}
                label={t("users.title")}
                initialSort={{ key: "name", dir: "ascending" }}
                filters={
                  <SearchBox
                    size="small"
                    className={styles.search}
                    value={search}
                    onChange={(_, d) => setSearch(d.value)}
                    placeholder={t("users.search")}
                    aria-label={t("users.search")}
                  />
                }
                footer={users.data.length >= LIMIT ? <span className={styles.sub}>{t("users.limited", { count: LIMIT })}</span> : undefined}
                empty={
                  search ? undefined : (
                    <EmptyState icon={<Person20Regular />} title={t("users.none")}>
                      {t("users.noneText")}
                    </EmptyState>
                  )
                }
              />
            )
          )}
        </div>
      </Section>

      <ConfirmDialog
        open={confirm?.kind === "disable"}
        title={t("users.disableTitle", { name: confirm?.user.displayName ?? "" })}
        confirmLabel={t("users.disable")}
        busy={toggle.isPending}
        onConfirm={() => confirm && toggle.mutate({ id: confirm.user.id, enable: false })}
        onCancel={() => setConfirm(null)}
      >
        {t("users.disableText")}
      </ConfirmDialog>
      <ConfirmDialog
        open={confirm?.kind === "role"}
        title={confirm?.kind === "role" ? t("users.revokeRole", { role: confirm.role, name: confirm.user.displayName }) : ""}
        confirmLabel={t("project.remove")}
        busy={revoke.isPending}
        onConfirm={() => {
          if (confirm?.kind !== "role") return;
          const { role, user } = confirm;
          revoke.mutate(confirm.assignmentId, { onSuccess: () => notify(t("users.roleRemoved", { role, name: user.displayName })) });
        }}
        onCancel={() => setConfirm(null)}
      >
        {t("users.revokeRoleText")}
      </ConfirmDialog>
    </>
  );
}

/** A built-in local account: the temporary password is shown once and must be changed at the first sign-in. */
function CreateLocalUser({ onCreated }: { onCreated: (password: Schemas["TemporaryPassword"]) => void }) {
  const client = useClient();
  const { t } = useI18n();
  const styles = useStyles();
  const queryClient = useQueryClient();
  const [userName, setUserName] = useState("");
  const [displayName, setDisplayName] = useState("");
  const [email, setEmail] = useState("");
  const create = useMutation({
    mutationFn: () => unwrap(client.POST("/api/v1/users/local", { body: { userName, displayName, email: email || null } })),
    onSuccess: async (created) => {
      onCreated(created);
      setUserName("");
      setDisplayName("");
      setEmail("");
      await queryClient.invalidateQueries({ queryKey: ["users"] });
    },
  });
  const submit = (e: FormEvent) => {
    e.preventDefault();
    create.mutate();
  };
  return (
    <Panel labelledBy="new-user-title">
      <h2 id="new-user-title" className={styles.formTitle}>
        {t("users.newLocal")}
      </h2>
      <p className={styles.formIntro}>{t("users.newLocalIntro")}</p>
      <form className={styles.fields} onSubmit={submit} aria-label={t("users.newLocal")}>
        <Field label={t("signIn.userName")} required hint={t("users.userNameHint")}>
          <Input value={userName} onChange={(_, d) => setUserName(d.value)} />
        </Field>
        <Field label={t("users.displayName")} required>
          <Input value={displayName} onChange={(_, d) => setDisplayName(d.value)} />
        </Field>
        <Field label={t("users.email")}>
          <Input type="email" value={email} onChange={(_, d) => setEmail(d.value)} />
        </Field>
        <Button type="submit" appearance="primary" className={styles.submit} disabled={create.isPending || !userName || !displayName}>
          {t("users.create")}
        </Button>
      </form>
      {create.isError && <ErrorMessage error={create.error} />}
    </Panel>
  );
}

