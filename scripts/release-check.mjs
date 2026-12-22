import { execFileSync } from "node:child_process";
import { readFileSync } from "node:fs";
import { fileURLToPath } from "node:url";

// Проверка версий перед релизом (#188): согласованность файлов, метка -rc.N, занятые теги, части с изменениями без новой версии.
// Только читает файлы и локальную копию git. Правила — AGENTS.md, «Версии»
const USAGE = `node scripts/release-check.mjs [--release] [--final]

  без параметров  версии в файлах согласованы между собой
  --release       ещё и сверка с тегами: версия не выпущена и больше прошлых, изменённая часть получила новую версию
  --final         то же, что --release, и без -rc.N: перед слиянием релиза в develop

  Теги берутся локальные — сначала: git fetch --tags origin
  Код выхода: 0 — порядок, 1 — есть ошибки`;

const SEMVER = /^(\d+)\.(\d+)\.(\d+)(?:-rc\.(\d+))?$/;
const parse = (version) => version?.match(SEMVER)?.slice(1).map((n) => (n === undefined ? Infinity : Number(n)));

// Итоговая версия больше своих -rc.N
export function compareVersions(a, b) {
  const [x, y] = [parse(a), parse(b)];
  const i = x.findIndex((n, at) => n !== y[at]);
  return i < 0 ? 0 : x[i] - y[i];
}

export function checkFiles({ backend, ext, lock, manifest, manifestName, contract, extContract }) {
  const errors = [];
  if (!parse(backend)) errors.push(`backend: версия «${backend}» не вида X.Y.Z или X.Y.Z-rc.N`);
  if (!parse(ext)) errors.push(`расширение: версия «${ext}» не вида X.Y.Z или X.Y.Z-rc.N`);
  if (lock !== ext) errors.push(`package-lock.json: версия расширения ${lock}, в package.json — ${ext}`);

  const base = ext?.replace(/-rc\.\d+$/, "");
  if (manifest !== base) errors.push(`manifest.json: version ${manifest}, нужна ${base}`);
  const label = ext === base ? undefined : ext;
  if (manifestName !== label)
    errors.push(label ? `manifest.json: version_name ${manifestName ?? "нет"}, нужен ${label}` : `manifest.json: version_name ${manifestName} — убрать, версия итоговая`);

  if (!contract || contract !== extContract) errors.push(`контракт API: backend ${contract}, расширение ${extContract}`);
  return errors;
}

// part: { name, prefix, version, tags — все теги части, changed(tag) — изменился ли код части после тега }
export function checkPart({ name, prefix, version, tags, changed }, final = false) {
  const errors = [];
  if (!parse(version)) return errors;
  if (final && version.includes("-rc.")) errors.push(`${name}: ${version} — перед выпуском нужна итоговая версия`);

  const known = tags.filter((t) => t.startsWith(prefix)).map((t) => t.slice(prefix.length)).filter(parse);
  // Невыпущенный кандидат (backend-v1.0.0-rc.1) номер не занимает: сравнивать только с выпущенными
  const released = known.filter((v) => !v.includes("-rc.")).sort(compareVersions).at(-1);
  if (version === released) {
    if (changed(prefix + released)) errors.push(`${name}: код изменился после ${prefix}${released}, а версия прежняя`);
    return errors;
  }
  if (known.includes(version)) errors.push(`${name}: тег ${prefix}${version} уже есть — взять следующий номер`);
  if (released && compareVersions(version, released) < 0) errors.push(`${name}: ${version} меньше выпущенной ${released}`);
  return errors;
}

const ROOT = fileURLToPath(new URL("../", import.meta.url));
const read = (file) => readFileSync(ROOT + file, "utf8");
const git = (...args) => execFileSync("git", args, { cwd: ROOT, encoding: "utf8" }).trim();

export function readFiles() {
  const manifest = JSON.parse(read("extensions/hh/manifest.json"));
  return {
    backend: read("server/Directory.Build.props").match(/<Version>(.+?)<\/Version>/)?.[1],
    ext: JSON.parse(read("extensions/hh/package.json")).version,
    lock: JSON.parse(read("package-lock.json")).packages["extensions/hh"]?.version,
    manifest: manifest.version,
    manifestName: manifest.version_name,
    contract: Number(read("server/src/HhAutoApplier.Application/ApiContract.cs").match(/const int Version = (\d+);/)?.[1]),
    extContract: Number(read("extensions/hh/src/api/version.ts").match(/API_VERSION = (\d+);/)?.[1]),
  };
}

function main(args) {
  const unknown = args.filter((a) => !["--release", "--final"].includes(a));
  if (unknown.length) {
    console.log(USAGE);
    return args.includes("--help") ? 0 : 1;
  }
  const final = args.includes("--final");
  const files = readFiles();
  const errors = checkFiles(files);

  if (final || args.includes("--release")) {
    const tags = git("tag", "--list").split("\n");
    if (!tags.some((t) => t.startsWith("backend-v"))) errors.push("нет тегов: git fetch --tags origin");
    // Те же пути, что в AGENTS.md; веб раздаёт backend, поэтому его правки — тоже выпуск backend
    const changedIn = (...paths) => (tag) => git("diff", "--name-only", tag, "--", ...paths) !== "";
    errors.push(
      ...checkPart({ name: "backend", prefix: "backend-v", version: files.backend, tags, changed: changedIn("server/src", "web/src", "packages/ui/src") }, final),
      ...checkPart({ name: "расширение", prefix: "ext-v", version: files.ext, tags, changed: changedIn("extensions/hh/src", "packages/ui/src") }, final),
    );
  }

  console.log(`Backend ${files.backend}, расширение ${files.ext}, контракт API ${files.contract}`);
  for (const error of errors) console.log(`✗ ${error}`);
  if (!errors.length) console.log("✓ Версии в порядке");
  return errors.length ? 1 : 0;
}

if (process.argv[1] === fileURLToPath(import.meta.url)) process.exitCode = main(process.argv.slice(2));
