// Which sites open: the browsing level of this computer (essential / clean / shopping — the same levels and the
// same decisions as on the phones), YouTube Shorts and Google's picture search. Runs in the main page only; the
// site is held back (content.css, data-fp-gate) until it is known to be open.

(() => {
  const fp = globalThis.__filterPhone;
  if (!fp || fp.gate || window !== window.top || !/^https?:$/.test(location.protocol)) {
    return;
  }
  fp.gate = true;
  const { config } = fp;
  const html = () => document.documentElement;
  const host = location.hostname;
  let checked = "";

  const block = (why, more = {}) => chrome.runtime.sendMessage({ type: "fp:block", why, url: location.href, ...more }).catch(() => {});

  function gate(state) {
    state ? html()?.setAttribute("data-fp-gate", state) : html()?.removeAttribute("data-fp-gate");
  }

  async function site() {
    const level = config.paused ? "" : config.web;
    if (checked === level) {
      return;
    }
    checked = level;
    if (!level) {
      gate("");
      return;
    }
    gate("wait");
    const started = Date.now();
    const shown = setTimeout(() => checked === level && html()?.hasAttribute("data-fp-gate") && gate("checking"), 600);
    for (let tries = 0; checked === level; tries++) {
      const answer = await chrome.runtime.sendMessage({ type: "fp:site", host }).catch(() => null);
      if (checked !== level) {
        break;
      }
      if (answer?.state === "open") {
        gate("");
        break;
      }
      if (answer?.state === "blocked") {
        window.stop();
        await block("site", { reason: answer.reason ?? "", ask: Boolean(answer.can_request) });
        break;
      }
      if (answer?.state !== "checking" && Date.now() - started > 12_000) {
        await block("offline"); // the server does not answer: not decided, so not open; the page offers to try again
        break;
      }
      await new Promise((r) => setTimeout(r, Math.min(3000, 700 + 300 * tries)));
    }
    clearTimeout(shown);
  }

  /** Parts of open sites that were turned off: also when the site moves there without loading a page. */
  function parts() {
    if (config.paused) {
      return;
    }
    const url = new URL(location.href);
    if (config.shorts === "block" && /(^|\.)youtube\.com$/.test(host) && /^\/shorts(\/|$)/.test(url.pathname)) {
      block("shorts");
      return;
    }
    if (/(^|\.)google\.[a-z.]{2,6}$/.test(host)) {
      const pictures = /^images\./.test(host) || url.pathname === "/imghp" || url.searchParams.get("tbm") === "isch" || url.searchParams.get("udm") === "2";
      if (pictures && (config.googleImages === "block" || config.images === "hide")) {
        block("images");
      }
    }
  }

  let ready = false;
  const apply = () => {
    ready = true;
    site();
    parts();
  };
  fp.onConfig(apply);
  let last = location.href;
  setInterval(() => {
    if (ready && location.href !== last) {
      last = location.href;
      parts();
    }
  }, 400);
})();
