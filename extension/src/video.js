// Videos. The sound always goes on; the picture is blurred (content.css) until its first frame was checked, and
// while a woman is seen in it. About twice a second a small copy of the current frame is checked on this computer
// (never sent anywhere): the faces at once, and now and then the whole picture. A player that does not let the
// page read its frames (some embedded players) stays blurred, with its sound.

(() => {
  const fp = globalThis.__filterPhone;
  if (!fp || fp.video) {
    return;
  }
  const STATE = "data-fp-state";
  const FRAME_SIDE = 448; // px, longer side of the copy
  const EVERY_MS = 600; // between checks while playing
  const HIDDEN_EVERY_MS = 400; // while blurred: comes back quickly
  const DEEP_EVERY_MS = 8000;
  const ANSWER_MS = 4000;
  const CLEAR_AFTER = 2; // checks in a row without a woman before a blurred video is shown again
  const MIN_SIDE = 48;

  const videos = new Map(); // element -> state
  fp.video = videos;
  const { config } = fp;
  const checking = () => !config.paused && config.level > 0 && config.video === "filter";
  const canvas = document.createElement("canvas");
  let timer = 0;

  function show(v, state) {
    if (v.getAttribute(STATE) !== state) {
      v.setAttribute(STATE, state);
    }
  }

  function stop(event) {
    if (!config.paused && config.video === "block") {
      event.target.pause();
      event.target.muted = true;
    }
  }

  function track(v) {
    if (videos.has(v)) {
      return;
    }
    const s = { busy: false, last: 0, deep: 0, clear: 0, seen: false, src: "", unreadable: false };
    videos.set(v, s);
    const fresh = () => {
      const src = v.currentSrc || v.src;
      if (src !== s.src) { // another video in the same player: from the beginning
        Object.assign(s, { src, clear: 0, seen: false, unreadable: false, deep: 0 });
        if (checking()) {
          show(v, "pending");
        }
      }
      s.last = 0;
      soon();
    };
    for (const name of ["loadstart", "loadeddata", "seeked", "play", "playing", "resize"]) {
      v.addEventListener(name, fresh);
    }
    v.addEventListener("play", stop, true);
    v.addEventListener("playing", stop, true);
    if (!config.paused && config.video === "block") {
      stop({ target: v });
    }
    show(v, checking() || config.video === "block" ? "pending" : "clean");
    poster(v);
    soon();
  }

  /** The still picture before a video starts. */
  function poster(v) {
    const url = v.poster;
    if (!url || !checking()) {
      return;
    }
    fp.check(url, (verdict) => {
      if (v.poster === url && verdict !== "clean") {
        v.removeAttribute("poster");
      }
    });
  }

  const onPage = (v) => {
    const r = v.getBoundingClientRect();
    return r.width >= 2 && r.height >= 2 && r.bottom > -200 && r.top < innerHeight + 200;
  };

  function copy(v) {
    const scale = Math.min(1, FRAME_SIDE / Math.max(v.videoWidth, v.videoHeight));
    canvas.width = Math.max(1, Math.round(v.videoWidth * scale));
    canvas.height = Math.max(1, Math.round(v.videoHeight * scale));
    canvas.getContext("2d").drawImage(v, 0, 0, canvas.width, canvas.height);
    return canvas.toDataURL("image/jpeg", 0.8); // throws when the page may not read the frames
  }

  function decide(v, s, verdict) {
    if (verdict === "blocked") {
      s.clear = 0;
      s.seen = true;
      show(v, "blocked");
    } else if (verdict === "clean") {
      s.clear++;
      if (!s.seen || s.clear >= CLEAR_AFTER) {
        s.seen = false;
        show(v, "clean");
      }
    } else if (verdict === "same" && !s.seen) {
      show(v, "clean");
    }
  }

  function look(v, s, now) {
    let data;
    try {
      data = copy(v);
    } catch {
      s.unreadable = true; // another site's video without permission to read it
      show(v, "unverified");
      return;
    }
    s.last = now;
    const deep = s.deep === 0 || now - s.deep > DEEP_EVERY_MS;
    const { src } = s;
    let first = true;
    const id = fp.frame(data, deep, (verdict) => {
      if (first) {
        first = false;
        s.busy = false;
        clearTimeout(limit);
      }
      if (deep) {
        s.deep = performance.now();
      }
      if (s.src === src && checking()) {
        decide(v, s, verdict);
      }
      soon();
    });
    if (!id) {
      return; // the picture desk is not up yet: again in a moment
    }
    s.busy = true;
    const limit = setTimeout(() => {
      s.busy = false;
      soon();
    }, ANSWER_MS);
    setTimeout(() => fp.endFrame(id), ANSWER_MS * 3);
  }

  function tick() {
    timer = 0;
    if (!checking()) {
      return;
    }
    const now = performance.now();
    let next = 0;
    for (const [v, s] of videos) {
      if (!v.isConnected) {
        if (v.paused) {
          videos.delete(v);
        }
        continue;
      }
      if (s.unreadable || document.hidden) {
        continue;
      }
      if (v.readyState < 2 || Math.min(v.videoWidth, v.videoHeight) < MIN_SIDE) {
        continue; // "loadeddata" comes back here
      }
      if (s.busy || !onPage(v)) {
        next = next || 400;
        continue;
      }
      const every = s.last === 0 ? 0 : v.getAttribute(STATE) === "clean" ? EVERY_MS : HIDDEN_EVERY_MS;
      if (now - s.last >= every || s.last === 0) {
        if (v.paused && s.last !== 0 && !s.seen && v.getAttribute(STATE) === "clean") {
          continue; // a paused frame that was already checked
        }
        look(v, s, now);
      }
      next = 150;
    }
    if (next) {
      timer = setTimeout(tick, next);
    }
  }

  function soon() {
    if (!timer) {
      timer = setTimeout(tick, 0);
    }
  }

  fp.onElements.push((el) => {
    if (el instanceof HTMLVideoElement) {
      track(el);
      poster(el);
    }
  });
  fp.onConfig(() => {
    for (const [v, s] of videos) {
      Object.assign(s, { last: 0, deep: 0, clear: 0, seen: false, unreadable: false });
      show(v, checking() || (!config.paused && config.video === "block") ? "pending" : "clean");
      if (!config.paused && config.video === "block") {
        stop({ target: v });
      }
    }
    soon();
  });
  fp.onRetire.push(() => {
    clearTimeout(timer);
    videos.clear();
  });
  document.addEventListener("visibilitychange", soon);
  addEventListener("scroll", soon, { passive: true });
  for (const root of fp.roots) {
    root.querySelectorAll("video").forEach(track);
  }
})();
