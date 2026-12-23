import { Button, Field, Input, Select, makeStyles, tokens } from "@fluentui/react-components";
import { BrainCircuit20Regular, Delete16Regular } from "@fluentui/react-icons";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState, type FormEvent } from "react";
import { unwrap, useClient, type Schemas } from "../api";
import { useI18n } from "../i18n";
import { ModelWizard } from "./ModelWizard";
import {
  Chip,
  ClassificationGuide,
  classifications,
  Code,
  ConfirmDialog,
  EmptyState,
  ErrorMessage,
  LoadingState,
  PageHeader,
  Panel,
  Reveal,
  Section,
  StatusDot,
  useClassification,
  useNotify,
} from "../ui";

const useStyles = makeStyles({
  note: { margin: `0 0 ${tokens.spacingVerticalL}`, color: tokens.colorNeutralForeground2, maxWidth: "85ch" },
  split: {
    display: "grid",
    gap: tokens.spacingHorizontalL,
    gridTemplateColumns: "minmax(0, 3fr) minmax(16rem, 2fr)",
    alignItems: "start",
    "@media (max-width: 1100px)": { gridTemplateColumns: "minmax(0, 1fr)" },
  },
  form: { display: "grid", gap: tokens.spacingVerticalM },
  formTitle: { margin: 0, fontSize: tokens.fontSizeBase300, fontWeight: tokens.fontWeightSemibold },
  group: { display: "grid", gap: tokens.spacingVerticalXS, border: "none", margin: 0, padding: 0, minWidth: 0 },
  legend: { padding: 0, fontSize: tokens.fontSizeBase200, fontWeight: tokens.fontWeightSemibold, color: tokens.colorNeutralForeground3, marginBlockEnd: tokens.spacingVerticalXS },
  fields: { display: "grid", gap: `${tokens.spacingVerticalS} ${tokens.spacingHorizontalM}`, gridTemplateColumns: "repeat(auto-fit, minmax(min(13rem, 100%), 1fr))", alignItems: "start" },
  inline: {
    display: "grid",
    gap: `${tokens.spacingVerticalS} ${tokens.spacingHorizontalM}`,
    gridTemplateColumns: "repeat(2, minmax(0, 1fr)) auto",
    alignItems: "start",
    "@media (max-width: 900px)": { gridTemplateColumns: "minmax(0, 1fr)" },
  },
  inlineButton: { marginBlockStart: "22px", justifySelf: "start" },
  submit: { justifySelf: "start" },
  stack: { display: "grid", gap: tokens.spacingVerticalM },
  guide: { fontSize: tokens.fontSizeBase200 },
  wizard: { marginBlockEnd: tokens.spacingVerticalXL },
  manual: {
    marginBlockStart: tokens.spacingVerticalXXL,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusLarge,
    padding: `${tokens.spacingVerticalM} ${tokens.spacingHorizontalL}`,
  },
  manualSummary: { cursor: "pointer", fontSize: tokens.fontSizeBase300, fontWeight: tokens.fontWeightSemibold },
  manualBody: { display: "grid", gap: tokens.spacingVerticalM, marginBlockStart: tokens.spacingVerticalM },
  keyCell: { display: "inline-flex", alignItems: "center", gap: tokens.spacingHorizontalS, flexWrap: "wrap" },
  serviceHead: { display: "flex", alignItems: "center", gap: `${tokens.spacingVerticalXS} ${tokens.spacingHorizontalM}`, flexWrap: "wrap" },
  address: { color: tokens.colorNeutralForeground2, fontSize: tokens.fontSizeBase200, overflowWrap: "anywhere" },
  models: { listStyleType: "none", margin: `${tokens.spacingVerticalM} 0 0`, padding: 0, display: "grid", gap: tokens.spacingVerticalS },
  modelRow: {
    display: "flex", alignItems: "center", gap: tokens.spacingHorizontalM, flexWrap: "wrap",
    paddingBlockStart: tokens.spacingVerticalS, borderTop: `1px solid ${tokens.colorNeutralStroke2}`,
  },
});

type Model = Schemas["AllowedModelDto"];

/** The global secret that holds a provider's API key: named after the provider, in the form `${secret:NAME}` allows. */
export const providerSecretName = (providerKey: string) => "LLM_" + providerKey.toUpperCase().replace(/[^A-Z0-9]/g, "_");

/**
 * Model providers (DOMAIN-MODEL §4): the LLM services the platform may call, and the models allowed on each. Needed only
 * for agentic scenarios (a model chooses the tools), AI-drafted scenarios and the optional LLM judge; deterministic
 * scenarios call tools directly and need no model. A provider's location and maximum data classification decide which
 * projects' data may be sent to it (SECURITY §7).
 */
export function ProvidersPage() {
  const client = useClient();
  const { t } = useI18n();
  const styles = useStyles();
  const notify = useNotify();
  const classificationName = useClassification();
  const queryClient = useQueryClient();
  const providers = useQuery({ queryKey: ["providers"], queryFn: () => unwrap(client.GET("/api/v1/model-providers")) });
  // Every model, disabled ones too: projects choose from /allowed-models, which leaves those out.
  const models = useQuery({ queryKey: ["allowed-models", "all"], queryFn: () => unwrap(client.GET("/api/v1/allowed-models/all")) });
  const [key, setKey] = useState("");
  const [type, setType] = useState("openai-compatible");
  const [baseUrl, setBaseUrl] = useState("");
  // The service's API key as typed: sent once to be stored encrypted (a global secret), never shown or kept in the page.
  const [apiKey, setApiKey] = useState("");
  const [rekey, setRekey] = useState<{ key: string; value: string } | null>(null);
  const [location, setLocation] = useState("on-prem");
  const [classification, setClassification] = useState("internal");
  const [provider, setProvider] = useState("");
  const [modelId, setModelId] = useState("");
  const [manual, setManual] = useState(false);
  const [deleting, setDeleting] = useState<{ provider: string } | { model: Model } | null>(null);
  const refresh = async () => {
    await queryClient.invalidateQueries({ queryKey: ["providers"] });
    await queryClient.invalidateQueries({ queryKey: ["allowed-models"] });
  };
  // A key needs three things the Api keeps apart: the secret itself, the provider naming it, and the binding that ties
  // the secret to the provider's address (it is sent nowhere else). Until 2026-12-20 only the second had a screen.
  const bind = async (providerKey: string, name: string) => {
    const bindings = await unwrap(client.GET("/api/v1/model-providers/{providerKey}/credential-binding", { params: { path: { providerKey } } }));
    if (!bindings.some((b) => b.secretName === name && !b.invalidatedUtc))
      await unwrap(client.POST("/api/v1/model-providers/{providerKey}/credential-binding", { params: { path: { providerKey } } }));
  };
  const store = (name: string, value: string, providerKey: string) =>
    unwrap(client.PUT("/api/v1/secrets/{name}", { params: { path: { name } }, body: { value, description: `API key of the model provider ${providerKey}` } }));
  const create = useMutation({
    mutationFn: async () => {
      const name = apiKey ? providerSecretName(key) : null;
      if (name) await store(name, apiKey, key);
      await unwrap(client.POST("/api/v1/model-providers", {
        body: { key, type, baseUrl: baseUrl || null, credentialSecretName: name, networkLocation: location, maxDataClassification: classification },
      }));
      if (name) await bind(key, name);
    },
    onSuccess: async () => {
      notify(t("providers.added", { key }));
      setKey("");
      setBaseUrl("");
      setApiKey("");
      await refresh();
    },
  });
  const changeKey = useMutation({
    mutationFn: async ({ key: providerKey, value }: { key: string; value: string }) => {
      const provider = (providers.data ?? []).find((p) => p.key === providerKey)!;
      const name = provider.credentialSecretName ?? providerSecretName(providerKey);
      await store(name, value, providerKey);
      if (!provider.credentialSecretName)
        await unwrap(client.PUT("/api/v1/model-providers/{providerKey}", {
          params: { path: { providerKey } },
          body: { baseUrl: provider.baseUrl, credentialSecretName: name, networkLocation: provider.networkLocation, maxDataClassification: provider.maxDataClassification, enabled: provider.enabled },
        }));
      await bind(providerKey, name);
    },
    onSuccess: async (_, { key: providerKey }) => {
      notify(t("providers.key.saved", { key: providerKey }));
      setRekey(null);
      await refresh();
    },
  });
  const allow = useMutation({
    mutationFn: () =>
      unwrap(client.POST("/api/v1/model-providers/{providerKey}/models", { params: { path: { providerKey: provider } }, body: { modelId, capabilityOverrides: null, pricing: null } })),
    onSuccess: async () => {
      notify(t("providers.allowed", { model: modelId }));
      setModelId("");
      await refresh();
    },
  });
  // Disable and enable keep everything as it is; delete takes a service with its models and its stored key
  //. Executions that used them keep saying what they used.
  const toggleProvider = useMutation({
    mutationFn: (p: (typeof list)[number]) =>
      unwrap(client.PUT("/api/v1/model-providers/{providerKey}", {
        params: { path: { providerKey: p.key } },
        body: { baseUrl: p.baseUrl, credentialSecretName: p.credentialSecretName, networkLocation: p.networkLocation, maxDataClassification: p.maxDataClassification, enabled: !p.enabled },
      })),
    onSuccess: async (p) => {
      notify(t(p.enabled ? "providers.enabledNow" : "providers.disabledNow", { name: p.key }));
      await refresh();
    },
  });
  const toggleModel = useMutation({
    mutationFn: (m: Model) =>
      unwrap(client.PUT("/api/v1/allowed-models/{allowedModelId}", {
        params: { path: { allowedModelId: m.id } },
        body: { enabled: !m.enabled, capabilityOverrides: m.capabilityOverrides, pricing: m.pricing },
      })),
    onSuccess: async (m) => {
      notify(t(m.enabled ? "providers.enabledNow" : "providers.disabledNow", { name: m.modelId }));
      await refresh();
    },
  });
  const remove = useMutation({
    mutationFn: async (target: { provider: string } | { model: Model }) => {
      if ("provider" in target) await unwrap(client.DELETE("/api/v1/model-providers/{providerKey}", { params: { path: { providerKey: target.provider } } }));
      else await unwrap(client.DELETE("/api/v1/allowed-models/{allowedModelId}", { params: { path: { allowedModelId: target.model.id } } }));
      return "provider" in target ? target.provider : target.model.modelId;
    },
    onSuccess: async (name) => {
      notify(t("providers.deleted", { name }));
      setDeleting(null);
      await queryClient.invalidateQueries({ queryKey: ["secrets"] });
      await refresh();
    },
  });
  const toggling = toggleProvider.isPending || toggleModel.isPending;
  const submitProvider = (e: FormEvent) => {
    e.preventDefault();
    create.mutate();
  };
  const submitModel = (e: FormEvent) => {
    e.preventDefault();
    allow.mutate();
  };

  const list = providers.data ?? [];
  const modelList = models.data ?? [];
  const state = (enabled: boolean, name: string, toggle: () => void) => (
    <span className={styles.keyCell}>
      <StatusDot tone={enabled ? "good" : "neutral"}>{enabled ? t("common.yes") : t("common.no")}</StatusDot>
      <Button size="small" disabled={toggling} aria-label={`${t(enabled ? "providers.disable" : "providers.enable")}: ${name}`} onClick={toggle}>
        {t(enabled ? "providers.disable" : "providers.enable")}
      </Button>
    </span>
  );
  const deleteButton = (name: string, target: { provider: string } | { model: Model }) => (
    <Button size="small" appearance="subtle" icon={<Delete16Regular />} aria-label={`${t("providers.delete")}: ${name}`} onClick={() => setDeleting(target)}>
      {t("providers.delete")}
    </Button>
  );
  const whereIs = (p: { networkLocation: string }) => (
    <Chip tone={p.networkLocation === "external" ? "warn" : "neutral"}>{t(p.networkLocation === "external" ? "modelWizard.outside" : "modelWizard.inside")}</Chip>
  );
  const deletingModels = deleting && "provider" in deleting ? modelList.filter((m) => m.providerKey === deleting.provider).length : 0;

  return (
    <>
      <PageHeader title={t("providers.title")} intro={t("providers.intro")} />
      <Reveal label={t("providers.newModel")} open={providers.isSuccess && list.length === 0}>
        <ModelWizard />
      </Reveal>

      {/* One list: each
          service once, with its address, token and state, and its models under it. */}
      <Section title={t("providers.services")} id="providers">
        <div className={styles.stack}>
          {providers.isError && <ErrorMessage error={providers.error} />}
          {models.isError && <ErrorMessage error={models.error} />}
          {(toggleProvider.isError || toggleModel.isError) && <ErrorMessage error={toggleProvider.error ?? toggleModel.error} />}
          {providers.isPending ? (
            <LoadingState rows={2} />
          ) : list.length === 0 ? (
            <EmptyState icon={<BrainCircuit20Regular />} title={t("providers.none")}>
              {t("providers.noneText")}
            </EmptyState>
          ) : (
            [...list].sort((x, y) => x.key.localeCompare(y.key)).map((p) => {
              const own = modelList.filter((m) => m.providerKey === p.key).sort((x, y) => x.modelId.localeCompare(y.modelId));
              return (
                <Panel key={p.key} labelledBy={`service-${p.key}`}>
                  <div className={styles.serviceHead}>
                    <h3 id={`service-${p.key}`} className={styles.formTitle}>
                      <Code plain>{p.key}</Code>
                    </h3>
                    <span className={styles.address}>{p.baseUrl ?? p.type}</span>
                    {whereIs(p)}
                    <span className={styles.address}>{t("providers.maxClassification")}: {classificationName(p.maxDataClassification)}</span>
                    <span className={styles.keyCell}>
                      {p.credentialSecretName ? t("providers.key.set") : t("providers.key.none")}
                      <Button
                        size="small"
                        aria-label={`${t(p.credentialSecretName ? "providers.key.change" : "providers.key.add")}: ${p.key}`}
                        onClick={() => setRekey({ key: p.key, value: "" })}
                      >
                        {t(p.credentialSecretName ? "providers.key.change" : "providers.key.add")}
                      </Button>
                    </span>
                    {state(p.enabled, p.key, () => toggleProvider.mutate(p))}
                    {deleteButton(p.key, { provider: p.key })}
                  </div>
                  {own.length === 0 ? (
                    <p className={styles.note}>{t("providers.noModelsOf")}</p>
                  ) : (
                    <ul className={styles.models} aria-label={t("providers.modelsOf", { name: p.key })}>
                      {own.map((m) => (
                        <li key={m.id} className={styles.modelRow}>
                          <Code plain>{m.modelId}</Code>
                          {state(m.enabled, m.modelId, () => toggleModel.mutate(m))}
                          {deleteButton(m.modelId, { model: m })}
                        </li>
                      ))}
                    </ul>
                  )}
                </Panel>
              );
            })
          )}
        </div>
      </Section>

      <ConfirmDialog
        open={rekey !== null}
        danger={false}
        busy={changeKey.isPending || !rekey?.value}
        title={t("providers.key.title", { key: rekey?.key ?? "" })}
        confirmLabel={t("providers.key.save")}
        onConfirm={() => rekey && changeKey.mutate(rekey)}
        onCancel={() => {
          setRekey(null);
          changeKey.reset();
        }}
      >
        <Field label={t("providers.apiKey")} hint={t("providers.key.replaceHint")}>
          <Input type="password" autoComplete="off" value={rekey?.value ?? ""} onChange={(_, d) => setRekey((r) => (r ? { ...r, value: d.value } : r))} />
        </Field>
        {changeKey.isError && <ErrorMessage error={changeKey.error} />}
      </ConfirmDialog>

      <ConfirmDialog
        open={deleting !== null}
        busy={remove.isPending}
        title={deleting && "provider" in deleting ? t("providers.delete.serviceTitle", { name: deleting.provider }) : t("providers.delete.modelTitle", { name: deleting?.model.modelId ?? "" })}
        confirmLabel={t("providers.delete")}
        onConfirm={() => deleting && remove.mutate(deleting)}
        onCancel={() => {
          setDeleting(null);
          remove.reset();
        }}
      >
        <p>{deleting && "provider" in deleting ? t("providers.delete.serviceText", { count: deletingModels }) : t("providers.delete.modelText")}</p>
        <p>{t("providers.delete.history")}</p>
        {remove.isError && <ErrorMessage error={remove.error} />}
      </ConfirmDialog>


      {/* The form at the top does both of these; two more ways to add the same thing on one page were read as two
          different things to do. Closed until a person opens it. */}
      <details className={styles.manual} open={manual}>
        <summary
          className={styles.manualSummary}
          onClick={(e) => {
            e.preventDefault();
            setManual(!manual);
          }}
        >
          {t("providers.manual")}
        </summary>
        <div className={styles.manualBody}>
          <p className={styles.note}>{t("providers.manualText")}</p>
          <h3 className={styles.formTitle}>{t("providers.manual.service")}</h3>
        <div className={styles.split}>
          <Panel>
            <form className={styles.form} onSubmit={submitProvider} aria-label={t("providers.add")}>
              <fieldset className={styles.group}>
                <legend className={styles.legend}>{t("providers.group.service")}</legend>
                <div className={styles.fields}>
                  <Field label={t("projects.key")} required hint={t("common.keyHint")}>
                    <Input value={key} onChange={(_, d) => setKey(d.value.toLowerCase().replace(/\s+/g, "-"))} />
                  </Field>
                  <Field label={t("providers.type")} hint={t("providers.typeHint")}>
                    <Select value={type} onChange={(_, d) => setType(d.value)}>
                      {["openai-compatible", "ollama", "openai", "anthropic", "gemini"].map((v) => (
                        <option key={v} value={v}>
                          {v}
                        </option>
                      ))}
                    </Select>
                  </Field>
                </div>
              </fieldset>
              <fieldset className={styles.group}>
                <legend className={styles.legend}>{t("providers.group.connection")}</legend>
                <div className={styles.fields}>
                  <Field label={t("providers.baseUrl")} hint={t("providers.baseUrlHint")}>
                    <Input value={baseUrl} onChange={(_, d) => setBaseUrl(d.value)} />
                  </Field>
                  <Field label={t("providers.apiKey")} hint={t("providers.apiKeyHint")}>
                    <Input type="password" autoComplete="off" value={apiKey} onChange={(_, d) => setApiKey(d.value)} />
                  </Field>
                </div>
              </fieldset>
              <fieldset className={styles.group}>
                <legend className={styles.legend}>{t("providers.group.data")}</legend>
                <div className={styles.fields}>
                  <Field label={t("providers.location")} hint={t("providers.locationHint")}>
                    <Select value={location} onChange={(_, d) => setLocation(d.value)}>
                      <option value="on-prem">on-prem</option>
                      <option value="external">external</option>
                    </Select>
                  </Field>
                  <Field label={t("providers.maxClassification")} hint={t("providers.classificationHint")}>
                    <Select value={classification} onChange={(_, d) => setClassification(d.value)}>
                      {classifications.map((v) => (
                        <option key={v} value={v}>
                          {classificationName(v)}
                        </option>
                      ))}
                    </Select>
                  </Field>
                </div>
              </fieldset>
              <Button type="submit" appearance="primary" className={styles.submit} disabled={create.isPending || !key}>
                {t("providers.add")}
              </Button>
              {create.isError && <ErrorMessage error={create.error} />}
            </form>
          </Panel>
          <Panel labelledBy="classes-title" className={styles.guide}>
            <h3 id="classes-title" className={styles.formTitle}>
              {t("classification.title")}
            </h3>
            <ClassificationGuide forProviders />
          </Panel>
        </div>

          {list.length > 0 && (
            <Panel labelledBy="allow-model-title">
              <h3 id="allow-model-title" className={styles.formTitle}>
                {t("providers.manual.model")}
              </h3>
              <form className={styles.inline} onSubmit={submitModel} aria-label={t("providers.allow")}>
                <Field label={t("providers.provider")}>
                  <Select value={provider} onChange={(_, d) => setProvider(d.value)}>
                    <option value="">{t("providers.chooseProvider")}</option>
                    {list.map((p) => (
                      <option key={p.key} value={p.key}>
                        {p.key}
                      </option>
                    ))}
                  </Select>
                </Field>
                <Field label={t("providers.modelId")} hint={t("providers.modelIdHint")}>
                  <Input value={modelId} onChange={(_, d) => setModelId(d.value)} />
                </Field>
                <Button type="submit" className={styles.inlineButton} disabled={allow.isPending || !provider || !modelId}>
                  {t("providers.allow")}
                </Button>
              </form>
              {allow.isError && <ErrorMessage error={allow.error} />}
            </Panel>
          )}
          {!list.length && <p className={styles.note}>{t("providers.noModelsFirst")}</p>}
        </div>
      </details>
    </>
  );
}
