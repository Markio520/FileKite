import { build, transform } from "esbuild";
import { createHash } from "node:crypto";
import { readFile, writeFile } from "node:fs/promises";

const script = await build({
  entryPoints: ["explorer.js"],
  bundle: true,
  format: "iife",
  platform: "browser",
  target: "es2022",
  minify: true,
  legalComments: "inline",
  metafile: true,
  write: false,
});
const modules = new Set();
for (const output of Object.values(script.metafile.outputs)) {
  for (const [path, part] of Object.entries(output.inputs)) {
    const pkg = path.match(/^node_modules\/(?:@[^/]+\/)?[^/]+/)?.[0];
    if (part.bytesInOutput && pkg) modules.add(pkg);
  }
}
const licenses = [];
for (const dir of [...modules].sort()) {
  const { name, version } = JSON.parse(await readFile(dir + "/package.json", "utf8"));
  licenses.push(name + " " + version + "\n" + await readFile(dir + "/LICENSE", "utf8"));
}
const notices = licenses.join("\n\n").replaceAll("&", "&amp;").replaceAll("<", "&lt;");
const js = script.outputFiles[0].text.replace(/<\/script/gi, "<\\/script");
const { code: css } = await transform(await readFile("explorer.css", "utf8"), { loader: "css", minify: true });
const hash = text => "'sha256-" + createHash("sha256").update(text).digest("base64") + "'";
const template = await readFile("template.html", "utf8");
// Use function replacements so dollar patterns in the bundled SDK are literal.
const html = template.replace("SCRIPT_HASH", hash(js)).replace("STYLE_HASH", hash(css))
  .replace("THIRD_PARTY_LICENSES", () => notices)
  .replace("/* INLINE_STYLE */", () => css).replace("/* INLINE_SCRIPT */", () => js);
if (Buffer.byteLength(html) >= 2 * 1024 * 1024) throw new Error("Explorer resource exceeds 2 MiB.");
await writeFile("explorer.html", html);
console.log(`explorer.html (${Buffer.byteLength(html).toLocaleString()} bytes)`);
