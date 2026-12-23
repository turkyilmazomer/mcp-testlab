import { useMutation, useQueryClient } from "@tanstack/react-query";
import { unwrap, useClient } from "../api";
import { useI18n } from "../i18n";
import { ConfirmDialog, ErrorMessage, useNotify } from "../ui";

/** Deletes one test after a question that says what goes with it and what stays. `test` is the one asked about, or null. */
export function DeleteTest({ projectKey, test, onClose, onDeleted }: {
  projectKey: string;
  test: { key: string; title: string } | null;
  onClose(): void;
  onDeleted?(key: string): void;
}) {
  const { t } = useI18n();
  const client = useClient();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const remove = useMutation({
    mutationFn: (scenarioKey: string) => unwrap(client.DELETE("/api/v1/projects/{projectKey}/scenarios/{scenarioKey}", { params: { path: { projectKey, scenarioKey } } })),
    onSuccess: (_, key) => {
      notify(t("tests.deleted"));
      onClose();
      onDeleted?.(key);
      // Lists that name tests; not the deleted test itself, which would only answer "not found" now.
      return queryClient.invalidateQueries({ predicate: (q) => q.queryKey[1] === projectKey && ["scenarios", "suites", "suite", "dataset", "datasets", "coverage"].includes(String(q.queryKey[0])) });
    },
  });
  return (
    <ConfirmDialog open={test != null} title={t("tests.deleteTitle", { title: test?.title ?? "" })} confirmLabel={t("tests.deleteNow")} busy={remove.isPending}
      onConfirm={() => test && remove.mutate(test.key)} onCancel={() => { remove.reset(); onClose(); }}>
      <p>{t("tests.deleteConfirm")}</p>
      {remove.isError && <ErrorMessage error={remove.error} />}
    </ConfirmDialog>
  );
}
