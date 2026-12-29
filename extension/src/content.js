// Runs in every page and frame from the first moment. Every picture is hidden by content.css until it was
// checked; this script asks the picture desk (offscreen.js) about each picture as soon as its address is known —
// while the page is still downloading it — starting with what is on the screen, and marks the answer:
// data-fp-state / data-fp-bg = pending | clean | blocked | paint | unverified.

(() => {
  if (globalThis.__filterPhone?.alive()) {
    return;
  }
  document.dispatchEvent(new CustomEvent("filterphone:retire")); // a copy from before an update of the extension

  const STATE = "data-fp-state";
  const BG = "data-fp-bg";
  const MIN_SIDE = 24; // shorter side, px: smaller pictures are icons (as on the server)
  const EAGER = 16; // the first pictures of a page are asked about at once, before the page is laid out
  const REMEMBER = 3000;
  const RETRY_MS = [2000, 10_000, 40_000];
  const PICTURES = "img, input[type='image'], svg image";
  const alive = () => Boolean(chrome.runtime?.id);

  const config = { paused: false, level: 1, images: "filter", video: "filter", web: "", shorts: "allow", googleImages: "allow", youtube: "allow" };
  const listeners = [];
  const fp = (globalThis.__filterPhone = { alive, config, onConfig: (f) => listeners.push(f), roots: new Set(), onElements: [], onRetire: [] });
  const filtering = () => !config.paused && config.level > 0 && config.images === "filter";

  // ---------------------------------------------------------------- the picture desk

  const questions = new Map(); // id -> { url, visible, answer }
  const frames = new Map(); // id -> answer
  const answers = new Map(); // url -> { v, src }: the same picture again on this page is shown at once
  let port = null;
  let opening = false;
  let failures = 0;
  let nextId = 1;
  let asks = [];
  let drops = [];
  let flushing = false;

  function connect() {
    if (port || opening) {
      return;
    }
    opening = true;
    let p;
    try {
      p = chrome.runtime.connect({ name: "fp" });
    } catch {
      return; // the extension was updated: the new copy of this script takes over
    }
    p.onMessage.addListener((m) => {
      if (m.t === "ready") {
        port = p;
        opening = false;
        failures = 0;
        asks = [...questions.keys()]; // everything that is still open (also after a reconnect)
        flush();
      } else if (m.t === "res") {
        const q = questions.get(m.id);
        questions.delete(m.id);
        if (q) {
          if (m.v !== "fail") {
            learn(q.url, m);
          }
          q.answer(m.v, m.src);
        }
      } else if (m.t === "frame") {
        frames.get(m.id)?.(m.v);
      }
    });
    p.onDisconnect.addListener(() => {
      void chrome.runtime.lastError;
      port = null;
      opening = false;
      if (questions.size > 0 && alive()) {
        const wait = failures === 0 ? 0 : Math.min(5000, 200 * 2 ** failures);
        failures++;
        setTimeout(() => chrome.runtime.sendMessage({ type: "fp:wake" }).then(connect, connect), wait);
      }
    });
  }

  function learn(url, { v, src }) {
    if (url.length < 4000) {
      answers.set(url, { v, src });
      if (answers.size > REMEMBER) {
        answers.delete(answers.keys().next().value);
      }
    }
  }

  function flush() {
    if (!port) {
      connect();
      return;
    }
    const items = [...new Set(asks)].filter((id) => questions.has(id)).map((id) => ({ id, url: questions.get(id).url, visible: questions.get(id).visible }));
    asks = [];
    // What is on the screen first; in pieces, so one huge page is not one huge message.
    items.sort((a, b) => b.visible - a.visible);
    for (let i = 0; i < items.length; i += 100) {
      port.postMessage({ t: "ask", items: items.slice(i, i + 100) });
    }
    if (drops.length > 0) {
      port.postMessage({ t: "drop", ids: drops });
      drops = [];
    }
  }

  function later() {
    if (!flushing) {
      flushing = true;
      queueMicrotask(() => {
        flushing = false;
        flush();
      });
    }
  }

  /** Asks about one picture; answer(v, src) is called once. Returns the question's id. */
  function ask(url, visible, answer) {
    const id = nextId++;
    questions.set(id, { url, visible, answer });
    asks.push(id);
    later();
    return id;
  }

  function drop(id) {
    if (questions.delete(id)) {
      drops.push(id);
      later();
    }
  }

  fp.check = (url, answer) => {
    const hit = answers.get(url);
    return hit ? answer(hit.v, hit.src) : ask(url, true, answer);
  };
  /** One video frame: { data } or, when this page may not read it, { url, time, playing } of the video file. */
  fp.frame = (frame, deep, answer) => {
    if (!port) {
      connect();
      return 0;
    }
    const id = nextId++;
    frames.set(id, answer);
    port.postMessage({ t: "frame", id, deep, ...frame });
    return id;
  };
  fp.endFrame = (id) => frames.delete(id);

  // ---------------------------------------------------------------- the state of one element

  // el -> { url, kind: "img" | "bg", id, v, tries, near }
  const records = new WeakMap();
  let eager = 0;

  function mark(el, kind, v, src) {
    const attribute = kind === "bg" ? BG : STATE;
    const property = kind === "bg" ? "background-image" : "content";
    const record = records.get(el);
    if (record?.painted) {
      record.painted = false;
      el.style.removeProperty(property);
    }
    if (v === "paint") {
      if (el instanceof HTMLElement && src) {
        if (record) {
          record.painted = true;
        }
        el.style.setProperty(property, `url("${src}")`, "important");
      } else {
        v = "blocked";
      }
    }
    if (el.getAttribute(attribute) !== v) {
      el.setAttribute(attribute, v);
    }
  }

  const near = new IntersectionObserver((entries) => {
    for (const { target, isIntersecting, boundingClientRect: r } of entries) {
      const record = records.get(target);
      if (!record) {
        near.unobserve(target);
      } else if (isIntersecting) {
        record.near = true;
        want(target, record, r.bottom > 0 && r.top < innerHeight);
      } else {
        record.near = false;
        if (record.id) {
          drop(record.id); // scrolled past before it was checked
          record.id = 0;
        }
      }
    }
  }, { rootMargin: "700px 200px 1400px", scrollMargin: "0px 600px" }); // also a little ahead in carousels

  const onScreen = new IntersectionObserver((entries) => {
    for (const { target, isIntersecting } of entries) {
      const record = records.get(target);
      if (isIntersecting && record?.id && questions.has(record.id)) {
        questions.get(record.id).visible = true;
        asks.push(record.id);
        later();
      }
    }
  });

  function stopWatching(el) {
    near.unobserve(el);
    onScreen.unobserve(el);
  }

  function finish(el, record, v, src) {
    record.v = v;
    record.id = 0;
    mark(el, record.kind, v, src);
    stopWatching(el);
  }

  // Pages carry dozens of invisible 1 x 1 "pictures" that only report the visit to advertisers.
  const PICTURE_NAME = /\.(jpe?g|png|webp|avif|gif|bmp|jfif)$/i;
  function mayBePixel(el, record) {
    if (record.kind !== "img" || record.sure || !/^http/i.test(record.url)) {
      return false;
    }
    const image = el instanceof HTMLImageElement;
    if (image && el.complete && el.naturalWidth) {
      return false; // it is here: its real size is known (pictureLoaded)
    }
    const width = image ? el.getAttribute("width") : "";
    const height = image ? el.getAttribute("height") : "";
    if ((width && parseInt(width, 10) <= 2) || (height && parseInt(height, 10) <= 2)) {
      return true;
    }
    return !PICTURE_NAME.test(record.url.split(/[?#]/, 1)[0]) && el.getBoundingClientRect().height < 8;
  }

  function want(el, record, visible) {
    if (record.v || record.id || !filtering() || mayBePixel(el, record)) {
      return;
    }
    if (record.pixels) {
      readPixels(el, record);
      return;
    }
    record.id = ask(record.url, visible, (v, src) => {
      record.id = 0;
      if (records.get(el) !== record) {
        return; // the element shows another picture by now
      }
      if (v === "fail") {
        readPixels(el, record); // the desk cannot read the address (blob:, one-time links): the picture itself can
      } else {
        finish(el, record, v, src);
      }
    });
  }

  /** The picture as this page shows it, small. Only pictures the page may read (its own, blob:, CORS). */
  function readPixels(el, record) {
    record.pixels = true;
    if (!(el instanceof HTMLImageElement) || !el.complete) {
      if (!(el instanceof HTMLImageElement)) {
        failed(el, record);
      }
      return; // the load event comes back here
    }
    if (!el.naturalWidth) {
      return; // broken picture: nothing to show
    }
    let data;
    try {
      const scale = Math.min(1, 448 / Math.max(el.naturalWidth, el.naturalHeight));
      const canvas = document.createElement("canvas");
      canvas.width = Math.max(1, Math.round(el.naturalWidth * scale));
      canvas.height = Math.max(1, Math.round(el.naturalHeight * scale));
      const ctx = canvas.getContext("2d");
      ctx.fillStyle = "#fff";
      ctx.fillRect(0, 0, canvas.width, canvas.height);
      ctx.imageSmoothingQuality = "high";
      ctx.drawImage(el, 0, 0, canvas.width, canvas.height);
      data = canvas.toDataURL("image/jpeg", 0.88);
    } catch {
      failed(el, record);
      return;
    }
    record.id = ask(data, true, (v, src) => {
      record.id = 0;
      if (records.get(el) !== record) {
        return;
      }
      if (v === "fail") {
        failed(el, record);
      } else {
        finish(el, record, v, src);
      }
    });
  }

  /** Could not be checked now: a grey box, and tried again by itself. */
  function failed(el, record) {
    mark(el, record.kind, "unverified");
    const wait = RETRY_MS[record.tries];
    record.tries++;
    if (wait) {
      setTimeout(() => {
        if (records.get(el) === record && !record.v && el.isConnected) {
          record.pixels = false;
          want(el, record, true);
        }
      }, wait);
    }
  }

  function begin(el, kind, url) {
    const old = records.get(el);
    if (old?.url === url && old.kind === kind) {
      return;
    }
    if (old?.id) {
      drop(old.id);
    }
    const record = { url, kind, id: 0, v: "", tries: 0, near: false, pixels: url.startsWith("blob:"), sure: false, painted: old?.painted ?? false };
    records.set(el, record);
    const hit = answers.get(url);
    if (hit) {
      finish(el, record, hit.v, hit.src);
      return;
    }
    if (drawing(url)) {
      finish(el, record, "clean");
      return;
    }
    mark(el, kind, "pending");
    if (!filtering()) {
      return;
    }
    if (kind === "img" && eager < EAGER && !record.pixels && PICTURE_NAME.test(url.split(/[?#]/, 1)[0])) {
      eager++;
      want(el, record, false);
    }
    near.unobserve(el); // observing again reports the present position (the element may have been here before)
    near.observe(el);
    onScreen.unobserve(el);
    onScreen.observe(el);
  }

  /** A drawing inside the page itself (data:image/svg+xml) without a photo in it. */
  function drawing(url) {
    if (!/^data:image\/svg/i.test(url)) {
      return false;
    }
    try {
      const comma = url.indexOf(",");
      const text = /;base64$/i.test(url.slice(0, comma)) ? atob(url.slice(comma + 1)) : decodeURIComponent(url.slice(comma + 1));
      return !/<(image|feImage|foreignObject)\b/i.test(text);
    } catch {
      return false;
    }
  }

  // ---------------------------------------------------------------- pictures

  function absolute(url) {
    try {
      return new URL(url, document.baseURI).href;
    } catch {
      return "";
    }
  }

  /** The address the element is showing or about to show ("" when the browser has not chosen yet). */
  function addressOf(el) {
    if (el instanceof SVGImageElement) {
      return absolute(el.href.baseVal);
    }
    if (el instanceof HTMLImageElement && (el.srcset || el.parentElement instanceof HTMLPictureElement)) {
      return el.currentSrc;
    }
    return el.src;
  }

  function handlePicture(el, changed = false) {
    const url = addressOf(el);
    const waitForChoice = el instanceof HTMLImageElement && (el.srcset || el.parentElement instanceof HTMLPictureElement);
    if (changed && waitForChoice) {
      // The browser picks the new address in a moment; until then nothing of it may be seen.
      const old = records.get(el);
      if (old?.id) {
        drop(old.id);
      }
      records.delete(el);
      mark(el, "img", "pending");
      setTimeout(() => handlePicture(el), 0);
      return;
    }
    if (url) {
      begin(el, "img", url);
    } else if (el.hasAttribute(STATE)) {
      records.delete(el);
      mark(el, "img", "pending");
    }
  }

  /** The picture arrived. Small ones are icons; a picture that only the page can read is read now. */
  function pictureLoaded(event) {
    const el = event.target;
    if (el instanceof HTMLLinkElement) {
      sweepAll(); // a style sheet arrived: backgrounds may have changed
      return;
    }
    if (!(el instanceof HTMLImageElement || el instanceof HTMLInputElement || el instanceof SVGImageElement)) {
      return;
    }
    const url = el instanceof HTMLImageElement ? el.currentSrc || el.src : addressOf(el);
    if (url) {
      begin(el, "img", url);
    }
    const record = records.get(el);
    if (!record || record.v) {
      return;
    }
    if (el instanceof HTMLImageElement && el.naturalWidth && Math.min(el.naturalWidth, el.naturalHeight) < MIN_SIDE) {
      if (record.id) {
        drop(record.id);
      }
      finish(el, record, "clean");
    } else if (!record.id && filtering()) {
      record.sure = true;
      if (record.pixels && record.near) {
        readPixels(el, record);
      } else if (record.near) {
        want(el, record, true);
      }
    }
  }

  // ---------------------------------------------------------------- backgrounds

  const URLS = /url\(\s*(?:"((?:[^"\\]|\\.)*)"|'((?:[^'\\]|\\.)*)'|([^)"']*))\s*\)/g;

  /** The first photo-like address in a background-image value ("" when there is none). */
  function backgroundUrl(value) {
    for (const m of (value || "").matchAll(URLS)) {
      const raw = (m[1] ?? m[2] ?? m[3] ?? "").replace(/\\(.)/g, "$1");
      if (raw && !raw.startsWith("#")) {
        const url = absolute(raw);
        if (url && !drawing(url)) {
          return url;
        }
      }
    }
    return "";
  }

  function handleStyle(el) {
    const record = records.get(el);
    if (record?.painted) {
      return; // our own change
    }
    const url = backgroundUrl(el.style?.backgroundImage);
    if (url) {
      if (el instanceof HTMLImageElement) {
        return; // the picture itself decides
      }
      begin(el, "bg", url);
    } else if (!record?.sheet) { // a drawing, a mask, another property with url(), or no background any more
      if (record?.kind === "bg") {
        records.delete(el);
      }
      mark(el, "bg", "clean");
    }
  }

  // Backgrounds from style sheets: found by looking at the computed style of new elements just before they are
  // painted, a few milliseconds per frame.
  const SKIP = /^(SCRIPT|STYLE|LINK|META|HEAD|TITLE|BR|HR|IMG|VIDEO|AUDIO|SOURCE|IFRAME|CANVAS|OPTION|TEMPLATE|NOSCRIPT)$/;
  let sweep = new Set();
  let sweeping = false;

  function sweepLater(el) {
    if (el instanceof HTMLElement && !SKIP.test(el.tagName)) {
      sweep.add(el);
      if (!sweeping) {
        sweeping = true;
        requestAnimationFrame(sweepSome);
      }
    }
  }

  function sweepSome() {
    const until = performance.now() + 5;
    const found = [];
    if (filtering()) {
      for (const el of sweep) {
        sweep.delete(el);
        if (el.isConnected && !records.has(el) && !el.style.backgroundImage) {
          const image = getComputedStyle(el).backgroundImage;
          if (image.includes("url(")) {
            const url = backgroundUrl(image);
            if (url && el.offsetWidth >= 40 && el.offsetHeight >= 40) {
              found.push([el, url]);
            }
          }
        }
        if (performance.now() > until) {
          break;
        }
      }
    } else {
      sweep.clear();
    }
    for (const [el, url] of found) {
      begin(el, "bg", url);
      records.get(el).sheet = true;
    }
    sweeping = sweep.size > 0;
    if (sweeping) {
      requestAnimationFrame(sweepSome);
    }
  }

  function sweepAll() {
    for (const root of fp.roots) {
      root.querySelectorAll("*").forEach(sweepLater);
    }
  }

  // ---------------------------------------------------------------- the page

  const SHADOW_CSS = `
    img:not([data-fp-state]), img[data-fp-state="pending"], input[type="image"]:not([data-fp-state="clean"]),
    svg image:not([data-fp-state="clean"]) { opacity: 0 !important; }
    :is(img, input[type="image"]):is([data-fp-state="blocked"], [data-fp-state="unverified"]) {
      object-position: -99999px -99999px !important; background: #dfe3e8 !important; opacity: 1 !important; }
    [style*="url("]:not([data-fp-bg="clean"], [data-fp-bg="paint"]),
    :is([data-fp-bg="pending"], [data-fp-bg="blocked"], [data-fp-bg="unverified"]) { background-image: none !important; }`;
  const SHADOW_VIDEO_CSS = `video:not([data-fp-state="clean"]) {
    filter: blur(var(--fp-blur, 36px)) grayscale(0.6) !important; clip-path: inset(0) !important; }`;
  let shadowSheets = null;
  let undefinedElements = new Set(); // custom elements whose code has not arrived: they get their shadow later

  /** Pages built from web components keep pictures in shadow trees: the same rules and watching there. */
  function lookForShadow(el) {
    const custom = el.tagName.includes("-");
    if (!custom && !(el instanceof HTMLElement && el.childElementCount === 0 && /^(DIV|SPAN|SECTION|ARTICLE|MAIN|ASIDE)$/.test(el.tagName))) {
      return;
    }
    const root = chrome.dom?.openOrClosedShadowRoot?.(el);
    if (root) {
      undefinedElements.delete(el);
      watchRoot(root);
    } else if (custom && el.matches(":not(:defined)")) {
      if (undefinedElements.size === 0) {
        setTimeout(retryShadows, 300, 0);
      }
      undefinedElements.add(el);
    }
  }

  function retryShadows(n) {
    const list = [...undefinedElements];
    undefinedElements = new Set();
    list.filter((el) => el.isConnected).forEach((el) => {
      const root = chrome.dom.openOrClosedShadowRoot(el);
      if (root) {
        watchRoot(root);
      } else if (el.matches(":not(:defined)")) {
        undefinedElements.add(el);
      }
    });
    if (undefinedElements.size > 0 && n < 12) {
      setTimeout(retryShadows, 300 * (n + 2), n + 1);
    }
  }

  function applyShadowSheets(root) {
    shadowSheets ??= [SHADOW_CSS, SHADOW_VIDEO_CSS].map((css) => {
      const sheet = new CSSStyleSheet();
      sheet.replaceSync(css);
      return sheet;
    });
    const on = [filtering() || config.images === "hide", !config.paused && config.video !== "allow"];
    const others = root.adoptedStyleSheets.filter((s) => !shadowSheets.includes(s));
    root.adoptedStyleSheets = [...others, ...shadowSheets.filter((_, i) => on[i])];
  }

  function handle(el) {
    if (el.matches(PICTURES)) {
      handlePicture(el);
    }
    if (el.hasAttribute("style") && el.getAttribute("style").includes("url(")) {
      handleStyle(el);
    }
    fp.onElements.forEach((f) => f(el));
  }

  const INTERESTING = `${PICTURES}, video, [style*='url(']`;

  function scan(node) {
    if (node.nodeType !== Node.ELEMENT_NODE) {
      return;
    }
    if (node.matches(INTERESTING)) {
      handle(node);
    }
    lookForShadow(node);
    sweepLater(node);
    if (node.firstElementChild) {
      node.querySelectorAll("*").forEach((el) => {
        if (el.matches(INTERESTING)) {
          handle(el);
        }
        lookForShadow(el);
        sweepLater(el);
      });
    }
  }

  function changed(mutations) {
    for (const m of mutations) {
      const el = m.target;
      if (m.type === "childList") {
        m.addedNodes.forEach(scan);
      } else if (m.attributeName === "style") {
        if (el.getAttribute("style")?.includes("url(") || records.get(el)?.kind === "bg") {
          handleStyle(el);
        }
      } else if (m.attributeName === "class") {
        sweepLater(el);
      } else if (el instanceof HTMLSourceElement) {
        const img = el.parentElement?.querySelector?.(":scope > img");
        if (img) {
          handlePicture(img, true);
        }
      } else if (el.matches(PICTURES)) {
        handlePicture(el, true);
      } else if (m.attributeName === "poster") {
        fp.onElements.forEach((f) => f(el));
      }
    }
  }

  const observer = new MutationObserver(changed);

  function watchRoot(root) {
    if (fp.roots.has(root)) {
      return;
    }
    fp.roots.add(root);
    observer.observe(root, {
      childList: true, subtree: true, attributes: true,
      attributeFilter: ["src", "srcset", "style", "class", "href", "xlink:href", "poster"],
    });
    root.addEventListener("load", pictureLoaded, true);
    if (root !== document) {
      applyShadowSheets(root);
    }
    (root === document ? [document.documentElement].filter(Boolean) : [...root.children]).forEach(scan);
  }

  // ---------------------------------------------------------------- settings

  function applyConfig(next) {
    const before = { ...config };
    Object.assign(config, next ?? {});
    const html = document.documentElement;
    const set = (name, value) => (value ? html?.setAttribute(name, value) : html?.removeAttribute(name));
    set("data-fp-images", config.paused ? "off" : config.images === "hide" ? "hide" : config.level === 0 ? "off" : "");
    set("data-fp-video", config.paused || config.video === "allow" ? "off" : config.video === "block" ? "block" : "");
    set("data-fp-shorts", !config.paused && config.shorts === "block" ? "block" : "");
    for (const root of fp.roots) {
      if (root !== document) {
        applyShadowSheets(root);
      }
    }
    if (filtering() && (before.level !== config.level || before.paused !== config.paused || before.images !== config.images)) {
      answers.clear();
      [...questions.keys()].forEach(drop); // asked by the old settings: their answers no longer count
      eager = 0;
      for (const root of fp.roots) {
        root.querySelectorAll(`${PICTURES}, [${BG}], [style*='url(']`).forEach((el) => {
          records.delete(el);
          handle(el);
        });
      }
      sweepAll();
    }
    listeners.forEach((f) => f(config, before));
  }

  function retire() {
    observer.disconnect();
    near.disconnect();
    onScreen.disconnect();
    port?.disconnect();
    questions.clear();
    fp.onRetire.forEach((f) => f());
    chrome.runtime?.id || (globalThis.__filterPhone = null);
  }
  document.addEventListener("filterphone:retire", retire, { once: true });

  watchRoot(document);
  document.addEventListener("DOMContentLoaded", sweepAll, { once: true });
  chrome.storage.local.get("config").then((s) => applyConfig(s.config), () => applyConfig());
  chrome.storage.onChanged.addListener((changes, area) => {
    if (area === "local" && changes.config) {
      applyConfig(changes.config.newValue);
    }
  });
})();
