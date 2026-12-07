import { normalizeReleases, type ReleaseViewModel } from './releases';
import { GITHUB_RELEASES_API } from './urls';

/**
 * Build-time server helper to pre-populate published releases (fetching 25 so drafts
 * don't crowd out the top 10 published releases when authenticated with GITHUB_TOKEN).
 */
export async function fetchReleasesAtBuild(token?: string): Promise<ReleaseViewModel[]> {
  try {
    const headers: Record<string, string> = {
      Accept: 'application/vnd.github+json',
      'User-Agent': 'Longplay-Site-Builder',
    };
    if (token) {
      headers.Authorization = `Bearer ${token}`;
    }

    const response = await fetch(`${GITHUB_RELEASES_API}?per_page=25`, {
      headers,
      signal: AbortSignal.timeout(4000),
    });

    if (!response.ok) {
      return [];
    }

    const data: unknown = await response.json();
    return normalizeReleases(data);
  } catch {
    return [];
  }
}
