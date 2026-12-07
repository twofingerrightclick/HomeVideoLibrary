export const GITHUB_USER = 'twofingerrightclick';
export const GITHUB_PROFILE_URL = `https://github.com/${GITHUB_USER}`;
export const GITHUB_REPO = `${GITHUB_USER}/HomeVideoLibrary`;
export const GITHUB_REPO_URL = `https://github.com/${GITHUB_REPO}`;
export const GITHUB_RELEASES_URL = `${GITHUB_REPO_URL}/releases`;
export const GITHUB_RELEASES_API = `https://api.github.com/repos/${GITHUB_REPO}/releases`;

/**
 * Joins an internal path with Astro's configured BASE_URL so links and public assets
 * work both at root (`/`) and on a GitHub Pages subpath (`/HomeVideoLibrary/`).
 */
export function withBase(path: string): string {
  const base = import.meta.env.BASE_URL.replace(/\/+$/, '');
  const clean = path.replace(/^\/+/, '');
  if (!clean) {
    return base ? `${base}/` : '/';
  }
  return base ? `${base}/${clean}` : `/${clean}`;
}
