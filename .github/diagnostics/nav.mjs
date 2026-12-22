// Opens example.com in a new tab of the running Chrome and prints Chrome's own network error, or "open".
const base = `http://127.0.0.1:${process.argv[2]}`;
const tab = await fetch(`${base}/json/new?about:blank`, { method: "PUT" }).then(r => r.json());
const ws = new WebSocket(tab.webSocketDebuggerUrl);
await new Promise(r => { ws.onopen = r; });
const reply = new Promise(r => { ws.onmessage = e => r(JSON.parse(e.data)); });
ws.send(JSON.stringify({ id: 1, method: "Page.navigate", params: { url: "https://example.com/" } }));
console.log((await reply).result?.errorText || "open");
await fetch(`${base}/json/close/${tab.id}`);
process.exit(0);
