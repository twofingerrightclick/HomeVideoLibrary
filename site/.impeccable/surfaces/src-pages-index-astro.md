---
version: 1
slug: "src-pages-index-astro"
primary_target: "src/pages/index.astro"
related_targets: ["src/layouts/BaseLayout.astro","src/styles/global.css"]
---

# Surface Brief: Longplay Website (`/`)

- **Mode:** Persuade
- **Target:** `src/pages/index.astro` (governs shared chrome across `/blog/`, `/about/`, `/terms/`)
- **Approved Comp:** `.impeccable/mocks/comp-c-split-desk.png`
- **Visual World:** Dark Mode One-Bit Desktop (`medium-native-one-bit-desktop`, seed `1f95c14f`)

## Audience & Job
- Family VHS/home-video owners seeking a trustworthy macOS or Windows (beta) app to download right away, and tech-savvy archivists verifying MKV + SQLite portability.
- Primary action: Download Longplay for macOS (Apple Silicon) or Windows (beta, x64) via live GitHub Releases, or inspect MKV/SQLite proof one click away.

## Compositional & System Commitments (from approved comp)
- **Palette:** Deep matte black `#090a0b`, chalk-white `#ecece8` for 1px borders/ink/inverted buttons, muted chalk `#a8a8a3` for secondary copy, ordered 1-bit stipple dithers for desktop ground and diagram tiles. Zero soft blurred shadows, zero neon glows, zero gradients. Full-color reserved strictly for real desktop app screenshots.
- **Corner & Line Language:** 0px sharp corners on all windows, buttons, and panels; 1px solid `#ecece8` borders; classic horizontal pinstripe title bars framing centered titles; crisp `[x]` close box and `[+]`/`[-]` WindowShade toggles; marching-ants focus/hover accents.
- **Typography:** Condensed bold uppercase `Roboto Condensed` (self-hosted) for display headlines and primary CTA; clean readable sans for body copy; monospace for file paths, `.mkv` filenames, and release tags. No eyebrows/kickers or section numbers.
- **First Viewport (60/40 Split Inspector Desk):**
  - Top sticky 1-bit menu bar: `Longplay` left; `Blog`, `About`, `Terms`, `GitHub` right.
  - Left ~60% primary showcase window (`Longplay — Home Video Library`): bold headline, concise 1-sentence pitch, inverted white `DOWNLOAD FOR MACOS` primary button with crisp 1px outer offset frame, secondary `WINDOWS BETA` button, and real `hero-library.jpg` screenshot inside a 1px white bezel.
  - Right ~40% inspector rail: stacked collapsible WindowShade palettes (`Inside .mkv — Portable Files` open by default with 1-bit 4-tile MKV diagram + expandable folder/SQLite proof; `Tape Shelf & Previews`, `Chapters & Moments`, `Search, Albums & Light Editing`, `Download & Releases` collapsed by default `[+]` so the home page stays calm and simple).
- **Below the Fold:**
  - Compact 1-bit Download & Releases window (`#download`) preserving full live GitHub Releases hydration and expandable `<details>` release notes (all collapsed by default except latest, or cleanly compact).
  - Compact 1-bit Blog & Capture Guides window (`#blog`) linking to both blog posts.
- **Implementation Medium Inventory:**
  - Menu bar, windows, pinstripe title bars, stipple dithers, WindowShade disclosures, buttons: semantic HTML + CSS + inline crisp 1-bit SVG icons (16×16 / 20×20 pixel-aligned).
  - App screenshots (`hero-library.jpg`, `crop-spines.jpg`, `chapters-full.jpg`, `crop-chapters-inspector.jpg`, `crop-transport-deck.jpg`, `crop-drawer.jpg`): existing project assets via Astro `<Image />`.
  - No additional raster assets needed; all 1-bit geometry and icons are authored crisp vector/CSS.
