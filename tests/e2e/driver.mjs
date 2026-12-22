// Plays on a real Jellyfin the way apps do, and checks what reaches the fake Dimfall.
// Runs next to fake.mjs; run.sh calls one phase at a time, with restarts of Jellyfin between them.
import assert from "node:assert/strict";
import { readFileSync, writeFileSync } from "node:fs";

const JELLYFIN = process.env.JELLYFIN;
const DIMFALL = process.env.DIMFALL;
const CODE = "TESTCODE2345";
const PLUGIN = "a9bc4e82a0b24ccc8f3837c7a6d3c31e";
const FILE = "/tmp/driver.json";
const sleep = (seconds) => new Promise((done) => setTimeout(done, seconds * 1000));
const log = (text) => console.log(`${new Date().toISOString().slice(11, 19)} ${text}`);
const load = () => JSON.parse(readFileSync(FILE, "utf8"));
const save = (data) => writeFileSync(FILE, JSON.stringify(data));

const fake = async (change) => {
  const res = await fetch("http://127.0.0.1:9090/", {
    method: "POST",
    body: change ? JSON.stringify(change) : undefined,
  });
  return res.json();
};

async function call(method, path, { token, device = "admin", body, expect = [200, 204] } = {}) {
  const auth = `MediaBrowser Client="e2e", Device="${device}", DeviceId="${device}", Version="1"`;
  const res = await fetch(JELLYFIN + path, {
    method,
    headers: {
      authorization: token ? `${auth}, Token="${token}"` : auth,
      "content-type": "application/json",
    },
    body: body ? JSON.stringify(body) : undefined,
  });
  const text = await res.text();
  assert.ok(expect.includes(res.status), `${method} ${path}: ${res.status} ${text.slice(0, 300)}`);
  return text && res.headers.get("content-type")?.includes("json") ? JSON.parse(text) : text;
}

async function until(what, probe, seconds = 60) {
  const end = Date.now() + seconds * 1000;
  for (;;) {
    try {
      const found = await probe();
      if (found) return found;
    } catch (error) {
      if (Date.now() > end) throw error;
    }
    if (Date.now() > end) throw new Error(`Timed out: ${what}`);
    await sleep(1);
  }
}

const ready = () => until("Jellyfin", () => call("GET", "/System/Info/Public"), 180);
const login = async (name, device) => {
  const res = await call("POST", "/Users/AuthenticateByName", {
    device,
    body: { Username: name, Pw: "pw" },
  });
  return { token: res.AccessToken, id: res.User.Id, session: res.SessionInfo.Id, device };
};

// One app of one person, reporting positions in seconds.
// With a source, the reports say which version of a film is playing.
const app = (who, source) => {
  const report = (path, item, at, paused = false) =>
    call("POST", `/Sessions/${path}`, {
      token: who.token,
      device: who.device,
      body: {
        ItemId: item,
        MediaSourceId: source,
        PositionTicks: at * 1e7,
        IsPaused: paused,
        PlaySessionId: `${who.device}-${item}`,
        CanSeek: true,
        PlayMethod: "DirectPlay",
      },
    });
  return {
    start: (item, at = 0) => report("Playing", item, at),
    progress: (item, at, paused) => report("Playing/Progress", item, at, paused),
    stop: (item, at) => report("Playing/Stopped", item, at),
    async view(item, to) {
      await this.start(item);
      await sleep(2);
      await this.progress(item, Math.round(to / 2));
      await sleep(2);
      await this.stop(item, to);
    },
  };
};

const sessions = async (item, user) =>
  (await fake()).events.filter(
    (e) => e.type === "session" && e.itemId === item && (!user || e.userId === user),
  );
const marks = async (item, type) =>
  (await fake()).events.filter((e) => e.itemId === item && e.type === type);
const view = (s) => call("GET", "/Dimfall/Status", { token: s.admin.token });
const connect = (s, code = CODE, url = DIMFALL) =>
  call("POST", "/Dimfall/Connect", {
    token: s.admin.token,
    body: { url, code, serverUrl: JELLYFIN },
  });
const apiKeys = async (s) =>
  (await call("GET", "/Auth/Keys", { token: s.admin.token })).Items.filter(
    (k) => k.AppName === "Dimfall",
  );
const mark = (s, item, user, method = "POST") =>
  call(method, `/UserPlayedItems/${item}?userId=${user}`, { token: s.admin.token });

const phases = {
  async setup() {
    await ready();
    const startup = async (method, path, body) =>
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
    const admin = await login("admin", "admin");
    for (const name of ["alice", "bob", "carol"])
      await call("POST", "/Users/New", { token: admin.token, body: { Name: name, Password: "pw" } });
    for (const [name, type, path] of [
      ["Films", "movies", "/media/movies"],
      ["Series", "tvshows", "/media/shows"],
    ])
      await call(
        "POST",
        `/Library/VirtualFolders?name=${name}&collectionType=${type}&paths=${encodeURIComponent(path)}&refreshLibrary=true`,
        { token: admin.token, body: { LibraryOptions: {} } },
      );
    const items = await until(
      "library",
      async () => {
        const res = await call(
          "GET",
          `/Items?userId=${admin.id}&recursive=true&includeItemTypes=Movie,Episode,Series&sortBy=SortName`,
          { token: admin.token },
        );
        const playable = res.Items.filter((i) => i.Type !== "Series" && i.RunTimeTicks);
        return playable.length === 7 && res.Items;
      },
      180,
    );
    const s = {
      admin,
      films: items.filter((i) => i.Type === "Movie").map((i) => i.Id),
      episodes: items.filter((i) => i.Type === "Episode").map((i) => i.Id),
      series: items.find((i) => i.Type === "Series").Id,
      alice: await login("alice", "alice-tv"),
      phone: await login("alice", "alice-phone"),
      bob: await login("bob", "bob-tv"),
      carol: await login("carol", "carol-tv"),
    };
    await fake({ users: [s.alice.id, s.bob.id] });
    save(s);
  },

  async pair() {
    const s = load();
    await call("GET", "/Dimfall/Status", { token: s.alice.token, device: "alice-tv", expect: [403] });
    await call("POST", "/Dimfall/Connect", { body: { url: DIMFALL, code: CODE }, expect: [401] });

    const wrong = await connect(s, "WRONGCODE");
    assert.equal(wrong.ok, false);
    assert.match(wrong.message, /wrong, used or expired/);
    assert.equal((await apiKeys(s)).length, 0, "the key of a failed pairing is deleted");

    const done = await connect(s);
    assert.equal(done.ok, true, done.message);
    assert.equal((await apiKeys(s)).length, 1);
    await until("linked users", async () => (await fake()).statuses.length > 0, 30);
    const status = await view(s);
    assert.equal(status.paired, true);
    assert.match(status.line, /Connected to Dimfall\./);
    assert.deepEqual(status.warnings, []);
    const config = JSON.stringify(
      await call("GET", `/Plugins/${PLUGIN}/Configuration`, { token: s.admin.token }),
    );
    const secrets = await fake();
    for (const secret of [...secrets.keys, ...secrets.apiKeys, CODE])
      assert.ok(!config.includes(secret) && !JSON.stringify(status).includes(secret));
    assert.match(await call("GET", "/web/ConfigurationPage?name=Dimfall", { token: s.admin.token }), /dimfallForm/);
    log("paired; the API key the plugin made worked at once");
  },

  async play() {
    const s = load();
    const [alpha, beta, gamma] = s.films;
    const [one, two] = s.episodes;

    // The app that vanishes is started first: Jellyfin takes minutes to give up on it.
    const phone = app(s.phone);
    await phone.start(gamma);
    for (const at of [50, 100]) {
      await sleep(2);
      await phone.progress(gamma, at);
    }
    const vanishedAt = Date.now();

    await app(s.alice).view(alpha, 390);
    const [normal] = await until("normal viewing", async () => {
      const found = await sessions(alpha, s.alice.id);
      return found.length > 0 && found;
    });
    assert.equal(normal.positionSeconds, 390);
    assert.equal(normal.runtimeSeconds, 400);
    assert.equal(normal.playedPercentage, 90);
    assert.equal(normal.item.providerIds.tmdb, "101");
    assert.ok(normal.playedSeconds >= 2 && normal.playedSeconds <= 8, `played ${normal.playedSeconds}`);
    log("normal viewing: ok");

    await app(s.alice).view(beta, 200);
    const [half] = await until("stop halfway", async () => {
      const found = await sessions(beta, s.alice.id);
      return found.length > 0 && found;
    });
    assert.equal(half.positionSeconds, 200);
    log("stop halfway: ok");

    const tv = app(s.alice);
    await tv.start(one);
    await call("POST", `/Sessions/${s.alice.session}/User/${s.bob.id}`, { token: s.admin.token });
    await sleep(2);
    await tv.progress(one, 100);
    await until("playing in status", async () => {
      // A second playback start makes the plugin send its status now.
      await app(s.bob).start(two);
      await app(s.bob).stop(two, 5);
      const playing = (await fake()).statuses.at(-1).playing;
      return playing.filter((p) => p.itemId === one.replaceAll("-", "")).length === 2;
    });
    await sleep(2);
    await tv.stop(one, 380);
    await until("two people", async () => (await sessions(one)).length === 2);
    const both = await sessions(one);
    assert.deepEqual(both.map((e) => e.userId).sort(), [s.alice.id, s.bob.id].sort());
    assert.equal(both[0].item.kind, "episode");
    assert.equal(both[0].item.season, 1);
    assert.equal(both[0].item.episode, 1);
    assert.ok(both[0].item.seriesName);
    await call("DELETE", `/Sessions/${s.alice.session}/User/${s.bob.id}`, { token: s.admin.token });
    log("two people in one session: ok");

    await mark(s, two, s.alice.id);
    await until("marked", async () => (await marks(two, "marked")).length === 1);
    await mark(s, two, s.alice.id, "DELETE");
    await until("unmarked", async () => (await marks(two, "unmarked")).length === 1);
    const before = (await fake()).events.length;
    await mark(s, s.series, s.bob.id);
    await until("a series", async () => (await fake()).events.length >= before + 3);
    await sleep(3);
    assert.equal((await fake()).events.length, before + 3, "one mark per episode");
    log("marks by hand: ok");

    const carol = app(s.carol);
    await carol.view(alpha, 390);
    await mark(s, beta, s.carol.id);
    await carol.start(two);
    await app(s.alice).start(two);
    await app(s.alice).stop(two, 5);
    await sleep(3);
    await carol.stop(two, 5);
    log("someone not linked: played and marked");

    const [vanished] = await until(
      "vanished app",
      async () => {
        const found = await sessions(gamma, s.alice.id);
        return found.length > 0 && found;
      },
      720,
    );
    assert.equal(vanished.positionSeconds, 100, "not where Jellyfin guessed it went");
    assert.ok(vanished.playedSeconds <= 6, `played ${vanished.playedSeconds}`);
    const watched = await call("GET", `/Items/${gamma}?userId=${s.alice.id}`, { token: s.admin.token });
    log(
      `vanished app: ok after ${Math.round((Date.now() - vanishedAt) / 1000)} s; Jellyfin says played=${watched.UserData.Played}`,
    );

    const all = await fake();
    const nobody = s.carol.id.replaceAll("-", "");
    assert.ok(!all.bodies.some((b) => b.includes(nobody)), "nothing about the unlinked");
    assert.deepEqual(all.errors, []);
    log("nothing about the unlinked: ok");
  },

  // A film in two versions: Jellyfin 12 copies "played" from one to the other while it plays.
  async versions() {
    const s = load();
    const omega = s.films[3];
    const film = await call("GET", `/Items/${omega}?userId=${s.alice.id}`, { token: s.admin.token });
    assert.equal(film.MediaSources.length, 2, "one film, two versions");
    const short = film.MediaSources.find((m) => m.RunTimeTicks < 350e7);
    const ids = film.MediaSources.map((m) => m.Id);
    const about = async (type) =>
      (await fake()).events.filter((e) => ids.includes(e.itemId) && e.type === type);

    const tv = app(s.alice, short.Id);
    await tv.view(omega, 290);
    await sleep(3);
    await tv.view(omega, 290);
    await until("two viewings", async () => (await about("session")).length === 2);
    await sleep(3);
    assert.equal((await about("marked")).length, 0, "Jellyfin's own copies are not marks");
    for (const viewing of await about("session")) {
      assert.equal(viewing.runtimeSeconds, 300, "the runtime of the version that played");
      assert.equal(viewing.positionSeconds, 290);
    }
    log("two versions, watched twice: two viewings and no marks");

    // By hand, right after a stop that did not finish the film.
    await mark(s, omega, s.alice.id, "DELETE");
    await sleep(3);
    for (const [item, app_] of [
      [omega, tv],
      [s.films[1], app(s.alice)],
    ]) {
      await mark(s, item, s.alice.id, "DELETE");
      await sleep(3);
      const before = (await fake()).events.filter((e) => e.type === "marked").length;
      await app_.view(item, 100);
      await mark(s, item, s.alice.id);
      await until(
        "a mark right after a stop",
        async () => (await fake()).events.filter((e) => e.type === "marked").length > before,
      );
    }
    log("by hand right after an unfinished stop: marked");
    await sleep(3);

    // What one mark by hand on the two-version film sends.
    const counts = async () => [(await about("marked")).length, (await about("unmarked")).length];
    const [marked, unmarked] = await counts();
    await mark(s, omega, s.alice.id, "DELETE");
    await mark(s, omega, s.alice.id);
    await until("both", async () => {
      const [m, u] = await counts();
      return m > marked && u > unmarked;
    });
    await sleep(3);
    const [m, u] = await counts();
    log(`two versions, by hand: ${m - marked} marked, ${u - unmarked} unmarked`);
  },

  // Dimfall goes away. Jellyfin is restarted while something plays and events wait.
  async down() {
    const s = load();
    const [alpha, beta] = s.films;
    s.before = (await fake()).events.length;
    await fake({ mode: "down" });
    await app(s.alice).view(alpha, 395);
    await mark(s, s.episodes[2], s.alice.id);
    await app(s.phone).start(beta, 120);
    await until("waiting", async () => {
      const line = (await view(s)).line;
      return line.includes("could not be reached") && line.includes("Waiting: 2.");
    });
    save(s);
    log("Dimfall down: two events wait");
  },

  async back() {
    const s = load();
    await ready();
    await until("still waiting after the restart", async () =>
      (await view(s)).line.includes("Waiting: 3."),
    );
    await fake({ mode: "up" });
    await until("all of it", async () => (await fake()).events.length === s.before + 3, 360);
    const got = (await fake()).events.slice(s.before);
    assert.deepEqual(got.map((e) => e.type).sort(), ["marked", "session", "session"]);
    assert.ok(got.some((e) => e.positionSeconds === 120), "what played at the restart");
    assert.equal((await view(s)).line.includes("Waiting: 0."), true);
    log("Dimfall back after a restart of Jellyfin: nothing lost");
  },

  async revoke() {
    const s = load();
    const [, two] = s.episodes;
    const before = (await fake()).events.length;
    await fake({ mode: "revoked" });
    await mark(s, two, s.alice.id);
    await until("401", async () => (await view(s)).line.startsWith("No longer connected"));
    assert.match((await view(s)).line, /Waiting: 1\./);
    log("401 shows as no longer connected, the event waits");

    await fake({ mode: "up", keepApiKey: false });
    const keys = (await apiKeys(s)).length;
    assert.equal((await connect(s)).ok, true);
    assert.equal((await apiKeys(s)).length, keys, "keepApiKey false deletes the new one");
    await until("what waited", async () => (await fake()).events.length === before + 1);
    log("paired again: what waited arrived");

    const done = await call("POST", "/Dimfall/Disconnect", { token: s.admin.token });
    assert.equal(done.ok, true);
    assert.equal((await fake()).unpairs, 1);
    assert.equal((await view(s)).paired, false);
    const quiet = (await fake()).bodies.length;
    await mark(s, two, s.alice.id, "DELETE");
    await app(s.alice).view(s.films[0], 100);
    await sleep(5);
    assert.equal((await fake()).bodies.length, quiet, "silent after disconnecting");
    assert.deepEqual((await fake()).errors, []);
    log("disconnect: ok");

    const [plugin] = (await call("GET", "/Plugins", { token: s.admin.token })).filter(
      (p) => p.Name === "Dimfall",
    );
    await call("DELETE", `/Plugins/${plugin.Id}/${plugin.Version}`, { token: s.admin.token });
    log("uninstalled");
  },

  // Every secret that was in play, for run.sh to look for in Jellyfin's logs.
  async secrets() {
    const all = await fake();
    console.log([CODE, ...all.keys, ...all.apiKeys].join("\n"));
  },
};

await phases[process.argv[2]]();
