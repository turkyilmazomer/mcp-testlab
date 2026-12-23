import "@fontsource/roboto/latin-ext-400.css";
import "@fontsource/roboto/latin-400.css";
import "@fontsource/roboto/latin-ext-500.css";
import "@fontsource/roboto/latin-500.css";
import "@fontsource/roboto/latin-ext-700.css";
import "@fontsource/roboto/latin-700.css";
import { RendererProvider, createDOMRenderer } from "@fluentui/react-components";
import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import { BrowserRouter } from "react-router";
import { createSentinelClient } from "@mcp-sentinel/api-client";
import { App } from "./App";

// Strict CSP (no 'unsafe-inline'): Fluent's style elements carry the nonce the Api put into this page and its CSP header.
const nonce = document.querySelector<HTMLMetaElement>('meta[name="csp-nonce"]')?.content;
const renderer = createDOMRenderer(document, nonce && nonce !== "__CSP_NONCE__" ? { styleElementAttributes: { nonce } } : {});

createRoot(document.getElementById("root")!).render(
  <StrictMode>
    <RendererProvider renderer={renderer} targetDocument={document}>
      <BrowserRouter>
        <App client={createSentinelClient()} />
      </BrowserRouter>
    </RendererProvider>
  </StrictMode>,
);
