import { Button, Field, Input, MessageBar, MessageBarBody, Select, makeStyles, tokens } from "@fluentui/react-components";
import { People20Regular } from "@fluentui/react-icons";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState, type FormEvent } from "react";
import { hasGlobal, unwrap, useClient, useMe, type Schemas } from "../api";
import { useI18n } from "../i18n";
import type { MessageKey } from "../messages";
import { Code, ConfirmDialog, DataTable, EmptyState, ErrorMessage, LoadingState, PageHeader, Panel, Reveal, Section, type Column } from "../ui";

const useStyles = makeStyles({
  split: {
    display: "grid",
    gap: tokens.spacingHorizontalL,
    gridTemplateColumns: "minmax(0, 1fr) minmax(16rem, 20rem)",
    alignItems: "start",
    marginBlockStart: tokens.spacingVerticalXXL,
    "@media (max-width: 1000px)": { gridTemplateColumns: "minmax(0, 1fr)" },
  },
  form: { display: "grid", gap: tokens.spacingVerticalS },
  formTitle: { margin: 0, fontSize: tokens.fontSizeBase300, fontWeight: tokens.fontWeightSemibold },
  submit: { justifySelf: "start" },
  muted: { color: tokens.colorNeutralForeground3 },
  rowActions: { display: "flex", gap: tokens.spacingHorizontalXS, justifyContent: "flex-end", flexWrap: "wrap" },
  // Fields with and without a hint line side by side: aligned at their labels; the buttons line up with the boxes.
  add: { display: "flex", gap: tokens.spacingHorizontalS, alignItems: "start", flexWrap: "wrap", marginBlockStart: tokens.spacingVerticalM, "& > button": { marginBlockStart: "22px" } },
  addField: { flex: "1 1 14rem", maxWidth: "24rem" },
  text: { margin: 0, color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200 },
});

/** Teams own projects; a team mapped to an identity-provider group gets its members from that group. */
export function TeamsPage() {
  const client = useClient();
  const { t } = useI18n();
  const styles = useStyles();
  const queryClient = useQueryClient();
  const [key, setKey] = useState("");
  const [name, setName] = useState("");
  const [open, setOpen] = useState<string | null>(null);
  const teams = useQuery({ queryKey: ["teams"], queryFn: () => unwrap(client.GET("/api/v1/teams")) });
  const create = useMutation({
    mutationFn: () => unwrap(client.POST("/api/v1/teams", { body: { key, name, externalGroupId: null } })),
    onSuccess: async () => {
      setKey("");
      setName("");
      await queryClient.invalidateQueries({ queryKey: ["teams"] });
    },
  });

  const submit = (e: FormEvent) => {
    e.preventDefault();
    create.mutate();
  };

  const list = teams.data ?? [];
  const columns: Column<Schemas["TeamDto"]>[] = [
    { key: "key", header: t("teams.key"), sort: (x) => x.key, cell: (x) => <Code plain>{x.key}</Code> },
    { key: "name", header: t("teams.name"), sort: (x) => x.name, cell: (x) => x.name },
    {
      key: "group",
      header: t("teams.group"),
      sort: (x) => x.externalGroupId,
      cell: (x) => (x.externalGroupId ? <Code plain>{x.externalGroupId}</Code> : <span className={styles.muted}>{t("teams.noGroup")}</span>),
      minor: true,
    },
    { key: "members", header: t("teams.members"), align: "end", sort: (x) => x.memberCount, cell: (x) => x.memberCount },
    { key: "actions", header: t("teams.actions"), align: "end", cell: (x) => (
        <span className={styles.rowActions}>
          <Button size="small" appearance="subtle" aria-label={t("teams.membersButton", { name: x.name })} aria-expanded={open === x.key} onClick={() => setOpen(open === x.key ? null : x.key)}>
            {t("teams.manageMembers")}
          </Button>
          <DeleteTeam team={x} />
        </span>
      ),
    },
  ];

  return (
    <>
      <PageHeader title={t("teams.title")} intro={t("teams.intro")} />
      <Reveal label={t("teams.new")}>
        <Panel labelledBy="create-team-title">
          <h2 id="create-team-title" className={styles.formTitle}>
            {t("teams.create")}
          </h2>
          <form className={styles.form} onSubmit={submit} aria-label={t("teams.create")}>
            <Field label={t("teams.key")} required hint={t("teams.keyHint")}>
              <Input value={key} onChange={(_, d) => setKey(d.value)} />
            </Field>
            <Field label={t("teams.name")} required>
              <Input value={name} onChange={(_, d) => setName(d.value)} />
            </Field>
            <Button type="submit" appearance="primary" className={styles.submit} disabled={create.isPending}>
              {t("teams.create")}
            </Button>
          </form>
          {create.isError && <ErrorMessage error={create.error} />}
          {create.isSuccess && (
            <MessageBar intent="success">
              <MessageBarBody>{t("teams.created", { key: create.data.key })}</MessageBarBody>
            </MessageBar>
          )}
        </Panel>
      </Reveal>
        <Section title={t("teams.list")} id="teams" first>
          {teams.isError && <ErrorMessage error={teams.error} />}
          {teams.isPending ? (
            <LoadingState rows={3} />
          ) : (
            teams.data && (
              <DataTable
                rows={list}
                columns={columns}
                rowKey={(x) => x.key}
                label={t("teams.title")}
                search={list.length > 10 ? (x) => `${x.key} ${x.name} ${x.externalGroupId ?? ""}` : undefined}
                initialSort={{ key: "name", dir: "ascending" }}
                empty={
                  <EmptyState icon={<People20Regular />} title={t("teams.none")}>
                    {t("teams.noneText")}
                  </EmptyState>
                }
              />
            )
          )}
        </Section>
      {open && list.some((x) => x.key === open) && <TeamMembers key={open} team={list.find((x) => x.key === open)!} />}
    </>
  );
}

const teamRoles = ["member", "maintainer"] as const;

/**
 * The people of one team: add someone, change their role in the team, take them out. A member has every role the team
 * holds in its projects. A team mapped to an identity-provider group gets its members from that group, not from here.
 */
function TeamMembers({ team }: { team: Schemas["TeamDto"] }) {
  const client = useClient();
  const { t } = useI18n();
  const styles = useStyles();
  const me = useMe().data ?? undefined;
  const queryClient = useQueryClient();
  const path = { teamKey: team.key };
  const [search, setSearch] = useState("");
  const [userId, setUserId] = useState("");
  const [role, setRole] = useState<(typeof teamRoles)[number]>("member");
  const mapped = !!team.externalGroupId;
  const seesUsers = hasGlobal(me, "users.manage");
  const members = useQuery({ queryKey: ["team-members", team.key], queryFn: () => unwrap(client.GET("/api/v1/teams/{teamKey}/members", { params: { path } })) });
  const users = useQuery({
    queryKey: ["users", { search }],
    enabled: seesUsers && !mapped,
    queryFn: () => unwrap(client.GET("/api/v1/users", { params: { query: { search, limit: 50 } } })),
  });
  const refresh = () => Promise.all([queryClient.invalidateQueries({ queryKey: ["team-members", team.key] }), queryClient.invalidateQueries({ queryKey: ["teams"] })]);
  const set = useMutation({
    mutationFn: (x: { userId: string; role: string }) => unwrap(client.PUT("/api/v1/teams/{teamKey}/members/{userId}", { params: { path: { ...path, userId: x.userId } }, body: { role: x.role } })),
    onSuccess: async () => {
      setUserId("");
      await refresh();
    },
  });
  const remove = useMutation({
    mutationFn: (id: string) => unwrap(client.DELETE("/api/v1/teams/{teamKey}/members/{userId}", { params: { path: { ...path, userId: id } } })),
    onSuccess: refresh,
  });

  const inTeam = new Set(members.data?.map((m) => m.userId));
  const candidates = (users.data ?? []).filter((u) => u.status === "active" && !inTeam.has(u.id));
  const columns: Column<Schemas["TeamMemberDto"]>[] = [
    { key: "name", header: t("teams.person"), sort: (m) => m.displayName, cell: (m) => m.displayName },
    { key: "email", header: t("teams.email"), sort: (m) => m.email, cell: (m) => m.email ?? <span className={styles.muted}>—</span>, minor: true },
    { key: "role", header: t("teams.role"), sort: (m) => m.role, cell: (m) => t(`teams.role.${m.role}` as MessageKey) },
    ...(mapped
      ? []
      : ([
          {
            key: "actions",
            header: t("teams.actions"),
            align: "end",
            cell: (m) => (
              <Button size="small" appearance="subtle" disabled={remove.isPending} aria-label={t("teams.removeMember", { name: m.displayName })} onClick={() => remove.mutate(m.userId)}>
                {t("teams.remove")}
              </Button>
            ),
          },
        ] as Column<Schemas["TeamMemberDto"]>[])),
  ];

  return (
    <Section title={t("teams.membersOf", { name: team.name })} description={t(mapped ? "teams.membersMapped" : "teams.membersIntro")} id="team-members">
      {members.isError && <ErrorMessage error={members.error} />}
      {members.isPending && <LoadingState rows={2} />}
      {members.data && (
        <DataTable
          rows={members.data}
          columns={columns}
          rowKey={(m) => m.userId}
          label={t("teams.membersOf", { name: team.name })}
          initialSort={{ key: "name", dir: "ascending" }}
          empty={<EmptyState compact title={t("teams.noMembers")}>{mapped ? t("teams.membersMapped") : t("teams.noMembersText")}</EmptyState>}
        />
      )}
      {remove.isError && <ErrorMessage error={remove.error} />}
      {!mapped && !seesUsers && <p className={styles.text}>{t("teams.needsUsers")}</p>}
      {!mapped && seesUsers && (
        <form
          className={styles.add}
          aria-label={t("teams.addMember")}
          onSubmit={(e) => {
            e.preventDefault();
            if (userId && !set.isPending) set.mutate({ userId, role });
          }}
        >
          <Field label={t("teams.findPerson")} className={styles.addField}>
            <Input value={search} onChange={(_, d) => setSearch(d.value)} />
          </Field>
          <Field label={t("teams.person")} className={styles.addField} hint={users.data && candidates.length === 0 ? t("teams.nobodyFound") : undefined}>
            <Select value={userId} onChange={(_, d) => setUserId(d.value)}>
              <option value="">{t("teams.choosePerson")}</option>
              {candidates.map((u) => (
                <option key={u.id} value={u.id}>
                  {u.displayName}
                  {u.email ? ` (${u.email})` : ""}
                </option>
              ))}
            </Select>
          </Field>
          <Field label={t("teams.role")}>
            <Select value={role} onChange={(_, d) => setRole(d.value as (typeof teamRoles)[number])}>
              {teamRoles.map((r) => (
                <option key={r} value={r}>
                  {t(`teams.role.${r}` as MessageKey)}
                </option>
              ))}
            </Select>
          </Field>
          <Button type="submit" appearance="primary" disabled={!userId || set.isPending}>
            {t("teams.addMember")}
          </Button>
        </form>
      )}
      {set.isError && <ErrorMessage error={set.error} />}
    </Section>
  );
}

/** Delete a team that owns no project, after a confirmation; a team with projects says which ones and how to free it. */
function DeleteTeam({ team }: { team: { key: string; name: string; memberCount: number } }) {
  const client = useClient();
  const { t } = useI18n();
  const queryClient = useQueryClient();
  const [asking, setAsking] = useState(false);
  const remove = useMutation({
    mutationFn: () => unwrap(client.DELETE("/api/v1/teams/{teamKey}", { params: { path: { teamKey: team.key } } })),
    onSuccess: async () => {
      setAsking(false);
      await queryClient.invalidateQueries({ queryKey: ["teams"] });
    },
  });
  return (
    <>
      <Button size="small" appearance="subtle" onClick={() => setAsking(true)}>{t("teams.delete")}</Button>
      <ConfirmDialog
        open={asking}
        title={t("teams.deleteConfirmTitle", { name: team.name })}
        confirmLabel={t("teams.deleteNow")}
        busy={remove.isPending}
        onConfirm={() => remove.mutate()}
        onCancel={() => { setAsking(false); remove.reset(); }}
      >
        <p>{t("teams.deleteConfirm", { members: String(team.memberCount) })}</p>
        {remove.isError && <ErrorMessage error={remove.error} />}
      </ConfirmDialog>
    </>
  );
}
