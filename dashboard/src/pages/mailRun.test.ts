import { describe, expect, it } from "vitest";
import { runMail, sharable } from "./mailRun";

const texts: Record<string, string> = { "mail.subject": "{server}: {verdict}", "mail.head": "{server}/{environment} {verdict}", "mail.when": "Bitiş {when}", "mail.counts": "{passed}/{total}, {open} sonuçsuz",
  "mail.failed": "Geçmeyenler:", "mail.passed": "Geçenler:", "mail.more": "{count} test daha", "mail.link": "{link}" };
const t = (key: string, values: Record<string, string | number> = {}) => texts[key]!.replace(/\{(\w+)\}/g, (_, k: string) => String(values[k]));
const run = { server: "stok", environment: "test", counters: { total: 2, passed: 1, failed: 1, errored: 0, completed: 2 } } as never;
const item = (scenario: string, outcome: string, reason: string | null = null) => ({ scenario, outcome, reason, targetOrdinal: 0, trial: 1 }) as never;
const text = { t, verdict: "Kaldı", when: "bugün", title: (s: string) => `Başlık ${s}`, outcome: () => "Kaldı", reason: (i: { reason?: string | null }) => i.reason ?? "", link: null } as never;
const read = (address: string) => ({ subject: decodeURIComponent(/subject=([^&]*)/.exec(address)![1]!), body: decodeURIComponent(/body=(.*)$/.exec(address)![1]!) });

describe("a run's result as a mail", () => {
  it("puts what did not pass first, with its reason, and names nobody as the recipient", () => {
    const address = runMail(run, [item("a", "passed"), item("b", "failed", "18 bekleniyordu & 17 geldi")], text);
    expect(address.startsWith("mailto:?subject=")).toBe(true);
    expect(read(address)).toEqual({ subject: "stok: Kaldı", body: ["stok/test Kaldı", "Bitiş bugün", "1/2, 0 sonuçsuz", "", "Geçmeyenler:", "- Başlık b: Kaldı (18 bekleniyordu & 17 geldi)", "", "Geçenler:", "- Başlık a"].join("\r\n") });
  });

  it("counts tests that ended without a result, and does not say so twice", () => {
    const some = { server: "stok", environment: "test", counters: { total: 3, passed: 1, failed: 0, errored: 0, completed: 3 } } as never;
    const { body } = read(runMail(some, [item("a", "not-evaluated", "Kaldı: beklenti onaylanmadı")], text));
    expect(body).toContain("1/3, 2 sonuçsuz");
    expect(body).toContain("- Başlık a: Kaldı (beklenti onaylanmadı)");
  });

  it("stays short enough for Windows to hand it over, and counts what is left out", () => {
    const address = runMail(run, Array.from({ length: 80 }, (_, i) => item(`şöyle-${i}`, "failed", "ğüşiöç ".repeat(40))), text);
    expect(address.length).toBeLessThanOrEqual(1900);
    const { body } = read(address);
    const listed = body.split("\r\n").filter((l) => l.startsWith("- ")).length;
    expect(listed).toBeGreaterThan(0);
    expect(body.endsWith(`${80 - listed} test daha`)).toBe(true);
  });

  it("does not send an address that only works on this computer", () => {
    expect(["localhost", "127.0.0.1", "testlab.example"].map(sharable)).toEqual([false, false, true]);
  });
});
