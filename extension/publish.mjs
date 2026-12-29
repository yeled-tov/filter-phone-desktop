// Sends filterphone-chrome.zip to the Chrome Web Store for review (Chrome Web Store API v2). Runs on the main branch,
// and only does something when manifest.json has a version the store does not have yet. Google still reviews every
// version; once approved it reaches the PCs by itself.
//
// CHROME_STORE_KEY        the JSON key of the service account that was added to the store's developer account
// CHROME_STORE_PUBLISHER  the publisher ID (Developer Dashboard > Publisher > Settings)

import { createSign } from "node:crypto";
import { readFile } from "node:fs/promises";
import { fileURLToPath } from "node:url";

const ITEM = "bdelejpiohldkkkffacgmkiocgfocnen";
const SCOPE = "https://www.googleapis.com/auth/chromewebstore";

/** 1.0.10 is newer than 1.0.9. */
export function isNewer(a, b) {
  const [x, y] = [a, b].map((v) => v.split(".").map(Number));
  for (let i = 0; i < 4; i++) {
    if ((x[i] ?? 0) !== (y[i] ?? 0)) {
      return (x[i] ?? 0) > (y[i] ?? 0);
    }
  }
  return false;
}

async function accessToken(key, call) {
  const part = (o) => Buffer.from(JSON.stringify(o)).toString("base64url");
  const now = Math.floor(Date.now() / 1000);
  const claim = `${part({ alg: "RS256", typ: "JWT" })}.${part({ iss: key.client_email, scope: SCOPE, aud: key.token_uri, iat: now, exp: now + 600 })}`;
  const signature = createSign("RSA-SHA256").update(claim).sign(key.private_key, "base64url");
  const body = new URLSearchParams({ grant_type: "urn:ietf:params:oauth:grant-type:jwt-bearer", assertion: `${claim}.${signature}` });
  return (await call("sign in", key.token_uri, { method: "POST", body })).access_token;
}

export async function publish({ key, publisher, version, zip, api = "https://chromewebstore.googleapis.com", log = console.log, pause = 5000 }) {
  const call = async (what, url, options) => {
    const res = await fetch(url, options);
    const text = await res.text();
    if (!res.ok) {
      throw new Error(`${what}: HTTP ${res.status} ${text.slice(0, 1000)}`);
    }
    return text ? JSON.parse(text) : {};
  };
  const headers = { authorization: `Bearer ${await accessToken(key, call)}` };
  const item = `publishers/${publisher}/items/${ITEM}`;
  const status = () => call("status", `${api}/v2/${item}:fetchStatus`, { headers });
  const post = (action) => call(action, `${api}/v2/${item}:${action}`, { method: "POST", headers });

  const { publishedItemRevisionStatus: live, submittedItemRevisionStatus: sent } = await status();
  const versionOf = (revision) => revision?.distributionChannels?.[0]?.crxVersion ?? "0";
  log(`in the store: ${versionOf(live)}${sent ? `; sent before: ${versionOf(sent)} (${sent.state})` : ""}; here: ${version}`);
  if (!isNewer(version, versionOf(live))) {
    return "nothing new";
  }
  if (sent && !isNewer(version, versionOf(sent))) {
    return `already sent (${sent.state})`; // a rejected version too: it is sent again only as a new version
  }
  if (sent?.state === "PENDING_REVIEW") {
    await post("cancelSubmission"); // an older version still waits for its review: this one takes its place
  }
  let { uploadState } = await call("upload", `${api}/upload/v2/${item}:upload`, { method: "POST", headers, body: zip });
  for (let i = 0; i < 60 && uploadState === "IN_PROGRESS"; i++) {
    await new Promise((r) => setTimeout(r, pause));
    uploadState = (await status()).lastAsyncUploadState;
  }
  if (uploadState !== "SUCCEEDED") {
    throw new Error(`upload: ${uploadState}`);
  }
  const { state, warningInfo } = await post("publish");
  (warningInfo?.warnings ?? []).forEach((w) => log(`warning: ${w.reason} ${w.description}`));
  return state;
}

if (process.argv[1] === fileURLToPath(import.meta.url)) {
  const { CHROME_STORE_KEY: key, CHROME_STORE_PUBLISHER: publisher } = process.env;
  if (!key || !publisher) {
    console.log("::notice::The Chrome Web Store key is not set up (docs/CHROME_STORE.md): the package was not sent.");
  } else {
    const at = (name) => new URL(name, import.meta.url);
    const { version } = JSON.parse(await readFile(at("manifest.json"), "utf8"));
    const result = await publish({ key: JSON.parse(key), publisher: publisher.trim(), version, zip: await readFile(at("filterphone-chrome.zip")) });
    console.log(`::notice::Chrome Web Store, version ${version}: ${result}`);
  }
}
