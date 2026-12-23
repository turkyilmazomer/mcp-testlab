import { Button, Checkbox, Field, Input, Select, makeStyles, tokens } from "@fluentui/react-components";
import { Globe20Regular } from "@fluentui/react-icons";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState, type FormEvent } from "react";
import { unwrap, useClient, type Schemas } from "../api";
import { useI18n } from "../i18n";
import type { MessageKey } from "../messages";
import {
  Chip,
  Code,
  ConfirmDialog,
  DataTable,
  EmptyState,
  ErrorMessage,
  LoadingState,
  PageHeader,
  Panel,
  Reveal,
  Section,
  useNotify,
  type Column,
} from "../ui";

const useStyles = makeStyles({
  form: { display: "grid", gap: tokens.spacingVerticalM },
  formTitle: { margin: 0, fontSize: tokens.fontSizeBase300, fontWeight: tokens.fontWeightSemibold },
  group: { display: "grid", gap: tokens.spacingVerticalXS, border: "none", margin: 0, padding: 0, minWidth: 0 },
  legend: { padding: 0, fontSize: tokens.fontSizeBase200, fontWeight: tokens.fontWeightSemibold, color: tokens.colorNeutralForeground3, marginBlockEnd: tokens.spacingVerticalXS },
  fields: { display: "grid", gap: `${tokens.spacingVerticalS} ${tokens.spacingHorizontalM}`, gridTemplateColumns: "repeat(auto-fit, minmax(min(13rem, 100%), 1fr))", alignItems: "start" },
  submit: { justifySelf: "start" },
  example: { margin: 0, color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200 },
  muted: { color: tokens.colorNeutralForeground3 },
  stack: { display: "grid", gap: tokens.spacingVerticalM },
});

const target = (r: Schemas["NetworkRuleDto"]) => r.hostPattern ?? r.cidr ?? "";

/**
 * Network rules (SECURITY §8.2): workers may connect only where a rule allows — to MCP servers (purpose mcp) and model
 * endpoints (purpose llm), by host name or address range, on given ports, https unless http is allowed. Without a rule a
 * connection is refused and the item says why. Needs network.manage.
 */
export function NetworkRulesPage() {
  const client = useClient();
  const { t } = useI18n();
  const styles = useStyles();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const rules = useQuery({ queryKey: ["network-rules"], queryFn: () => unwrap(client.GET("/api/v1/network-rules")) });
  const [purpose, setPurpose] = useState("mcp");
  const [pool, setPool] = useState("");
  const [host, setHost] = useState("");
  const [cidr, setCidr] = useState("");
  const [ports, setPorts] = useState("443");
  const [allowHttp, setAllowHttp] = useState(false);
  const [removing, setRemoving] = useState<Schemas["NetworkRuleDto"] | null>(null);
  const create = useMutation({
    mutationFn: () =>
      unwrap(client.POST("/api/v1/network-rules", {
        body: { purpose, workerPool: pool || null, hostPattern: host || null, cidr: cidr || null, ports: ports || null, allowHttp },
      })),
    onSuccess: async () => {
      notify(t("network.added", { target: host || cidr }));
      setHost("");
      setCidr("");
      await queryClient.invalidateQueries({ queryKey: ["network-rules"] });
    },
  });
  const remove = useMutation({
    mutationFn: (ruleId: string) => unwrap(client.DELETE("/api/v1/network-rules/{ruleId}", { params: { path: { ruleId } } })),
    onSuccess: async () => {
      setRemoving(null);
      await queryClient.invalidateQueries({ queryKey: ["network-rules"] });
    },
  });
  const submit = (e: FormEvent) => {
    e.preventDefault();
    create.mutate();
  };

  const list = rules.data ?? [];
  const columns: Column<Schemas["NetworkRuleDto"]>[] = [
    {
      key: "purpose",
      header: t("network.purpose"),
      sort: (r) => r.purpose,
      cell: (r) => <Chip tone={r.purpose === "mcp" ? "info" : "neutral"}>{t(`network.purpose.${r.purpose}` as MessageKey)}</Chip>,
    },
    {
      key: "pool",
      header: t("network.pool"),
      sort: (r) => r.workerPool ?? "",
      cell: (r) => (r.workerPool ? <Code plain>{r.workerPool}</Code> : <span className={styles.muted}>{t("network.allPools")}</span>),
    },
    { key: "target", header: t("network.target"), sort: target, cell: (r) => <Code plain>{target(r)}</Code> },
    { key: "ports", header: t("network.ports"), sort: (r) => r.ports, cell: (r) => <Code plain>{r.ports}</Code> },
    {
      key: "protocol",
      header: t("network.protocol"),
      sort: (r) => (r.allowHttp ? 1 : 0),
      cell: (r) => (r.allowHttp ? <Chip tone="warn">http + https</Chip> : "https"),
    },
    {
      key: "actions",
      header: t("workers.actions"),
      align: "end",
      cell: (r) => (
        <Button size="small" appearance="subtle" onClick={() => setRemoving(r)} aria-label={t("network.removeNamed", { target: target(r) })}>
          {t("network.remove")}
        </Button>
      ),
    },
  ];

  return (
    <>
      <PageHeader
        title={t("network.title")}
        intro={t("network.intro")}
      />


      <Reveal label={t("network.new")}>
      <Section first title={t("network.add")} description={t("network.example")} id="add-rule">
        <Panel>
          <form className={styles.form} onSubmit={submit} aria-label={t("network.add")}>
            <fieldset className={styles.group}>
              <legend className={styles.legend}>{t("network.group.who")}</legend>
              <div className={styles.fields}>
                <Field label={t("network.purpose")} hint={t(`network.purposeHint.${purpose}` as MessageKey)}>
                  <Select value={purpose} onChange={(_, d) => setPurpose(d.value)}>
                    <option value="mcp">{t("network.purpose.mcp")}</option>
                    <option value="llm">{t("network.purpose.llm")}</option>
                  </Select>
                </Field>
                <Field label={t("network.pool")} hint={t("network.poolHint")}>
                  <Input value={pool} onChange={(_, d) => setPool(d.value)} />
                </Field>
              </div>
            </fieldset>
            <fieldset className={styles.group}>
              <legend className={styles.legend}>{t("network.group.where")}</legend>
              <div className={styles.fields}>
                <Field label={t("network.host")} hint={t("network.hostHint")}>
                  <Input value={host} onChange={(_, d) => setHost(d.value)} />
                </Field>
                <Field label={t("network.cidr")} hint={t("network.cidrHint")}>
                  <Input value={cidr} onChange={(_, d) => setCidr(d.value)} />
                </Field>
                <Field label={t("network.ports")} hint={t("network.portsHint")}>
                  <Input value={ports} onChange={(_, d) => setPorts(d.value)} />
                </Field>
              </div>
              <Checkbox checked={allowHttp} onChange={(_, d) => setAllowHttp(!!d.checked)} label={t("network.allowHttp")} />
            </fieldset>
            <Button type="submit" appearance="primary" className={styles.submit} disabled={create.isPending || (!host && !cidr)}>
              {t("network.add")}
            </Button>
            {create.isError && <ErrorMessage error={create.error} />}
          </form>
        </Panel>
      </Section>
      </Reveal>

      <Section title={t("network.rules")} id="rules">
        <div className={styles.stack}>
          {rules.isError && <ErrorMessage error={rules.error} />}
          {remove.isError && <ErrorMessage error={remove.error} />}
          {rules.isPending ? (
            <LoadingState rows={3} />
          ) : (
            rules.data && (
              <DataTable
                rows={list}
                columns={columns}
                rowKey={(r) => r.id}
                label={t("network.title")}
                search={list.length > 10 ? (r) => `${target(r)} ${r.workerPool ?? ""} ${r.ports}` : undefined}
                searchLabel={t("network.search")}
                initialSort={{ key: "pool", dir: "ascending" }}
                empty={
                  <EmptyState icon={<Globe20Regular />} title={t("network.none")}>
                    {t("network.noneText")}
                  </EmptyState>
                }
              />
            )
          )}
        </div>
      </Section>


      <ConfirmDialog
        open={!!removing}
        title={removing ? t("network.removeNamed", { target: target(removing) }) : ""}
        confirmLabel={t("network.remove")}
        busy={remove.isPending}
        onConfirm={() => removing && remove.mutate(removing.id)}
        onCancel={() => setRemoving(null)}
      >
        {t("network.removeText")}
      </ConfirmDialog>
    </>
  );
}
