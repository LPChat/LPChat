// Tells whether a copy of LPChat is what was signed.
//
//   node release.mjs check FOLDER_OR_ZIP [KEY]   is this what was signed? KEY: a public key; without it, the
//                                                release-key.pem beside this program. It also says no to a version
//                                                older than the one this program came with
//
// It is worth as much as the copy of this program and of release-key.pem that you use for it: take the ones from the
// version you already have and trust, never the ones that came with the package you want to check. Without this
// program, openssl says whether the list is the signed one, and sha256sum whether a file is the one on the list:
//   openssl dgst -sha256 -verify release-key.pem -signature release.sig release.json
import crypto from "node:crypto";
import fs from "node:fs";
import path from "node:path";
import { pathToFileURL } from "node:url";
import zlib from "node:zlib";

export const NAME = "LPChat";
export const LIST = "release.json";
export const SIGNATURE = "release.sig";
export const TEST = "TEST KEY";
const REPO = path.resolve(import.meta.dirname, "..");
export const KEY_FILE = path.join(import.meta.dirname, "release-key.pem");

/**
 * What a signed list is about, or null if nothing was ever given out like that. `said`: the package, or only the
 * plugin, in words. `at`: where the plugin's files are in it.
 */
function kindOf({ name, version, files }) {
  if (name !== NAME || !/^\d+\.\d+\.\d+$/.test(version)) return null;
  if (Object.hasOwn(files, `${NAME}.json`)) return { said: "It is the plugin by itself.", at: "" };
  if (Object.hasOwn(files, `plugin/${NAME}.json`)) return { said: "It is the package for players.", at: "plugin/" };
  return null;
}

// What Dalamud 15 itself writes into the folder of an installed plugin. Release.cs has the same list, and says why it
// does no harm.
const DALAMUDS = [`${NAME}.json.tmp`, ".disabled", ".testing"];

export const sha256 = async (bytes) => Buffer.from(await crypto.subtle.digest("SHA-256", bytes)).toString("hex");

/** A public key as people compare it: 3F9A-77C2-... */
export const shortKey = (pem) =>
  crypto
    .createHash("sha256")
    .update(crypto.createPublicKey(pem).export({ format: "der", type: "spki" }))
    .digest("hex")
    .slice(0, 20)
    .toUpperCase()
    .match(/.{4}/g)
    .join("-");

/** Is it a key for trying things out, which proves nothing? */
export const isTestKey = (pem) => pem.slice(0, pem.indexOf("-----BEGIN")).includes(TEST);

// ---- what is there: { name with /: function that reads it }. A link is never read, so it has no function. ----

export async function inFolder(root) {
  const files = new Map();
  await (async function walk(dir, at) {
    for (const e of await fs.promises.readdir(dir, { withFileTypes: true })) {
      const full = path.join(dir, e.name);
      const name = at + e.name;
      // Node.js lists what OneDrive keeps as links, too. Only a second look tells them apart
      const is = e.isSymbolicLink() ? await fs.promises.lstat(full) : e;
      if (is.isDirectory()) await walk(full, name + "/");
      else files.set(name, is.isFile() ? () => fs.promises.readFile(full) : null);
    }
  })(root, "");
  return files;
}

/**
 * A ZIP, without unpacking it. It has to look exactly like the ones that are made here: whatever two programs could
 * unpack in two ways isn't accepted.
 */
function inZip(file) {
  const b = fs.readFileSync(file);
  const end = b.length - 22;
  const files = new Map();
  const seen = new Set();

  const must = (ok) => {
    if (!ok) throw new Error("This ZIP is damaged or isn't one of ours. Don't unpack it.");
  };

  // The whole of what is there: something could lie behind the end of a packed file, too, and most programs say nothing
  // about it.
  const unpacked = (data, most) => {
    try {
      const { buffer, engine } = zlib.inflateRawSync(data, { maxOutputLength: Math.max(most, 1), info: true });
      must(engine.bytesWritten === data.length);
      return buffer;
    } catch {
      return must(false);
    }
  };

  const asText = (bytes) => {
    try {
      return new TextDecoder("utf-8", { fatal: true, ignoreBOM: true }).decode(bytes);
    } catch {
      return must(false);
    }
  };

  must(
    end >= 0 && b.readUInt32LE(end) === 0x06054b50 && b.readUInt16LE(end + 20) === 0 && b.readUInt32LE(end + 4) === 0,
  );
  const count = b.readUInt16LE(end + 10);
  const start = b.readUInt32LE(end + 16);
  must(count === b.readUInt16LE(end + 8) && start + b.readUInt32LE(end + 12) === end);
  let at = start;
  let next = 0;
  for (let i = 0; i < count; i++) {
    must(at + 46 <= end && b.readUInt32LE(at) === 0x02014b50);
    const flags = b.readUInt16LE(at + 8);
    const method = b.readUInt16LE(at + 10);
    const packed = b.readUInt32LE(at + 20);
    const size = b.readUInt32LE(at + 24);
    const long = b.readUInt16LE(at + 28);
    const kind = b.readUInt32LE(at + 38) >>> 28;
    const here = b.readUInt32LE(at + 42);
    const crc = b.readUInt32LE(at + 16);
    // Only files, no links. Each comes right after the one before, says the same about itself as the list at the end
    // does, and nothing is in between.
    must(kind === 0 || kind === 8);
    // and no other marks: a folder, hidden, runs with somebody else's rights
    must(b.readUInt16LE(at + 38) === 0 && [0, 0o600].includes(b.readUInt16LE(at + 40) & 0o7777));
    must(
      (flags === 0 || flags === 0x800) &&
        (method === 0 || method === 8) &&
        b.readUInt16LE(at + 30) === 0 &&
        b.readUInt16LE(at + 32) === 0 &&
        here === next &&
        here + 30 + long + packed <= start,
    );
    must(
      b.readUInt32LE(here) === 0x04034b50 &&
        b.subarray(here + 6, here + 28).equals(b.subarray(at + 8, at + 30)) &&
        b.readUInt16LE(here + 28) === 0 &&
        b.subarray(here + 30, here + 30 + long).equals(b.subarray(at + 46, at + 46 + long)),
    );
    const name = asText(b.subarray(at + 46, at + 46 + long));
    const data = b.subarray(here + 30 + long, here + 30 + long + packed);
    must(
      /^[^\\:*?"<>|\p{C}]+$/u.test(name) &&
        name.split("/").every((part) => part !== "" && !/[. ]$/.test(part)) &&
        !seen.has(name.toLowerCase()),
    );
    seen.add(name.toLowerCase());
    files.set(name, async () => {
      const out = method === 0 ? data : unpacked(data, size);
      must(!zlib.crc32 || zlib.crc32(out) === crc);
      must(out.length === size);
      return out;
    }); // Node.js 22.0 and 22.1 don't have crc32
    at += 46 + long;
    next = here + 30 + long + packed;
  }
  must(at === end && next === start);
  return files;
}

// ---- comparing ----

/** The signed list, or null if the signature doesn't fit. Nothing in it is even looked at before that. */
async function signedList(files, key) {
  const [text, sign] = await Promise.all([files.get(LIST)(), files.get(SIGNATURE)()]);
  const pub = crypto.createPublicKey(key);
  if (pub.asymmetricKeyType !== "rsa" || pub.asymmetricKeyDetails.modulusLength < 4096)
    throw new Error("That isn't a key that releases are signed with.");
  const list = crypto.verify("sha256", text, { key: pub, padding: crypto.constants.RSA_PKCS1_PADDING }, sign)
    ? JSON.parse(text.toString("utf8"))
    : null;
  // whatever is in there twice, or could be read in two ways, looks different when it is written again
  return asWritten(list).equals(text) ? list : null;
}

/** The one way in which a list is written. */
export const asWritten = (list) => Buffer.from(JSON.stringify(list, null, 1) + "\n");

/**
 * Did Dalamud write this manifest, with more fields? Then it still names this plugin and this version. Nothing else in
 * it matters to us.
 */
const isDalamuds = (bytes, { name, version }) => {
  try {
    const m = JSON.parse(bytes.toString("utf8"));
    return m.InternalName === name && m.AssemblyVersion === `${version}.0`;
  } catch {
    return false;
  }
};

/**
 * Compares a package, or a plugin folder, with what was signed. Gives back { state: "good" | "unsigned" | "changed",
 * name, version, date, count, key, test, changed, missing, extra, notes }. `asItIs`: a ZIP, which nobody has used yet,
 * so nothing in it may differ.
 */
async function compare(files, key, { asItIs = false } = {}) {
  const r = {
    state: "changed",
    key: shortKey(key),
    test: isTestKey(key),
    changed: [],
    missing: [],
    extra: [],
    notes: [],
  };
  if (!files.has(LIST) && !files.has(SIGNATURE)) return { ...r, state: "unsigned" };
  r.missing.push(...[LIST, SIGNATURE].filter((f) => !files.get(f)));
  if (r.missing.length) return r;
  const list = await signedList(files, key);
  const kind = list && kindOf(list);
  if (!kind) {
    r.changed.push(`${LIST} or ${SIGNATURE} (or it was signed with another key)`);
    return r;
  }
  Object.assign(r, { name: list.name, version: list.version, date: list.date, count: Object.keys(list.files).length });
  const { said, at } = kind;
  r.notes.push(said);
  for (const [name, hash] of Object.entries(list.files)) {
    const read = files.get(name);
    if (!read) r.missing.push(name);
    else {
      const bytes = await read();
      if ((await sha256(bytes)) === hash) continue;
      if (!asItIs && name === `${at}${NAME}.json` && isDalamuds(bytes, list))
        r.notes.push(
          `${name} was written anew, as Dalamud does when it installs a plugin. Nothing in it is run. If this copy was never in the game, that is odd: unpack it again.`,
        );
      else r.changed.push(name);
    }
  }
  r.extra = [...files.keys()].filter(
    (f) =>
      !Object.hasOwn(list.files, f) &&
      f !== LIST &&
      f !== SIGNATURE &&
      (asItIs || !files.get(f) || !DALAMUDS.some((d) => f === at + d)),
  ); // a link is none of Dalamud's
  if (r.changed.length + r.missing.length + r.extra.length === 0) r.state = "good";
  return r;
}

/** `target`: a package folder, a plugin folder, or the ZIP of either. */
export async function look(target, key) {
  if ((await fs.promises.stat(target)).isDirectory()) return compare(await inFolder(target), key);
  let files = inZip(target);
  if (!files.has(LIST)) {
    // in a folder of its own, as in ours
    const names = [...files.keys()];
    const [top] = (names.find((f) => /^[^/]+\/release\.json$/.test(f)) ?? names[0] ?? "").split("/");
    const beside = names.filter((f) => !f.startsWith(top + "/"));
    files = new Map(
      [...files].filter(([f]) => f.startsWith(top + "/")).map(([f, read]) => [f.slice(top.length + 1), read]),
    );
    const r = await compare(files, key, { asItIs: true });
    if (r.state !== "unsigned" && beside.length)
      return { ...r, state: "changed", extra: [...r.extra, ...beside.map((f) => `${f} (beside the folder ${top})`)] };
    if (r.version && top !== `${r.name}-${r.version}`)
      return { ...r, state: "changed", changed: [...r.changed, `the name of its folder, ${top}`] };
    return r;
  }
  return compare(files, key, { asItIs: true });
}

/**
 * What came of it, in plain words. A file's name may hold signs that a terminal obeys, for example to wipe out what
 * stands there.
 */
export function describe(r) {
  const some = (what, names) =>
    names
      .slice(0, 30)
      .map((f) => `  ${what}: ${f.replace(/\p{C}/gu, "?")}`)
      .concat(names.length > 30 ? [`  ${what}: ${names.length - 30} more`] : []);

  if (r.state === "unsigned")
    return [
      "This copy isn't signed, so nobody can say where it comes from. That is as it should be only if you built it yourself from the source.",
    ];
  const by = r.version
    ? [
        `Signed with the key ${r.key}. ${r.test ? "That is only a TEST KEY: it proves nothing to anybody but the developer." : "Is that the one you know?"}`,
      ]
    : [];
  if (r.state === "good")
    return [
      `This is ${r.name} ${r.version} of ${r.date}, exactly as it was signed. ${r.count} files checked.`,
      ...r.notes,
      ...by,
    ];
  return [
    `DON'T USE THIS COPY. It isn't what was signed${r.version ? ` as ${r.name} ${r.version}` : ""}:`,
    ...some("changed", r.changed),
    ...some("missing", r.missing),
    ...some("not part of it", r.extra),
    ...r.notes,
    ...by,
  ];
}

/**
 * Which version this copy of the program came with: in a package, and in the folder of the project. Null if nobody
 * knows.
 */
function ours() {
  for (const [file, version] of [
    [path.join(import.meta.dirname, LIST), /"version": ?"(\d+\.\d+\.\d+)"/],
    [path.join(REPO, "Directory.Build.props"), /<Version>(\d+\.\d+\.\d+)/],
  ])
    try {
      return version.exec(fs.readFileSync(file, "utf8"))[1];
    } catch {
      /* it isn't there */
    }
  return null;
}

const isOlder = (a, b) => {
  const [x, y] = [a, b].map((v) => v.split(".").map(Number));
  const i = x.findIndex((n, k) => n !== y[k]);
  return i >= 0 && x[i] < y[i];
};

async function main([what, target, more]) {
  if (what !== "check" || !target) {
    console.log("node release.mjs check FOLDER_OR_ZIP [PUBLIC_KEY]");
    process.exitCode = 2;
    return [];
  }
  for (const f of [target, more ?? KEY_FILE]) if (!fs.existsSync(f)) throw new Error(`There is no ${path.resolve(f)}.`);
  const pub = fs.readFileSync(more ?? KEY_FILE, "utf8");
  const r = await look(path.resolve(target), pub);
  const inIt = path.relative(path.resolve(target), import.meta.dirname);
  const mine = ours();
  const older = r.state === "good" && mine !== null && isOlder(r.version, mine);
  // Whoever finds the file goes by its name. If that is the name of something else of ours, somebody gave it to it.
  // Behind it may be more: a browser puts " (1)" there.
  const called = new RegExp(`^${NAME}(?:-[a-z]+)?-\\d+\\.\\d+\\.\\d+`, "i").exec(
    path.basename(path.resolve(target)),
  )?.[0];
  const other = r.state === "good" && !!called && called.toLowerCase() !== `${r.name}-${r.version}`.toLowerCase();
  if (r.state !== "good" || older || other) process.exitCode = 1;
  return [
    ...describe(r),
    ...(other
      ? [`DON'T USE IT AS ${called}: it was signed as ${r.name}-${r.version}, and somebody gave it another name.`]
      : []),
    ...(older
      ? [
          `DON'T USE IT, unless you want to go back on purpose: it is older than version ${mine}, which this program came with. An older version can have holes that were closed since, and bringing it back is a way to use them.`,
        ]
      : r.state === "good"
        ? ["Is that the version you expect? An old one with holes in it is signed just as well."]
        : []),
    ...(!inIt.startsWith("..") && !path.isAbsolute(inIt)
      ? [
          "But this program is part of what you are checking: whoever changed the one can change the other. Use the release.mjs and release-key.pem of a version that you trust.",
        ]
      : []),
  ];
}

if (process.argv[1] && import.meta.url === pathToFileURL(fs.realpathSync(process.argv[1])).href) {
  try {
    for (const line of await main(process.argv.slice(2))) console.log(line);
  } catch (e) {
    console.error(e.message);
    process.exitCode = 1;
  }
}
