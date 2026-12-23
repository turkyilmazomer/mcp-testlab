/// <reference types="vitest/config" />
import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";

declare const process: { env: Record<string, string | undefined> };

// The production bundle is served by the Api (same origin). In development, Vite proxies the Api so the session cookie
// and anti-forgery token work unchanged.
const api = process.env.SENTINEL_API_URL ?? "https://localhost:5001";
const proxy = Object.fromEntries(["/api", "/bff", "/openapi", "/signin-oidc", "/signout-callback-oidc"].map((p) => [p, { target: api, secure: false }]));

export default defineConfig({
  plugins: [react()],
  build: { outDir: "dist", sourcemap: false, assetsInlineLimit: 0 },   // no inline assets: CSP img-src/font-src stay 'self'
  server: { proxy },
  // UI tests drive a whole page with user-event; under a full parallel run some take longer than vitest's 5 s default.
  test: { environment: "jsdom", setupFiles: ["./src/test-setup.ts"], css: false, testTimeout: 15000 },
});
