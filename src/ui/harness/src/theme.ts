// The theme colors (Fluent 2, D-35) for code that needs a color as a value (SVG fills and strokes in the dependency map and
// the timeline chart). Everything else uses the Tailwind tokens in styles/globals.css, which hold the same colors.
// Light only: there is no dark theme, on purpose (D-18).
export const palette = {
  navy: '#0a2a4a',
  navy2: '#1f3f5f',
  navy3: '#4a6582',
  navy4: '#6a8199',
  blue: '#0f6cbd',
  blueDark: '#115ea3',
  gold: '#f7630c',
  goldDark: '#bc4b09',
  white: '#ffffff',
  lightBlue: '#ebf3fc',
  lightGold: '#fff9f5',
  lightGrey: '#f5f5f5',
  line: '#e0e0e0',
  lineStrong: '#d1d1d1',
  muted: '#adadad',
} as const;

// The Reporting page's chart colors (wave 8, W8-02-3): the brand navy and blue, teal, and amber for flags. Every series
// color keeps at least 3 to 1 against the white card (WCAG 1.4.11), and every series also has a label, a pattern or a
// shape, never color alone (components/charts/charts.test.ts checks the ratios). The tints are fills behind navy text
// only: the target band and the low end of the heat grid.
export const chart = {
  navy: '#0a2a4a',
  blue: '#0071dc',
  teal: '#00807a',
  amber: '#b86e00',
  slate: '#4a6582',
  grid: '#e0e0e0',
  axis: '#d1d1d1',
  tealTint: '#e6f2f1',
  blueTint: '#ebf3fc',
  // The heat grid's two halves: light blues under navy text, then blue to navy under white text.
  heat: { light: '#ebf3fc', lightEnd: '#8fbdee', darkStart: '#0071dc', dark: '#0a2a4a' },
  // The portfolios of the dependency network, in the order the read gives them; a seventh portfolio starts again.
  portfolios: ['#0071dc', '#00807a', '#b86e00', '#6b4fbb', '#0a2a4a', '#5c7a00'],
} as const;

// The health board's status colors (wave 8, W8-05-13), the same values as the tokens in styles/globals.css: text and
// icon color on its soft background. Every pair keeps at least 4.5 to 1 for the text and 3 to 1 for the icon
// (pages/health/logic.test.ts checks the ratios). Yellow is a pair of its own, never Fluent's warning orange.
export const health = {
  green: { fg: '#107c10', bg: '#f1faf1' },
  yellow: { fg: '#7a5c00', bg: '#fff8db' },
  red: { fg: '#b10e1c', bg: '#fdf3f4' },
  grey: { fg: '#4a6582', bg: '#f5f5f5' },
} as const;
