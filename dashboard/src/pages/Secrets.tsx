import { Button, Field, Input, MessageBar, MessageBarBody, Textarea, makeStyles, tokens } from "@fluentui/react-components";
import { Key20Regular, LockClosed16Regular } from "@fluentui/react-icons";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useRef, useState, type FormEvent } from "react";
import { useParams } from "react-router";
import { hasProject, unwrap, useClient, useMe, type Schemas } from "../api";
import { useI18n } from "../i18n";
import { Chip, Code, DataTable, EmptyState, ErrorMessage, LoadingState, PageHeader, Panel, Reveal, Section, useFormat, type Column } from "../ui";

const useStyles = makeStyles({
  layout: {
    display: "grid",
    gap: tokens.spacingHorizontalXL,
    gridTemplateColumns: "minmax(0, 1fr) minmax(20rem, 26rem)",
    alignItems: "start",
    "@media (max-width: 1100px)": { gridTemplateColumns: "minmax(0, 1fr)" },
  },
  form: { display: "grid", gap: tokens.spacingVerticalS },
  panelTitle: { margin: 0, display: "flex", alignItems: "center", gap: tokens.spacingHorizontalS },
  note: { margin: 0, color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200 },
  value: { fontFamily: tokens.fontFamilyMonospace },
  sub: { color: tokens.colorNeutralForeground3 },
});

/**
 * The project's secrets: tokens, API keys and OAuth sign-ins that server connections refer to as ${secret:NAME}.
 * Values are write-only — never shown again, only replaced (a new version).
 */
export function SecretsPage() {
  const { projectKey = "" } = useParams();
  const client = useClient();
  const secrets = useQuery({ queryKey: ["secrets", projectKey], queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/secrets", { params: { path: { projectKey } } })) });
  const { t, formatDateTime } = useI18n();
  const f = useFormat();
  const me = useMe().data;
  const styles = useStyles();
  const queryClient = useQueryClient();
  const [name, setName] = useState("");
  const [value, setValue] = useState("");
  const [description, setDescription] = useState("");
  const canSet = hasProject(me, projectKey, "secrets.bind");
  // The secret whose value is being replaced (chosen from the list): its name is kept, only the value is asked for.
  const [changing, setChanging] = useState<string | null>(null);
  const valueField = useRef<HTMLTextAreaElement>(null);
  const put = useMutation({
    // A value pasted with a space or a line break around it is not what the server expects: the edges are cut off.
    mutationFn: () =>
      unwrap(client.PUT("/api/v1/projects/{projectKey}/secrets/{name}", {
        params: { path: { projectKey, name: name.trim() } }, body: { value: value.trim(), description: description.trim() || null },
      })),
    onSuccess: async () => {
      setValue("");   // write-only: the value is not kept in the page
      setDescription("");
      setChanging(null);
      await queryClient.invalidateQueries({ queryKey: ["secrets", projectKey] });
    },
  });
  const submit = (e: FormEvent) => {
    e.preventDefault();
    put.mutate();
  };
  const change = (secret: Schemas["SecretDto"]) => {
    setChanging(secret.name);
    setName(secret.name);
    setValue("");
    setDescription(secret.description ?? "");
    put.reset();
  };
  // The form may only appear with this choice: the new value is typed right away once it is there.
  useEffect(() => { if (changing) valueField.current?.focus(); }, [changing]);
  const columns: Column<Schemas["SecretDto"]>[] = [
    { key: "name", header: t("secrets.name"), sort: (s) => s.name, cell: (s) => <Code plain>{s.name}</Code> },
    { key: "version", header: t("secrets.version"), sort: (s) => s.version, cell: (s) => <Chip tone="neutral">v{s.version}</Chip> },
    {
      key: "updated",
      header: t("secrets.updated"),
      sort: (s) => s.rotatedUtc ?? s.createdUtc,
      cell: (s) => <span title={formatDateTime(s.rotatedUtc ?? s.createdUtc)}>{f.relative(s.rotatedUtc ?? s.createdUtc)}</span>,
    },
    {
      key: "description",
      header: t("secrets.description"),
      cell: (s) => s.description ?? <span className={styles.sub}>—</span>,
      wrap: true,
      minor: true,
    },
    ...(canSet
      ? [{
          key: "change",
          header: "",
          // OAuth sign-ins are written by "Sign in to the server", never typed.
          cell: (s: Schemas["SecretDto"]) => (
            <Button size="small" aria-label={`${t("secrets.change")}: ${s.name}`} onClick={() => change(s)}>
              {t("secrets.change")}
            </Button>
          ),
        } satisfies Column<Schemas["SecretDto"]>]
      : []),
  ];

  const list = (
    <Section first title={t("a.secrets.stored")} description={t("a.secrets.storedText")}>
      {secrets.isPending && <LoadingState rows={4} />}
      {secrets.isError && <ErrorMessage error={secrets.error} />}
      {secrets.data && (
        <DataTable
          rows={secrets.data}
          columns={columns}
          rowKey={(s) => s.name}
          label={t("secrets.title")}
          search={secrets.data.length > 8 ? (s) => `${s.name} ${s.description ?? ""}` : undefined}
          searchLabel={t("a.secrets.search")}
          initialSort={{ key: "name", dir: "ascending" }}
          empty={
            <EmptyState icon={<Key20Regular />} title={t("secrets.none")}>
              {canSet ? t("a.secrets.emptyText") : t("a.secrets.emptyTextReader")}
            </EmptyState>
          }
        />
      )}
    </Section>
  );

  return (
    <>
      <PageHeader title={t("secrets.title")} intro={t("secrets.intro")} />
      {canSet && (
        <Reveal label={t("secrets.new")} open={!!changing} onClose={() => { setChanging(null); setName(""); setDescription(""); }}>
          <Panel labelledBy="secret-set-title">
            <h2 id="secret-set-title" className={styles.panelTitle}>
              <LockClosed16Regular aria-hidden="true" />
              {changing ? t("secrets.changing", { name: changing }) : t("secrets.set")}
            </h2>
            <p className={styles.note}>{changing ? t("secrets.changeHint") : t("secrets.setIntro")}</p>
            <form className={styles.form} onSubmit={submit} aria-label={t("secrets.set")}>
              <Field label={t("secrets.name")} required hint={changing ? undefined : t("secrets.nameHint")}>
                <Input value={name} readOnly={!!changing} onChange={(_, d) => setName(d.value)} className={styles.value} />
              </Field>
              <Field label={t("secrets.value")} required hint={t("secrets.valueHint")}>
                <Textarea ref={valueField} value={value} onChange={(_, d) => setValue(d.value)} resize="vertical" spellCheck={false} autoComplete="off" textarea={{ className: styles.value }} />
              </Field>
              <Field label={t("secrets.description")}>
                <Input value={description} onChange={(_, d) => setDescription(d.value)} />
              </Field>
              {put.isError && <ErrorMessage error={put.error} />}
              {put.isSuccess && (
                <MessageBar intent="success">
                  <MessageBarBody>{t("secrets.saved", { name: put.data.name, version: put.data.version })}</MessageBarBody>
                </MessageBar>
              )}
              <div>
                <Button type="submit" appearance="primary" disabled={put.isPending || !name.trim() || !value.trim()}>
                  {t("secrets.set")}
                </Button>{" "}
                {changing && (
                  <Button
                    onClick={() => {
                      setChanging(null);
                      setName("");
                      setDescription("");
                    }}
                  >
                    {t("secrets.otherName")}
                  </Button>
                )}
              </div>
            </form>
          </Panel>
        </Reveal>
      )}
      {list}
    </>
  );
}
