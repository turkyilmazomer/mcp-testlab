import type { Schemas } from "../api";

type Translate = (key: "mail.subject" | "mail.head" | "mail.when" | "mail.counts" | "mail.failed" | "mail.passed" | "mail.more" | "mail.link", values?: Record<string, string | number>) => string;

/**
 * Windows hands a mail address of about 2,000 characters to Outlook and drops a longer one without a word, so the text
 * stops before that. "ş" takes six of them.
 */
const LIMIT = 1900;

/**
 * A new message in the person's own mail program with a run's result in it. Nothing is sent by the platform: the person reads it, chooses who gets it and sends it. What did
 * not pass stands first, with its reason; what no longer fits is counted.
 */
export function runMail(x: Schemas["ExecutionDto"], items: Schemas["ExecutionItemDto"][], text: {
  t: Translate;
  verdict: string;
  when: string;
  title(scenario: string): string;
  outcome(item: Schemas["ExecutionItemDto"]): string;
  reason(item: Schemas["ExecutionItemDto"]): string;
  /** The run's address, only where others can open it. */
  link: string | null;
}) {
  const { t } = text;
  const c = x.counters;
  // Whatever has no result: an error, or a test none of whose expectations a person has approved yet.
  const open = Math.max(0, c.total - c.passed - c.failed);
  const subject = t("mail.subject", { server: x.server, verdict: text.verdict, passed: c.passed, total: c.total });
  const address = (lines: string[]) => `mailto:?subject=${encodeURIComponent(subject)}&body=${encodeURIComponent(lines.join("\r\n"))}`;
  const short = (s: string, n: number) => { const one = s.replace(/\s+/g, " ").trim(); return one.length > n ? `${one.slice(0, n - 1).trimEnd()}…` : one; };
  const lines = [
    t("mail.head", { server: x.server, environment: x.environment, verdict: text.verdict }),
    t("mail.when", { when: text.when }),
    t("mail.counts", { passed: c.passed, failed: c.failed, open, total: c.total }),
    ...(text.link ? [t("mail.link", { link: text.link })] : []),
  ];
  const bad = items.filter((i) => i.outcome !== "passed");
  const good = items.filter((i) => i.outcome === "passed");
  const why = (i: Schemas["ExecutionItemDto"]) => {
    // A reason that begins with the outcome's own word would say it twice.
    const [said, said2] = [text.outcome(i), text.reason(i)];
    return said2.toLocaleLowerCase().startsWith(`${said.toLocaleLowerCase()}:`) ? said2.slice(said.length + 1).trim() : said2;
  };
  const rows = [
    ...bad.map((i, n) => [...(n === 0 ? ["", t("mail.failed")] : []), `- ${short(text.title(i.scenario), 90)}: ${text.outcome(i)}${why(i) ? ` (${short(why(i), 110)})` : ""}`]),
    ...good.map((i, n) => [...(n === 0 ? ["", t("mail.passed")] : []), `- ${short(text.title(i.scenario), 90)}`]),
  ];
  for (const [n, row] of rows.entries()) {
    const left = rows.length - n - 1;
    const next = [...lines, ...row];
    // Room is kept for the line that says how many are not listed.
    if (address(left > 0 ? [...next, "", t("mail.more", { count: left })] : next).length > LIMIT) return address([...lines, "", t("mail.more", { count: left + 1 })]);
    lines.push(...row);
  }
  return address(lines);
}

/** Whether this page's address means the same to someone else: on a one-person installation it is only this computer. */
export const sharable = (hostname: string) => !/^(localhost|127\..*|\[?::1\]?)$/.test(hostname);
