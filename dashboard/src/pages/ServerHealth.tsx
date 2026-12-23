import { MessageBar, MessageBarBody } from "@fluentui/react-components";
import { Link } from "react-router";
import type { Schemas } from "../api";
import { useI18n } from "../i18n";
import { useFormat } from "../ui";

/** Workers look at every server each half minute; pages that show it ask as often as that is worth. */
export const HEALTH_REFRESH_MS = 15_000;

/** The server's address does not answer, as a worker last saw it. "Not known" is not down. */
export const isDown = (e: Schemas["ServerEnvironmentDto"] | undefined) => e?.health?.status === "down";

/** Said above everything that would run: nothing can, until the server answers (the Api refuses it too). */
export function ServerDown({ projectKey, server, environment }: { projectKey: string; server: Schemas["ServerDto"]; environment: string }) {
  const { t } = useI18n();
  const f = useFormat();
  const health = server.environments.find((e) => e.environment === environment)?.health;
  if (health?.status !== "down") return null;
  return (
    <MessageBar intent="error" layout="multiline">
      <MessageBarBody>
        {t("health.testsOff", { server: server.name, when: health.sinceUtc ? f.relative(health.sinceUtc) : "—" })}{" "}
        <Link to={`/projects/${encodeURIComponent(projectKey)}/servers?server=${encodeURIComponent(server.key)}`}>{t("home.seeWhy")}</Link>
      </MessageBarBody>
    </MessageBar>
  );
}
