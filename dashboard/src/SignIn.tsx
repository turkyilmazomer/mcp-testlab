import { Button, Field, Input, MessageBar, MessageBarBody, makeStyles, tokens } from "@fluentui/react-components";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState, type FormEvent } from "react";
import { useLocation, useSearchParams } from "react-router";
import { ApiError, unwrap, useClient } from "./api";
import { useI18n } from "./i18n";
import { Logo } from "./shell/Logo";
import { ErrorMessage, LoadingState } from "./ui";

const useStyles = makeStyles({
  canvas: {
    minHeight: "100vh",
    boxSizing: "border-box",
    display: "grid",
    placeItems: "center",
    padding: `${tokens.spacingVerticalXXXL} ${tokens.spacingHorizontalL}`,
    backgroundColor: tokens.colorNeutralBackground2,
    color: tokens.colorNeutralForeground1,
  },
  column: { width: "100%", maxWidth: "25rem", display: "grid", gap: tokens.spacingVerticalL },
  brand: { display: "flex", alignItems: "center", justifyContent: "center", gap: tokens.spacingHorizontalS },
  brandName: { fontWeight: tokens.fontWeightSemibold, fontSize: tokens.fontSizeBase400, letterSpacing: "-0.01em" },
  card: {
    display: "grid",
    gap: tokens.spacingVerticalL,
    padding: `${tokens.spacingVerticalXXL} ${tokens.spacingHorizontalXXL}`,
    backgroundColor: tokens.colorNeutralBackground1,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusXLarge,
    boxShadow: tokens.shadow4,
    "@media (max-width: 480px)": { padding: tokens.spacingHorizontalL },
  },
  head: { display: "grid", gap: tokens.spacingVerticalXS },
  title: { margin: 0, fontSize: tokens.fontSizeBase500, lineHeight: tokens.lineHeightBase500, fontWeight: tokens.fontWeightSemibold, letterSpacing: "-0.01em" },
  body: { margin: 0, color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200, lineHeight: tokens.lineHeightBase200 },
  section: { display: "grid", gap: tokens.spacingVerticalM },
  subtitle: { margin: 0, fontSize: tokens.fontSizeBase300, fontWeight: tokens.fontWeightSemibold },
  form: { display: "grid", gap: tokens.spacingVerticalM },
  wide: { width: "100%" },
  or: {
    display: "flex",
    alignItems: "center",
    gap: tokens.spacingHorizontalM,
    margin: 0,
    color: tokens.colorNeutralForeground3,
    fontSize: tokens.fontSizeBase200,
    "::before": { content: '""', flexGrow: 1, borderTop: `1px solid ${tokens.colorNeutralStroke2}` },
    "::after": { content: '""', flexGrow: 1, borderTop: `1px solid ${tokens.colorNeutralStroke2}` },
  },
  message: { margin: 0 },
});

/**
 * Sign-in (SECURITY §3): with the organization's identity provider (OIDC), with a built-in local account, or either —
 * whatever this installation offers. A local account whose password was set by an administrator (or at bootstrap)
 * must choose a new one before the session starts. Shown before the shell: a centred card on the app's canvas.
 */
export function SignIn() {
  const { t } = useI18n();
  const client = useClient();
  const styles = useStyles();
  const queryClient = useQueryClient();
  const location = useLocation();
  const [params] = useSearchParams();
  const returnUrl = encodeURIComponent(location.pathname + (location.search.replace(/[?&]login=failed/, "") || ""));
  const options = useQuery({ queryKey: ["sign-in-options"], queryFn: () => unwrap(client.GET("/bff/sign-in-options")) });
  const [userName, setUserName] = useState("");
  const [password, setPassword] = useState("");
  const [newPassword, setNewPassword] = useState("");
  const [repeat, setRepeat] = useState("");
  const [mustChange, setMustChange] = useState(false);
  const signIn = useMutation({
    mutationFn: () => unwrap(client.POST("/bff/local-login", { body: { userName, password, newPassword: mustChange ? newPassword : null } })),
    onSuccess: async () => {
      client.resetAntiforgery();   // the anti-forgery token is bound to the signed-in user
      await queryClient.invalidateQueries({ queryKey: ["me"] });
    },
    onError: (error) => {
      if (error instanceof ApiError && error.problem?.type?.endsWith(":password-change-required")) setMustChange(true);
    },
  });
  const mismatch = mustChange && repeat.length > 0 && repeat !== newPassword;
  const submit = (e: FormEvent) => {
    e.preventDefault();
    if (!mismatch) signIn.mutate();
  };
  const failure = signIn.error instanceof ApiError ? signIn.error : null;
  const changeRequired = failure?.problem?.type?.endsWith(":password-change-required");

  const brand = (
    <div className={styles.brand}>
      <Logo size={28} />
      <span className={styles.brandName}>{t("app.title")}</span>
    </div>
  );

  if (options.isPending || options.isError)
    return (
      <main className={styles.canvas}>
        <div className={styles.column}>
          {brand}
          <div className={styles.card}>{options.isPending ? <LoadingState rows={3} /> : <ErrorMessage error={options.error} />}</div>
        </div>
      </main>
    );
  const { oidc, localAccounts } = options.data;

  return (
    <main className={styles.canvas}>
      <div className={styles.column}>
        {brand}
        <div className={styles.card}>
          <div className={styles.head}>
            <h1 className={styles.title}>{t("signIn.title")}</h1>
            <p className={styles.body}>{t("signIn.body")}</p>
          </div>
          {params.get("login") === "failed" && (
            <MessageBar intent="error" layout="multiline" className={styles.message}>
              <MessageBarBody>{t("signIn.failed")}</MessageBarBody>
            </MessageBar>
          )}
          {localAccounts && (
            <section className={styles.section} aria-labelledby="local-sign-in">
              <h2 id="local-sign-in" className={styles.subtitle}>
                {mustChange ? t("signIn.newPasswordTitle") : t("signIn.localTitle")}
              </h2>
              {mustChange && <p className={styles.body}>{t("signIn.newPasswordIntro")}</p>}
              <form className={styles.form} onSubmit={submit} aria-label={t("signIn.localTitle")}>
                <Field label={t("signIn.userName")} required>
                  <Input value={userName} autoComplete="username" disabled={mustChange} onChange={(_, d) => setUserName(d.value)} />
                </Field>
                <Field label={mustChange ? t("signIn.currentPassword") : t("signIn.password")} required>
                  <Input type="password" value={password} autoComplete="current-password" disabled={mustChange} onChange={(_, d) => setPassword(d.value)} />
                </Field>
                {mustChange && (
                  <>
                    <Field label={t("signIn.newPassword")} required hint={t("signIn.passwordRule")}>
                      <Input type="password" value={newPassword} autoComplete="new-password" onChange={(_, d) => setNewPassword(d.value)} />
                    </Field>
                    <Field label={t("signIn.repeatPassword")} required validationMessage={mismatch ? t("signIn.mismatch") : undefined}>
                      <Input type="password" value={repeat} autoComplete="new-password" onChange={(_, d) => setRepeat(d.value)} />
                    </Field>
                  </>
                )}
                <Button
                  type="submit"
                  appearance={oidc && !mustChange ? "secondary" : "primary"}
                  className={styles.wide}
                  disabled={signIn.isPending || !userName || !password || (mustChange && (!newPassword || newPassword !== repeat))}
                >
                  {mustChange ? t("signIn.saveAndSignIn") : t("signIn.localButton")}
                </Button>
                {failure && !changeRequired && (
                  <MessageBar intent="error" layout="multiline" className={styles.message}>
                    <MessageBarBody>
                      {failure.status === 401 ? t("signIn.wrong") : failure.status === 429 ? t("signIn.tooMany") : failure.message}
                      {failure.status === 401 && oidc && <> {t("signIn.wrongCompany", { button: t("signIn.button") })}</>}
                    </MessageBarBody>
                  </MessageBar>
                )}
              </form>
            </section>
          )}
          {localAccounts && oidc && <p className={styles.or}>{t("signIn.or")}</p>}
          {oidc && (
            <Button as="a" appearance="primary" className={styles.wide} href={`/bff/login?returnUrl=${returnUrl}`}>
              {t("signIn.button")}
            </Button>
          )}
          {!mustChange && (
            <p className={styles.body}>
              {t("signIn.noAccount")}
              {oidc && <> {t("signIn.noAccountCompany")}</>}
            </p>
          )}
        </div>
      </div>
    </main>
  );
}
