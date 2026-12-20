(() => {
  'use strict';

  const root = document.documentElement;
  const motionQuery = window.matchMedia('(prefers-reduced-motion: reduce)');
  const hoverQuery = window.matchMedia('(hover: hover) and (pointer: fine)');
  const motionOn = () => root.dataset.motion === 'on';
  const $ = (selector, scope = document) => scope.querySelector(selector);
  const $$ = (selector, scope = document) => Array.from(scope.querySelectorAll(selector));
  const clamp = (value, min, max) => Math.min(max, Math.max(min, value));
  const hasIO = 'IntersectionObserver' in window;

  /* ------------------------------------------------------------------------
     Header, scroll progress and mobile navigation
     ------------------------------------------------------------------------ */

  const header = $('.site-header');
  const progressBar = $('#scrollProgress');
  let scrollTicking = false;

  function updateScrollUI() {
    scrollTicking = false;
    const y = window.scrollY || 0;
    if (header) header.classList.toggle('is-scrolled', y > 12);
    if (progressBar) {
      const max = document.documentElement.scrollHeight - window.innerHeight;
      progressBar.style.transform = `scaleX(${max > 0 ? clamp(y / max, 0, 1) : 0})`;
    }
  }

  function requestScrollUI() {
    if (!scrollTicking) {
      scrollTicking = true;
      window.requestAnimationFrame(updateScrollUI);
    }
  }

  window.addEventListener('scroll', requestScrollUI, { passive: true });
  window.addEventListener('resize', requestScrollUI);
  updateScrollUI();

  const navLinks = $$('.primary-nav a[href^="#"]');
  const navSections = navLinks
    .map((link) => document.getElementById(link.hash.slice(1)))
    .filter(Boolean);
  const heroSection = $('.hero');

  if (hasIO && navSections.length) {
    const navObserver = new IntersectionObserver(
      (entries) => {
        entries.forEach((entry) => {
          if (!entry.isIntersecting) return;
          if (entry.target === heroSection) {
            navLinks.forEach((link) => link.classList.remove('is-current'));
            return;
          }
          const match = navLinks.find((link) => link.hash === `#${entry.target.id}`);
          if (!match) return;
          navLinks.forEach((link) => link.classList.toggle('is-current', link === match));
        });
      },
      { rootMargin: '-42% 0px -52% 0px', threshold: 0 }
    );
    navSections.forEach((section) => navObserver.observe(section));
    if (heroSection) navObserver.observe(heroSection);
  }

  const menuBtn = $('#menuBtn');
  const mobileNav = $('#mobileNav');

  function setMenu(open) {
    if (!menuBtn || !mobileNav) return;
    menuBtn.setAttribute('aria-expanded', String(open));
    menuBtn.setAttribute('aria-label', open ? 'Close menu' : 'Open menu');
    mobileNav.hidden = !open;
  }

  if (menuBtn && mobileNav) {
    menuBtn.addEventListener('click', () => setMenu(mobileNav.hidden));
    $$('a', mobileNav).forEach((link) => link.addEventListener('click', () => setMenu(false)));
    document.addEventListener('keydown', (event) => {
      if (event.key === 'Escape' && !mobileNav.hidden) {
        setMenu(false);
        menuBtn.focus();
      }
    });
    window.addEventListener('resize', () => {
      if (window.innerWidth > 1040 && !mobileNav.hidden) setMenu(false);
    });
  }

  /* ------------------------------------------------------------------------
     Scroll reveal
     ------------------------------------------------------------------------ */

  if (hasIO) {
    root.classList.add('reveal-ready');
    const revealObserver = new IntersectionObserver(
      (entries, observer) => {
        entries.forEach((entry) => {
          if (!entry.isIntersecting) return;
          entry.target.classList.add('is-in');
          observer.unobserve(entry.target);
        });
      },
      { rootMargin: '0px 0px -7% 0px', threshold: 0.08 }
    );
    $$('[data-reveal]').forEach((el) => revealObserver.observe(el));
  }

  /* ------------------------------------------------------------------------
     Stat counters
     ------------------------------------------------------------------------ */

  const counters = $$('[data-count]').map((el) => ({
    el,
    key: el.dataset.stat || '',
    target: Number(el.dataset.count) || 0,
    suffix: el.dataset.suffix || '',
    done: false,
    raf: 0
  }));

  function formatCount(counter, value) {
    return Math.round(value).toLocaleString('en-US') + counter.suffix;
  }

  function finishCounter(counter) {
    if (counter.raf) window.cancelAnimationFrame(counter.raf);
    counter.raf = 0;
    counter.el.textContent = formatCount(counter, counter.target);
    counter.el.classList.remove('is-counting');
    counter.done = true;
  }

  function runCounter(counter) {
    if (counter.done) return;
    if (!motionOn()) {
      finishCounter(counter);
      return;
    }
    const duration = 1500;
    const start = performance.now();
    counter.el.classList.add('is-counting');
    const tick = (now) => {
      if (!motionOn()) {
        finishCounter(counter);
        return;
      }
      const progress = clamp((now - start) / duration, 0, 1);
      const eased = 1 - Math.pow(1 - progress, 3);
      counter.el.textContent = formatCount(counter, counter.target * eased);
      if (progress < 1) {
        counter.raf = window.requestAnimationFrame(tick);
      } else {
        finishCounter(counter);
      }
    };
    counter.raf = window.requestAnimationFrame(tick);
  }

  if (counters.length && hasIO) {
    const countObserver = new IntersectionObserver(
      (entries, observer) => {
        entries.forEach((entry) => {
          if (!entry.isIntersecting) return;
          const counter = counters.find((item) => item.el === entry.target);
          if (!counter) return;
          observer.unobserve(entry.target);
          runCounter(counter);
        });
      },
      { threshold: 0.35 }
    );
    counters.forEach((counter) => countObserver.observe(counter.el));
  }

  /* ------------------------------------------------------------------------
     Live release data
     ------------------------------------------------------------------------ */

  const releasesEndpoint = 'https://api.github.com/repos/PrimeBuild-pc/TweakHub/releases?per_page=100';
  const LIVE_REFRESH_MS = 5 * 60 * 1000;
  const LIVE_FETCH_TIMEOUT = 8000;
  const dateFormatter = new Intl.DateTimeFormat('en-GB', {
    day: 'numeric',
    month: 'long',
    year: 'numeric',
    timeZone: 'UTC'
  });
  let liveFetchedAt = 0;
  let livePending = false;

  function applyCounterValue(key, value) {
    if (!key || !Number.isFinite(value)) return;
    const counter = counters.find((item) => item.key === key);
    if (!counter) return;
    const next = Math.max(0, Math.round(value));
    counter.target = next;
    counter.el.dataset.count = String(next);
    if (counter.raf) return;
    counter.el.textContent = formatCount(counter, next);
  }

  function applyLiveReleases(releases) {
    const list = releases.filter((release) => release && !release.draft);
    if (!list.length) return;

    const downloads = list.reduce(
      (total, release) =>
        total +
        (Array.isArray(release.assets)
          ? release.assets.reduce((sum, asset) => sum + (Number(asset.download_count) || 0), 0)
          : 0),
      0
    );

    applyCounterValue('downloads', downloads);
    applyCounterValue('releases', list.length);

    const stable = list
      .filter((release) => !release.prerelease && release.published_at)
      .sort((a, b) => Date.parse(b.published_at) - Date.parse(a.published_at))[0];

    if (stable) {
      const rawTag = String(stable.tag_name || '').trim();
      const version = rawTag ? (/^v/i.test(rawTag) ? rawTag : `v${rawTag}`) : '';
      if (version) {
        $$('[data-live-version]').forEach((el) => {
          el.textContent = version;
        });
      }

      const assets = Array.isArray(stable.assets) ? stable.assets : [];
      const installer = assets.find((asset) => /^TweakHub-Setup-.+\.exe$/i.test(asset.name || ''));
      const portable = assets.find((asset) => /portable\.zip$/i.test(asset.name || ''));

      if (installer && installer.name) {
        $$('[data-live-installer]').forEach((el) => {
          el.textContent = installer.name;
        });
      }
      if (installer && installer.browser_download_url) {
        $$('[data-download="installer"]').forEach((link) => {
          link.href = installer.browser_download_url;
        });
      }
      if (portable && portable.browser_download_url) {
        $$('[data-download="portable"]').forEach((link) => {
          link.href = portable.browser_download_url;
        });
      }

      const published = new Date(stable.published_at);
      if (!Number.isNaN(published.getTime())) {
        const label = dateFormatter.format(published);
        $$('[data-live-date]').forEach((el) => {
          el.textContent = label;
          if (el.tagName === 'TIME') el.setAttribute('datetime', published.toISOString().slice(0, 10));
        });
      }
    }

    root.dataset.liveStats = 'live';
  }

  async function fetchReleases() {
    const releases = [];
    let url = releasesEndpoint;

    for (let page = 0; url && page < 10; page += 1) {
      const controller = new AbortController();
      const timer = window.setTimeout(() => controller.abort(), LIVE_FETCH_TIMEOUT);
      let response;
      try {
        response = await fetch(url, {
          headers: { Accept: 'application/vnd.github+json' },
          referrerPolicy: 'no-referrer',
          cache: 'no-store',
          signal: controller.signal
        });
      } finally {
        window.clearTimeout(timer);
      }
      if (!response.ok) throw new Error(`GitHub API responded with ${response.status}`);
      const batch = await response.json();
      if (!Array.isArray(batch)) throw new Error('Unexpected GitHub API response');
      releases.push(...batch);
      if (!batch.length) break;
      const link = response.headers.get('link') || '';
      const next = /<([^>]+)>;\s*rel="next"/.exec(link);
      url = next ? next[1] : '';
    }

    return releases;
  }

  async function refreshLiveReleases() {
    if (livePending || document.hidden) return;
    livePending = true;
    try {
      const releases = await fetchReleases();
      if (releases.length) applyLiveReleases(releases);
    } catch (error) {
      /* Keep the baked-in snapshot and release links when GitHub is unreachable or rate-limited. */
    } finally {
      livePending = false;
      liveFetchedAt = Date.now();
    }
  }

  refreshLiveReleases();
  window.setInterval(() => {
    if (Date.now() - liveFetchedAt >= LIVE_REFRESH_MS) refreshLiveReleases();
  }, 60 * 1000);
  document.addEventListener('visibilitychange', () => {
    if (!document.hidden && Date.now() - liveFetchedAt >= LIVE_REFRESH_MS) refreshLiveReleases();
  });

  /* ------------------------------------------------------------------------
     Hero stage
     ------------------------------------------------------------------------ */

  const heroStage = $('#heroStage');
  const heroShots = $$('[data-hero-shot]');
  const heroButtons = $$('[data-hero]');
  const heroTag = $('#heroTag');
  const heroTags = ['01 / Registry Tweaks', '02 / Security overview', '03 / Devices'];
  const HERO_INTERVAL = 5600;
  let heroIndex = 0;
  let heroTimer = 0;
  let heroInView = !hasIO;
  let heroLocked = false;

  function clearHeroTimer() {
    if (heroTimer) {
      window.clearTimeout(heroTimer);
      heroTimer = 0;
    }
  }

  function syncHero() {
    heroButtons.forEach((btn) => {
      const active = Number(btn.dataset.hero) === heroIndex;
      btn.classList.toggle('is-active', active);
      btn.setAttribute('aria-pressed', String(active));
    });
    heroShots.forEach((shot) => {
      shot.classList.toggle('is-active', Number(shot.dataset.heroShot) === heroIndex);
    });
    if (heroTag) heroTag.textContent = heroTags[heroIndex] || '';
  }

  function scheduleHero() {
    clearHeroTimer();
    if (!motionOn() || heroLocked || !heroInView || document.hidden || heroShots.length < 2) return;
    heroTimer = window.setTimeout(() => {
      heroTimer = 0;
      heroIndex = (heroIndex + 1) % heroShots.length;
      syncHero();
      scheduleHero();
    }, HERO_INTERVAL);
  }

  function selectHero(index, userInitiated) {
    if (!heroShots.length) return;
    heroIndex = ((index % heroShots.length) + heroShots.length) % heroShots.length;
    if (userInitiated) heroLocked = true;
    syncHero();
    scheduleHero();
  }

  heroButtons.forEach((btn) => {
    btn.addEventListener('click', () => selectHero(Number(btn.dataset.hero), true));
  });

  if (heroStage && hasIO) {
    const heroObserver = new IntersectionObserver(
      (entries) => {
        entries.forEach((entry) => {
          heroInView = entry.isIntersecting;
          if (heroInView) scheduleHero();
          else clearHeroTimer();
        });
      },
      { threshold: 0.2 }
    );
    heroObserver.observe(heroStage);
  }

  document.addEventListener('visibilitychange', () => {
    if (document.hidden) clearHeroTimer();
    else scheduleHero();
  });

  /* ------------------------------------------------------------------------
     Workbench tour
     ------------------------------------------------------------------------ */

  const tour = $('[data-tour]');
  const tourTabsWrap = $('.tour-tabs');
  const tourTabs = $$('[data-tour-tab]');
  const tourData = tourTabs
    .map((tab) => ({ tab, panel: document.getElementById(tab.getAttribute('aria-controls')) }))
    .filter((item) => item.panel);
  const tourToggle = $('#tourToggle');
  const tourToggleLabel = $('#tourToggleLabel');
  const tourProgress = $('.tour-progress');
  const TOUR_MS = 6000;

  let tourIndex = 0;
  let tourPlaying = true;
  let tourInView = false;
  let tourHover = false;
  let tourTabFocus = false;
  let tourTimer = 0;
  let tourEnterTimer = 0;
  let tourVT = null;
  let tourVTBusy = false;

  function clearTourTimer() {
    if (tourTimer) {
      window.clearTimeout(tourTimer);
      tourTimer = 0;
    }
  }

  function hideTourProgress() {
    if (tourProgress) tourProgress.classList.remove('is-visible', 'is-paused');
  }

  function syncTourToggle() {
    if (tourToggle) {
      tourToggle.dataset.playing = String(tourPlaying);
      tourToggle.setAttribute('aria-label', tourPlaying ? 'Pause tour' : 'Play tour');
    }
    if (tourToggleLabel) tourToggleLabel.textContent = tourPlaying ? 'Pause tour' : 'Play tour';
  }

  function tourCanRun() {
    return motionOn() && tourPlaying && tourInView && !tourHover && !tourTabFocus && !document.hidden;
  }

  function startTourTiming() {
    clearTourTimer();
    if (!motionOn() || !tourPlaying) {
      hideTourProgress();
      return;
    }
    if (!tourCanRun()) {
      if (tourProgress && tourProgress.classList.contains('is-visible')) {
        tourProgress.classList.add('is-paused');
      }
      return;
    }
    if (tourProgress) {
      tourProgress.classList.remove('is-visible', 'is-paused');
      void tourProgress.offsetWidth;
      tourProgress.classList.add('is-visible');
    }
    tourTimer = window.setTimeout(() => {
      tourTimer = 0;
      showTour(tourIndex + 1, { auto: true });
    }, TOUR_MS);
  }

  function bringTabIntoView(tab) {
    if (!tourTabsWrap) return;
    if (tourTabsWrap.scrollWidth <= tourTabsWrap.clientWidth + 4) return;
    const wrapRect = tourTabsWrap.getBoundingClientRect();
    const tabRect = tab.getBoundingClientRect();
    if (tabRect.left < wrapRect.left + 12 || tabRect.right > wrapRect.right - 12) {
      tourTabsWrap.scrollBy({
        left: tabRect.left - wrapRect.left - (wrapRect.width - tabRect.width) / 2,
        behavior: motionOn() ? 'smooth' : 'auto'
      });
    }
  }

  function markTourEntering(panel, mode) {
    window.clearTimeout(tourEnterTimer);
    panel.classList.remove('enter-info', 'enter-all');
    void panel.offsetWidth;
    panel.classList.add(mode === 'all' ? 'enter-all' : 'enter-info');
    tourEnterTimer = window.setTimeout(() => {
      panel.classList.remove('enter-info', 'enter-all');
    }, 720);
  }

  function applyTourPanel(target) {
    tourIndex = target;
    tourData.forEach((item, i) => {
      const active = i === target;
      item.tab.classList.toggle('is-active', active);
      item.tab.setAttribute('aria-selected', String(active));
      item.tab.tabIndex = active ? 0 : -1;
      item.panel.hidden = !active;
      item.panel.classList.remove('enter-info', 'enter-all');
    });
    bringTabIntoView(tourData[target].tab);
  }

  function showTour(nextIndex, { user = false, auto = false } = {}) {
    if (!tourData.length) return;
    const target = ((nextIndex % tourData.length) + tourData.length) % tourData.length;

    if (user) {
      tourPlaying = false;
      syncTourToggle();
    }

    if (target === tourIndex) {
      if (auto) startTourTiming();
      else {
        clearTourTimer();
        if (!tourPlaying) hideTourProgress();
      }
      return;
    }

    const panel = tourData[target].panel;
    const canUseVT = motionOn() && typeof document.startViewTransition === 'function';

    window.clearTimeout(tourEnterTimer);

    if (canUseVT && !tourVTBusy) {
      tourVTBusy = true;
      try {
        const transition = document.startViewTransition(() => applyTourPanel(target));
        tourVT = transition;
        const settle = () => {
          if (tourVT === transition) {
            tourVT = null;
            tourVTBusy = false;
          }
          if (motionOn() && tourIndex === target) markTourEntering(panel, 'info');
        };
        transition.finished.then(settle, settle);
      } catch (error) {
        tourVTBusy = false;
        applyTourPanel(target);
        if (motionOn()) markTourEntering(panel, 'all');
      }
    } else {
      if (tourVT) {
        try {
          tourVT.skipTransition();
        } catch (error) {
          /* ignore */
        }
        tourVT = null;
        tourVTBusy = false;
      }
      applyTourPanel(target);
      if (motionOn()) markTourEntering(panel, 'all');
    }

    startTourTiming();
  }

  tourTabs.forEach((tab, index) => {
    tab.addEventListener('click', () => showTour(index, { user: true }));
    tab.addEventListener('keydown', (event) => {
      let next = null;
      if (event.key === 'ArrowDown' || event.key === 'ArrowRight') next = (index + 1) % tourTabs.length;
      else if (event.key === 'ArrowUp' || event.key === 'ArrowLeft') next = (index - 1 + tourTabs.length) % tourTabs.length;
      else if (event.key === 'Home') next = 0;
      else if (event.key === 'End') next = tourTabs.length - 1;
      if (next === null) return;
      event.preventDefault();
      tourTabs[next].focus();
      showTour(next, { user: true });
    });
  });

  if (tourToggle) {
    tourToggle.addEventListener('click', () => {
      if (!motionOn()) return;
      tourPlaying = !tourPlaying;
      syncTourToggle();
      startTourTiming();
    });
    syncTourToggle();
  }

  if (tour && hoverQuery.matches) {
    tour.addEventListener('mouseenter', () => {
      tourHover = true;
      clearTourTimer();
      if (tourPlaying && tourProgress && tourProgress.classList.contains('is-visible')) {
        tourProgress.classList.add('is-paused');
      }
    });
    tour.addEventListener('mouseleave', () => {
      tourHover = false;
      startTourTiming();
    });
  }

  if (tourTabsWrap) {
    tourTabsWrap.addEventListener('focusin', (event) => {
      if (!event.target.closest('[data-tour-tab]')) return;
      tourTabFocus = true;
      clearTourTimer();
      if (tourPlaying && tourProgress && tourProgress.classList.contains('is-visible')) {
        tourProgress.classList.add('is-paused');
      }
    });
    tourTabsWrap.addEventListener('focusout', (event) => {
      if (event.relatedTarget && tourTabsWrap.contains(event.relatedTarget)) return;
      tourTabFocus = false;
      startTourTiming();
    });
  }

  if (tour && hasIO) {
    const tourObserver = new IntersectionObserver(
      (entries) => {
        entries.forEach((entry) => {
          tourInView = entry.isIntersecting;
          if (tourInView) startTourTiming();
          else {
            clearTourTimer();
            if (tourProgress) tourProgress.classList.add('is-paused');
          }
        });
      },
      { threshold: 0.25 }
    );
    tourObserver.observe(tour);
  } else {
    tourInView = true;
  }

  /* ------------------------------------------------------------------------
     Playbook runner
     ------------------------------------------------------------------------ */

  const runner = $('[data-runner]');
  const runnerSteps = runner ? $$('[data-step]', runner) : [];
  const runnerStatus = $('#runnerStatus');
  const runnerCount = $('#runnerCount');
  const runnerReplay = $('#runnerReplay');
  const RUN_STEP_MS = 760;

  let runnerInView = !hasIO;
  let runnerStarted = false;
  let runnerTimers = [];
  let runnerToken = 0;

  function runnerClearTimers() {
    runnerTimers.forEach((id) => window.clearTimeout(id));
    runnerTimers = [];
    runnerToken += 1;
  }

  function runnerLater(fn, ms) {
    const token = runnerToken;
    const id = window.setTimeout(() => {
      if (token === runnerToken) fn();
    }, ms);
    runnerTimers.push(id);
  }

  function setStepState(step, state, label) {
    step.dataset.state = state;
    const status = $('[data-status]', step);
    if (status) status.textContent = label;
  }

  function finishRunnerInstant() {
    if (!runner || !runnerSteps.length) return;
    runnerClearTimers();
    runnerSteps.forEach((step) => setStepState(step, 'done', 'Done'));
    if (runnerCount) runnerCount.textContent = `${runnerSteps.length} / ${runnerSteps.length} steps`;
    if (runnerStatus) runnerStatus.textContent = 'Sample run complete';
  }

  function resetRunnerIdle() {
    if (!runner || !runnerSteps.length) return;
    runnerClearTimers();
    runnerSteps.forEach((step) => setStepState(step, 'queued', 'Queued'));
    if (runnerCount) runnerCount.textContent = `0 / ${runnerSteps.length} steps`;
    if (runnerStatus) runnerStatus.textContent = 'Ready to preview';
  }

  function runRunnerStep(index) {
    if (index >= runnerSteps.length) {
      if (runnerStatus) runnerStatus.textContent = 'Playbook completed';
      return;
    }
    const step = runnerSteps[index];
    setStepState(step, 'running', 'Running');
    runnerLater(() => {
      setStepState(step, 'done', 'Done');
      if (runnerCount) runnerCount.textContent = `${index + 1} / ${runnerSteps.length} steps`;
      if (index + 1 >= runnerSteps.length) {
        if (runnerStatus) runnerStatus.textContent = 'Playbook completed';
      } else {
        runRunnerStep(index + 1);
      }
    }, RUN_STEP_MS);
  }

  function runRunner() {
    if (!runner || !runnerSteps.length) return;
    if (!motionOn()) {
      finishRunnerInstant();
      return;
    }
    runnerClearTimers();
    runnerSteps.forEach((step) => setStepState(step, 'queued', 'Queued'));
    if (runnerCount) runnerCount.textContent = `0 / ${runnerSteps.length} steps`;
    if (runnerStatus) runnerStatus.textContent = 'Validating playbook';
    runnerLater(() => {
      if (runnerStatus) runnerStatus.textContent = 'Running playbook';
      runRunnerStep(0);
    }, 520);
  }

  function startRunnerIfVisible() {
    if (!motionOn() || runnerStarted || !runnerInView) return;
    runnerStarted = true;
    runRunner();
  }

  if (runnerReplay) {
    runnerReplay.addEventListener('click', () => {
      runnerStarted = true;
      runRunner();
    });
  }

  if (runner && hasIO) {
    const runnerObserver = new IntersectionObserver(
      (entries) => {
        entries.forEach((entry) => {
          runnerInView = entry.isIntersecting;
          if (runnerInView) startRunnerIfVisible();
        });
      },
      { threshold: 0.3 }
    );
    runnerObserver.observe(runner);
  }

  /* ------------------------------------------------------------------------
     Copy buttons and spotlight cards
     ------------------------------------------------------------------------ */

  $$('[data-copy]').forEach((btn) => {
    const label = $('span', btn);
    const original = label ? label.textContent : 'Copy';
    let resetTimer = 0;

    btn.addEventListener('click', async () => {
      const target = $(btn.dataset.copy);
      if (!target) return;
      const text = target.textContent.replace(/\s+/g, ' ').trim();
      let copied = false;

      try {
        if (navigator.clipboard && window.isSecureContext) {
          await navigator.clipboard.writeText(text);
          copied = true;
        }
      } catch (error) {
        copied = false;
      }

      if (!copied) {
        try {
          const area = document.createElement('textarea');
          area.value = text;
          area.setAttribute('readonly', '');
          area.style.position = 'fixed';
          area.style.opacity = '0';
          document.body.appendChild(area);
          area.select();
          copied = document.execCommand('copy');
          area.remove();
        } catch (error) {
          copied = false;
        }
      }

      window.clearTimeout(resetTimer);
      if (copied) {
        btn.classList.add('is-copied');
        if (label) label.textContent = 'Copied';
        resetTimer = window.setTimeout(() => {
          btn.classList.remove('is-copied');
          if (label) label.textContent = original;
        }, 1900);
      } else {
        const range = document.createRange();
        range.selectNodeContents(target);
        const selection = window.getSelection();
        if (selection) {
          selection.removeAllRanges();
          selection.addRange(range);
        }
        if (label) label.textContent = 'Selected';
        resetTimer = window.setTimeout(() => {
          if (label) label.textContent = original;
        }, 1900);
      }
    });
  });

  $$('[data-spot]').forEach((card) => {
    card.addEventListener('pointermove', (event) => {
      if (event.pointerType !== 'mouse') return;
      const rect = card.getBoundingClientRect();
      card.style.setProperty('--mx', `${event.clientX - rect.left}px`);
      card.style.setProperty('--my', `${event.clientY - rect.top}px`);
    });
  });

  /* ------------------------------------------------------------------------
     Motion toggle
     ------------------------------------------------------------------------ */

  const motionToggle = $('#motionToggle');
  const motionState = $('#motionState');

  function syncMotionUI() {
    const on = motionOn();

    if (motionToggle) {
      motionToggle.setAttribute('aria-pressed', String(on));
      motionToggle.setAttribute('aria-label', `Motion ${on ? 'on' : 'off'}, toggle animations`);
    }
    if (motionState) motionState.textContent = on ? 'On' : 'Off';

    if (!on) {
      clearHeroTimer();
      counters.forEach((counter) => {
        if (counter.el.classList.contains('is-counting')) finishCounter(counter);
      });
      clearTourTimer();
      hideTourProgress();
      tourHover = false;
      tourTabFocus = false;
      finishRunnerInstant();
    } else {
      scheduleHero();
      startTourTiming();
      runnerStarted = false;
      resetRunnerIdle();
      startRunnerIfVisible();
    }
  }

  if (motionToggle) {
    motionToggle.addEventListener('click', () => {
      const next = motionOn() ? 'off' : 'on';
      root.dataset.motion = next;
      try {
        localStorage.setItem('primebuild-pages-motion', next);
      } catch (error) {
        /* storage can be blocked; the toggle still works for this visit */
      }
      syncMotionUI();
    });
  }

  /* ------------------------------------------------------------------------
     Initial state
     ------------------------------------------------------------------------ */

  syncHero();

  if (!motionOn()) {
    finishRunnerInstant();
  } else {
    resetRunnerIdle();
  }

  syncMotionUI();

  motionQuery.addEventListener('change', () => {
    // The saved choice wins; without a saved choice, follow the system again.
    try {
      if (!localStorage.getItem('primebuild-pages-motion')) {
        root.dataset.motion = motionQuery.matches ? 'off' : 'on';
        syncMotionUI();
      }
    } catch (error) {
      /* ignore */
    }
  });
})();
