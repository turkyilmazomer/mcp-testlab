import { FluentProvider, makeStyles, tokens } from "@fluentui/react-components";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { useEffect, useState, type ReactNode } from "react";
import { Navigate, Route, Routes } from "react-router";
import { ClientContext, hasGlobal, useMe, type Client, type Schemas } from "./api";
import { I18nProvider, useI18n } from "./i18n";
import type { Locale } from "./messages";
import { Shell } from "./shell/Shell";
import { ThemeModeContext, initialThemeMode, storeThemeMode, themeOf, useWideScreen, type ThemeMode } from "./theme";
import { EmptyState, ErrorMessage, LoadingState } from "./ui";
import { HomePage } from "./pages/Home";
import { AuditPage } from "./admin/Audit";
import { ProvidersPage } from "./admin/Providers";
import { TeamsPage } from "./admin/Teams";
import { UsersPage } from "./admin/Users";
import { WorkersPage } from "./admin/Workers";
import { OAuthReturnPage, ServersPage } from "./pages/Servers";
import { TestsPage } from "./pages/Tests";
import { SecretsPage } from "./pages/Secrets";
import { ProjectSettingsPage } from "./pages/ProjectSettings";
import { StartPage } from "./pages/Start";
import { SignIn } from "./SignIn";
import { AccountPage } from "./pages/Account";
import { Moved, ProjectLayout } from "./pages/ProjectLayout";
import { AdminLayout } from "./admin/AdminLayout";
import { movedPages } from "./shell/navigation";
import { NetworkRulesPage } from "./admin/NetworkRules";
import { CatalogImpactPage } from "./pages/CatalogImpact";
import { DatasetPage, DatasetsPage } from "./pages/Datasets";
import { ExecutionItemPage } from "./pages/ExecutionItem";
import { ExecutionPage, ExecutionsPage, PollIntervalContext } from "./pages/Executions";
import { ProjectPage } from "./pages/Project";
import { ReviewPage } from "./pages/Review";
import { RunPage } from "./pages/Run";
import { CoveragePage } from "./pages/Coverage";
import { GatesPage } from "./pages/Gates";
import { ReleasesPage } from "./pages/Releases";
import { MyWorkPage } from "./pages/Scenarios";
import { TrendsPage } from "./pages/Trends";
import { TriagePage } from "./pages/Triage";
import { ScenarioDetailPage } from "./pages/ScenarioDetail";
import { ScenarioWizardPage } from "./pages/ScenarioWizard";

/** `pollIntervalMs`: live-progress polling interval (tests shorten it). */
export function App({ client, locale, pollIntervalMs = 2000 }: { client: Client; locale?: Locale; pollIntervalMs?: number }) {
  const [queryClient] = useState(() => new QueryClient({ defaultOptions: { queries: { retry: false, refetchOnWindowFocus: false } } }));
  const [mode, setModeState] = useState<ThemeMode>(initialThemeMode);
  const theme = themeOf(mode, useWideScreen());
  const setMode = (next: ThemeMode) => {
    storeThemeMode(next);
    setModeState(next);
  };
  // The page behind the app (overscroll, scrollbars) follows the theme; set through the CSSOM, which the CSP allows.
  useEffect(() => {
    document.documentElement.style.colorScheme = mode;
    document.body.style.backgroundColor = theme.colorNeutralBackground2;
    document.body.style.margin = "0";
  }, [mode, theme]);
  return (
    <ThemeModeContext.Provider value={{ mode, setMode }}>
    {/* No className on the provider: Fluent copies it to the portal node of toasts, menus and dialogs. */}
    <FluentProvider theme={theme}>
      <div className={useRootStyles().root}>
      <I18nProvider {...(locale ? { locale } : {})}>
        <ClientContext.Provider value={client}>
          <QueryClientProvider client={queryClient}>
            <PollIntervalContext.Provider value={pollIntervalMs}>
              <Session />
            </PollIntervalContext.Provider>
          </QueryClientProvider>
        </ClientContext.Provider>
      </I18nProvider>
      </div>
    </FluentProvider>
    </ThemeModeContext.Provider>
  );
}

const useRootStyles = makeStyles({
  root: { minHeight: "100vh", backgroundColor: tokens.colorNeutralBackground2, WebkitFontSmoothing: "antialiased", MozOsxFontSmoothing: "grayscale" },
  center: { display: "grid", placeItems: "center", minHeight: "60vh", padding: tokens.spacingHorizontalXL },
});

/** Signed in → the shell; 401 → the sign-in page (the SPA shell is the only post-login landing, OQ-23). */
function Session() {
  const { t } = useI18n();
  const me = useMe();
  const styles = useRootStyles();
  if (me.isPending)
    return (
      <div className={styles.center}>
        <LoadingState rows={3} label={t("app.loading")} />
      </div>
    );
  if (me.isError)
    return (
      <div className={styles.center}>
        <ErrorMessage error={me.error} />
      </div>
    );
  return me.data ? <Routed me={me.data} /> : <SignIn />;
}

function Routed({ me }: { me: Schemas["MeResponse"] }) {
  const { t } = useI18n();
  return (
    <Shell me={me}>
          <Routes>
            <Route path="/" element={<HomePage />} />
            <Route path="/projects" element={<Navigate replace to="/" />} />
            <Route path="/projects/:projectKey" element={<ProjectLayout />}>
              <Route index element={<ProjectPage />} />
              {Object.keys(movedPages).map((from) => <Route key={from} path={from} element={<Moved from={from} />} />)}
              <Route path="work" element={<MyWorkPage />} />
              <Route path="tests" element={<TestsPage />} />
              <Route path="scenarios/new" element={<ScenarioWizardPage />} />
              <Route path="scenarios/:scenarioKey" element={<ScenarioDetailPage />} />
              <Route path="scenarios/:scenarioKey/versions/:number/review" element={<ReviewPage />} />
              <Route path="datasets" element={<DatasetsPage />} />
              <Route path="datasets/:datasetKey" element={<DatasetPage />} />
              <Route path="servers" element={<ServersPage />} />
              <Route path="oauth/:signInId" element={<OAuthReturnPage />} />
              <Route path="secrets" element={<SecretsPage />} />
              <Route path="settings" element={<ProjectSettingsPage />} />
              <Route path="run" element={<RunPage />} />
              <Route path="gates" element={<GatesPage />} />
              <Route path="coverage" element={<CoveragePage />} />
              <Route path="triage" element={<TriagePage />} />
              <Route path="releases" element={<ReleasesPage />} />
              <Route path="trends" element={<TrendsPage />} />
              <Route path="catalog-impact" element={<CatalogImpactPage />} />
              <Route path="executions" element={<ExecutionsPage />} />
              <Route path="executions/:executionId" element={<ExecutionPage />} />
              <Route path="executions/:executionId/items/:scenario/:target/:trial" element={<ExecutionItemPage />} />
            </Route>
            <Route path="/start" element={<StartPage />} />
            <Route path="/account" element={<AccountPage />} />
            <Route element={<AdminLayout />}>
              <Route path="/admin/teams" element={<Guard allowed={hasGlobal(me, "teams.manage")}><TeamsPage /></Guard>} />
              <Route path="/admin/users" element={<Guard allowed={hasGlobal(me, "users.manage")}><UsersPage /></Guard>} />
              <Route path="/admin/providers" element={<Guard allowed={hasGlobal(me, "providers.manage")}><ProvidersPage /></Guard>} />
              <Route path="/admin/network-rules" element={<Guard allowed={hasGlobal(me, "network.manage")}><NetworkRulesPage /></Guard>} />
              <Route path="/admin/workers" element={<Guard allowed={hasGlobal(me, "workers.manage")}><WorkersPage /></Guard>} />
              <Route path="/admin/audit" element={<Guard allowed={hasGlobal(me, "audit.read")}><AuditPage /></Guard>} />
            </Route>
            <Route path="/oauth/unknown" element={<NotFound text={t("oauthReturn.unknown")} />} />
            <Route path="*" element={<NotFound />} />
          </Routes>
    </Shell>
  );
}

/** Hides admin pages without the permission; the Api enforces it regardless. */
function Guard({ allowed, children }: { allowed: boolean; children: ReactNode }) {
  return allowed ? children : <NotFound />;
}

function NotFound({ text }: { text?: string }) {
  const { t } = useI18n();
  return (
    <>
      <h1>{t("common.notFoundTitle")}</h1>
      <EmptyState title={text ?? t("common.notFound")} />
    </>
  );
}

export { ErrorMessage };
