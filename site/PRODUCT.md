# Longplay Website

<!-- impeccable:product-schema 1 -->

## Platform

web

## Users

Two overlapping groups visiting the Longplay website:
- People who have digitized (or are preparing to digitize) family VHS tapes and home movies and want a simple, trustworthy desktop app they can download right away.
- Tech-savvy archivists and self-hosters evaluating whether the MKV + SQLite storage model genuinely avoids lock-in before trusting it with a family archive.

## Product Purpose

Introduce Longplay (installed as **Home Video Library**), earn trust quickly by leading with the simple home-video shelf story while keeping technical MKV + SQLite proof one click away, and guide visitors to download the desktop app or explore the open-source repository and digitization guides.

## Positioning

Longplay is not a walled cloud service or proprietary media vault. Every video is stored as an ordinary Matroska (`.mkv`) file in a folder the user chooses, with titles, descriptions, chapters, moments, tags, and up to 20 chosen frames embedded directly inside the MKV alongside a plain, rebuildable SQLite catalog (`library.db`) for folder paths and albums. Copy a file to any drive or open it in VLC, IINA, Plex, or Jellyfin with zero export step.

## Operating Context

- Visitors evaluate the site on desktop and mobile browsers before downloading the macOS app (Apple Silicon) or the Windows beta (x64), or building from source on Linux.
- The Windows beta ships in the same GitHub releases as macOS, but not every release has a Windows build. The site offers the newest release that has one and says the beta is coming when none does.
- The site is a static Astro + Tailwind CSS site deployed to GitHub Pages (`https://twofingerrightclick.github.io/HomeVideoLibrary`).
- Live release metadata and direct download links hydrate from GitHub Releases at build time and refresh client-side from the GitHub Releases API.
- The home page must stay calm, simple, and scannable: detailed explanations belong behind clean expandable disclosures/drawers linked directly from the key feature elements they support, rather than dumped all at once on the page.

## Capabilities and Constraints

- Static Astro 5 + Tailwind CSS v4 site in `site/` (must preserve `ASTRO_SITE` / `ASTRO_BASE` base-path handling via `withBase()`).
- Must preserve live GitHub Releases download card and expandable release notes (`DownloadSection`).
- Must preserve all existing routes and content: Home (`/`), Blog index (`/blog/`) and posts (*Why I Built Longplay*, *How to Digitize VHS Tapes at Home*), About (`/about/`, including the candid note and Austen Frostad's bio), and Terms & Licenses (`/terms/`).
- Must not fabricate testimonials, user counts, benchmarks, pricing, or unverified binaries. macOS 15+ on Apple Silicon is the packaged release, Windows 10/11 x64 is a packaged beta, and Linux is build-from-source.
- Always label Windows as beta. Copy that isn't driven by release data must not claim a Windows download exists; the download card is the source of truth.

## Brand Commitments

- Product name: **Longplay** (desktop app installs as **Home Video Library**).
- Author: Austen Frostad (`@twofingerrightclick`).
- Free and open source.
- The website is its own visual boundary (`site/`) distinct from the Avalonia desktop app, though it showcases real screenshots of the desktop app.

## Evidence on Hand

- Real desktop app screenshots in `site/src/assets/images/`:
  - `hero-demo-poster.jpg` (first frame of the hero recording: tapes standing on the shelf)
  - `crop-spines.jpg` (close-up of stacked VHS spines with handwritten labels)
  - `chapters-full.jpg` (video playback view with chapter list and transport controls)
  - `crop-chapters-inspector.jpg` (chapter inspector panel)
  - `crop-transport-deck.jpg` (transport deck with chaptered scrub bar and amber counter)
  - `crop-drawer.jpg` (left search and albums drawer)
- Silent app recording `site/src/assets/videos/hero-demo.mp4` (1280×882 H.264, cropped to the app's content): shelf, scene previews, playback, chapters and moments.
- Two published blog posts in `site/src/content/blog/`.
- Live GitHub Releases API data from `twofingerrightclick/HomeVideoLibrary`.
- Existing site fonts in `site/src/assets/fonts/` (available if chosen, not mandatory for the redesign).

## Product Principles

- Lead with clarity and warmth; reveal technical depth on demand rather than all at once.
- Prove portability concretely (real folder layout, real MKV contents, real screenshots) instead of relying on marketing claims.
- Keep the path to Download unmistakable from the first viewport without feeling aggressive or cluttered.
- Respect every visitor's time: scannable overview first, expandable depth for those who want to inspect how it works.

## Accessibility & Inclusion

- Keyboard-navigable disclosures, skip link, clear focus indicators, WCAG AA contrast, and `prefers-reduced-motion` support across all interactive elements.
