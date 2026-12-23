import { useEffect, useState } from "react";

/** The dashboard's script as a page names it: /assets/index-<hash>.js. The hash changes with every build. */
export function scriptOf(html: string): string | null {
  return /<script[^>]*\bsrc="(\/assets\/[^"]+\.js)"/.exec(html)?.[1] ?? null;
}

const loadedScript = () => document.querySelector('script[type="module"][src^="/assets/"]')?.getAttribute("src") ?? null;

/**
 * True once the Api serves a newer dashboard than the one this tab loaded. A tab left open over an update keeps
 * running the old code: pages then lack what was added since (seen: the buttons that confirm a draft's expectations),
 * and nothing tells the person why. Checked when the tab is looked at again and every few minutes; a failed check
 * says nothing. Not active where the page was not built (development, tests without a script element).
 */
export function useNewerDashboard(intervalMs = 5 * 60_000): boolean {
  const [newer, setNewer] = useState(false);
  useEffect(() => {
    const loaded = loadedScript();
    if (!loaded || newer) return;
    let stopped = false;
    const check = async () => {
      try {
        const response = await fetch("/", { cache: "no-store", headers: { Accept: "text/html" } });
        if (!response.ok) return;
        const served = scriptOf(await response.text());
        if (!stopped && served && served !== loaded) setNewer(true);
      } catch {
        // offline or the Api is restarting: the next check will tell
      }
    };
    const onVisible = () => {
      if (document.visibilityState === "visible") void check();
    };
    document.addEventListener("visibilitychange", onVisible);
    const timer = window.setInterval(() => void check(), intervalMs);
    return () => {
      stopped = true;
      document.removeEventListener("visibilitychange", onVisible);
      window.clearInterval(timer);
    };
  }, [newer, intervalMs]);
  return newer;
}
