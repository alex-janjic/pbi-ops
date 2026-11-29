// Checks WCAG contrast for the token pairs the system relies on.
// Usage: npm run check:contrast
import { readFileSync } from "node:fs";
import { fileURLToPath } from "node:url";

const css = readFileSync(fileURLToPath(new URL("../src/styles/tokens.css", import.meta.url)), "utf8");

function block(selector) {
  const start = css.indexOf(selector + " {");
  const end = css.indexOf("\n}", start);
  const vars = {};
  for (const m of css.slice(start, end).matchAll(/(--[\w-]+):\s*oklch\(([\d.]+) ([\d.]+) ([\d.]+)\)/g)) {
    vars[m[1]] = [Number(m[2]), Number(m[3]), Number(m[4])];
  }
  return vars;
}

function toLinearRgb([L, C, H]) {
  const h = (H * Math.PI) / 180;
  const a = C * Math.cos(h);
  const b = C * Math.sin(h);
  const l = (L + 0.3963377774 * a + 0.2158037573 * b) ** 3;
  const m = (L - 0.1055613458 * a - 0.0638541728 * b) ** 3;
  const s = (L - 0.0894841775 * a - 1.291485548 * b) ** 3;
  return [
    4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s,
    -1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s,
    -0.0041960863 * l - 0.7034186147 * m + 1.707614701 * s,
  ].map((v) => Math.min(1, Math.max(0, v)));
}

const luminance = (c) => {
  const [r, g, b] = toLinearRgb(c);
  return 0.2126 * r + 0.7152 * g + 0.0722 * b;
};

export function hex(c) {
  return (
    "#" +
    toLinearRgb(c)
      .map((v) => (v <= 0.0031308 ? 12.92 * v : 1.055 * v ** (1 / 2.4) - 0.055))
      .map((v) => Math.round(v * 255).toString(16).padStart(2, "0"))
      .join("")
  );
}

function ratio(a, b) {
  const [hi, lo] = [luminance(a), luminance(b)].sort((x, y) => y - x);
  return (hi + 0.05) / (lo + 0.05);
}

// [foreground, background, minimum ratio]
const pairs = [
  ["--ink", "--canvas", 4.5],
  ["--ink", "--paper", 4.5],
  ["--ink", "--surface", 4.5],
  ["--ink", "--mist", 4.5],
  ["--ink-soft", "--canvas", 4.5],
  ["--ink-soft", "--mist", 4.5],
  ["--ink-muted", "--canvas", 4.5],
  ["--ink-muted", "--surface", 4.5],
  ["--ink-muted", "--paper", 4.5],
  ["--ink-inverse", "--ink", 4.5],
  ["--brand-ink", "--brand", 4.5],
  ["--blue", "--canvas", 4.5],
  ["--blue", "--surface", 4.5],
  ["--blue", "--paper", 4.5],
  ["--blue-deep", "--blue-soft", 4.5],
  ["--field-ink", "--field-yellow", 4.5],
  ["--field-ink", "--field-teal", 4.5],
  ["--field-ink", "--field-blue", 4.5],
  ["--field-ink", "--field-coral", 4.5],
  ["--field-ink-soft", "--field-yellow", 4.5],
  ["--field-ink-soft", "--field-teal", 4.5],
  ["--field-ink-soft", "--field-blue", 4.5],
  ["--field-ink-soft", "--field-coral", 4.5],
  ["--healthy-fg", "--healthy-bg", 4.5],
  ["--attention-fg", "--attention-bg", 4.5],
  ["--critical-fg", "--critical-bg", 4.5],
  ["--running-fg", "--running-bg", 4.5],
  ["--neutral-fg", "--neutral-bg", 4.5],
  ["--healthy-fg", "--surface", 4.5],
  ["--attention-fg", "--surface", 4.5],
  ["--critical-fg", "--surface", 4.5],
  ["--running-fg", "--surface", 4.5],
  ["--healthy-solid", "--surface", 3],
  ["--attention-solid", "--surface", 3],
  ["--critical-solid", "--surface", 3],
  ["--running-solid", "--surface", 3],
  ["--neutral-solid", "--surface", 3],
  ["--line-strong", "--surface", 1.5],
  ["--rail-fg", "--rail", 4.5],
  ["--rail-muted", "--rail", 4.5],
  ["--rail-fg", "--rail-active", 4.5],
  ["--brand", "--rail", 3],
];

let failed = 0;
for (const [name, selector] of [["light", ":root"], ["dark", ".dark"]]) {
  const vars = block(selector);
  console.log(`\n${name}`);
  for (const [fg, bg, min] of pairs) {
    if (!vars[fg] || !vars[bg]) {
      console.log(`  ??    ${fg} on ${bg}: token missing`);
      failed++;
      continue;
    }
    const r = ratio(vars[fg], vars[bg]);
    const ok = r >= min;
    if (!ok) failed++;
    console.log(`  ${ok ? "ok  " : "FAIL"}  ${r.toFixed(2).padStart(5)} (min ${min})  ${fg} ${hex(vars[fg])} on ${bg} ${hex(vars[bg])}`);
  }
  // Destructive buttons carry white (light) or canvas-dark (dark) text.
  const white = name === "light" ? [1, 0, 0] : vars["--canvas"];
  const r = ratio(white, vars["--destructive"]);
  if (r < 4.5) failed++;
  console.log(`  ${r >= 4.5 ? "ok  " : "FAIL"}  ${r.toFixed(2).padStart(5)} (min 4.5)  button text on --destructive ${hex(vars["--destructive"])}`);
}

if (failed) {
  console.error(`\n${failed} pair(s) below their minimum.`);
  process.exit(1);
}
console.log("\nAll pairs pass.");
