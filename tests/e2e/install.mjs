// The phases of install.sh. "repository" serves the zips and the manifest.json made from them; the
// others act as an admin in Jellyfin's dashboard.
import assert from "node:assert/strict";
import { execFileSync } from "node:child_process";
import { mkdirSync, readdirSync, readFileSync, copyFileSync, writeFileSync } from "node:fs";
import { createServer } from "node:http";

const { JELLYFIN, DIMFALL, REPOSITORY } = process.env;
const PLUGIN = "a9bc4e82a0b24ccc8f3837c7a6d3c31e";
const TAG = "v0.0.0-test";
const sleep = (seconds) => new Promise((done) => setTimeout(done, seconds * 1000));

async function call(method, path, { token, body } = {}) {
  const auth = 'MediaBrowser Client="e2e", Device="admin", DeviceId="admin", Version="1"';
  const res = await fetch(JELLYFIN + path, {
    method,
    headers: {
      authorization: token ? `${auth}, Token="${token}"` : auth,
      "content-type": "application/json",
    },
    body: body ? JSON.stringify(body) : undefined,
  });
  const text = await res.text();
  assert.ok(res.ok, `${method} ${path}: ${res.status} ${text.slice(0, 300)}`);
  return text && res.headers.get("content-type")?.includes("json") ? JSON.parse(text) : text;
}

async function until(what, probe, seconds = 120) {
  const end = Date.now() + seconds * 1000;
  let last;
  while (Date.now() < end) {
    try {
      const found = await probe();
      if (found) return found;
    } catch (error) {
      last = error;
    }
    await sleep(1);
  }
  throw new Error(`Timed out: ${what}`, { cause: last });
}

const login = () =>
  until("signing in", async () => {
    const body = { Username: "admin", Pw: "pw" };
    return (await call("POST", "/Users/AuthenticateByName", { body })).AccessToken;
  });
const plugin = async (token) =>
  (await call("GET", "/Plugins", { token })).filter((p) => p.Id.replaceAll("-", "") === PLUGIN);
const status = (token) => call("GET", "/Dimfall/Status", { token });

const phases = {
  async repository() {
    const zips = readdirSync("/artifacts").filter((name) => name.endsWith(".zip"));
    mkdirSync(`/zips/${TAG}`, { recursive: true });
    for (const name of zips) {
      const series = name.match(/_jellyfin-(.*)\.zip$/)[1];
      copyFileSync(`/artifacts/${name}`, `/zips/${TAG}/${name}`);
      copyFileSync(`/artifacts/jellyfin-${series}/meta.json`, `/zips/${TAG}/${name}.json`);
    }
    const release = {
      tag_name: TAG,
      body: "A test",
      published_at: "2026-01-01T00:00:00Z",
      assets: zips.map((name) => ({ name, browser_download_url: `${REPOSITORY}/${TAG}/${name}` })),
    };
    writeFileSync("/zips/releases.json", JSON.stringify([release]));
    const args = ["/e2e/manifest.mjs", "/zips/releases.json", "/zips"];
    writeFileSync("/zips/manifest.json", execFileSync("node", args));
    createServer((req, res) => {
      res.setHeader("content-type", req.url.endsWith(".json") ? "application/json" : "application/zip");
      res.end(readFileSync(`/zips${req.url}`));
    }).listen(8081);
  },

  async install() {
    await until("Jellyfin", () => call("GET", "/System/Info/Public"));
    const startup = (method, path, body) =>
      until(path, async () => {
        await call(method, path, { body });
        return true;
      });
    await startup("POST", "/Startup/Configuration", {
      UICulture: "en-US",
      MetadataCountryCode: "US",
      PreferredMetadataLanguage: "en",
    });
    await until("first user", () => call("GET", "/Startup/User"));
    await startup("POST", "/Startup/User", { Name: "admin", Password: "pw" });
    await startup("POST", "/Startup/Complete");
    const token = await login();
    await call("POST", "/Repositories", {
      token,
      body: [{ Name: "Dimfall", Url: `${REPOSITORY}/manifest.json`, Enabled: true }],
    });
    const found = (await call("GET", "/Packages", { token })).find((p) => p.name === "Dimfall");
    assert.ok(found, "Dimfall is in the list of plugins");
    console.log("offered:", found.versions.map((v) => `${v.version} for ${v.targetAbi}`).join(", "));
    await call("POST", "/Packages/Installed/Dimfall", { token });
    await until("the installation", async () => (await plugin(token)).length, 60);
  },

  async connect() {
    const token = await login();
    const [mine] = await plugin(token);
    assert.equal(mine.Status, "Active");
    console.log("installed:", mine.Version);
    // From the package itself: this network cannot reach GitHub.
    assert.equal(mine.HasImage, true, "a picture in the dashboard");
    await call("GET", `/Plugins/${mine.Id}/${mine.Version}/Image`, { token });
    const done = await call("POST", "/Dimfall/Connect", {
      token,
      body: { url: DIMFALL, code: "TESTCODE2345", serverUrl: JELLYFIN },
    });
    assert.equal(done.ok, true, done.message);
    assert.equal((await status(token)).paired, true);
  },

  async update() {
    const token = await login();
    const before = await plugin(token);
    console.log("after updating Jellyfin:", before.map((p) => `${p.Version} ${p.Status}`).join(", "));
    const tasks = await call("GET", "/ScheduledTasks", { token });
    const task = tasks.find((t) => t.Key === "PluginUpdates");
    // Jellyfin runs it by itself at the start and once a day; asking again does no harm.
    await call("POST", `/ScheduledTasks/Running/${task.Id}`, { token });
    await until(
      "the update",
      async () => (await plugin(token)).some((p) => p.Version !== before[0].Version || before.length > 1),
      90,
    );
  },

  async connected() {
    const token = await login();
    const all = await plugin(token);
    console.log("in the end:", all.map((p) => `${p.Version} ${p.Status}`).join(", "));
    assert.ok(all.some((p) => p.Status === "Active" && p.Version.endsWith(".1")), "the build for 12");
    const now = await until("the plugin", () => status(token), 60);
    assert.equal(now.paired, true, "still connected to Dimfall");
    console.log("still connected:", now.line);
    // The number the dashboard shows is the one it removes by.
    const mine = all.find((p) => p.Status === "Active");
    await call("DELETE", `/Plugins/${mine.Id}/${mine.Version}`, { token });
    const left = (await plugin(token)).filter((p) => p.Status === "Active");
    assert.equal(left.length, 0, "removed");
    console.log("removed:", mine.Version);
  },
};

await phases[process.argv[2]]();
