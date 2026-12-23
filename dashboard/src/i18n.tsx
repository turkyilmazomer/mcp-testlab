import { createContext, useCallback, useContext, useEffect, useMemo, useState, type ReactNode } from "react";
import { catalogs, type Locale, type MessageKey } from "./messages";

interface I18n {
  locale: Locale;
  setLocale(locale: Locale): void;
  t(key: MessageKey, values?: Record<string, string | number>): string;
  formatDateTime(value: string | Date): string;
}

const I18nContext = createContext<I18n | undefined>(undefined);
const storageKey = "sentinel.locale";

function initialLocale(): Locale {
  const stored = globalThis.localStorage?.getItem(storageKey);
  if (stored === "en" || stored === "tr") return stored;
  return globalThis.navigator?.language?.toLowerCase().startsWith("tr") ? "tr" : "en";
}

export function I18nProvider({ children, locale: fixed }: { children: ReactNode; locale?: Locale }) {
  const [locale, setLocaleState] = useState<Locale>(fixed ?? initialLocale);

  useEffect(() => {
    document.documentElement.lang = locale;   // screen readers pronounce Turkish text correctly
  }, [locale]);

  const setLocale = useCallback((next: Locale) => {
    globalThis.localStorage?.setItem(storageKey, next);
    setLocaleState(next);
  }, []);

  const value = useMemo<I18n>(() => {
    const dateTime = new Intl.DateTimeFormat(locale === "tr" ? "tr-TR" : "en-GB", { dateStyle: "medium", timeStyle: "short", timeZone: "UTC" });
    return {
      locale,
      setLocale,
      t: (key, values) => (catalogs[locale][key] ?? key).replace(/\{(\w+)\}/g, (_, name: string) => String(values?.[name] ?? `{${name}}`)),
      formatDateTime: (v) => `${dateTime.format(typeof v === "string" ? new Date(v) : v)} UTC`,
    };
  }, [locale, setLocale]);

  return <I18nContext.Provider value={value}>{children}</I18nContext.Provider>;
}

export function useI18n(): I18n {
  const context = useContext(I18nContext);
  if (!context) throw new Error("useI18n outside I18nProvider");
  return context;
}
