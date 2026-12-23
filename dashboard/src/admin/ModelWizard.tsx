import { Button, Field, Input, MessageBar, MessageBarBody, Select, makeStyles, tokens } from "@fluentui/react-components";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState, type FormEvent } from "react";
import { Link } from "react-router";
import { unwrap, useClient, type Client } from "../api";
import { useI18n } from "../i18n";
import type { MessageKey } from "../messages";
import { ErrorMessage, Panel, StatusDot, type Tone } from "../ui";

/**
 * A model in one go. It took
 * four places: a network rule for the service's address, a provider with its key, the model allowed on it, and the
 * model added to a project. Three answers are enough — the service's address, its token if it wants one, the model's
 * name — and each step is done through the same Api calls the separate pages make, said one by one; what already
 * exists is left as it is, so it can be run again for a second model or after a failure.
 */
export interface Service {
  /** What the provider is given as base URL: without a trailing slash and without "/chat/completions". */
  baseUrl: string;
  host: string;
  port: string;
  http: boolean;
  /** A literal IPv4 address: its network rule names the address as a range, which also covers loopback. */
  ip: boolean;
}

export function parseService(input: string): Service | null {
  const text = input.trim().replace(/\/+$/, "").replace(/\/chat\/completions$/i, "").replace(/\/+$/, "");
  let url: URL;
  try {
    url = new URL(text);
  } catch {
    return null;
  }
  if (url.protocol !== "https:" && url.protocol !== "http:") return null;
  if (!url.hostname) return null;
  const http = url.protocol === "http:";
  return { baseUrl: text, host: url.hostname, port: url.port || (http ? "80" : "443"), http, ip: /^\d{1,3}(\.\d{1,3}){3}$/.test(url.hostname) };
}

/** A key the platform accepts (a-z, 0-9, '.', '_', '-'; 3–128), from what a person or a service calls something. */
export function keyFrom(text: string, fallback: string): string {
  const key = text.toLowerCase().replace(/[^a-z0-9._-]+/g, "-").replace(/^[^a-z0-9]+|[^a-z0-9]+$/g, "").slice(0, 48).replace(/[^a-z0-9]+$/, "");
  return key.length >= 3 ? key : fallback;
}

/** Words that name what a host is, not whose it is: "api.minimax.io" is MiniMax's service, not one called "api". */
const generic = new Set(["api", "apis", "www", "ai", "llm", "llms", "gateway", "gw", "inference", "models", "model", "chat", "app", "openai", "v1"]);

/** The short name a service gets from its host: the first part that is not a generic word, else the first part. */
export function serviceKey(service: Service): string {
  if (service.ip) return `ai-${service.host.replace(/\./g, "-")}`;
  const parts = service.host.toLowerCase().split(".");
  const named = parts.slice(0, Math.max(parts.length - 1, 1)).find((p) => !generic.has(p));
  return keyFrom(named ?? parts[0] ?? "", "model-service");
}

const secretName = (providerKey: string) => "LLM_" + providerKey.toUpperCase().replace(/[^A-Z0-9]/g, "_");

type StepName = "rule" | "provider" | "model" | "project";
type StepState = "running" | "done" | "skipped" | "failed";

interface Answers {
  service: Service;
  key: string;
  token: string;
  model: string;
  location: string;
  project: string;
}

/** Does the four things in order; `step` reports each. Returns the short name the model has in the project, if any. */
export async function addModel(client: Client, a: Answers, step: (name: StepName, state: StepState) => void): Promise<void> {
  const run = async (name: StepName, action: () => Promise<StepState>) => {
    step(name, "running");
    try {
      step(name, await action());
    } catch (e) {
      step(name, "failed");
      throw e;
    }
  };

  await run("rule", async () => {
    const rules = await unwrap(client.GET("/api/v1/network-rules"));
    const range = `${a.service.host}/32`;
    const covers = (ports: string) => ports === "*" || ports.split(",").map((p) => p.trim()).includes(a.service.port);
    if (rules.some((r) => r.purpose === "llm" && r.workerPool == null && (r.hostPattern === a.service.host || r.cidr === range) && covers(r.ports) && (r.allowHttp || !a.service.http)))
      return "skipped";
    await unwrap(client.POST("/api/v1/network-rules", {
      body: { purpose: "llm", workerPool: null, hostPattern: a.service.ip ? null : a.service.host, cidr: a.service.ip ? range : null, ports: a.service.port, allowHttp: a.service.http },
    }));
    return "done";
  });

  await run("provider", async () => {
    const providers = await unwrap(client.GET("/api/v1/model-providers"));
    const existing = providers.find((p) => p.key === a.key);
    const token = a.token.trim();
    const name = token ? secretName(a.key) : (existing?.credentialSecretName ?? null);
    if (token) await unwrap(client.PUT("/api/v1/secrets/{name}", { params: { path: { name: name! } }, body: { value: token, description: `API key of the model provider ${a.key}` } }));
    if (!existing)
      await unwrap(client.POST("/api/v1/model-providers", {
        body: { key: a.key, type: "openai-compatible", baseUrl: a.service.baseUrl, credentialSecretName: name, networkLocation: a.location, maxDataClassification: "internal" },
      }));
    else if (existing.baseUrl !== a.service.baseUrl || existing.credentialSecretName !== name)
      await unwrap(client.PUT("/api/v1/model-providers/{providerKey}", {
        params: { path: { providerKey: a.key } },
        body: { baseUrl: a.service.baseUrl, credentialSecretName: name, networkLocation: existing.networkLocation, maxDataClassification: existing.maxDataClassification, enabled: existing.enabled },
      }));
    if (name) {
      const bindings = await unwrap(client.GET("/api/v1/model-providers/{providerKey}/credential-binding", { params: { path: { providerKey: a.key } } }));
      if (!bindings.some((b) => b.secretName === name && !b.invalidatedUtc))
        await unwrap(client.POST("/api/v1/model-providers/{providerKey}/credential-binding", { params: { path: { providerKey: a.key } } }));
    }
    return existing && !token && existing.baseUrl === a.service.baseUrl ? "skipped" : "done";
  });

  let allowedId = "";
  let usable = new Set<string>();
  await run("model", async () => {
    const allowed = await unwrap(client.GET("/api/v1/allowed-models/all"));   // a disabled one is there already too
    usable = new Set(allowed.filter((m) => m.enabled).map((m) => m.id));
    const existing = allowed.find((m) => m.providerKey === a.key && m.modelId === a.model);
    if (existing) {
      allowedId = existing.id;
      return "skipped";
    }
    allowedId = (await unwrap(client.POST("/api/v1/model-providers/{providerKey}/models", { params: { path: { providerKey: a.key } }, body: { modelId: a.model, capabilityOverrides: null, pricing: null } }))).id;
    return "done";
  });

  if (!a.project) return;
  await run("project", async () => {
    const path = { projectKey: a.project };
    const key = keyFrom(a.model, "model");
    const configured = await unwrap(client.GET("/api/v1/projects/{projectKey}/model-configurations", { params: { path } }));
    const existing = configured.find((c) => c.key === key);
    const current = existing?.versions.find((v) => v.version === existing.currentVersion);
    if (existing && (current?.allowedModelId === allowedId || (current && usable.has(current.allowedModelId)))) return "skipped";
    if (existing) {
      // The project's setting names a model that was deleted (or disabled) and is added again: it moves to the new one.
      await unwrap(client.POST("/api/v1/projects/{projectKey}/model-configurations/{key}/versions", {
        params: { path: { ...path, key } },
        body: { allowedModelId: allowedId, parameters: (current?.parameters ?? { temperature: 0 }) as never },
      }));
      return "done";
    }
    await unwrap(client.POST("/api/v1/projects/{projectKey}/model-configurations", { params: { path }, body: { key, allowedModelId: allowedId, parameters: { temperature: 0 } as never } }));
    return "done";
  });
}

const useStyles = makeStyles({
  title: { margin: 0, fontSize: tokens.fontSizeBase400, fontWeight: tokens.fontWeightSemibold },
  text: { margin: 0, color: tokens.colorNeutralForeground2, maxWidth: "85ch" },
  form: { display: "grid", gap: tokens.spacingVerticalM },
  fields: { display: "grid", gap: `${tokens.spacingVerticalS} ${tokens.spacingHorizontalM}`, gridTemplateColumns: "repeat(auto-fit, minmax(min(16rem, 100%), 1fr))", alignItems: "start" },
  wide: { gridColumn: "1 / -1" },
  submit: { justifySelf: "start" },
  steps: { listStyleType: "none", margin: 0, padding: 0, display: "grid", gap: tokens.spacingVerticalXS },
  details: { color: tokens.colorNeutralForeground2, fontSize: tokens.fontSizeBase200 },
});

const stepTone: Record<StepState, Tone> = { running: "info", done: "good", skipped: "neutral", failed: "bad" };
const order: StepName[] = ["rule", "provider", "model", "project"];

export function ModelWizard() {
  const { t } = useI18n();
  const styles = useStyles();
  const client = useClient();
  const queryClient = useQueryClient();
  const projects = useQuery({ queryKey: ["projects"], queryFn: () => unwrap(client.GET("/api/v1/projects")), retry: false });
  const [address, setAddress] = useState("");
  const [token, setToken] = useState("");
  const [model, setModel] = useState("");
  const [project, setProject] = useState("");
  const [location, setLocation] = useState("on-prem");
  const [name, setName] = useState<string | null>(null);   // the provider's short name, when the person typed one
  const [steps, setSteps] = useState<Partial<Record<StepName, StepState>>>({});
  const [sentToken, setSentToken] = useState(false);   // the field is emptied after a success; what was done is still said
  const service = parseService(address);
  // An address by number has no name in it ("127" was what the first label gave): the whole address then, with dashes.
  const key = name ?? (service ? serviceKey(service) : "");
  const add = useMutation({
    mutationFn: () => {
      setSteps({});
      setSentToken(token.trim().length > 0);
      return addModel(client, { service: service!, key, token, model: model.trim(), location, project }, (step, state) => setSteps((s) => ({ ...s, [step]: state })));
    },
    onSuccess: () => setToken(""),   // write-only: not kept in the page
    onSettled: () => queryClient.invalidateQueries(),
  });
  const ready = !!service && model.trim().length > 0 && /^[a-z0-9][a-z0-9._-]{2,127}$/.test(key);
  const submit = (e: FormEvent) => {
    e.preventDefault();
    if (ready && !add.isPending) add.mutate();
  };
  const shown = order.filter((s) => steps[s]);

  return (
    <Panel labelledBy="model-wizard-title">
      <form className={styles.form} onSubmit={submit} aria-label={t("modelWizard.title")}>
        <h2 id="model-wizard-title" className={styles.title}>
          {t("modelWizard.title")}
        </h2>
        <p className={styles.text}>{t("modelWizard.intro")}</p>
        <div className={styles.fields}>
          <Field
            className={styles.wide}
            label={t("modelWizard.address")}
            required
            hint={t("modelWizard.addressHint")}
            validationState={address.trim() && !service ? "error" : "none"}
            validationMessage={address.trim() && !service ? t("modelWizard.addressWrong") : undefined}
          >
            <Input value={address} onChange={(_, d) => setAddress(d.value)} placeholder="https://ai.example.internal" />
          </Field>
          <Field label={t("modelWizard.model")} required hint={t("modelWizard.modelHint")}>
            <Input value={model} onChange={(_, d) => setModel(d.value)} />
          </Field>
          <Field label={t("providers.apiKey")} hint={t("modelWizard.tokenHint")}>
            <Input type="password" autoComplete="off" value={token} onChange={(_, d) => setToken(d.value)} />
          </Field>
          <Field label={t("modelWizard.project")} hint={t("modelWizard.projectHint")}>
            <Select value={project} onChange={(_, d) => setProject(d.value)}>
              <option value="">{t("modelWizard.noProject")}</option>
              {(projects.data ?? []).filter((p) => p.status === "active").map((p) => (
                <option key={p.key} value={p.key}>
                  {p.name} ({p.key})
                </option>
              ))}
            </Select>
          </Field>
        </div>
        <details className={styles.details}>
          <summary>{t("modelWizard.more")}</summary>
          <div className={styles.fields}>
            <Field label={t("modelWizard.name")} hint={t("modelWizard.nameHint")}>
              <Input value={key} onChange={(_, d) => setName(d.value.toLowerCase().replace(/\s+/g, "-"))} />
            </Field>
            <Field label={t("providers.location")} hint={t("providers.locationHint")}>
              <Select value={location} onChange={(_, d) => setLocation(d.value)}>
                <option value="on-prem">{t("modelWizard.inside")}</option>
                <option value="external">{t("modelWizard.outside")}</option>
              </Select>
            </Field>
          </div>
        </details>
        <Button type="submit" appearance="primary" className={styles.submit} disabled={!ready || add.isPending}>
          {t("modelWizard.add")}
        </Button>
        {shown.length > 0 && (
          <ol aria-label={t("modelWizard.steps")} className={styles.steps}>
            {shown.map((s) => (
              <li key={s}>
                <StatusDot tone={stepTone[steps[s]!]}>
                  {t((s === "provider" && !sentToken ? "modelWizard.step.providerNoToken" : `modelWizard.step.${s}`) as MessageKey, { host: service ? `${service.host}:${service.port}` : "", key, model: model.trim(), project })} —{" "}
                  {t(`modelWizard.state.${steps[s]!}` as MessageKey)}
                </StatusDot>
              </li>
            ))}
          </ol>
        )}
        {add.isError && <ErrorMessage error={add.error} />}
        {add.isSuccess && (
          <MessageBar intent="success" layout="multiline">
            <MessageBarBody>
              {project ? (
                <>
                  {t("modelWizard.doneProject", { model: model.trim() })} <Link to={`/projects/${encodeURIComponent(project)}/tests`}>{t("projectNav.tests")}</Link>
                </>
              ) : (
                t("modelWizard.done", { model: model.trim() })
              )}
            </MessageBarBody>
          </MessageBar>
        )}
      </form>
    </Panel>
  );
}
