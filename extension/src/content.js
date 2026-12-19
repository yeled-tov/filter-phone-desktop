// Runs in every page and frame from the first moment. Media is blurred by content.css until checked; this
// script sends each image to the on-device filter (visible ones first) and marks it "clean" (shown),
// "blocked" (grey box) or "unverified" (could not be checked: stays blurred). Videos follow the
// administrator's setting.

(() => {
  if (window.__filterPhone) {
    return;
  }
  window.__filterPhone = true;

  const STATE = "data-fp-state";
  const MIN_SIDE = 24; // shorter side, px: smaller pictures are icons (as on the server)
  const MEDIA = "img, input[type='image'], video, [style*='url(']";
  const config = { paused: false, video: "block" };
  const lastUrl = new WeakMap();
  const visible = new WeakSet();

  const root = () => document.documentElement;

  function applyConfig(managed) {
    config.paused = managed?.paused === true;
    config.video = managed?.video === "allow" ? "allow" : "block";
    root()?.toggleAttribute("data-fp-off", config.paused);
    if (!config.paused) {
      document.querySelectorAll("video").forEach(handleVideo);
    }
  }
  chrome.storage?.managed?.get(null).then(applyConfig, () => applyConfig({}));
  chrome.storage?.onChanged?.addListener((_changes, area) => {
    if (area === "managed") {
      chrome.storage.managed.get(null).then(applyConfig, () => {});
    }
  });

  const intersection = new IntersectionObserver((entries) => {
    for (const e of entries) {
      if (e.isIntersecting) {
        visible.add(e.target);
      } else {
        visible.delete(e.target);
      }
    }
  }, { rootMargin: "300px" });

  async function check(el, url) {
    lastUrl.set(el, url);
    let verdict = "error";
    try {
      verdict = (await chrome.runtime.sendMessage({ type: "fp:check", url, visible: visible.has(el) }))?.verdict ?? "error";
    } catch {
      // The extension was reloaded; the page keeps the media blurred.
    }
    if (lastUrl.get(el) === url) {
      el.setAttribute(STATE, verdict === "clean" || verdict === "blocked" ? verdict : "unverified");
    }
  }

  function absolute(url) {
    try {
      return new URL(url, document.baseURI).href;
    } catch {
      return null;
    }
  }

  const attached = new WeakSet();

  /** Checks the picture the image element currently shows (after it loaded), once per URL. */
  function evaluateImage(img) {
    const url = img.currentSrc || img.src;
    if (!url || lastUrl.get(img) === url) {
      return;
    }
    if (img.naturalWidth && Math.min(img.naturalWidth, img.naturalHeight) < MIN_SIDE) {
      lastUrl.set(img, url);
      img.setAttribute(STATE, "clean"); // an icon, not a photo
      return;
    }
    if (!/^(https?|data):/i.test(url)) {
      lastUrl.set(img, url);
      img.setAttribute(STATE, "unverified"); // blob:/other schemes are not readable from the filter
      return;
    }
    img.setAttribute(STATE, "pending");
    check(img, url);
  }

  function handleImage(img) {
    if (!attached.has(img)) {
      attached.add(img);
      intersection.observe(img);
      img.addEventListener("load", () => evaluateImage(img));
    }
    if (img.complete && img.naturalWidth) {
      evaluateImage(img);
    }
  }

  /** The image's source changed: blur it again at once, then check the new picture when it has loaded. */
  function sourceChanged(img) {
    lastUrl.delete(img);
    img.setAttribute(STATE, "pending");
    handleImage(img);
  }

  function handleBackground(el) {
    const match = /url\(\s*(['"]?)([^'")]+)\1\s*\)/i.exec(el.getAttribute("style") || "");
    const url = match && absolute(match[2]);
    if (!url || lastUrl.get(el) === url) {
      return;
    }
    if (!/^(https?|data):/i.test(url)) {
      lastUrl.set(el, url);
      el.setAttribute(STATE, "unverified");
      return;
    }
    intersection.observe(el);
    el.setAttribute(STATE, "pending");
    check(el, url);
  }

  function stopVideo(event) {
    const v = event.target;
    if (!config.paused && config.video !== "allow" && v instanceof HTMLVideoElement) {
      v.pause();
      v.muted = true;
    }
  }

  function handleVideo(video) {
    if (config.video === "allow") {
      video.setAttribute(STATE, "clean");
      return;
    }
    video.setAttribute(STATE, "blocked");
    if (!video.__fpStop) {
      video.__fpStop = true;
      video.addEventListener("play", stopVideo, true);
      video.addEventListener("playing", stopVideo, true);
    }
    if (!config.paused) {
      video.pause();
      video.muted = true;
    }
  }

  function handle(el) {
    if (el instanceof HTMLImageElement || (el instanceof HTMLInputElement && el.type === "image")) {
      handleImage(el);
    } else if (el instanceof HTMLVideoElement) {
      handleVideo(el);
    } else if (el.hasAttribute?.("style")) {
      handleBackground(el);
    }
  }

  function scan(node) {
    if (node.nodeType !== Node.ELEMENT_NODE) {
      return;
    }
    if (node.matches(MEDIA)) {
      handle(node);
    }
    node.querySelectorAll(MEDIA).forEach(handle);
  }

  new MutationObserver((mutations) => {
    for (const m of mutations) {
      if (m.type === "childList") {
        m.addedNodes.forEach(scan);
      } else if (m.target.nodeType === Node.ELEMENT_NODE) {
        if (m.attributeName === "style" && m.target.matches("[style*='url(']")) {
          handleBackground(m.target);
        } else if (m.target instanceof HTMLImageElement) {
          sourceChanged(m.target);
        }
      }
    }
  }).observe(document, { childList: true, subtree: true, attributes: true, attributeFilter: ["src", "srcset", "style"] });

  if (document.documentElement) {
    scan(document.documentElement);
  }
})();
