// Routes image checks from the pages to the offscreen document that runs the on-device filter, creating that
// document on first use (and again if Chrome closed it).

const OFFSCREEN = "offscreen.html";
let creating = null;

async function ensureOffscreen() {
  if (await chrome.offscreen.hasDocument()) {
    return;
  }
  creating ??= chrome.offscreen
    .createDocument({ url: OFFSCREEN, reasons: ["WORKERS"], justification: "Runs FilterPhone's image filter on this computer." })
    .finally(() => {
      creating = null;
    });
  await creating;
}

/** Waits until the offscreen document listens (it may still be loading right after it was created). */
async function ready() {
  for (let i = 0; i < 100; i++) {
    try {
      if ((await chrome.runtime.sendMessage({ type: "fp:ping" }))?.ready) {
        return;
      }
    } catch {
      // "Receiving end does not exist" while the document loads.
    }
    await new Promise((r) => setTimeout(r, 50));
  }
  throw new Error("offscreen document did not start");
}

chrome.runtime.onMessage.addListener((message, sender, reply) => {
  if (message?.type !== "fp:check" || !sender.tab || typeof message.url !== "string") {
    return false;
  }
  ensureOffscreen()
    .then(ready)
    .then(() => chrome.runtime.sendMessage({ type: "fp:analyze", url: message.url, visible: Boolean(message.visible) && sender.tab.active }))
    .then((r) => reply(r ?? { verdict: "error" }), () => reply({ verdict: "error" }));
  return true;
});
