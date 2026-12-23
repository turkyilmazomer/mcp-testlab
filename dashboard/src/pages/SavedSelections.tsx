import { Button, Field, Input, Menu, MenuItem, MenuList, MenuPopover, MenuTrigger, makeStyles, tokens } from "@fluentui/react-components";
import { ChevronDown16Regular, Delete16Regular, Save16Regular } from "@fluentui/react-icons";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState, type FormEvent } from "react";
import { hasProject, unwrap, useClient, useMe, type Schemas } from "../api";
import { useI18n } from "../i18n";
import { ConfirmDialog, ErrorMessage, useNotify } from "../ui";
import { keyFromTitle } from "./gatePolicy";

const useStyles = makeStyles({
  row: { display: "flex", gap: tokens.spacingHorizontalS, alignItems: "end", flexWrap: "wrap" },
  form: { display: "flex", gap: tokens.spacingHorizontalS, alignItems: "end", flexWrap: "wrap" },
});

type Suite = Schemas["SuiteSummaryDto"];

/**
 * Tests ticked together, kept under a name (the platform's test suites). They were a page of their own beside "test
 * sets", and nobody could tell the two apart; choosing tests happens in the list, so
 * keeping a choice belongs there. The Api and `sentinel run --suite KEY` are the same as before.
 */
export function SavedSelections({ projectKey, server, chosen, onPick }: { projectKey: string; server: string; chosen: string[]; onPick(suite: Schemas["SuiteDto"]): void }) {
  const { t } = useI18n();
  const styles = useStyles();
  const client = useClient();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const edit = hasProject(useMe().data, projectKey, "scenarios.edit");
  const path = { projectKey };
  const [name, setName] = useState<string | null>(null);
  const [deleting, setDeleting] = useState<Suite | null>(null);
  const suites = useQuery({ queryKey: ["suites", projectKey], queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/suites", { params: { path } })) });
  const mine = (suites.data ?? []).filter((s) => s.server === server);
  const refresh = () => queryClient.invalidateQueries({ queryKey: ["suites", projectKey] });
  const pick = useMutation({
    mutationFn: (suiteKey: string) => unwrap(client.GET("/api/v1/projects/{projectKey}/suites/{suiteKey}", { params: { path: { ...path, suiteKey } } })),
    onSuccess: onPick,
  });
  const save = useMutation({
    mutationFn: async (title: string) => {
      const suiteKey = keyFromTitle(title);
      await unwrap(client.POST("/api/v1/projects/{projectKey}/suites", { params: { path }, body: { key: suiteKey, name: title, server, description: null } }));
      // One request per test, in order: the platform stores a suite entry by entry.
      for (const scenarioKey of chosen)
        await unwrap(client.PUT("/api/v1/projects/{projectKey}/suites/{suiteKey}/entries/{scenarioKey}", { params: { path: { ...path, suiteKey, scenarioKey } }, body: { pinnedVersion: null } }));
      return title;
    },
    onSuccess: (title) => {
      setName(null);
      notify(t("tests.saved.done", { name: title }));
    },
    onSettled: refresh,
  });
  const remove = useMutation({
    mutationFn: (suiteKey: string) => unwrap(client.DELETE("/api/v1/projects/{projectKey}/suites/{suiteKey}", { params: { path: { ...path, suiteKey } } })),
    onSuccess: () => {
      setDeleting(null);
      return refresh();
    },
  });
  const submit = (e: FormEvent) => {
    e.preventDefault();
    if (name?.trim() && keyFromTitle(name)) save.mutate(name.trim());
  };
  if (mine.length === 0 && !(edit && chosen.length > 0)) return null;
  return (
    <>
      <div className={styles.row}>
        {mine.length > 0 && (
          <Menu>
            <MenuTrigger disableButtonEnhancement>
              <Button icon={<ChevronDown16Regular />} iconPosition="after" disabled={pick.isPending}>{t("tests.saved")}</Button>
            </MenuTrigger>
            <MenuPopover>
              <MenuList>
                {mine.map((s) => (
                  <MenuItem key={s.key} secondaryContent={t("tests.saved.count", { count: s.entries })} title={`sentinel run --remote --suite ${s.key}`} onClick={() => pick.mutate(s.key)}>
                    {s.name}
                  </MenuItem>
                ))}
                {edit && mine.map((s) => (
                  <MenuItem key={`delete-${s.key}`} icon={<Delete16Regular />} onClick={() => setDeleting(s)}>{t("tests.saved.delete", { name: s.name })}</MenuItem>
                ))}
              </MenuList>
            </MenuPopover>
          </Menu>
        )}
        {edit && chosen.length > 0 && name === null && (
          <Button appearance="subtle" icon={<Save16Regular />} onClick={() => { save.reset(); setName(""); }}>{t("tests.saved.save")}</Button>
        )}
      </div>
      {name !== null && (
        <form className={styles.form} onSubmit={submit} aria-label={t("tests.saved.save")}>
          <Field label={t("tests.saved.name")} hint={t("tests.saved.nameHint", { count: chosen.length })}>
            <Input value={name} autoFocus maxLength={120} onChange={(_, d) => setName(d.value)} />
          </Field>
          <Button type="submit" appearance="primary" disabled={!name.trim() || !keyFromTitle(name) || chosen.length === 0 || save.isPending}>{t("tests.saved.keep")}</Button>
          <Button onClick={() => setName(null)}>{t("common.cancel")}</Button>
        </form>
      )}
      {pick.isError && <ErrorMessage error={pick.error} />}
      {save.isError && <ErrorMessage error={save.error} />}
      <ConfirmDialog
        open={deleting != null}
        title={t("suites.deleteConfirmTitle", { name: deleting?.name ?? "" })}
        confirmLabel={t("servers.deleteNow")}
        busy={remove.isPending}
        onConfirm={() => deleting && remove.mutate(deleting.key)}
        onCancel={() => { setDeleting(null); remove.reset(); }}
      >
        <p>{t("suites.deleteConfirm")}</p>
        {remove.isError && <ErrorMessage error={remove.error} />}
      </ConfirmDialog>
    </>
  );
}
