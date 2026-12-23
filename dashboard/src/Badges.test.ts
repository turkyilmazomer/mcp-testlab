import { describe, expect, it } from "vitest";

/** Every .tsx source under src, as text (Vite's glob import: no Node APIs, so it builds in the dashboard image too). */
const sources = import.meta.glob<string>("./**/*.tsx", { query: "?raw", import: "default", eager: true });

describe("badges", () => {
  // Fluent's outline + subtle badge draws white text (colorNeutralForegroundStaticInverted): invisible on the light theme.
  // Seen in Chrome on the Workers page (M8); jsdom tests find the text, so they cannot catch it.
  it("never use the outline appearance with the subtle colour", () => {
    expect(Object.keys(sources).length).toBeGreaterThan(20);
    const offenders = Object.entries(sources)
      .filter(([, text]) => /appearance="outline"[^>]*color="subtle"|color="subtle"[^>]*appearance="outline"/.test(text))
      .map(([file]) => file);
    expect(offenders).toEqual([]);
  });
});
