// A stand-in for Dimfall that follows the calls of the plugin, for tests against a real Jellyfin.
// Port 8080 is Dimfall; port 9090 (localhost only) is how a test steers it and reads what arrived.
import { randomBytes } from "node:crypto";
import { createServer } from "node:http";

export const CODE = "TESTCODE2345";
const state = {
  mode: "up", // up | down | revoked
  users: [],
  keepApiKey: true,
  key: null,
  keys: [],
  apiKeys: [],
  pairs: 0,
  unpairs: 0,
  events: [],
  statuses: [],
  bodies: [],
  errors: [],
};

const TIME = /^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(\.\d+)?Z$/;
const ID = /^[0-9a-f]{32}$/;
const UUID7 = /^[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/;

const check = (ok, what, value) => {
  if (!ok) state.errors.push(`${what}: ${JSON.stringify(value)}`);
};

function checkEvent(e) {
  check(UUID7.test(e.id), "event id", e);
  check(["session", "marked", "unmarked"].includes(e.type), "type", e);
  check(ID.test(e.userId) && ID.test(e.itemId), "ids", e);
  check(TIME.test(e.at), "at", e);
  check(["movie", "episode"].includes(e.item?.kind) && typeof e.item.name === "string", "item", e);
  check(typeof e.item?.providerIds === "object", "providerIds", e);
  if (e.type !== "session") return;
  check(typeof e.sessionId === "string" && TIME.test(e.startedAt) && e.at === e.endedAt, "times", e);
  for (const field of ["playedSeconds", "playedPercentage"])
    check(Number.isInteger(e[field]), field, e);
  for (const field of ["positionSeconds", "runtimeSeconds"])
    check(e[field] === null || Number.isInteger(e[field]), field, e);
}

const send = (res, status, body, headers = {}) => {
  res.writeHead(status, {
    "content-type": status < 400 ? "application/json" : "application/problem+json",
    ...headers,
  });
  res.end(body === undefined ? undefined : JSON.stringify(body));
};

const read = async (req) => {
  let text = "";
  for await (const chunk of req) text += chunk;
  return text;
};

async function pair(res, body) {
  if (body.code !== CODE) return send(res, 403, { code: "pairing_code_invalid" });
  let info;
  try {
    const answer = await fetch(`${body.server.url}/System/Info`, {
      headers: { authorization: `MediaBrowser Token="${body.apiKey}"` },
    });
    if (!answer.ok) return send(res, 422, { code: "server_key_refused" });
    info = await answer.json();
  } catch {
    return send(res, 422, { code: "server_unreachable" });
  }
  if (info.Id.replaceAll("-", "").toLowerCase() !== body.server.id.replaceAll("-", "").toLowerCase())
    return send(res, 422, { code: "server_mismatch" });
  state.pairs++;
  state.key = `dfp_${randomBytes(32).toString("base64url")}`;
  state.keys.push(state.key);
  state.apiKeys.push(body.apiKey);
  send(res, 200, { key: state.key, name: "Dimfall", keepApiKey: state.keepApiKey });
}

createServer(async (req, res) => {
  if (state.mode === "down") return req.socket.destroy();
  const call = req.url.replace("/api/v1/plugins/jellyfin/", "");
  const text = await read(req);
  state.bodies.push(text);
  const body = text ? JSON.parse(text) : null;
  if (req.method === "POST" && call === "pair") return pair(res, body);
  if (state.mode === "revoked" || req.headers.authorization !== `Bearer ${state.key}`)
    return send(res, 401, { code: "plugin_key_invalid" });
  if (req.method === "DELETE" && call === "pair") {
    state.unpairs++;
    state.key = null;
    res.writeHead(204);
    return res.end();
  }
  if (call === "status") {
    check(TIME.test(body.sentAt) && Number.isInteger(body.waiting), "status", body);
    state.statuses.push(body);
    return send(res, 200, {
      users: state.users,
      minPluginVersion: "0.1.0",
      serverTime: new Date().toISOString(),
    });
  }
  if (call === "events") {
    check(body.events.length >= 1 && body.events.length <= 100, "batch", body.events.length);
    body.events.forEach(checkEvent);
    const results = body.events.map((e) => {
      if (!state.users.includes(e.userId))
        return { id: e.id, status: "refused", code: "not_linked" };
      if (!state.events.some((known) => known.id === e.id)) state.events.push(e);
      return { id: e.id, status: "accepted" };
    });
    return send(res, 200, { results });
  }
  send(res, 404, { code: "not_found" });
}).listen(8080);

createServer(async (req, res) => {
  const text = await read(req);
  if (text) Object.assign(state, JSON.parse(text));
  send(res, 200, state);
}).listen(9090, "127.0.0.1");
