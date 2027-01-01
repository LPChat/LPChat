// Makes the key that packages of LPChat are signed with, and signs them. release.mjs tells whether a copy is what was
// signed.
//
//   node packaging/sign.mjs new-key FILE     makes the key pair. The private half goes into FILE, outside this
//                                            repository and locked with a passphrase it asks for; the public half into
//                                            packaging/release-key.pem
//   node packaging/sign.mjs sign FOLDER      signs a package folder with the private key that LPCHAT_RELEASE_KEY names
//   node packaging/sign.mjs try-key          does the passphrase open that private key, and does it belong to
//                                            packaging/release-key.pem? Changes nothing
import crypto from "node:crypto";
import fs from "node:fs";
import path from "node:path";
import readline from "node:readline";
import {
  asWritten,
  inFolder,
  isTestKey,
  KEY_FILE,
  LIST,
  look,
  NAME,
  sha256,
  shortKey,
  SIGNATURE,
  TEST,
} from "./release.mjs";

const MIN_PASSPHRASE = 20;
const REPO = path.resolve(import.meta.dirname, "..");

// ---- the private key ----

/** Asks for something nobody should see. Without a terminal it is the next line that comes in. */
async function ask(question) {
  process.stderr.write(question);
  if (!process.stdin.isTTY) {
    process.stderr.write("(this window can't hide what you type) ");
    lines ??= readline.createInterface({ input: process.stdin })[Symbol.asyncIterator]();
    const { value = "" } = await lines.next();
    process.stderr.write("\n");
    return value;
  }
  process.stderr.write("(nothing is shown while you type) ");
  const input = readline.createInterface({
    input: process.stdin,
    output: new (await import("node:stream")).Writable({ write: (_, __, done) => done() }),
    terminal: true,
  });
  try {
    return await new Promise((r) => input.question("", r));
  } finally {
    input.close();
    process.stderr.write("\n");
  }
}

let lines = null;

/** Whatever is in a repository's folder ends up in it, or in a package, sooner or later. */
function mustBeOutside(folder) {
  for (let dir = fs.realpathSync.native(folder); ; dir = path.dirname(dir)) {
    if (path.relative(REPO, dir) === "" || fs.existsSync(path.join(dir, ".git")))
      throw new Error(
        "The private key must not be in a repository. Choose a place outside, best a USB stick that is only plugged in for a release.",
      );
    if (dir === path.dirname(dir)) break;
  }
}

async function newKey(file, test) {
  file = path.resolve(file);
  if (!fs.existsSync(path.dirname(file))) throw new Error(`There is no folder ${path.dirname(file)}. Make it first.`);
  mustBeOutside(path.dirname(file));
  if (fs.existsSync(file)) throw new Error(`${file} exists already. A key is never overwritten.`);
  if (fs.existsSync(KEY_FILE) && !isTestKey(fs.readFileSync(KEY_FILE, "utf8")))
    throw new Error(
      "release-key.pem holds a real key already. If you really want another one, delete that file first, and tell everybody who checks releases.",
    );
  const passphrase = await ask(
    `Passphrase for the new key, at least ${MIN_PASSPHRASE} characters. Good are five or more words picked by chance, not a sentence: `,
  );
  if (passphrase.length < MIN_PASSPHRASE) throw new Error("That is too short.");
  if ((await ask("The same once more: ")) !== passphrase) throw new Error("That wasn't the same.");
  const { privateKey, publicKey } = crypto.generateKeyPairSync("rsa", {
    modulusLength: 4096,
    publicKeyEncoding: { format: "pem", type: "spki" },
    privateKeyEncoding: { format: "pem", type: "pkcs8", cipher: "aes-256-cbc", passphrase },
  });
  fs.writeFileSync(file, privateKey, { mode: 0o600, flag: "wx" });
  fs.writeFileSync(KEY_FILE, `${test ? ABOUT_TEST : ABOUT}Short form: ${shortKey(publicKey)}\n\n${publicKey}`);
  return [
    `The private key is in ${file}. Keep a copy of it, and keep the passphrase somewhere else.`,
    `The public key is in ${KEY_FILE}: ${shortKey(publicKey)}`,
    "It counts from the next build. While you build, this has to name the private key, in PowerShell:",
    `  $env:LPCHAT_RELEASE_KEY = '${file.replaceAll("'", "''")}'`,
  ];
}

const ABOUT = `The public half of the key that releases of ${NAME} are signed with. Anybody may have it.\n`;

const ABOUT_TEST = `${TEST}. It proves nothing to anybody, because its private half isn't kept secret.\n`;

async function privateKey() {
  const file = process.env.LPCHAT_RELEASE_KEY;
  if (!file || !fs.existsSync(file)) throw new Error("Set LPCHAT_RELEASE_KEY to the file with the private key.");
  mustBeOutside(path.dirname(path.resolve(file)));
  const beside = path.join(path.dirname(file), "passphrase.txt");
  const test = isTestKey(fs.readFileSync(KEY_FILE, "utf8"));
  const passphrase =
    test && fs.existsSync(beside)
      ? fs.readFileSync(beside, "utf8").trim()
      : await ask("Passphrase of the release key: "); // only a test key may have it beside it
  let key;
  try {
    key = crypto.createPrivateKey({ key: fs.readFileSync(file), passphrase });
  } catch {
    throw new Error(
      `The passphrase doesn't open ${file}.${test ? " packaging/release-key.pem is only a test key: make your own first." : ""}`,
    );
  }
  if (shortKey(key) !== shortKey(fs.readFileSync(KEY_FILE)))
    throw new Error(`${file} doesn't belong to packaging/release-key.pem.`);
  return key;
}

// ---- signing ----

async function sign(folder) {
  const props = fs.readFileSync(path.join(REPO, "Directory.Build.props"), "utf8");
  const version = /<Version>([\d.]+)\.0</.exec(props)[1];
  const date = /<ReleaseDate>([\d-]+)</.exec(props)[1];
  const is = path.basename(folder);
  if (is !== `${NAME}-${version}`)
    throw new Error(`Directory.Build.props says ${version}, so a package is called ${NAME}-${version}, and not ${is}.`);
  const manifest = path.join(folder, "plugin", `${NAME}.json`);
  if (!fs.existsSync(manifest)) throw new Error(`There is no plugin in ${is}. It goes into the folder "plugin" there.`);
  if (JSON.parse(fs.readFileSync(manifest, "utf8")).AssemblyVersion !== `${version}.0`)
    throw new Error(`Directory.Build.props says ${version}, but what is in ${is} says something else.`);
  const key = await privateKey();
  const parts = ["plugin", "."]; // the plugin's pair first, because the package's list covers it
  for (const part of parts) {
    const dir = path.join(folder, part);
    const files = {};
    for (const f of [LIST, SIGNATURE]) fs.rmSync(path.join(dir, f), { force: true });
    for (const [f, read] of [...(await inFolder(dir))].sort(([a], [b]) => (a < b ? -1 : 1)))
      files[f] = await sha256(await read());
    const text = asWritten({ name: NAME, version, date, files });
    fs.writeFileSync(path.join(dir, LIST), text);
    fs.writeFileSync(
      path.join(dir, SIGNATURE),
      crypto.sign("sha256", text, { key, padding: crypto.constants.RSA_PKCS1_PADDING }),
    );
  }
  const pub = fs.readFileSync(KEY_FILE, "utf8"); // as everybody else will look at it, and the plugin at itself
  for (const part of parts)
    if ((await look(path.join(folder, part), pub)).state !== "good")
      throw new Error("The private key doesn't belong to packaging/release-key.pem.");
  return [
    `Signed ${NAME} ${version} of ${date} with the key ${shortKey(pub)}${isTestKey(pub) ? ", which is only a TEST KEY" : ""}.`,
  ];
}

async function main([what, ...given]) {
  if (what === "new-key" && given[0]) return newKey(given[0], given[1] === "--test");
  if (what === "sign" && given[0]) return sign(path.resolve(given[0]));
  if (what === "try-key") {
    await privateKey();
    return ["The passphrase opens the release key."];
  }
  console.log(
    "node packaging/sign.mjs new-key FILE\nnode packaging/sign.mjs sign FOLDER\nnode packaging/sign.mjs try-key",
  );
  process.exitCode = 2;
  return [];
}

try {
  for (const line of await main(process.argv.slice(2))) console.log(line);
} catch (e) {
  console.error(e.message);
  process.exitCode = 1;
}
