interface ActiveRun {
  direction: 'opening' | 'closing';
  animations: Animation[];
}

const OPEN_DURATION_MS = 480;
const CLOSE_DURATION_MS = 300;
const OPEN_SLIT_PX = 22;
const CLOSE_SLIT_PX = 16;

function prefersReducedMotion(): boolean {
  return window.matchMedia('(prefers-reduced-motion: reduce)').matches;
}

function getParts(panel: HTMLDetailsElement): {
  body: HTMLElement | null;
  inner: HTMLElement | null;
} {
  const body = panel.querySelector<HTMLElement>(':scope > .bit-shade-body');
  const inner = body?.querySelector<HTMLElement>(':scope > .bit-shade-inner') ?? null;
  return { body, inner };
}

function cleanupStyles(
  panel: HTMLDetailsElement,
  body: HTMLElement | null,
  inner: HTMLElement | null
): void {
  panel.classList.remove('is-crt-opening', 'is-crt-closing');
  if (body) {
    body.style.height = '';
    body.style.overflow = '';
    body.style.backgroundColor = '';
  }
  if (inner) {
    inner.style.opacity = '';
    inner.style.transform = '';
    inner.style.filter = '';
  }
}

export function initCrtAccordions(): void {
  const groups = document.querySelectorAll<HTMLElement>('[data-crt-accordion]');

  groups.forEach((group) => {
    if (group.dataset.crtBound === 'true') return;
    group.dataset.crtBound = 'true';

    const panels = Array.from(group.querySelectorAll<HTMLDetailsElement>(':scope > details.bit-shade'));
    const activeRuns = new WeakMap<HTMLDetailsElement, ActiveRun>();

    const cancelRun = (panel: HTMLDetailsElement) => {
      const existing = activeRuns.get(panel);
      if (existing) {
        existing.animations.forEach((anim) => anim.cancel());
        activeRuns.delete(panel);
      }
      const { body, inner } = getParts(panel);
      cleanupStyles(panel, body, inner);
    };

    const closePanel = (panel: HTMLDetailsElement) => {
      const existing = activeRuns.get(panel);
      if (!panel.open || existing?.direction === 'closing') return;

      const { body, inner } = getParts(panel);
      const startHeight = body ? body.getBoundingClientRect().height : 0;

      cancelRun(panel);

      if (prefersReducedMotion() || !body || !inner || startHeight <= 0) {
        panel.open = false;
        return;
      }

      const slitHeight = Math.min(CLOSE_SLIT_PX, startHeight);
      body.style.overflow = 'hidden';

      // Force reflow so the CSS ::after beam animation restarts cleanly on rapid clicks
      void body.offsetHeight;
      panel.classList.add('is-crt-closing');

      const bodyAnim = body.animate(
        [
          {
            height: `${startHeight}px`,
            backgroundColor: '#0b0c0d',
            easing: 'cubic-bezier(0.4, 0, 0.2, 1)',
            offset: 0,
          },
          {
            height: `${slitHeight}px`,
            backgroundColor: '#000000',
            easing: 'cubic-bezier(0.4, 0, 1, 1)',
            offset: 0.68,
          },
          {
            height: '0px',
            backgroundColor: '#000000',
            offset: 1,
          },
        ],
        { duration: CLOSE_DURATION_MS, fill: 'forwards' }
      );

      const innerAnim = inner.animate(
        [
          {
            opacity: 1,
            transform: 'scaleY(1)',
            filter: 'brightness(1)',
            easing: 'cubic-bezier(0.4, 0, 0.2, 1)',
            offset: 0,
          },
          {
            opacity: 0.35,
            transform: 'scaleY(0.88)',
            filter: 'brightness(1.5)',
            offset: 0.52,
          },
          {
            opacity: 0,
            transform: 'scaleY(0.82)',
            filter: 'brightness(0.4)',
            offset: 0.72,
          },
          {
            opacity: 0,
            transform: 'scaleY(0.82)',
            filter: 'brightness(0)',
            offset: 1,
          },
        ],
        { duration: CLOSE_DURATION_MS, fill: 'forwards' }
      );

      const run: ActiveRun = {
        direction: 'closing',
        animations: [bodyAnim, innerAnim],
      };
      activeRuns.set(panel, run);

      bodyAnim.onfinish = () => {
        if (activeRuns.get(panel) !== run) return;
        activeRuns.delete(panel);
        panel.open = false;
        bodyAnim.cancel();
        innerAnim.cancel();
        cleanupStyles(panel, body, inner);
      };
    };

    const openPanel = (panel: HTMLDetailsElement) => {
      const existing = activeRuns.get(panel);
      if (panel.open && existing?.direction !== 'closing') return;

      const { body, inner } = getParts(panel);
      const resumeHeight = panel.open && body ? body.getBoundingClientRect().height : 0;

      cancelRun(panel);

      // Keep one-at-a-time exclusive behavior within each accordion group
      panels.forEach((other) => {
        if (other !== panel && other.open && activeRuns.get(other)?.direction !== 'closing') {
          closePanel(other);
        }
      });

      panel.open = true;

      if (prefersReducedMotion() || !body || !inner) return;

      const targetHeight = Math.ceil(inner.scrollHeight);
      if (targetHeight <= 0) return;

      body.style.overflow = 'hidden';
      body.style.backgroundColor = '#000000';

      // Force reflow so the CSS ::after beam animation restarts cleanly on rapid clicks
      void body.offsetHeight;
      panel.classList.add('is-crt-opening');

      const slitHeight = Math.min(OPEN_SLIT_PX, targetHeight);
      const isResumingMidFlight = resumeHeight > slitHeight;

      const bodyKeyframes: Keyframe[] = isResumingMidFlight
        ? [
            {
              height: `${resumeHeight}px`,
              backgroundColor: '#000000',
              easing: 'cubic-bezier(0.16, 1, 0.3, 1)',
              offset: 0,
            },
            {
              height: `${targetHeight}px`,
              backgroundColor: '#0b0c0d',
              offset: 1,
            },
          ]
        : [
            {
              height: `${resumeHeight}px`,
              backgroundColor: '#000000',
              easing: 'cubic-bezier(0.22, 1, 0.36, 1)',
              offset: 0,
            },
            {
              height: `${slitHeight}px`,
              backgroundColor: '#000000',
              easing: 'cubic-bezier(0.16, 1, 0.3, 1)',
              offset: 0.28,
            },
            {
              height: `${targetHeight}px`,
              backgroundColor: '#0b0c0d',
              offset: 1,
            },
          ];

      const innerKeyframes: Keyframe[] = isResumingMidFlight
        ? [
            {
              opacity: 0.3,
              transform: 'scaleY(0.95)',
              filter: 'brightness(1.5)',
              easing: 'cubic-bezier(0.16, 1, 0.3, 1)',
              offset: 0,
            },
            {
              opacity: 1,
              transform: 'scaleY(1)',
              filter: 'brightness(1)',
              offset: 1,
            },
          ]
        : [
            {
              opacity: 0,
              transform: 'scaleY(0.92)',
              filter: 'brightness(2)',
              offset: 0,
            },
            {
              opacity: 0,
              transform: 'scaleY(0.92)',
              filter: 'brightness(1.8)',
              easing: 'cubic-bezier(0.16, 1, 0.3, 1)',
              offset: 0.26,
            },
            {
              opacity: 0.72,
              transform: 'scaleY(0.97)',
              filter: 'brightness(1.45)',
              easing: 'cubic-bezier(0.16, 1, 0.3, 1)',
              offset: 0.48,
            },
            {
              opacity: 1,
              transform: 'scaleY(1)',
              filter: 'brightness(1)',
              offset: 1,
            },
          ];

      const duration = isResumingMidFlight ? 320 : OPEN_DURATION_MS;

      const bodyAnim = body.animate(bodyKeyframes, { duration, fill: 'forwards' });
      const innerAnim = inner.animate(innerKeyframes, { duration, fill: 'forwards' });

      const run: ActiveRun = {
        direction: 'opening',
        animations: [bodyAnim, innerAnim],
      };
      activeRuns.set(panel, run);

      bodyAnim.onfinish = () => {
        if (activeRuns.get(panel) !== run) return;
        activeRuns.delete(panel);
        bodyAnim.cancel();
        innerAnim.cancel();
        cleanupStyles(panel, body, inner);
      };
    };

    panels.forEach((panel) => {
      const summary = panel.querySelector<HTMLElement>(':scope > summary');
      if (!summary) return;

      summary.addEventListener('click', (event) => {
        event.preventDefault();
        const existing = activeRuns.get(panel);
        const isEffectivelyOpen = panel.open && existing?.direction !== 'closing';
        if (isEffectivelyOpen) {
          closePanel(panel);
        } else {
          openPanel(panel);
        }
      });
    });
  });
}
