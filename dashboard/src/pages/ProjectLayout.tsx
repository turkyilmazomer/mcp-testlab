import { MessageBar, MessageBarBody, makeStyles, tokens } from "@fluentui/react-components";
import { ArrowLeft16Regular } from "@fluentui/react-icons";
import { useQuery } from "@tanstack/react-query";
import { Link, Navigate, Outlet, useLocation, useParams } from "react-router";
import { unwrap, useClient } from "../api";
import { useI18n } from "../i18n";
import { locateInProject, movedPages, projectHref } from "../shell/navigation";
import { PageTabs } from "../shell/PageTabs";

const useStyles = makeStyles({
  back: {
    display: "inline-flex", alignItems: "center", gap: tokens.spacingHorizontalXS, marginBlockEnd: tokens.spacingVerticalM,
    color: tokens.colorNeutralForeground2, textDecoration: "none", ":hover": { color: tokens.colorNeutralForeground1, textDecoration: "underline" },
  },
});

/**
 * Every project page sits in this frame. The sidebar lists the project's groups and the top bar says where you are; here,
 * the pages of the current group are tabs, and a page reached from another one shows the way back to it.
 */
export function ProjectLayout() {
  const { projectKey = "" } = useParams();
  const { t } = useI18n();
  const client = useClient();
  const styles = useStyles();
  const location = useLocation();
  const project = useQuery({
    queryKey: ["project", projectKey],
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}", { params: { path: { projectKey } } })),
  });
  const { group, item, deeper, parent } = locateInProject(location.pathname, projectKey);

  return (
    <>
      {/* A page about one thing (a run, a test set) has its way back instead of the tabs. */}
      {!deeper && !parent && (
        <PageTabs
          label={t("projectNav.pagesOf", { group: t(group.label) })}
          tabs={group.items.filter((i) => !i.hidden).map((i) => ({ to: projectHref(projectKey, i.path), label: t(i.label), current: i.path === item.path }))}
        />
      )}
      {parent && !deeper && (
        <Link className={styles.back} to={projectHref(projectKey, parent.path)}>
          <ArrowLeft16Regular aria-hidden="true" />
          {t(parent.label)}
        </Link>
      )}
      {project.data?.status === "archived" && (
        <MessageBar intent="warning">
          <MessageBarBody>{t("project.archivedBanner")}</MessageBarBody>
        </MessageBar>
      )}
      <Outlet />
    </>
  );
}

/** An address of an earlier version leads to where its content is now, with its query (an open suite, a filter) kept. */
export function Moved({ from }: { from: string }) {
  const { projectKey = "" } = useParams();
  const { search } = useLocation();
  return <Navigate replace to={{ pathname: projectHref(projectKey, movedPages[from]!), search }} />;
}
