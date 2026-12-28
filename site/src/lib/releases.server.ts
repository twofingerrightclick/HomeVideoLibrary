import { normalizeReleases, RELEASES_PER_PAGE, type ReleaseViewModel } from './releases';
import { GITHUB_RELEASES_API } from './urls';

let cached: Promise<ReleaseViewModel[] | null> | undefined;

/**
 * Build-time helper to pre-populate published releases. Fetched once per build so every
 * component renders from the same data. Resolves to null when GitHub can't be reached.
 */
export function fetchReleasesAtBuild(token?: string): Promise<ReleaseViewModel[] | null> {
  cached ??= fetchReleases(token);
  return cached;
}

async function fetchReleases(token?: string): Promise<ReleaseViewModel[] | null> {
  try {
    const headers: Record<string, string> = {
      Accept: 'application/vnd.github+json',
      'User-Agent': 'Longplay-Site-Builder',
    };
    if (token) {
      headers.Authorization = `Bearer ${token}`;
    }

    const response = await fetch(`${GITHUB_RELEASES_API}?per_page=${RELEASES_PER_PAGE}`, {
      headers,
      signal: AbortSignal.timeout(4000),
    });

    if (!response.ok) {
      return null;
    }

    const data: unknown = await response.json();
    return Array.isArray(data) ? normalizeReleases(data) : null;
  } catch {
    return null;
  }
}
