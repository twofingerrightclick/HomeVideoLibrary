---
name: Longplay Website
description: Dark Mode One-Bit Desktop showcase for Longplay — Home Video Library.
colors:
  desk: "#090a0b"
  window: "#0b0c0d"
  surface: "#121416"
  ink: "#ecece8"
  ink-dim: "#a8a8a3"
  ink-muted: "#7e7e79"
  rule: "#323436"
typography:
  display:
    fontFamily: "Roboto Condensed, ui-sans-serif, system-ui, sans-serif"
    fontSize: "clamp(2.25rem, 5vw, 3.4rem)"
    fontWeight: 700
    lineHeight: 0.98
    letterSpacing: "-0.01em"
  headline:
    fontFamily: "Roboto Condensed, ui-sans-serif, system-ui, sans-serif"
    fontSize: "1.5rem"
    fontWeight: 700
    lineHeight: 1.15
    letterSpacing: "0.02em"
  body:
    fontFamily: "-apple-system, BlinkMacSystemFont, Segoe UI, Helvetica, Arial, sans-serif"
    fontSize: "1rem"
    fontWeight: 400
    lineHeight: 1.65
  mono:
    fontFamily: "ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, monospace"
    fontSize: "0.75rem"
    fontWeight: 400
    lineHeight: 1.5
rounded:
  none: "0px"
spacing:
  xs: "4px"
  sm: "12px"
  md: "16px"
  lg: "24px"
  xl: "32px"
components:
  button-primary:
    backgroundColor: "{colors.ink}"
    textColor: "{colors.desk}"
    rounded: "{rounded.none}"
    padding: "11px 22px"
  button-primary-hover:
    backgroundColor: "{colors.desk}"
    textColor: "{colors.ink}"
  button-secondary:
    backgroundColor: "{colors.window}"
    textColor: "{colors.ink}"
    rounded: "{rounded.none}"
    padding: "8px 15px"
  window:
    backgroundColor: "{colors.window}"
    textColor: "{colors.ink}"
    rounded: "{rounded.none}"
---

# Design System: Longplay Website

## Overview

**Creative North Star: "Dark Mode One-Bit Desktop"**

The Longplay website is an inverted classic personal-computer desktop built for calm scannability and honest local software. Deep obsidian desktop planes carry ordered 1-bit stipple dithers; crisp 1px chalk-white window chrome frames every section; and real full-color screenshots of the Longplay desktop app sit inside 1px bezels as the only color on the page.

Detailed technical explanations (MKV anatomy, SQLite catalog structure, shelf previews, chapters, editing, and release notes) stay tucked inside collapsible WindowShade inspector palettes so the first viewport stays simple and readable while deeper proof remains one click away.

**Key Characteristics:**
- Pure monochrome dark 1-bit chrome (`#090a0b` and `#ecece8`) with zero neon glows, zero gradients, and zero blurred drop shadows.
- Strictly 0px sharp corners, 1px solid borders, classic horizontal pinstripe title bars, and `[+]`/`[-]` WindowShade disclosures.
- Full-color reserved exclusively for real Longplay desktop app screenshots and recordings.

## Colors

A strict two-tone dark monochrome palette with two dimmed chalk steps for readable body copy and metadata, plus ordered 1-bit SVG stipple dithers for mid-tones.

### Primary
- **Chalk Ink** (`#ecece8`): Primary typography, 1px window borders, horizontal title-bar pinstripes, inverted primary button fills, and active hover inversions.

### Neutral
- **Desktop Obsidian** (`#090a0b`): Root desktop ground, sticky menu bar, nested diagrams, and inverted button ink.
- **Window Interior** (`#0b0c0d`): Main window and WindowShade panel backgrounds.
- **Code Surface** (`#121416`): Subtle inline code chips inside body text.
- **Dim Chalk** (`#a8a8a3`): Secondary body paragraphs and descriptions (~8.1:1 contrast on `#0b0c0d`).
- **Muted Chalk** (`#7e7e79`): Captions, timestamps, and tertiary metadata (~4.8:1 contrast on `#0b0c0d`).
- **Hairline Rule** (`#323436`): Internal horizontal dividers and secondary nested boxes.

### Named Rules
**The Monochrome Chrome Rule.** No colored accents, neon LEDs, or tinted panels appear in the web chrome. Full color belongs strictly to real desktop app screenshots inside 1px bezels.

## Typography

**Display Font:** Roboto Condensed (self-hosted variable TTF, fallback system sans)
**Body Font:** System sans-serif (`-apple-system, BlinkMacSystemFont, Segoe UI, Helvetica, Arial, sans-serif`)
**Label/Mono Font:** System monospace (`ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, monospace`)

**Character:** Tight, confident condensed uppercase display headlines paired with quiet, high-legibility UI body text and crisp monospace for file paths, `.mkv` filenames, release tags, and keyboard shortcuts.

### Hierarchy
- **Display** (700, `clamp(2.25rem, 5vw, 3.4rem)`, line-height `0.98`, uppercase): Hero headline only.
- **Headline** (700, `1.5rem`–`1.875rem`, line-height `1.15`): Window section headings and page titles.
- **Title** (500–700, `0.875rem`–`1.125rem`, line-height `1.3`): Window title bars, WindowShade headers, and blog card titles.
- **Body** (400, `0.875rem`–`1rem`, line-height `1.65`, measure `60–70ch`): Explanations, release notes, and blog prose.
- **Label / Mono** (400, `0.75rem`, line-height `1.5`): File paths, release version tags, dates, and `[+]`/`[-]` toggles.

### Named Rules
**The No-Eyebrow Rule.** Headings carry their own weight without decorative uppercase kickers or `01 / 02 / 03` section numbers above them.

## Layout

- **Container:** Centered `max-w-6xl` (`1152px`) on the home page; `max-w-4xl` (`896px`) on About, Terms, and Blog Index; `max-w-3xl` (`768px`) on individual blog posts.
- **First Viewport (Split Inspector Desk):** 12-column grid on desktop (`lg:grid-cols-12`, `gap-6`): left 7 columns (~58%) hold the primary showcase window; right 5 columns (~42%) hold the stacked WindowShade inspector rail. Stacks cleanly into 1 column below `1024px`.
- **Spacing Rhythm:** `24px` (`gap-6`) between desktop windows, `16px` (`space-y-4`) between stacked inspector palettes, `24px`–`32px` internal window padding.

## Elevation & Depth

No soft Gaussian shadows or backdrop blur. Windows sit above the stippled desktop plane via crisp 1px stepped hard-offset outlines (`4px 4px 0 0 #090a0b, 5px 5px 0 0 rgba(236, 236, 232, 0.35)`), echoing classic 1-bit desktop window depth.

### Named Rules
**The Stepped-Edge Rule.** All depth is conveyed by 1px borders, ordered 1-bit stipple dithers, or stepped 1px offset shadows—never blurred shadows or glass translucency.

## Shapes

Strictly `0px` sharp corners on every window, button, title bar, input, diagram tile, and image bezel. Focus rings use a `2px dashed #ecece8` outline (`2px` offset, `0px` radius).

## Components

### Buttons
- **Shape:** Sharp corners (`0px`).
- **Primary:** Solid chalk-white (`#ecece8`) fill, obsidian (`#090a0b`) bold uppercase Roboto Condensed text, `1px solid #ecece8` border, and a stepped double-edge offset shadow (`3px 3px 0 0 #090a0b, 4px 4px 0 0 #ecece8`). Inverts to black fill / white ink on hover; translates `(2px, 2px)` on active press.
- **Secondary:** Window interior (`#0b0c0d`) fill, `1px solid #ecece8` border, chalk-white uppercase text; inverts to white fill / black ink on hover.

### Desktop Window
- **Corner Style:** `0px`.
- **Title Bar:** Horizontal 1px pinstripe lines framing a solid-backed centered title label and a `16px × 16px` `[x]` close box on the left.
- **Border & Shadow:** `1px solid #ecece8` with stepped 1px offset shadow.

### WindowShade Inspector Palette
- **Collapsed State:** Single-row `1px solid #ecece8` header bar showing `▸`, title, and `[+]` toggle box; inverts on hover.
- **Expanded State:** Header transitions to horizontal pinstripes with `[-]` toggle box and reveals the 1px-bordered content body underneath.

### Download Cards
- **Layout:** macOS and Windows sit side by side at equal weight (`1px solid #ecece8`, `#090a0b` fill, `20px` padding) and stack below `1024px`. Linux follows in a smaller `1px solid #323436` text row.
- **Beta Label:** Windows always carries an outlined mono `BETA` chip beside its heading.
- **States:** With a download, the card shows the version chip, date and size, primary button, file name, and a link to that release's checksums on GitHub; Windows adds the SmartScreen note. Without one, a plain sentence replaces them. Never show a disabled or placeholder button.

### Hero Television
- **Cabinet:** The only rounded shape on the site, because it depicts an object. `1px` chalk outline, 50% dither, pinstripe speaker, antenna and feet.
- **Screen:** Rounded to follow the cabinet. A WebGL canvas draws the app recording with slight curvature, faint scanlines and the CRT beam switch-on used by the WindowShade palettes. Keep the curvature low enough to read the app's text.
- **Controls:** Play/Pause and Full screen; full screen shows the flat original.

### Navigation
- **Top Menu Bar:** Sticky `44px` (`h-11`) bar on `#090a0b` with `1px solid #ecece8` bottom border. Left: 1-bit VHS mark + `Longplay`. Right: `Blog`, `About`, `Terms`, `GitHub` (each inverts on hover/active). Mobile collapses into a `Menu` `<details>` dropdown window with Escape and outside-click dismissal.

## Do's and Don'ts

### Do:
- **Do** tuck detailed technical explanations behind WindowShade `<details>` disclosures so the home page stays calm and scannable.
- **Do** frame real desktop app screenshots edge-to-edge inside crisp `1px solid #ecece8` bezels.
- **Do** use instant `steps(2)` transitions and respect `prefers-reduced-motion: reduce`.

### Don't:
- **Don't** add soft drop shadows, neon glows, CSS gradients, or rounded pill buttons.
- **Don't** add decorative eyebrows/kickers or `01 / 02 / 03` section numbers above headings.
- **Don't** introduce accent colors into the web chrome; let the real app screenshots carry all color.
