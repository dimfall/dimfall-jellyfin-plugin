// Writes the plugin repository Jellyfin reads: every published release, newest first.
//
//   node scripts/manifest.mjs <releases.json> <folder> > manifest.json
//
// releases.json is GitHub's list of releases. The folder holds, per tag, the zips of that release
// and beside each zip its meta.json, as <zip>.json.
import { createHash } from "node:crypto";
import { existsSync, readFileSync } from "node:fs";
import { join } from "node:path";

const [list, folder] = process.argv.slice(2);
const releases = JSON.parse(readFileSync(list, "utf8")).filter((r) => !r.draft && !r.prerelease);

const versions = [];
let newest;
for (const release of releases) {
  for (const asset of release.assets.filter((a) => a.name.endsWith(".zip"))) {
    const zip = join(folder, release.tag_name, asset.name);
    if (!existsSync(`${zip}.json`)) throw new Error(`No meta.json for ${zip}`);
    const meta = JSON.parse(readFileSync(`${zip}.json`, "utf8"));
    versions.push({
      version: meta.version,
      changelog: (release.body ?? "").trim(),
      targetAbi: meta.targetAbi,
      sourceUrl: asset.browser_download_url,
      // Jellyfin compares MD5 and knows nothing else.
      checksum: createHash("md5").update(readFileSync(zip)).digest("hex"),
      timestamp: release.published_at,
    });
    if (!newest || compare(meta.version, newest.version) > 0) newest = meta;
  }
}
if (!newest) throw new Error("No published release has a zip");

// Jellyfin tells versions apart by number alone.
if (new Set(versions.map((v) => v.version)).size !== versions.length) {
  throw new Error("Two zips have the same version");
}
versions.sort((a, b) => compare(b.version, a.version));

function compare(a, b) {
  const [x, y] = [a, b].map((v) => v.split(".").map(Number));
  return x.map((n, i) => n - y[i]).find((n) => n !== 0) ?? 0;
}

const { guid, name, description, overview, category, owner } = newest;
const imageUrl =
  "https://raw.githubusercontent.com/dimfall/dimfall-jellyfin-plugin/main/docs/images/icon.png";
const plugin = { guid, name, description, overview, category, owner, imageUrl, versions };
process.stdout.write(`${JSON.stringify([plugin], null, 2)}\n`);
