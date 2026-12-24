// Сборка веба (#130): web/src → server/src/HhAutoApplier.Api/wwwroot (каталог целиком сгенерирован, в git его нет).
// Имена файлов — с отпечатком содержимого (app.[hash].js, app.[hash].css, icons.[hash].svg): новая сборка — новые имена,
// и браузер берёт свежие файлы без сброса кэша. index.html — из шаблона web/index.html со ссылками на них; его backend
// отдаёт с «no-cache», файлы с отпечатком — с кэшем на год (WebInterface.cs). web/static — как есть (старые адреса).
// node web/scripts/build.mjs [--out <каталог>] (в корне — npm run build:web); UI kit — пакет @hh-autoapplier/ui (packages/ui, #131)
import { build } from "esbuild";
import { cpSync, existsSync, mkdirSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { basename, dirname, join, relative, resolve } from "node:path";
import { fileURLToPath } from "node:url";

// --out — от каталога запуска, остальные пути — от папки web/
const outArg = process.argv.indexOf("--out");
const webDir = resolve(dirname(fileURLToPath(import.meta.url)), "..");
const out = resolve(outArg > 0 ? process.argv[outArg + 1] : join(webDir, "../server/src/HhAutoApplier.Api/wwwroot"));
process.chdir(webDir);

// Каталог — только результат сборки: старые файлы с отпечатком не копятся
rmSync(out, { recursive: true, force: true });
mkdirSync(out, { recursive: true });

const options = {
  // esbuild запоминает каталог запуска при импорте, до chdir: рабочий каталог — явно
  absWorkingDir: webDir,
  entryNames: "[name].[hash]",
  assetNames: "[name].[hash]",
  loader: { ".svg": "file", ".woff2": "file" },
  bundle: true,
  format: "esm",
  target: "es2022",
  minify: true,
  sourcemap: true,
  legalComments: "none",
  metafile: true,
  logLevel: "warning",
};

// Страница из шаблона: src/main.ts и index.html каталога from → каталог to
async function page(from, to, extra = {}) {
  const result = await build({ ...options, ...extra, entryPoints: { app: join(from, "src/main.ts") }, outdir: to,
    // Абсолютные адреса: страница открывается на любом пути (/vacancies, /kit/frame)
    publicPath: `/${relative(out, to)}` });
  // Адрес файла сборки от корня сайта
  const url = (file) => `/${relative(out, resolve(file)).replaceAll("\\", "/")}`;
  const [jsFile, js] = Object.entries(result.metafile.outputs).find(([file, o]) => o.entryPoint && file.endsWith(".js")) ?? [];
  if (!jsFile || !js.cssBundle) throw new Error("сборка веба: нет app.[hash].js или app.[hash].css");
  const html = readFileSync(join(from, "index.html"), "utf8").replace("{{css}}", url(js.cssBundle)).replace("{{js}}", url(jsFile));
  if (html.includes("{{")) throw new Error(`${from}/index.html: осталась неподставленная метка`);
  writeFileSync(join(to, "index.html"), html);
  return { jsFile, js };
}

// Значки — текстом внутри скрипта: main.ts вставляет спрайт в страницу
const { jsFile, js } = await page(".", out, { loader: { ...options.loader, ".svg": "text" } });
if (existsSync("static")) cpSync("static", out, { recursive: true });

// Прежний интерфейс (#248): исходники и свой UI kit — в web/old, отдаёт его сервер по cookie (WebInterface.cs)
const oldKit = (file) => join(webDir, "old/ui", file);
const old = join(out, "old");
await page("old", old, { alias: { "@hh-autoapplier/ui/icons.svg": oldKit("icons.svg"), "@hh-autoapplier/ui/tokens.css": oldKit("tokens.css"),
  "@hh-autoapplier/ui/ui.css": oldKit("ui.css"), "@hh-autoapplier/ui": oldKit("ui.ts") } });
cpSync("old/theme.js", join(old, "theme.js"));

// Заглушка и её стили доступны даже при первом офлайн-переходе: worker отдаёт их одним документом.
const offline = readFileSync("offline.html", "utf8").replace("{{css}}", () => readFileSync(js.cssBundle, "utf8"));
const workerPath = join(out, "service-worker.js");
const worker = readFileSync(workerPath, "utf8").replace('"__PWA_OFFLINE_PAGE__"', () => JSON.stringify(offline));
writeFileSync(workerPath, worker);

console.log(`веб собран в ${relative(process.cwd(), out)}: index.html, ${basename(jsFile)}, ${basename(js.cssBundle)}`);
