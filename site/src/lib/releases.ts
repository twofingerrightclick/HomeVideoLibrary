import { GITHUB_RELEASES_URL } from './urls';

export interface GitHubReleaseAsset {
  name: string;
  browser_download_url: string;
  size: number;
}

export interface GitHubReleaseRaw {
  tag_name: string;
  name: string | null;
  html_url: string;
  body: string | null;
  draft: boolean;
  prerelease: boolean;
  published_at: string | null;
  assets: GitHubReleaseAsset[];
}

export interface PrimaryDownload {
  url: string;
  label: string;
  fileName: string | null;
  sizeBytes: number | null;
  isDirectAsset: boolean;
}

export type NoteBlock =
  | { kind: 'heading'; text: string }
  | { kind: 'paragraph'; text: string }
  | { kind: 'list'; items: string[] };

export interface ReleaseViewModel {
  tagName: string;
  title: string;
  htmlUrl: string;
  publishedAt: string | null;
  prerelease: boolean;
  primaryDownload: PrimaryDownload;
  notes: NoteBlock[];
}

const MAX_NOTE_BLOCKS = 10;
const MAX_LIST_ITEMS = 12;
const MAX_PARAGRAPH_CHARS = 420;

function isSafeHttpsUrl(url: string | undefined | null): url is string {
  return typeof url === 'string' && url.startsWith('https://');
}

function isDownloadableArchive(name: string): boolean {
  const lower = name.toLowerCase();
  if (
    lower.endsWith('.json') ||
    lower.endsWith('.nupkg') ||
    lower === 'releases' ||
    lower.startsWith('releases.') ||
    lower.endsWith('.sha256') ||
    lower.endsWith('.sig')
  ) {
    return false;
  }
  return (
    lower.endsWith('.pkg') ||
    lower.endsWith('.dmg') ||
    lower.endsWith('.zip') ||
    lower.endsWith('.tar.gz')
  );
}

function isMacAssetName(name: string): boolean {
  const lower = name.toLowerCase();
  if (lower.endsWith('.pkg') || lower.endsWith('.dmg')) return true;
  return lower.includes('osx') || lower.includes('macos') || lower.includes('darwin') || lower.includes('arm64');
}

function isNonMacAssetName(name: string): boolean {
  const lower = name.toLowerCase();
  return (
    /(?:^|[^a-z])(win(?:32|64|dows)?|linux)(?:[^a-z]|$)/.test(lower) ||
    lower.endsWith('.exe') ||
    lower.endsWith('.msi') ||
    lower.endsWith('.appimage')
  );
}

export function pickPrimaryDownload(release: GitHubReleaseRaw): PrimaryDownload {
  const safeHtmlUrl = isSafeHttpsUrl(release.html_url) ? release.html_url : GITHUB_RELEASES_URL;
  const assets = Array.isArray(release.assets)
    ? release.assets.filter(
        (a): a is GitHubReleaseAsset =>
          Boolean(
            a &&
              typeof a === 'object' &&
              typeof a.name === 'string' &&
              isSafeHttpsUrl(a.browser_download_url) &&
              isDownloadableArchive(a.name)
          )
      )
    : [];

  const macAssets = assets.filter((a) => isMacAssetName(a.name) && !isNonMacAssetName(a.name));
  const macPool = macAssets.length > 0 ? macAssets : assets.filter((a) => !isNonMacAssetName(a.name));

  const pkg = macPool.find((a) => a.name.toLowerCase().endsWith('.pkg'));
  const dmg = macPool.find((a) => a.name.toLowerCase().endsWith('.dmg'));
  const portableZip = macPool.find(
    (a) => a.name.toLowerCase().includes('portable') && a.name.toLowerCase().endsWith('.zip')
  );
  const anyMacZip = macPool.find((a) => a.name.toLowerCase().endsWith('.zip'));
  const chosen = pkg ?? dmg ?? portableZip ?? anyMacZip ?? macPool[0] ?? assets[0];

  if (chosen) {
    const labelForMac = isMacAssetName(chosen.name) && !isNonMacAssetName(chosen.name);
    return {
      url: chosen.browser_download_url,
      label: labelForMac ? `Download ${release.tag_name} for macOS` : `Download ${release.tag_name}`,
      fileName: chosen.name,
      sizeBytes: typeof chosen.size === 'number' && chosen.size > 0 ? chosen.size : null,
      isDirectAsset: true,
    };
  }

  return {
    url: safeHtmlUrl,
    label: `View ${release.tag_name} on GitHub`,
    fileName: null,
    sizeBytes: null,
    isDirectAsset: false,
  };
}

function stripInlineMarkdown(line: string): string {
  return line
    .replace(/!?\[([^\]]+)\]\((https?:\/\/[^)]+)\)/g, '$1')
    .replace(/`([^`]+)`/g, '$1')
    .replace(/\*\*([^*]+)\*\*/g, '$1')
    .replace(/__([^_]+)__/g, '$1')
    .replace(/\*([^*]+)\*/g, '$1')
    .trim();
}

function clampText(text: string, maxChars: number): string {
  if (text.length <= maxChars) return text;
  return `${text.slice(0, maxChars - 1).trimEnd()}…`;
}

/**
 * Parses GitHub release markdown into structured plain-text blocks.
 * Rendered strictly via textContent / Astro text interpolation (zero innerHTML).
 */
export function parseReleaseNotes(body: string | null | undefined): NoteBlock[] {
  if (!body || !body.trim()) {
    return [{ kind: 'paragraph', text: 'See the GitHub release page for full details and package checksums.' }];
  }

  const lines = body.replace(/\r\n/g, '\n').split('\n');
  const blocks: NoteBlock[] = [];
  let listBuffer: string[] = [];
  let paraBuffer: string[] = [];
  let inCodeFence = false;

  const flushList = () => {
    if (listBuffer.length > 0) {
      const items =
        listBuffer.length > MAX_LIST_ITEMS
          ? [...listBuffer.slice(0, MAX_LIST_ITEMS), `Plus ${listBuffer.length - MAX_LIST_ITEMS} more changes on GitHub.`]
          : listBuffer;
      blocks.push({ kind: 'list', items });
      listBuffer = [];
    }
  };

  const flushPara = () => {
    if (paraBuffer.length > 0) {
      blocks.push({ kind: 'paragraph', text: clampText(paraBuffer.join(' '), MAX_PARAGRAPH_CHARS) });
      paraBuffer = [];
    }
  };

  for (const rawLine of lines) {
    const line = rawLine.trim();
    if (line.startsWith('```')) {
      flushList();
      flushPara();
      inCodeFence = !inCodeFence;
      continue;
    }
    if (inCodeFence) {
      continue;
    }

    if (!line) {
      flushList();
      flushPara();
      continue;
    }

    const headingMatch = line.match(/^#{1,6}\s+(.+)$/);
    if (headingMatch) {
      flushList();
      flushPara();
      const text = stripInlineMarkdown(headingMatch[1]);
      if (text) {
        blocks.push({ kind: 'heading', text: clampText(text, 120) });
      }
      continue;
    }

    const listMatch = line.match(/^[-*+]\s+(.+)$/) ?? line.match(/^\d+\.\s+(.+)$/);
    if (listMatch) {
      flushPara();
      const text = stripInlineMarkdown(listMatch[1]);
      if (text) {
        listBuffer.push(clampText(text, 240));
      }
      continue;
    }

    flushList();
    const cleaned = stripInlineMarkdown(line);
    if (cleaned) {
      paraBuffer.push(cleaned);
    }
  }

  flushList();
  flushPara();

  if (blocks.length === 0) {
    return [{ kind: 'paragraph', text: 'See the GitHub release page for full details.' }];
  }

  return blocks.slice(0, MAX_NOTE_BLOCKS);
}

export function normalizeReleases(raw: unknown): ReleaseViewModel[] {
  if (!Array.isArray(raw)) {
    return [];
  }

  const published = (raw as GitHubReleaseRaw[]).filter(
    (item) =>
      item &&
      typeof item === 'object' &&
      !item.draft &&
      typeof item.tag_name === 'string' &&
      item.tag_name.length > 0
  );

  return published.slice(0, 10).map((release) => ({
    tagName: release.tag_name,
    title: (release.name && release.name.trim()) || `Longplay ${release.tag_name}`,
    htmlUrl: isSafeHttpsUrl(release.html_url) ? release.html_url : GITHUB_RELEASES_URL,
    publishedAt: typeof release.published_at === 'string' ? release.published_at : null,
    prerelease: Boolean(release.prerelease),
    primaryDownload: pickPrimaryDownload(release),
    notes: parseReleaseNotes(release.body),
  }));
}

export function pickLatestRelease(releases: ReleaseViewModel[]): ReleaseViewModel | null {
  if (releases.length === 0) return null;
  return releases.find((r) => !r.prerelease) ?? releases[0];
}

export function releasesFingerprint(releases: ReleaseViewModel[]): string {
  return releases.map((r) => `${r.tagName}:${r.publishedAt ?? ''}:${r.primaryDownload.url}`).join('|');
}

export function formatBytes(bytes: number | null): string {
  if (!bytes || bytes <= 0) return '';
  const mb = bytes / (1024 * 1024);
  if (mb < 1) {
    return '< 1 MB';
  }
  if (mb >= 1024) {
    return `${(mb / 1024).toFixed(1)} GB`;
  }
  return `${Math.round(mb)} MB`;
}

export function formatReleaseDate(iso: string | null): string {
  if (!iso) return '';
  const date = new Date(iso);
  if (Number.isNaN(date.getTime())) return '';
  return date.toLocaleDateString('en-US', {
    year: 'numeric',
    month: 'short',
    day: 'numeric',
    timeZone: 'UTC',
  });
}
