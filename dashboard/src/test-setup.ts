import "@testing-library/jest-dom/vitest";
import { cleanup, configure } from "@testing-library/react";
import { afterEach } from "vitest";

// findBy*/waitFor wait 1 s by default; a full parallel run on a loaded CI machine sometimes needs longer to render a
// page after its fake requests (seen as rare failures in CI only). The wait ends as soon as the element appears.
configure({ asyncUtilTimeout: 5000 });

// Testing Library cleans up automatically only with Vitest globals; this suite does not use globals.
afterEach(() => cleanup());

// jsdom has no layout: Fluent components that observe their size (MessageBar reflow) get a no-op observer.
globalThis.ResizeObserver ??= class {
  observe() {}
  unobserve() {}
  disconnect() {}
};

// jsdom has no layout: no element has an offsetParent and <body> measures 0 × 0, which Fluent's focus library (Tabster)
// reads as "not displayed". An opened dialog then found no button to focus, focused itself, and was hidden from the
// accessibility tree 250 ms later: a test that looked for it after that did not find it (seen under load only).
// Browsers focus the first button (checked in Chrome, 2026-12-23).
Object.defineProperty(HTMLElement.prototype, "offsetParent", { configurable: true, get(this: HTMLElement) { return this.parentElement; } });
HTMLBodyElement.prototype.getBoundingClientRect = () => new DOMRect(0, 0, 1024, 768);
