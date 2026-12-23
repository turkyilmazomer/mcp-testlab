import { useMemo } from "react";
import { useI18n } from "../i18n";

/** Numbers and times in the reader's language: "3 min ago", "18 Dec", "1,234", "92%". Times are UTC like the rest of the product. */
export function useFormat() {
  const { locale } = useI18n();
  return useMemo(() => {
    const tag = locale === "tr" ? "tr-TR" : "en-GB";
    const relative = relativeTime(tag);
    const day = new Intl.DateTimeFormat(tag, { day: "numeric", month: "short", timeZone: "UTC" });
    const dayLong = new Intl.DateTimeFormat(tag, { weekday: "short", day: "numeric", month: "short", timeZone: "UTC" });
    const num = new Intl.NumberFormat(tag);
    const share = new Intl.NumberFormat(tag, { style: "percent", maximumFractionDigits: 1 });   // "97.9%", in Turkish "%97,9"
    return {
      relative,
      day: (value: string | Date) => day.format(new Date(value)),
      dayLong: (value: string | Date) => dayLong.format(new Date(value)),
      number: (value: number) => num.format(value),
      percent: (value: number | null | undefined) => (value == null ? "—" : share.format(value)),
    };
  }, [locale]);
}

/** "3 min ago", "1 day ago": hours and less in words where the language has them ("now"), days and longer counted. */
export function relativeTime(tag: string) {
  const rtf = new Intl.RelativeTimeFormat(tag, { numeric: "auto", style: "short" });
  // Days and longer as a number: "auto" says "evvelsi gün" for two days, a word readers took for one day (product
  // owner, 2026-12-22), and rounding called 37 hours two days.
  const counted = new Intl.RelativeTimeFormat(tag, { numeric: "always", style: "short" });
  const whole = (seconds: number, unit: number) => Math.sign(seconds) * Math.max(1, Math.floor(Math.abs(seconds) / unit));
  return (value: string | Date | null | undefined, now = Date.now()) => {
    if (!value) return "—";
    const seconds = Math.round((new Date(value).getTime() - now) / 1000);
    const abs = Math.abs(seconds);
    if (abs < 45) return rtf.format(0, "second");
    if (abs < 45 * 60) return rtf.format(Math.round(seconds / 60), "minute");
    if (abs < 22 * 3600) return rtf.format(Math.round(seconds / 3600), "hour");
    if (abs < 26 * 86400) return counted.format(whole(seconds, 86400), "day");
    if (abs < 320 * 86400) return counted.format(whole(seconds, 30 * 86400), "month");
    return counted.format(whole(seconds, 365 * 86400), "year");
  };
}
