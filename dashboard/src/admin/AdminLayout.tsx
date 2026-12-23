import { Outlet, useLocation } from "react-router";
import { useMe } from "../api";
import { useI18n } from "../i18n";
import { locateInAdmin } from "../shell/navigation";
import { PageTabs } from "../shell/PageTabs";

/** Every administration page sits in this frame: the pages of its subject are tabs above it. */
export function AdminLayout() {
  const { t } = useI18n();
  const me = useMe().data;
  const { pathname } = useLocation();
  const where = me && locateInAdmin(pathname, me);
  return (
    <>
      {where && (
        <PageTabs
          label={t("projectNav.pagesOf", { group: t(where.group.label) })}
          tabs={where.group.items.map((i) => ({ to: i.to, label: t(i.label), current: i === where.item }))}
        />
      )}
      <Outlet />
    </>
  );
}
