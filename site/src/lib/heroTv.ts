import { createCrtScreen } from './crtScreen';

const POWER_ON_MS = 620;

type IosVideo = HTMLVideoElement & { webkitEnterFullscreen?: () => void };

/**
 * Runs the hero television: plays the silent recording while it is in view and draws it through curved glass.
 * Visitors who prefer reduced motion or less data see the poster until they press play.
 */
export function initHeroTv(): void {
  const tv = document.querySelector<HTMLElement>('[data-hero-tv]');
  const video = tv?.querySelector<IosVideo>('video');
  const canvas = tv?.querySelector('canvas');
  const playButton = tv?.querySelector<HTMLButtonElement>('[data-tv-play]');
  const fullscreenButton = tv?.querySelector<HTMLButtonElement>('[data-tv-fullscreen]');
  if (!tv || !video || !canvas || !playButton || !fullscreenButton) return;

  const screen = createCrtScreen(canvas);
  if (!screen) return; // The plain video keeps its own controls.

  const reducedMotion = window.matchMedia('(prefers-reduced-motion: reduce)').matches;
  const saveData = (navigator as Navigator & { connection?: { saveData?: boolean } }).connection?.saveData ?? false;
  let wantsToPlay = !reducedMotion && !saveData;
  let poweredOnAt: number | undefined;
  let frame = 0;

  const draw = (now: number) => {
    const power = reducedMotion || poweredOnAt === undefined ? 1 : Math.min(1, (now - poweredOnAt) / POWER_ON_MS);
    screen.draw(video, power);
  };

  const loop = (now: number) => {
    draw(now);
    frame = video.paused ? 0 : requestAnimationFrame(loop);
  };

  const play = () => {
    // A browser may refuse autoplay; show the poster and leave the play button.
    video.play().catch(() => {
      if (poweredOnAt === undefined) canvas.hidden = true;
    });
  };

  const toggle = () => {
    wantsToPlay = video.paused;
    if (wantsToPlay) play();
    else video.pause();
  };

  const updatePlayButton = () => {
    playButton.textContent = video.paused ? 'Play' : 'Pause';
  };

  video.controls = false;
  playButton.hidden = false;
  fullscreenButton.hidden = false;
  canvas.hidden = !wantsToPlay; // A dark tube until the picture arrives.

  video.addEventListener('playing', () => {
    poweredOnAt ??= performance.now();
    canvas.hidden = false;
    if (!frame) frame = requestAnimationFrame(loop);
  });
  video.addEventListener('play', updatePlayButton);
  video.addEventListener('pause', updatePlayButton);
  video.addEventListener('click', toggle);
  canvas.addEventListener('click', toggle);
  playButton.addEventListener('click', toggle);

  // Full screen shows the original flat picture, with the browser's own controls.
  fullscreenButton.addEventListener('click', () => {
    if (video.requestFullscreen) void video.requestFullscreen().catch(() => {});
    else video.webkitEnterFullscreen?.();
  });
  document.addEventListener('fullscreenchange', () => {
    video.controls = document.fullscreenElement === video;
    if (!video.controls) wantsToPlay = !video.paused;
  });

  canvas.addEventListener('webglcontextlost', () => {
    canvas.remove();
    video.controls = true;
    playButton.hidden = true;
    fullscreenButton.hidden = true;
  });

  new ResizeObserver(() => {
    if (poweredOnAt !== undefined && video.paused) draw(performance.now());
  }).observe(canvas);

  new IntersectionObserver(
    ([entry]) => {
      if (document.fullscreenElement === video) return;
      if (!entry?.isIntersecting) video.pause();
      else if (wantsToPlay) play();
    },
    { threshold: 0.2 },
  ).observe(tv);
}
