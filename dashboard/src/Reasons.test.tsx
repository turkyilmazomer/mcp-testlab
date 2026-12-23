import { render, screen } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import { I18nProvider } from "./i18n";
import type { Locale } from "./messages";
import { useEvidenceText, useReason, useReleaseText } from "./reasons";

function Show({ texts }: { texts: string[] }) {
  const reason = useReason();
  return (
    <ul>
      {texts.map((text) => (
        <li key={text}>{reason(text)}</li>
      ))}
    </ul>
  );
}

const show = (locale: Locale, texts: string[]) =>
  render(
    <I18nProvider locale={locale}>
      <Show texts={texts} />
    </I18nProvider>,
  );

// The sentences exactly as ItemEvaluator, RunVerdicts, QualityGateEvaluator and the platform's worker loops write them.
const english = [
  "All 2 blocking assertion(s) passed.",
  "1 blocking assertion(s) failed: quantity, sku.",
  "All 3 evaluated scenario run(s) passed.",
  "1 of 4 scenario run(s) failed.",
  "2 of 4 scenario run(s) could not be evaluated (allowed error rate 10 %).",
  "Could not connect to the MCP server: Connection refused (fixture-mcp:8080)",
  "No worker finished the item after 3 attempt(s) (worker lost).",
  "2 blocking rule(s) failed: pass-rate, latency.",
  "All 4 blocking rule(s) passed.",
];

describe("verdict reasons", () => {
  it("shows the engine's sentences in Turkish, keeping counts, ids and details", () => {
    show("tr", english);
    for (const text of [
      "Sonucu belirleyen 2 beklentinin hepsi tuttu.",
      "1 beklenti tutmadı: quantity, sku.",
      "Değerlendirilen 3 testin hepsi geçti.",
      "4 testten 1 tanesi kaldı.",
      "4 testten 2 tanesi değerlendirilemedi (izin verilen hata oranı 10 %).",
      "MCP sunucusuna bağlanılamadı: Connection refused (fixture-mcp:8080)",
      "3 denemeden sonra hiçbir worker bu testi bitiremedi (worker kayboldu).",
      "2 engelleyici kural sağlanmadı: pass-rate, latency.",
      "4 engelleyici kuralın hepsi sağlandı.",
    ])
      expect(screen.getByText(text)).toBeInTheDocument();
  });

  it("says in Turkish what became of each expectation the engine names with its own word", () => {
    // Read on a real run, 2026-12-21: "… değerlendirilemedi: ms-wrong-type-rejected (Inconclusive), ms-missing-rejected (Inconclusive)."
    show("tr", ["2 blocking assertion(s) could not be evaluated: ms-wrong-type-rejected (Inconclusive), ms-missing-rejected (Inconclusive).", "1 blocking assertion(s) failed: quantity (Failed)."]);
    expect(screen.getByText("2 beklenti denetlenemedi: ms-wrong-type-rejected (denetlenemedi), ms-missing-rejected (denetlenemedi).")).toBeInTheDocument();
    expect(screen.getByText("1 beklenti tutmadı: quantity (tutmadı).")).toBeInTheDocument();
  });

  it("says in Turkish that a test was run but not evaluated, and how much of a run nobody judged", () => {
    show("tr", [
      "Not evaluated: none of the 5 expectation(s) is confirmed (3 held, 2 did not).",
      "Not evaluated: the scenario has no blocking assertion.",
      "All 3 evaluated scenario run(s) passed. 37 scenario run(s) were not evaluated.",
      "1 of 2 scenario run(s) failed. 1 scenario run(s) were not evaluated.",
    ]);
    for (const text of [
      "Değerlendirilmedi: 5 beklentinin hiçbiri henüz onaylanmadı (3 tuttu, 2 tutmadı). Sonuç almak için testi açıp beklentilerini onaylayın.",
      "Değerlendirilmedi: bu testte sonucu belirleyen bir beklenti yok.",
      "Değerlendirilen 3 testin hepsi geçti. 37 test değerlendirilmedi.",
      "2 testten 1 tanesi kaldı. 1 test değerlendirilmedi.",
    ])
      expect(screen.getByText(text)).toBeInTheDocument();
  });

  it("leaves English unchanged and shows an unknown sentence as written", () => {
    show("en", [...english, "Skipped: requires a model."]);
    for (const text of english) expect(screen.getByText(text)).toBeInTheDocument();
    expect(screen.getByText("Skipped: requires a model.")).toBeInTheDocument();
  });
});

function ShowEvidence({ texts }: { texts: string[] }) {
  const evidence = useEvidenceText();
  return (
    <ul>
      {texts.map((text) => (
        <li key={text}>{evidence(text)}</li>
      ))}
    </ul>
  );
}

describe("what an assertion found", () => {
  // The sentences exactly as the engine's built-in assertions write them (Evaluation/Assertions/Builtin*.cs).
  const written = [
    "'get_stock' called 1 time(s).",
    "Expected 'get_stock' to be called 1 time(s), was called 0.",
    "'adjust_stock' was not called.",
    "'adjust_stock' was called 2 time(s) (blocked by policy).",
    "'adjust_stock' was called 1 time(s).",
    "Expected no tool calls, got 1: list_warehouses.",
    "No tool was called.",
    "'get_stock' selected as call #1.",
    "Expected 'get_stock' as call #1, got 'list_warehouses'.",
    "Call sequence does not match (ordered): expected [get_stock, adjust_stock], got [adjust_stock].",
    "The run ended without a final answer (MaxTurns).",
    "Final answer does not contain 'A-100'.",
    "3 model turns, more than the allowed 2.",
  ];

  it("is shown in Turkish, keeping tool names, counts and the test's own texts", () => {
    render(
      <I18nProvider locale="tr">
        <ShowEvidence texts={[...written, "A sentence of a custom assertion."]} />
      </I18nProvider>,
    );
    for (const text of [
      "'get_stock' 1 kez çağrıldı.",
      "'get_stock' 1 kez çağrılmalıydı, 0 kez çağrıldı.",
      "'adjust_stock' çağrılmadı.",
      "'adjust_stock' çağrılmamalıydı ama 2 kez çağrıldı (çağrı araç kurallarınca engellendi).",
      "'adjust_stock' çağrılmamalıydı ama 1 kez çağrıldı.",
      "Hiç araç çağrısı beklenmiyordu, ama 1 çağrı yapıldı: list_warehouses.",
      "Hiçbir araç çağrılmadı.",
      "'get_stock' 1. çağrı olarak seçildi.",
      "'get_stock' 1. çağrı olarak bekleniyordu; onun yerine 'list_warehouses' çağrıldı.",
      "Çağrıların sırası beklendiği gibi değil (ordered): beklenen [get_stock, adjust_stock], gerçekleşen [adjust_stock].",
      "Çalıştırma son yanıt verilmeden bitti (MaxTurns).",
      "Son yanıt şu metni içermiyor: 'A-100'.",
      "3 model turu; izin verilen 2 turdan fazla.",
      "A sentence of a custom assertion.",   // unknown sentences stay as written
    ])
      expect(screen.getByText(text)).toBeInTheDocument();
  });
});

function ShowRelease({ issues, sources }: { issues: string[]; sources: string[] }) {
  const text = useReleaseText();
  return (
    <ul>
      {issues.map((x) => (
        <li key={x}>{text.issue(x)}</li>
      ))}
      {sources.map((x) => (
        <li key={x}>{text.source(x)}</li>
      ))}
      <li>{text.target("no model")}</li>
      <li>{text.target("qwen")}</li>
    </ul>
  );
}

describe("what blocks a release", () => {
  it("is said in Turkish, with the run's source, the gate's reason and the changes kept", () => {
    // The sentences exactly as ReleaseService writes them.
    render(
      <I18nProvider locale="tr">
        <ShowRelease
          issues={[
            "suite hizli-kontrol on test: runs scenario versions that are not all approved.",
            "dataset gold v2 (q2) on prod-like: quality gate release v3 failed — 1 blocking rule(s) failed: pass-rate.",
            "dataset gold v2 on test: quality gate inconclusive (no evaluation was stored).",
            "ad-hoc on test: the run failed and is not gated.",
            "dataset gold v2 on test: 2 breaking tool catalog change(s): inventory: get_stock — a required argument was added",
            "Something a newer platform says.",
            "dataset gold v2 on test: something a newer platform says about a run.",
          ]}
          sources={["suite smoke", "dataset gold v2 (q2)", "ad-hoc"]}
        />
      </I18nProvider>,
    );
    for (const text of [
      "Kayıtlı seçim hizli-kontrol, test ortamı: çalıştırdığı testlerin hepsi onaylı değil.",
      "Test seti gold v2 (q2), prod-like ortamı: eşiği geçemedi (release v3). 1 engelleyici kural sağlanmadı: pass-rate.",
      "Test seti gold v2, test ortamı: eşik sonucu belirsiz (değerlendirme kaydı yok).",
      "Tek seferlik çalıştırma, test ortamı: çalıştırma “kaldı” olarak bitti ve hiçbir kalite eşiği değerlendirmedi.",
      "Test seti gold v2, test ortamı: sunucunun araç listesinde uyumu bozan 2 değişiklik: inventory: get_stock — a required argument was added",
      "Something a newer platform says.",
      "dataset gold v2 on test: something a newer platform says about a run.",   // an unknown issue stays whole, as written
      "Kayıtlı seçim smoke",
      "Test seti gold v2 (q2)",
      "Tek seferlik çalıştırma",
      "modelsiz testler",
      "qwen",
    ])
      expect(screen.getByText(text)).toBeInTheDocument();
  });
});
