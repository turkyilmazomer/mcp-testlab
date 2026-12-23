import { Button, Checkbox, Field, Input, MessageBar, MessageBarBody, MessageBarTitle, makeStyles, tokens } from "@fluentui/react-components";
import { Key20Regular } from "@fluentui/react-icons";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState, type FormEvent } from "react";
import { unwrap, useClient, useMe, type Schemas } from "../api";
import { useI18n } from "../i18n";
import type { MessageKey } from "../messages";
import {
  Chip,
  Code,
  CommandBlock,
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
  useFormat,
  useNotify,
  type Column,
} from "../ui";

const useStyles = makeStyles({
  layout: {
    display: "grid",
    gap: tokens.spacingHorizontalXL,
    gridTemplateColumns: "minmax(0, 1fr) minmax(18rem, 22rem)",
    alignItems: "start",
    "@media (max-width: 1100px)": { gridTemplateColumns: "minmax(0, 1fr)" },
  },
  column: { display: "grid", gap: tokens.spacingVerticalL, minWidth: 0 },
  panelTitle: { margin: 0, fontSize: tokens.fontSizeBase300, fontWeight: tokens.fontWeightSemibold },
  panelIntro: { margin: 0, color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200 },
  form: { display: "grid", gap: tokens.spacingVerticalS },
  tokenForm: { display: "grid", gap: tokens.spacingVerticalM },
  fields: { display: "grid", gap: `${tokens.spacingVerticalS} ${tokens.spacingHorizontalM}`, gridTemplateColumns: "repeat(auto-fit, minmax(min(14rem, 100%), 1fr))", alignItems: "start" },
  fieldset: { border: "none", margin: 0, padding: 0, minWidth: 0, display: "grid", gap: tokens.spacingVerticalXS },
  legend: { padding: 0, fontWeight: tokens.fontWeightSemibold, fontSize: tokens.fontSizeBase300 },
  scopesHint: { margin: 0, color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200 },
  scopes: {
    display: "grid",
    gridTemplateColumns: "repeat(auto-fill, minmax(min(20rem, 100%), 1fr))",
    gap: "2px",
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusMedium,
    padding: tokens.spacingVerticalXS,
    backgroundColor: tokens.colorNeutralBackground2,
  },
  permissionKey: { display: "block", fontFamily: tokens.fontFamilyMonospace, fontSize: tokens.fontSizeBase100, color: tokens.colorNeutralForeground3 },
  submit: { justifySelf: "start" },
  secret: { fontFamily: tokens.fontFamilyMonospace, overflowWrap: "anywhere", margin: `${tokens.spacingVerticalXS} 0` },
  muted: { color: tokens.colorNeutralForeground3 },
  stack: { display: "grid", gap: tokens.spacingVerticalM },
});

/** Permissions a CLI or a pipeline usually needs; offered first when the person holds them. */
const usual = ["project.read", "servers.read", "scenarios.read", "results.read", "executions.run"];

/** Days left before a token expires at which the list warns. */
const SOON = 7;

/** One's own account: the name and password of a local account, and personal API tokens for the CLI and VS Code. */
export function AccountPage() {
  const { t } = useI18n();
  const me = useMe().data;
  const styles = useStyles();
  if (!me) return null;
  return (
    <>
      <PageHeader title={t("account.title")} intro={t("account.intro")} />
      <div className={styles.layout}>
        <Tokens />
        <div className={styles.column}>
          {me.localAccount ? (
            <>
              <ChangeName key={me.displayName} name={me.displayName} />
              <ChangePassword />
            </>
          ) : (
            <Panel labelledBy="profile-title">
              <h2 id="profile-title" className={styles.panelTitle}>{t("account.profile")}</h2>
              <Facts items={[[t("account.fullName"), me.displayName], ...(me.email ? [[t("account.email"), me.email] as [string, string]] : [])]} />
              {/* Said here, where people look for it: the page had nothing to change and did not say why. */}
              <p className={styles.panelIntro}>{t("account.companyKeeps")}</p>
            </Panel>
          )}
        </div>
      </div>
    </>
  );
}

function ChangeName({ name }: { name: string }) {
  const { t } = useI18n();
  const client = useClient();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const styles = useStyles();
  const [value, setValue] = useState(name);
  const change = useMutation({
    mutationFn: () => unwrap(client.POST("/bff/profile", { body: { displayName: value.trim() } })),
    onSuccess: () => {
      client.resetAntiforgery();   // the session was renewed
      notify(t("account.nameChanged"));
      return queryClient.invalidateQueries({ queryKey: ["me"] });
    },
  });
  const unchanged = !value.trim() || value.trim() === name;
  return (
    <Panel labelledBy="profile-title">
      <h2 id="profile-title" className={styles.panelTitle}>{t("account.profile")}</h2>
      <form className={styles.form} aria-label={t("account.profile")} onSubmit={(e) => { e.preventDefault(); if (!unchanged && !change.isPending) change.mutate(); }}>
        <Field label={t("account.fullName")} required hint={t("account.fullNameHint")}>
          <Input autoComplete="name" maxLength={200} value={value} onChange={(_, d) => setValue(d.value)} />
        </Field>
        <Button type="submit" appearance="secondary" className={styles.submit} disabled={unchanged || change.isPending}>{t("account.changeName")}</Button>
        {change.isError && <ErrorMessage error={change.error} />}
      </form>
    </Panel>
  );
}

function ChangePassword() {
  const { t } = useI18n();
  const client = useClient();
  const styles = useStyles();
  const [current, setCurrent] = useState("");
  const [next, setNext] = useState("");
  const [repeat, setRepeat] = useState("");
  const change = useMutation({
    mutationFn: () => unwrap(client.POST("/bff/password", { body: { currentPassword: current, newPassword: next } })),
    onSuccess: () => {
      client.resetAntiforgery();   // the session was renewed
      setCurrent("");
      setNext("");
      setRepeat("");
    },
  });
  const mismatch = repeat.length > 0 && repeat !== next;
  const submit = (e: FormEvent) => {
    e.preventDefault();
    if (!mismatch) change.mutate();
  };
  return (
    <Panel labelledBy="password-title">
      <h2 id="password-title" className={styles.panelTitle}>
        {t("account.password")}
      </h2>
      <p className={styles.panelIntro}>{t("account.passwordIntro")}</p>
      <form className={styles.form} onSubmit={submit} aria-label={t("account.password")}>
        <Field label={t("signIn.currentPassword")} required>
          <Input type="password" autoComplete="current-password" value={current} onChange={(_, d) => setCurrent(d.value)} />
        </Field>
        <Field label={t("signIn.newPassword")} required hint={t("signIn.passwordRule")}>
          <Input type="password" autoComplete="new-password" value={next} onChange={(_, d) => setNext(d.value)} />
        </Field>
        <Field label={t("signIn.repeatPassword")} required validationMessage={mismatch ? t("signIn.mismatch") : undefined}>
          <Input type="password" autoComplete="new-password" value={repeat} onChange={(_, d) => setRepeat(d.value)} />
        </Field>
        <Button type="submit" appearance="secondary" className={styles.submit} disabled={change.isPending || !current || !next || next !== repeat}>
          {t("account.changePassword")}
        </Button>
        {change.isError && <ErrorMessage error={change.error} />}
        {change.isSuccess && (
          <MessageBar intent="success">
            <MessageBarBody>{t("account.passwordChanged")}</MessageBarBody>
          </MessageBar>
        )}
      </form>
    </Panel>
  );
}

type Token = Schemas["TokenSummary"];

function Tokens() {
  const { t, formatDateTime } = useI18n();
  const f = useFormat();
  const client = useClient();
  const me = useMe().data;
  const styles = useStyles();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const tokens = useQuery({ queryKey: ["my-tokens"], queryFn: () => unwrap(client.GET("/api/v1/me/tokens")) });
  const held = [...new Set([...(me?.globalPermissions ?? []), ...(me?.projects.flatMap((p) => p.permissions) ?? [])])].sort();
  // What a permission allows, in words; the key itself when the catalog does not know it (one added later).
  const permissionText = (key: string) => {
    const text = t(`permission.${key}` as MessageKey);
    return text === `permission.${key}` ? key : text;
  };
  const [name, setName] = useState("");
  const [days, setDays] = useState("30");
  const [scopes, setScopes] = useState<string[] | null>(null);
  const [revoking, setRevoking] = useState<Token | null>(null);
  const chosen = scopes ?? usual.filter((s) => held.includes(s));
  const create = useMutation({
    mutationFn: () => unwrap(client.POST("/api/v1/me/tokens", { body: { name, scopes: chosen, expiresInDays: Number(days) } })),
    onSuccess: async () => {
      setName("");
      await queryClient.invalidateQueries({ queryKey: ["my-tokens"] });
    },
  });
  const revoke = useMutation({
    mutationFn: (tokenId: string) => unwrap(client.DELETE("/api/v1/me/tokens/{tokenId}", { params: { path: { tokenId } } })),
    onSuccess: async () => {
      if (revoking) notify(t("account.revoked", { name: revoking.name }));
      setRevoking(null);
      await queryClient.invalidateQueries({ queryKey: ["my-tokens"] });
    },
  });
  const submit = (e: FormEvent) => {
    e.preventDefault();
    create.mutate();
  };
  const active = tokens.data?.filter((x) => !x.revokedUtc) ?? [];
  const daysLeft = (x: Token) => (new Date(x.expiresUtc).getTime() - Date.now()) / 86_400_000;

  const columns: Column<Token>[] = [
    { key: "name", header: t("account.tokenName"), sort: (x) => x.name, cell: (x) => x.name },
    { key: "prefix", header: t("account.tokenPrefix"), cell: (x) => <Code>{x.prefix}</Code> },
    {
      key: "expires",
      header: t("account.expires"),
      sort: (x) => x.expiresUtc,
      cell: (x) => (
        <span title={formatDateTime(x.expiresUtc)}>
          {daysLeft(x) < SOON ? <Chip tone="warn">{t("account.expiresSoon", { when: f.relative(x.expiresUtc) })}</Chip> : f.relative(x.expiresUtc)}
        </span>
      ),
    },
    {
      key: "used",
      header: t("account.lastUsed"),
      sort: (x) => x.lastUsedUtc,
      cell: (x) => (x.lastUsedUtc ? <span title={formatDateTime(x.lastUsedUtc)}>{f.relative(x.lastUsedUtc)}</span> : <span className={styles.muted}>{t("account.neverUsed")}</span>),
      minor: true,
    },
    {
      key: "actions",
      header: t("workers.actions"),
      align: "end",
      cell: (x) => (
        <Button size="small" appearance="subtle" onClick={() => setRevoking(x)} aria-label={t("account.revokeNamed", { name: x.name })}>
          {t("account.revoke")}
        </Button>
      ),
    },
  ];

  return (
    <div className={styles.column}>
      <Section title={t("account.tokens")} description={t("account.tokensIntro")} id="tokens" first>
        {tokens.isError && <ErrorMessage error={tokens.error} />}
        {revoke.isError && <ErrorMessage error={revoke.error} />}
        {tokens.isPending ? (
          <LoadingState rows={2} />
        ) : (
          <DataTable
            rows={active}
            columns={columns}
            rowKey={(x) => x.id}
            label={t("account.tokens")}
            initialSort={{ key: "expires", dir: "ascending" }}
            empty={<EmptyState compact icon={<Key20Regular />} title={t("account.noTokens")} />}
          />
        )}
        {create.data && (
          <MessageBar intent="success" layout="multiline">
            <MessageBarBody>
              <MessageBarTitle>{t("account.tokenCreated")}</MessageBarTitle>
              <p className={styles.secret}>{create.data.token}</p>
              {/* The commands never contain the token: a copied "export TOKEN=…" line ends up in the shell history. */}
              <div>{t("account.tokenUse")}</div>
              <CommandBlock command={`sentinel login --platform ${window.location.origin}`} />
              <div>{t("account.tokenUseThen")}</div>
              <CommandBlock command="sentinel run scenarios/ --remote --wait" />
              <div>{t("account.tokenUseCi", { url: window.location.origin })}</div>
            </MessageBarBody>
          </MessageBar>
        )}
      </Section>

      {held.length === 0 ? <p className={styles.panelIntro}>{t("account.noPermissions")}</p> : (
        <Reveal label={t("account.newTokenButton")}>
          <Panel labelledBy="new-token-title">
            <h3 id="new-token-title" className={styles.panelTitle}>
              {t("account.newToken")}
            </h3>
            <form className={styles.tokenForm} onSubmit={submit} aria-label={t("account.newToken")}>
              <div className={styles.fields}>
                <Field label={t("account.tokenName")} required hint={t("account.tokenNameHint")}>
                  <Input value={name} onChange={(_, d) => setName(d.value)} />
                </Field>
                <Field label={t("account.days")} hint={t("account.daysHint")}>
                  <Input type="number" min={1} max={90} value={days} onChange={(_, d) => setDays(d.value)} />
                </Field>
              </div>
              <fieldset className={styles.fieldset}>
                <legend className={styles.legend}>{t("account.scopes")}</legend>
                <p className={styles.scopesHint}>{t("account.scopesHint")}</p>
                <div className={styles.scopes}>
                  {held.map((s) => (
                    <Checkbox
                      key={s}
                      label={
                        <>
                          {permissionText(s)}
                          <span className={styles.permissionKey}>{s}</span>
                        </>
                      }
                      checked={chosen.includes(s)}
                      onChange={(_, d) => setScopes(d.checked ? [...chosen, s] : chosen.filter((x) => x !== s))}
                    />
                  ))}
                </div>
                <span className={styles.scopesHint} aria-live="polite">
                  {t("account.scopesChosen", { count: chosen.length, total: held.length })}
                </span>
              </fieldset>
              <Button type="submit" appearance="primary" className={styles.submit} disabled={create.isPending || !name || chosen.length === 0}>
                {t("account.createToken")}
              </Button>
              {create.isError && <ErrorMessage error={create.error} />}
            </form>
          </Panel>
        </Reveal>
      )}

      <ConfirmDialog
        open={!!revoking}
        title={t("account.revokeNamed", { name: revoking?.name ?? "" })}
        confirmLabel={t("account.revoke")}
        busy={revoke.isPending}
        onConfirm={() => revoking && revoke.mutate(revoking.id)}
        onCancel={() => setRevoking(null)}
      >
        {t("account.revokeText")}
      </ConfirmDialog>
    </div>
  );
}
