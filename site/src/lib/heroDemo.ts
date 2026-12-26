/**
 * Plays the silent hero recording once it scrolls into view, so it costs nothing until then.
 * Visitors who prefer reduced motion or less data keep the poster and can press play themselves.
 */
export function initHeroDemo(): void {
  const video = document.querySelector<HTMLVideoElement>('video[data-hero-demo]');
  const connection = (navigator as Navigator & { connection?: { saveData?: boolean } }).connection;
  if (!video || connection?.saveData || window.matchMedia('(prefers-reduced-motion: reduce)').matches) return;

  const observer = new IntersectionObserver(
    (entries) => {
      if (!entries.some((entry) => entry.isIntersecting)) return;
      observer.disconnect();
      // A browser may refuse autoplay; the poster and controls stay usable.
      video.play().catch(() => {});
    },
    { threshold: 0.25 },
  );
  observer.observe(video);
}
