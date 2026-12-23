import { describe, expect, it } from "vitest";
import { exportName, runCsv, runJson } from "./exportRun";

const item = (over: Record<string, unknown> = {}) => ({
  scenario: "odunc-hakki", targetOrdinal: 1, modelConfiguration: "minimax-m4", trial: 1, status: "completed", outcome: "failed",
  failureCategory: "wrong-tool", reason: 'Beklenen "get_borrowing_limit"; çağrılan: list_group_members', durationMs: 1234, completedUtc: "2026-12-22T09:00:00Z", attempts: 1, ...over,
});

describe("exporting a run", () => {
  const headers = ["Senaryo", "Model", "Deneme", "Durum", "Sonuç", "Kategori", "Neden", "Süre (ms)", "Deneme sayısı", "Bitiş (UTC)"];

  it("writes one row per scenario run that Excel opens with Turkish letters and its own separator", () => {
    const csv = runCsv([item() as never, item({ trial: 2, outcome: "passed", failureCategory: null, reason: null }) as never], headers, (r) => r ?? "", ";");
    expect(csv.startsWith("\uFEFF")).toBe(true);
    expect(csv.slice(1).split("\r\n")).toEqual([
      "Senaryo;Model;Deneme;Durum;Sonuç;Kategori;Neden;Süre (ms);Deneme sayısı;Bitiş (UTC)",
      'odunc-hakki;minimax-m4;1;completed;failed;wrong-tool;"Beklenen ""get_borrowing_limit""; çağrılan: list_group_members";1234;1;2026-12-22T09:00:00Z',
      "odunc-hakki;minimax-m4;2;completed;passed;;;1234;1;2026-12-22T09:00:00Z",
      "",
    ]);
  });

  it("uses the reason text the page shows, and a comma in English", () => {
    const csv = runCsv([item({ reason: "a, b" }) as never], headers, (r) => `shown: ${r}`, ",");
    expect(csv.split("\r\n")[1]).toContain(',"shown: a, b",');
  });

  it("names the file after the run and keeps everything in the JSON", () => {
    const execution = { id: "0193f4c2-0000-7000-8000-000000000001", server: "stok mcp", environment: "test", createdUtc: "2026-12-22T08:59:00Z" };
    expect(exportName(execution as never, "csv")).toBe("sentinel-stok-mcp-test-2026-12-22-0193f4c2.csv");
    const json = JSON.parse(runJson({ execution: execution as never, results: undefined, items: [item() as never] }));
    expect(json).toMatchObject({ format: "mcp-sentinel/run-export/v1", execution: { server: "stok mcp" }, items: [{ scenario: "odunc-hakki" }] });
  });
});
