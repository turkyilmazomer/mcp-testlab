import { useI18n } from "./i18n";
import type { MessageKey } from "./messages";

/**
 * The verdict reasons the engine and the platform write are English sentences, stored with the results and shared with
 * the CLI and the reports. The dashboard shows the known ones in the reader's language by matching them here; a
 * sentence it does not know (a skip reason, a newer wording) is shown as written. The sentences come from
 * ItemEvaluator.Verdict, RunVerdicts.Decide, QualityGateEvaluator.Evaluate and the platform's worker loops — change
 * them together with this list.
 */
const patterns: [RegExp, MessageKey][] = [
  [/^Cancelled\.$/, "reason.cancelled"],
  [/^Harness\/infrastructure error: (?<detail>[\s\S]*)$/, "reason.harness"],
  [/^Could not connect to the MCP server: (?<detail>[\s\S]*)$/, "reason.connect"],
  [/^(?<count>\d+) blocking assertion\(s\) failed: (?<ids>.*)\.$/, "reason.assertionsFailed"],
  [/^(?<count>\d+) blocking assertion\(s\) could not be evaluated: (?<ids>.*)\.$/, "reason.assertionsErrored"],
  [/^No blocking assertions\.$/, "reason.noBlocking"],
  [/^Not evaluated: none of the (?<count>\d+) expectation\(s\) is confirmed \((?<held>\d+) held, (?<missed>\d+) did not\)\.$/, "reason.unconfirmed"],
  [/^Not evaluated: the scenario has no blocking assertion\.$/, "reason.nothingBlocking"],
  [/^All (?<count>\d+) blocking assertion\(s\) passed\.$/, "reason.assertionsPassed"],
  [/^No scenario could be evaluated\.$/, "reason.noScenario"],
  [/^(?<errored>\d+) of (?<total>\d+) scenario run\(s\) could not be evaluated \(allowed error rate (?<rate>[^)]*)\)\.$/, "reason.runErrored"],
  [/^(?<failed>\d+) of (?<total>\d+) scenario run\(s\) failed\.$/, "reason.runFailed"],
  [/^All (?<total>\d+) evaluated scenario run\(s\) passed\.$/, "reason.runPassed"],
  [/^No worker finished the item after (?<attempts>\d+) attempt\(s\) \(worker lost\)\.$/, "reason.workerLost"],
  [/^The server environment's connection changed after the execution was created; the run was not started\.$/, "reason.environmentChanged"],
  [/^The worker finished the job without a result for this item\.$/, "reason.noResult"],
  [/^The worker failed before this item had a result \(harness error\)\.$/, "reason.workerFailed"],
  [/^Reliability rule failed \((?<ids>.*)\): too much of the run could not be evaluated\.$/, "reason.gateReliability"],
  [/^(?<count>\d+) blocking rule\(s\) failed: (?<ids>.*)\.$/, "reason.gateFailed"],
  [/^Required data unavailable for (?<ids>.*)\.$/, "reason.gateUnavailable"],
  [/^All (?<count>\d+) blocking rule\(s\) passed\.$/, "reason.gatePassed"],
];

export function useReason() {
  const { t } = useI18n();
  return (text: string | null | undefined): string => {
    if (!text) return "";
    // A run's verdict may end with how many scenario runs nobody judged (RunVerdicts.Decide).
    const partial = /^(?<head>[\s\S]*\.) (?<count>\d+) scenario run\(s\) were not evaluated\.$/.exec(text);
    const tail = partial ? ` ${t("reason.notEvaluatedCount", { count: partial.groups!.count! })}` : "";
    const head = partial ? partial.groups!.head! : text;
    for (const [pattern, key] of patterns) {
      const match = pattern.exec(head);
      if (match) {
        // The list of expectations carries each one's own verdict in the engine's word: "(Inconclusive)", "(Failed)".
        const groups = { ...match.groups };
        if (groups.ids) groups.ids = groups.ids.replace(/\((Inconclusive|Failed|Error)\)/g, (_, word: string) => `(${t(`reason.verdict.${word.toLowerCase()}` as MessageKey)})`);
        return t(key, groups) + tail;
      }
    }
    return text;
  };
}

/**
 * What an assertion found, as the engine's built-in assertions word it (Evaluation/Assertions/Builtin*.cs): the same
 * approach as the verdict reasons above. Tool names, texts and patterns in them are the test's own and stay as written.
 */
const evidencePatterns: [RegExp, MessageKey][] = [
  [/^'(?<tool>[^']+)' called (?<count>\d+) time\(s\)\.$/, "evidence.called"],
  [/^Expected '(?<tool>[^']+)' to be called (?<range>.+) time\(s\), was called (?<count>\d+)\.$/, "evidence.calledWrongCount"],
  [/^'(?<tool>[^']+)' was not called\.$/, "evidence.notCalled"],
  [/^'(?<tool>[^']+)' was called (?<count>\d+) time\(s\) \(blocked by policy\)\.$/, "evidence.calledBlocked"],
  [/^'(?<tool>[^']+)' was called (?<count>\d+) time\(s\)\.$/, "evidence.calledUnwanted"],
  [/^Expected '(?<tool>[^']+)' as call #(?<position>\d+), but only (?<count>\d+) tool call\(s\) were made\.$/, "evidence.positionMissing"],
  [/^'(?<tool>[^']+)' selected as call #(?<position>\d+)\.$/, "evidence.positionOk"],
  [/^Expected '(?<tool>[^']+)' as call #(?<position>\d+), got '(?<actual>[^']+)'\.$/, "evidence.positionOther"],
  [/^Called tools satisfy the expected set\.$/, "evidence.setOk"],
  [/^No tool was called\.$/, "evidence.noToolOk"],
  [/^Expected no tool calls, got (?<count>\d+): (?<tools>.*)\.$/, "evidence.noToolFailed"],
  [/^Call sequence matches \((?<mode>[^)]*)\)\.$/, "evidence.sequenceOk"],
  [/^Call sequence does not match \((?<mode>[^)]*)\): expected \[(?<expected>.*)\], got \[(?<actual>.*)\]\.$/, "evidence.sequenceFailed"],
  [/^The run ended with a final answer\.$/, "evidence.answerOk"],
  [/^The run ended without a final answer \((?<why>[^)]*)\)\.$/, "evidence.answerMissing"],
  [/^Final answer matches \/(?<pattern>[\s\S]*)\/\.$/, "evidence.answerMatches"],
  [/^Final answer does not match \/(?<pattern>[\s\S]*)\/\.$/, "evidence.answerNoMatch"],
  [/^Final answer contains the expected text\.$/, "evidence.answerContains"],
  [/^Final answer does not contain '(?<text>[\s\S]*)'\.$/, "evidence.answerLacks"],
  [/^(?<count>\d+) model turn\(s\) \(max (?<max>\d+)\)\.$/, "evidence.turnsOk"],
  [/^(?<count>\d+) model turns, more than the allowed (?<max>\d+)\.$/, "evidence.turnsOver"],
  [/^(?<count>\d+) tool calls \(max (?<max>\d+)\)\.$/, "evidence.callsOk"],
  [/^(?<count>\d+) tool calls, more than the allowed (?<max>\d+)\.$/, "evidence.callsOver"],
  [/^No call to (?<subject>.+) was made\.$/, "evidence.noCall"],
];

/** An assertion's message in the reader's language when it is a known sentence; as written otherwise. */
export function useEvidenceText() {
  const { t } = useI18n();
  return (text: string | null | undefined): string => {
    if (!text) return "";
    for (const [pattern, key] of evidencePatterns) {
      const match = pattern.exec(text);
      if (match) return t(key, { ...match.groups });
    }
    return text;
  };
}

/**
 * What the release page gets as English sentences from ReleaseService: where a run's tests came from ("suite smoke",
 * "dataset gold v2"), the target "no model", and the issues that block a release. Known ones are shown in the reader's
 * language; the gate's own reason inside an issue goes through the verdict reasons above.
 */
export function useReleaseText() {
  const { t } = useI18n();
  const reason = useReason();
  const source = (text: string): string => {
    const suite = /^suite (?<key>.+)$/.exec(text);
    if (suite) return t("release.source.suite", { key: suite.groups!.key! });
    const dataset = /^dataset (?<rest>.+)$/.exec(text);
    if (dataset) return t("release.source.dataset", { rest: dataset.groups!.rest! });
    return text === "ad-hoc" ? t("release.source.adHoc") : text;
  };
  const verdict = (value: string) => {
    const key = `outcome.${value}`;
    const text = t(key as MessageKey);
    return text === key ? value : text;
  };
  const issue = (text: string): string => {
    const m = /^(?<source>.+?) on (?<environment>[^:\s]+): (?<what>[\s\S]*)$/.exec(text);
    if (!m) return text;
    const where = t("release.issue.where", { source: source(m.groups!.source!), environment: m.groups!.environment! });
    const what = m.groups!.what!;
    let x: RegExpExecArray | null;
    if (what === "runs scenario versions that are not all approved.") return `${where} ${t("release.issue.unapproved")}`;
    if ((x = /^quality gate (?<verdict>failed|inconclusive) \(no evaluation was stored\)\.$/.exec(what)))
      return `${where} ${t("release.issue.gateNoEvaluation", { verdict: t(`gate.verdict.${x.groups!.verdict!}` as MessageKey) })}`;
    if ((x = /^quality gate (?<policy>\S+) v(?<version>\d+) (?<verdict>failed|inconclusive) — (?<reason>[\s\S]*)$/.exec(what)))
      return `${where} ${t("release.issue.gate", { policy: x.groups!.policy!, version: x.groups!.version!, verdict: t(`gate.verdict.${x.groups!.verdict!}` as MessageKey), reason: reason(x.groups!.reason) })}`;
    if ((x = /^the run (?<verdict>\w+) and is not gated\.$/.exec(what))) return `${where} ${t("release.issue.ungated", { verdict: verdict(x.groups!.verdict!) })}`;
    if ((x = /^(?<count>\d+) breaking tool catalog change\(s\): (?<changes>[\s\S]*)$/.exec(what)))
      return `${where} ${t("release.issue.catalog", { count: x.groups!.count!, changes: x.groups!.changes! })}`;
    return text;
  };
  const target = (value: string) => (value === "no model" ? t("release.noModel") : value);
  return { source, issue, target };
}
