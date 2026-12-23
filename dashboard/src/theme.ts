import { createDarkTheme, createLightTheme, type BrandVariants, type Theme } from "@fluentui/react-components";
import { createContext, useContext, useEffect, useState } from "react";

/**
 * MCP TestLab's design tokens. Every page styles itself with Fluent tokens (makeStyles + tokens.*), so the whole product
 * changes look here and nowhere else: one indigo brand ramp, navy/anthracite neutrals for the dark theme (the default),
 * calm greys for the light one, one type scale, one radius scale. Contrast is checked for WCAG 2.2 AA (4.5:1 for text)
 * against the surfaces the text sits on; the browser tests run axe on every page.
 */
export const brand: BrandVariants = {
  10: "#04051a",
  20: "#0b0e34",
  30: "#12164f",
  40: "#1a1f6b",
  50: "#232a88",
  60: "#2e36a6",
  70: "#3e47c8",
  80: "#4c55dc",
  90: "#5e67e6",
  100: "#737cee",
  110: "#8890f3",
  120: "#9ca3f6",
  130: "#b0b6f8",
  140: "#c4c9fa",
  150: "#d8dbfc",
  160: "#ebedfe",
};

const fontFamilyBase =
  'Roboto, -apple-system, BlinkMacSystemFont, "Segoe UI Variable Text", "Segoe UI", "Helvetica Neue", Arial, sans-serif';
const fontFamilyMonospace = 'ui-monospace, "SF Mono", "JetBrains Mono", "Cascadia Code", Menlo, Consolas, "Liberation Mono", monospace';

const px = (n: number) => `${n}px`;

/**
 * Shared by both themes: one type scale and one radius scale. The body text is 14 px, and one step larger on a wide
 * screen.
 */
const shape = (wide: boolean): Partial<Theme> => {
  const s = wide ? 1 : 0;
  return {
    fontFamilyBase,
    fontFamilyMonospace,
    fontFamilyNumeric: fontFamilyBase,
    fontSizeBase100: px(12 + s),
    fontSizeBase200: px(13 + s),
    fontSizeBase300: px(14 + s),
    fontSizeBase400: px(16 + s),
    fontSizeBase500: px(18 + 2 * s),
    fontSizeBase600: px(24 + 2 * s),
    fontSizeHero700: px(28 + 2 * s),
    lineHeightBase100: px(16 + 2 * s),
    lineHeightBase200: px(18 + 2 * s),
    lineHeightBase300: px(20 + 2 * s),
    lineHeightBase400: px(22 + 2 * s),
    lineHeightBase500: px(24 + 2 * s),
    lineHeightBase600: px(32 + 2 * s),
    lineHeightHero700: px(36 + 2 * s),
    borderRadiusSmall: "4px",
    borderRadiusMedium: "6px",
    borderRadiusLarge: "8px",
    borderRadiusXLarge: "12px",
  };
};

const baseDark = createDarkTheme(brand);
const darkTheme = (wide: boolean): Theme => ({
  ...baseDark,
  ...shape(wide),
  // Surfaces, darkest first: canvas (Background2) → panels, inputs, menus (Background1) → subtle fills (3–6).
  colorNeutralBackground1: "#13161d",
  colorNeutralBackground1Hover: "#1a1e27",
  colorNeutralBackground1Pressed: "#20252f",
  colorNeutralBackground1Selected: "#1d2230",
  colorNeutralBackground2: "#0d0f14",
  colorNeutralBackground2Hover: "#14171e",
  colorNeutralBackground2Pressed: "#191c24",
  colorNeutralBackground2Selected: "#171a22",
  colorNeutralBackground3: "#171b23",
  colorNeutralBackground3Hover: "#1d212b",
  colorNeutralBackground3Pressed: "#232833",
  colorNeutralBackground3Selected: "#20242e",
  colorNeutralBackground4: "#1b1f28",
  colorNeutralBackground5: "#20242e",
  colorNeutralBackground6: "#252a35",
  colorNeutralBackgroundDisabled: "#171a21",
  colorSubtleBackgroundHover: "#1b1f29",
  colorSubtleBackgroundPressed: "#212631",
  colorSubtleBackgroundSelected: "#1e2330",
  colorNeutralCardBackground: "#13161d",
  colorNeutralCardBackgroundHover: "#181c24",
  // Lines: hairlines between rows and around panels, a stronger one around inputs.
  colorNeutralStroke1: "#2d3340",
  colorNeutralStroke1Hover: "#3b4252",
  colorNeutralStroke1Pressed: "#454d5f",
  colorNeutralStroke1Selected: "#3b4252",
  colorNeutralStroke2: "#232834",
  colorNeutralStroke3: "#1c2029",
  colorNeutralStrokeSubtle: "#1c2029",
  colorNeutralStrokeAccessible: "#8c93a2",
  colorNeutralStrokeAccessibleHover: "#a3a9b6",
  // Text: 1 for content, 2 for secondary, 3 for labels and meta (≥ 4.5:1 on every surface above).
  colorNeutralForeground1: "#e8eaf0",
  colorNeutralForeground1Hover: "#ffffff",
  colorNeutralForeground2: "#aeb5c2",
  colorNeutralForeground2Hover: "#e8eaf0",
  colorNeutralForeground3: "#8f97a6",
  colorNeutralForeground3Hover: "#aeb5c2",
  colorNeutralForeground4: "#848c9b",
  colorNeutralForegroundDisabled: "#5c6371",
  // Brand: a calm indigo; links one step lighter so they stay readable on every dark surface.
  colorBrandBackground: brand[80],
  colorBrandBackgroundHover: brand[90],
  colorBrandBackgroundPressed: brand[70],
  colorBrandBackgroundSelected: brand[80],
  colorCompoundBrandBackground: brand[100],
  colorBrandBackground2: "#1c2040",
  colorBrandBackground2Hover: "#222754",
  colorBrandForeground1: brand[110],
  colorBrandForeground2: brand[120],
  colorBrandForegroundLink: brand[110],
  colorBrandForegroundLinkHover: brand[120],
  colorBrandForegroundLinkPressed: brand[100],
  colorBrandStroke1: brand[100],
  colorBrandStroke2: brand[50],
  shadow4: "0 0 0 1px rgba(0,0,0,0.35), 0 2px 6px rgba(0,0,0,0.35)",
  shadow8: "0 0 0 1px rgba(0,0,0,0.4), 0 4px 12px rgba(0,0,0,0.45)",
  shadow16: "0 0 0 1px rgba(0,0,0,0.45), 0 8px 24px rgba(0,0,0,0.5)",
  shadow28: "0 0 0 1px rgba(0,0,0,0.5), 0 14px 36px rgba(0,0,0,0.55)",
  shadow64: "0 0 0 1px rgba(0,0,0,0.5), 0 24px 64px rgba(0,0,0,0.6)",
});

const baseLight = createLightTheme(brand);
const lightTheme = (wide: boolean): Theme => ({
  ...baseLight,
  ...shape(wide),
  colorNeutralBackground1: "#ffffff",
  colorNeutralBackground2: "#f6f7f9",
  colorNeutralBackground2Hover: "#eef0f3",
  colorNeutralBackground3: "#f1f3f6",
  colorNeutralBackground4: "#eceef2",
  colorSubtleBackgroundHover: "#f0f2f5",
  colorSubtleBackgroundPressed: "#e6e9ee",
  colorSubtleBackgroundSelected: "#eceef2",
  colorNeutralStroke1: "#d3d7de",
  colorNeutralStroke2: "#e4e7ec",
  colorNeutralStroke3: "#eceef2",
  colorNeutralForeground1: "#14171f",
  colorNeutralForeground2: "#454c59",
  colorNeutralForeground3: "#5f6776",
  colorNeutralForeground4: "#666e7d",
  colorBrandBackground: brand[80],
  colorBrandBackgroundHover: brand[70],
  colorBrandBackgroundPressed: brand[60],
  colorBrandBackground2: "#eef0fe",
  colorBrandForeground1: brand[70],
  colorBrandForegroundLink: brand[70],
  colorBrandForegroundLinkHover: brand[60],
  shadow4: "0 0 0 1px rgba(15,20,30,0.06), 0 1px 3px rgba(15,20,30,0.08)",
  shadow8: "0 0 0 1px rgba(15,20,30,0.06), 0 4px 12px rgba(15,20,30,0.1)",
  shadow16: "0 0 0 1px rgba(15,20,30,0.06), 0 8px 24px rgba(15,20,30,0.12)",
});

const themes = { dark: [darkTheme(false), darkTheme(true)], light: [lightTheme(false), lightTheme(true)] } as const;
export const themeOf = (mode: ThemeMode, wide: boolean): Theme => themes[mode][wide ? 1 : 0];

const WIDE_SCREEN = "(min-width: 1900px)";

/** Whether the window is wide enough for the larger scale; follows the window. */
export function useWideScreen() {
  const [wide, setWide] = useState(() => globalThis.matchMedia?.(WIDE_SCREEN).matches ?? false);
  useEffect(() => {
    const query = globalThis.matchMedia?.(WIDE_SCREEN);
    if (!query) return;
    const follow = () => setWide(query.matches);
    query.addEventListener("change", follow);
    return () => query.removeEventListener("change", follow);
  }, []);
  return wide;
}

export type ThemeMode = "dark" | "light";
const storageKey = "sentinel.theme";

export function initialThemeMode(): ThemeMode {
  return globalThis.localStorage?.getItem(storageKey) === "light" ? "light" : "dark";
}

export function storeThemeMode(mode: ThemeMode) {
  globalThis.localStorage?.setItem(storageKey, mode);
}

export const ThemeModeContext = createContext<{ mode: ThemeMode; setMode(mode: ThemeMode): void }>({ mode: "dark", setMode: () => {} });
export const useThemeMode = () => useContext(ThemeModeContext);

/**
 * Status colours for charts (passed, failed, errored), one set per theme, checked with the dataviz validator against the
 * panel surface: colour-blind separation ≥ 9.7 ΔE, ≥ 3:1 on the dark panel. Every chart also names its series in a
 * legend and carries a table view, so colour is never the only signal.
 */
const chartDark = { passed: "#2bb3a0", failed: "#e5484d", errored: "#c78a22", neutral: "#5d6574", brand: brand[100] };
const chartLight = { passed: "#0f9484", failed: "#d93f45", errored: "#c98d00", neutral: "#a3a9b4", brand: brand[80] };
export type ChartColors = typeof chartDark;
export const useChartColors = (): ChartColors => (useThemeMode().mode === "light" ? chartLight : chartDark);
