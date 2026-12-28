import { GITHUB_RELEASES_URL } from './urls';

export interface GitHubReleaseAsset {
  name: string;
  browser_download_url: string;
  size: number;
  /** GitHub reports "uploaded" once complete; a failed upload stays in another state, such as "starter". */
  state?: string;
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

export type Platform = 'macos' | 'windows';

export interface PlatformDownload {
  url: string;
  label: string;
  fileName: string;
  sizeBytes: number | null;
  /** The file has to be extracted before the app can be opened. */
  isArchive: boolean;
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
  /** The direct download for each platform, or null when the release has none. */
  downloads: Record<Platform, PlatformDownload | null>;
  notes: NoteBlock[];
}

/** Releases fetched per request, enough to find a platform's newest build when recent releases lack one. */
export const RELEASES_PER_PAGE = 30;
/** Releases listed at once; the rest of the history is collapsed below them. */
export const RECENT_RELEASES = 3;
/** Releases shown in the release history, collapsed ones included. */
export const RELEASE_HISTORY_LIMIT = 10;

const MAX_NOTE_BLOCKS = 10;
const MAX_LIST_ITEMS = 12;
const MAX_PARAGRAPH_CHARS = 420;

function isSafeHttpsUrl(url: string | undefined | null): url is string {
  return typeof url === 'string' && url.startsWith('https://');
}

const PLATFORM_LABELS: Record<Platform, string> = {
  macos: 'macOS',
  windows: 'Windows (Beta)',
};

/** Asset name endings per platform, most preferred first. */
const PREFERRED_ENDINGS: Record<Platform, string[]> = {
  macos: ['.pkg', '.dmg', 'portable.zip', '.zip', '.tar.gz'],
  windows: ['setup.exe', 'portable.zip', '.zip'],
};

/**
 * Identifies the platform an asset is built for, or null when the name doesn't say.
 * Unlabelled assets are never offered, so one platform can't be handed another's build.
 */
function assetPlatform(name: string): Platform | null {
  const lower = name.toLowerCase();
  if (/(?:^|[^a-z])linux(?:[^a-z]|$)/.test(lower)) return null;
  if (/(?:^|[^a-z])win(?:32|64|dows)?(?:[^a-z]|$)/.test(lower) || lower.endsWith('.exe')) {
    // Only x64 Windows builds are supported.
    return /arm64|x86(?!_64)|win32/.test(lower) ? null : 'windows';
  }
  if (/osx|macos|darwin/.test(lower) || lower.endsWith('.pkg') || lower.endsWith('.dmg')) return 'macos';
  return null;
}

export function pickDownload(release: GitHubReleaseRaw, platform: Platform): PlatformDownload | null {
  const assets = (Array.isArray(release.assets) ? release.assets : []).filter(
    (a) =>
      a &&
      typeof a === 'object' &&
      typeof a.name === 'string' &&
      isSafeHttpsUrl(a.browser_download_url) &&
      (!a.state || a.state === 'uploaded') &&
      assetPlatform(a.name) === platform
  );

  for (const ending of PREFERRED_ENDINGS[platform]) {
    const chosen = assets.find((a) => a.name.toLowerCase().endsWith(ending));
    if (chosen) {
      return {
        url: chosen.browser_download_url,
        label: `Download ${release.tag_name} for ${PLATFORM_LABELS[platform]}`,
        fileName: chosen.name,
        sizeBytes: typeof chosen.size === 'number' && chosen.size > 0 ? chosen.size : null,
        isArchive: /\.(zip|tar\.gz)$/i.test(chosen.name),
      };
    }
  }

  return null;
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

  return published.map((release) => ({
    tagName: release.tag_name,
    title: (release.name && release.name.trim()) || `Longplay ${release.tag_name}`,
    htmlUrl: isSafeHttpsUrl(release.html_url) ? release.html_url : GITHUB_RELEASES_URL,
    publishedAt: typeof release.published_at === 'string' ? release.published_at : null,
    prerelease: Boolean(release.prerelease),
    downloads: {
      macos: pickDownload(release, 'macos'),
      windows: pickDownload(release, 'windows'),
    },
    notes: parseReleaseNotes(release.body),
  }));
}

/** Newest release that has a download for the platform, preferring stable releases. */
export function pickLatestRelease(releases: ReleaseViewModel[], platform: Platform): ReleaseViewModel | null {
  const candidates = releases.filter((r) => r.downloads[platform]);
  return candidates.find((r) => !r.prerelease) ?? candidates[0] ?? null;
}

/** Changes whenever the release history list needs to be rendered again. */
export function releasesFingerprint(releases: ReleaseViewModel[]): string {
  return releases
    .map((r) =>
      [
        r.tagName,
        r.publishedAt ?? '',
        r.prerelease ? 'pre' : '',
        r.downloads.macos?.url ?? '',
        r.downloads.windows?.url ?? '',
      ].join(':')
    )
    .join('|');
}

/** Everything a platform's download card shows, shared by the build-time and client-side renders. */
export type DownloadCardState =
  | {
      status: 'available';
      tagName: string;
      /** Release page, where GitHub lists a SHA-256 checksum beside each file. */
      htmlUrl: string;
      prerelease: boolean;
      meta: string;
      download: PlatformDownload;
    }
  /** Releases loaded, but none has a download for this platform. */
  | { status: 'none' }
  /** Release data could not be loaded. */
  | { status: 'unknown' };

export function downloadCardState(releases: ReleaseViewModel[] | null, platform: Platform): DownloadCardState {
  if (!releases) return { status: 'unknown' };
  const release = pickLatestRelease(releases, platform);
  const download = release?.downloads[platform];
  if (!release || !download) return { status: 'none' };
  return {
    status: 'available',
    tagName: release.tagName,
    htmlUrl: release.htmlUrl,
    prerelease: release.prerelease,
    meta: [formatReleaseDate(release.publishedAt), formatBytes(download.sizeBytes)].filter(Boolean).join(' · '),
    download,
  };
}

export function releaseCountLabel(count: number): string {
  if (count === 0) return 'No public releases published yet';
  if (count > RECENT_RELEASES) return `Showing the latest ${RECENT_RELEASES} releases`;
  return `Showing ${count} published release${count === 1 ? '' : 's'}`;
}

export function olderReleasesLabel(count: number): string {
  return `Show ${count} older release${count === 1 ? '' : 's'}`;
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
