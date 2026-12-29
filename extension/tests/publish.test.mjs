// Sending a version to the Chrome Web Store, against a stand-in for Google's API.

import { test } from "node:test";
import assert from "node:assert/strict";
import { createVerify, generateKeyPairSync } from "node:crypto";
import { createServer } from "node:http";
import { isNewer, publish } from "../publish.mjs";

const { publicKey, privateKey } = generateKeyPairSync("rsa", { modulusLength: 2048 });
const revision = (crxVersion, state) => ({ state, distributionChannels: [{ deployPercentage: 100, crxVersion }] });

async function send(version, status, { upload = ["SUCCEEDED"] } = {}) {
  const done = [];
  const server = createServer(async (req, res) => {
    const chunks = [];
    for await (const c of req) {
      chunks.push(c);
    }
    const body = Buffer.concat(chunks).toString();
    const reply = (o, code = 200) => res.writeHead(code, { "content-type": "application/json" }).end(JSON.stringify(o));
    if (req.url === "/token") {
      const [head, claim, signature] = new URLSearchParams(body).get("assertion").split(".");
      assert.ok(createVerify("RSA-SHA256").update(`${head}.${claim}`).verify(publicKey, signature, "base64url"));
      return reply({ access_token: "t" });
    }
    assert.equal(req.headers.authorization, "Bearer t");
    const action = /^\/(?:upload\/)?v2\/publishers\/p1\/items\/[a-p]{32}:(\w+)$/.exec(req.url)[1];
    if (action === "fetchStatus") {
      return reply({ ...status, lastAsyncUploadState: upload.length > 1 ? upload.splice(0, 1)[0] && upload[0] : upload[0] });
    }
    done.push(action === "upload" ? `upload ${body}` : action);
    return reply(action === "upload" ? { uploadState: upload[0] } : action === "publish" ? { state: "PENDING_REVIEW" } : {});
  });
  await new Promise((r) => server.listen(0, "127.0.0.1", r));
  const api = `http://127.0.0.1:${server.address().port}`;
  const key = { client_email: "a@b", token_uri: `${api}/token`, private_key: privateKey.export({ type: "pkcs8", format: "pem" }) };
  try {
    return { result: await publish({ key, publisher: "p1", version, zip: Buffer.from("zip"), api, log: () => {}, pause: 1 }), done };
  } finally {
    server.close();
  }
}

test("versions are compared as numbers", () => {
  assert.ok(isNewer("1.0.10", "1.0.9") && isNewer("1.0.1", "0.3.0") && !isNewer("1.0.1", "1.0.1") && !isNewer("1.0", "1.0.0"));
});

test("a new version is uploaded and sent for review, also when the store takes its time", async () => {
  const live = { publishedItemRevisionStatus: revision("0.3.0", "PUBLISHED") };
  assert.deepEqual(await send("1.0.1", live), { result: "PENDING_REVIEW", done: ["upload zip", "publish"] });
  assert.deepEqual((await send("1.0.1", live, { upload: ["IN_PROGRESS", "IN_PROGRESS", "SUCCEEDED"] })).done, ["upload zip", "publish"]);
  await assert.rejects(send("1.0.1", live, { upload: ["FAILED"] }), /upload: FAILED/);
});

test("a version the store already has, or already reviews, is not sent again; a newer one takes its place", async () => {
  const live = revision("1.0.1", "PUBLISHED");
  assert.deepEqual(await send("1.0.1", { publishedItemRevisionStatus: live }), { result: "nothing new", done: [] });
  const both = { publishedItemRevisionStatus: live, submittedItemRevisionStatus: revision("1.0.2", "PENDING_REVIEW") };
  assert.deepEqual(await send("1.0.2", both), { result: "already sent (PENDING_REVIEW)", done: [] });
  both.submittedItemRevisionStatus.state = "REJECTED";
  assert.deepEqual(await send("1.0.2", both), { result: "already sent (REJECTED)", done: [] });
  assert.deepEqual((await send("1.0.3", both)).done, ["upload zip", "publish"]);
  both.submittedItemRevisionStatus.state = "PENDING_REVIEW";
  assert.deepEqual((await send("1.0.3", both)).done, ["cancelSubmission", "upload zip", "publish"]);
});
