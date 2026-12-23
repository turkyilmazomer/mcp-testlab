# Dashboard design system

Fluent UI v9 with MCP TestLab's own tokens (`src/theme.ts`): dark theme by default, a light theme, an indigo brand,
navy/anthracite neutrals, one type scale (Roboto, body 14 px; one step larger from 1900 px wide) and one radius scale (4/6/8/12 px). Pages style themselves
only with `makeStyles` + `tokens.*`, never with hex values, so both themes stay correct. Import everything from `../ui`.

## Page anatomy

```tsx
<PageHeader title={…} intro={one sentence} action={<ButtonLink …/> or <Button …/>} meta={chips} back={{ to, label }} />
<StatGrid label="…"><StatCard label value hint tone icon to /></StatGrid>     // key numbers, when the page has them
<Section title="…" description="…" actions={…}> … </Section>                  // a titled part; no box
<Panel> … </Panel>                                                              // a box only for a form or a card in a grid
```

- One `h1` per page (PageHeader renders it). Sections use `h2` (Section renders it); a heading inside a Panel uses `h3`.
- "Back" links go in `PageHeader back`, not in a paragraph above the title.
- Do not put everything in Panels. Lists and tables sit directly on the page.

## Components

| Need | Use |
|---|---|
| Status word with colour | `Chip tone="good|warn|bad|neutral|info"` (tint, rounded) |
| Live/health state | `StatusDot tone>…label</StatusDot>` |
| Run verdict / gate verdict | `OutcomeBadge` (pages/Executions), `GateBadge` (pages/Report) |
| A list of records | `DataTable rows columns rowKey label search? filters? pageSize? initialSort? empty?` (sorting, search, pagination, framed). Columns: `{ key, header, cell, sort?, align?, minor?, wrap? }`. Keep the `label` = the old table's aria-label so tests and screen readers find it. |
| Small fixed table (facts, metrics) | Fluent `Table size="small"` — global styles frame and compact it |
| Label: value pairs | `Facts items={[[label, value], …]}` |
| Loading | `LoadingState rows?` (skeleton + "Loading…" for screen readers) |
| Nothing yet | `EmptyState icon title action?>explanation</EmptyState>` (`compact` inside panels) |
| Failure | `ErrorMessage error` (translates known problem codes) |
| Irreversible action | `ConfirmDialog open title confirmLabel onConfirm onCancel busy>what happens</ConfirmDialog>` |
| Short success confirmation | `const notify = useNotify(); notify(t("…"))` (toast) |
| Link that looks like a button | `ButtonLink to appearance icon` (never a `<Button>` inside a `<Link>`) |
| Identifiers, hashes, keys | `Code` (`plain` for no box) |
| Toolbar of filters | `Toolbar` |
| Times | `useFormat().relative(utc)` for "3 hr ago" (with `title={formatDateTime(utc)}`), `formatDateTime` for exact |
| Charts | `StackedColumns`, `DistributionBar`, `Ring`, `Sparkline` (`useChartColors()` from theme) |

Buttons: one `appearance="primary"` per view (the main action); others `secondary`, `subtle` for row actions; size
`small` in toolbars and rows. Destructive confirmations use `ConfirmDialog` (its confirm button is red).

Forms: group fields in a Panel with an `h3`; put related fields side by side in a responsive grid; the submit button is
last and primary; show `ErrorMessage` under the form.

## Rules that tests and audits rely on

- Text stays in `messages.ts` (English + Turkish); no literal UI text.
- Keep accessible names that tests use: table `aria-label`s, form `aria-label`s, button names, region names.
- WCAG 2.2 AA is audited with axe on every page: never colour alone (a word next to every colour), links inside text
  are underlined (global style), no nested interactive elements.
- Strict CSP: no `<style>` elements; `style={{…}}` props are fine (set through the CSSOM).
- Render a Fluent `Dialog` only while it is open (`{open && <Dialog open …>}`): a mounted closed Dialog makes Tabster
  put focusable `aria-hidden` helpers in `<body>`, which axe reports on every page. `ConfirmDialog` already does this.
