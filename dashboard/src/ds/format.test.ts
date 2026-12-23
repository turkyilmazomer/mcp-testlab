import { describe, expect, it } from "vitest";
import { relativeTime } from "./format";

describe("relative times", () => {
  const now = Date.parse("2026-12-22T12:00:00Z");
  const ago = (hours: number) => new Date(now - hours * 3600 * 1000);

  it("counts days and never says the day before yesterday for one", () => {
    const tr = relativeTime("tr-TR");
    expect([ago(0), ago(3), ago(23), ago(25), ago(37), ago(47), ago(49), ago(24 * 5)].map((v) => tr(v, now)))
      .toEqual(["şimdi", "3 sa. önce", "1 gün önce", "1 gün önce", "1 gün önce", "1 gün önce", "2 gün önce", "5 gün önce"]);
    expect([ago(24 * 40), ago(24 * 400)].map((v) => tr(v, now))).toEqual(["1 ay önce", "1 yıl önce"]);
  });

  it("does the same in English", () => {
    const en = relativeTime("en-GB");
    expect([ago(37), ago(49)].map((v) => en(v, now))).toEqual(["1 day ago", "2 days ago"]);
    expect(en(null, now)).toBe("—");
  });
});
