import { Button, Select, makeStyles, tokens } from "@fluentui/react-components";
import { Play16Regular } from "@fluentui/react-icons";
import { useMutation, useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { useNavigate } from "react-router";
import { hasProject, unwrap, useClient, useMe } from "../api";
import { useI18n } from "../i18n";
import { ErrorMessage } from "../ui";
import { HEALTH_REFRESH_MS, isDown } from "./ServerHealth";
import { RunWarning, examineRun, startRun, type RunCheck } from "./runCheck";

const useStyles = makeStyles({
  row: { display: "inline-flex", alignItems: "center", gap: tokens.spacingHorizontalS, flexWrap: "wrap" },
  why: { color: tokens.colorNeutralForeground2, fontSize: tokens.fontSizeBase200 },
});

/**
 * Runs one test where it is read, then opens its result. The environment and the model are asked for only when there is a choice.
 */
export function RunTest({ projectKey, server, scenario, version, assistant, primary, environment, model }: {
  projectKey: string;
  server: string;
  scenario: string;
  version: number;
  /** An assistant test needs a model. */
  assistant: boolean;
  primary?: boolean;
  /** Chosen already on the page around it: then not asked again. */
  environment?: string | undefined;
  model?: string | undefined;
}) {
  const { t } = useI18n();
  const styles = useStyles();
  const client = useClient();
  const navigate = useNavigate();
  const me = useMe().data;
  const path = { projectKey };
  const mayRun = hasProject(me, projectKey, "executions.run");
  const servers = useQuery({
    queryKey: ["servers", projectKey], enabled: mayRun, refetchInterval: HEALTH_REFRESH_MS,
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/servers", { params: { path } })),
  });
  const models = useQuery({
    queryKey: ["model-configurations", projectKey], enabled: mayRun && assistant,
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/model-configurations", { params: { path } })),
  });
  const [pickedEnvironment, setEnvironment] = useState("");
  const [pickedModel, setModel] = useState("");
  const [warning, setWarning] = useState<{ check: RunCheck; contents: string[] } | null>(null);

  const environments = servers.data?.find((s) => s.key === server)?.environments ?? [];
  const env = environment || pickedEnvironment || (environments[0]?.environment ?? "");
  const active = (models.data ?? []).filter((m) => m.status === "active");
  const modelKey = !assistant ? "" : model || pickedModel || (active[0]?.key ?? "");
  const down = isDown(environments.find((e) => e.environment === env));

  const run = useMutation({
    mutationFn: async (confirmed: string[] | null) => {
      let contents = confirmed;
      if (!contents) {
        const examined = await examineRun(client, projectKey, server, env, [{ scenario, version }]);
        contents = examined.versions.map((v) => JSON.stringify(v.content));
        if (examined.check.silent > 0) {
          setWarning({ check: examined.check, contents });
          return null;
        }
      }
      return startRun(client, projectKey, server, env, contents, modelKey);
    },
    onSuccess: (e) => {
      if (e) navigate(`/projects/${encodeURIComponent(projectKey)}/executions/${e.id}`);
    },
  });
  if (!mayRun) return null;
  const why = !servers.isSuccess ? null
    : !env ? t("run.one.noConnection")
      : down ? t("run.one.down")
        : assistant && models.isSuccess && !modelKey ? t("run.one.noModel") : null;
  return (
    <span className={styles.row}>
      {!environment && environments.length > 1 && (
        <Select size="small" aria-label={t("tests.environment")} value={env} onChange={(_, d) => setEnvironment(d.value)}>
          {environments.map((e) => <option key={e.environment} value={e.environment}>{e.environment}</option>)}
        </Select>
      )}
      {assistant && !model && active.length > 1 && (
        <Select size="small" aria-label={t("tests.model")} value={modelKey} onChange={(_, d) => setModel(d.value)}>
          {active.map((m) => <option key={m.key} value={m.key}>{m.key}</option>)}
        </Select>
      )}
      <Button size="small" appearance={primary ? "primary" : "secondary"} icon={<Play16Regular />} disabled={run.isPending || !env || down || (assistant && !modelKey)}
        onClick={() => run.mutate(null)}>
        {run.isPending ? t("tests.running") : t("run.one")}
      </Button>
      {why && <span className={styles.why} role="status">{why}</span>}
      {run.isError && <ErrorMessage error={run.error} />}
      <RunWarning check={warning?.check ?? null} projectKey={projectKey} environment={env} onCancel={() => setWarning(null)}
        onRun={() => {
          const contents = warning!.contents;
          setWarning(null);
          run.mutate(contents);
        }} />
    </span>
  );
}
