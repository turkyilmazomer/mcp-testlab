import type { Schemas } from "../api";

/**
 * A run's results as files: JSON with everything the page
 * read from the Api, and CSV with one row per scenario run, for Excel. Made in the browser from what the reader may
 * already see, so nothing new leaves the platform.
 */
export interface RunExport {
  execution: Schemas["ExecutionDto"];
  results: Schemas["ExecutionResultsDto"] | undefined;
  items: Schemas["ExecutionItemDto"][];
}

export const exportName = (e: Schemas["ExecutionDto"], extension: string) =>
  `sentinel-${e.server}-${e.environment}-${e.createdUtc.slice(0, 10)}-${e.id.slice(0, 8)}.${extension}`.replace(/[^A-Za-z0-9._-]+/g, "-");

export const runJson = (run: RunExport) => JSON.stringify({ format: "mcp-sentinel/run-export/v1", ...run }, null, 2);

/**
 * Excel opens a CSV with the list separator of the computer's language: ";" in Turkish, "," in English. The byte order
 * mark makes it read the file as UTF-8, so "İ" and "ş" stay as they are.
 */
export function runCsv(items: Schemas["ExecutionItemDto"][], headers: string[], reason: (text: string | null | undefined) => string, separator: ";" | ",") {
  const cell = (value: string | number | null | undefined) => {
    const text = value == null ? "" : String(value);
    return /[";,\n\r]/.test(text) ? `"${text.replace(/"/g, '""')}"` : text;
  };
  const rows = items.map((i) => [i.scenario, i.modelConfiguration, i.trial, i.status, i.outcome, i.failureCategory, reason(i.reason), i.durationMs, i.attempts, i.completedUtc]);
  return "\uFEFF" + [headers, ...rows].map((row) => row.map(cell).join(separator)).join("\r\n") + "\r\n";
}

export function download(name: string, type: string, text: string) {
  const url = URL.createObjectURL(new Blob([text], { type }));
  const link = document.createElement("a");
  link.href = url;
  link.download = name;
  document.body.appendChild(link);
  link.click();
  link.remove();
  setTimeout(() => URL.revokeObjectURL(url), 0);
}
