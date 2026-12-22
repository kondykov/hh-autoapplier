import assert from "node:assert/strict";
import { test } from "node:test";
import { checkFiles, checkPart, compareVersions, readFiles } from "../release-check.mjs";

const files = (over = {}) => ({ backend: "1.0.0", ext: "1.0.0", lock: "1.0.0", manifest: "1.0.0", manifestName: undefined, contract: 1, extContract: 1, ...over });
const part = (version, { tags = ["backend-v0.8.0", "backend-v0.8.1-rc.1", "backend-v0.8.1", "backend-v1.0.0-rc.1", "ext-v0.9.1"], changed = false } = {}) =>
  ({ name: "backend", prefix: "backend-v", version, tags, changed: () => changed });

test("версии в репозитории согласованы", () => assert.deepEqual(checkFiles(readFiles()), []));

test("порядок версий: rc меньше итоговой, 0.10 больше 0.9", () => {
  const sorted = ["1.0.0", "0.10.0", "1.0.0-rc.2", "0.9.2", "1.0.0-rc.10"].sort(compareVersions);
  assert.deepEqual(sorted, ["0.9.2", "0.10.0", "1.0.0-rc.2", "1.0.0-rc.10", "1.0.0"]);
});

test("кандидат: суффикс только в version_name манифеста", () => {
  const rc = { ext: "1.0.0-rc.2", lock: "1.0.0-rc.2" };
  assert.deepEqual(checkFiles(files({ ...rc, manifestName: "1.0.0-rc.2" })), []);
  assert.equal(checkFiles(files(rc)).length, 1);
  assert.equal(checkFiles(files({ ...rc, manifest: "1.0.0-rc.2", manifestName: "1.0.0-rc.2" })).length, 1);
});

test("итоговая версия: оставшийся version_name, забытый lock и разный контракт — ошибки", () => {
  assert.equal(checkFiles(files({ manifestName: "1.0.0-rc.2" })).length, 1);
  assert.equal(checkFiles(files({ lock: "0.10.0" })).length, 1);
  assert.equal(checkFiles(files({ extContract: 2 })).length, 1);
});

test("занятый тег кандидата и версия меньше выпущенной — ошибки", () => {
  assert.match(checkPart(part("1.0.0-rc.1"))[0], /уже есть/);
  assert.match(checkPart(part("0.8.0-rc.5"))[0], /меньше выпущенной 0\.8\.1/);
  assert.deepEqual(checkPart(part("1.0.0-rc.2")), []);
});

test("невыпущенный 1.0.0-rc.1 не мешает 0.9.0", () => assert.deepEqual(checkPart(part("0.9.0"), true), []));

test("часть без изменений остаётся на прежней версии, с изменениями — нет", () => {
  assert.deepEqual(checkPart(part("0.8.1"), true), []);
  assert.match(checkPart(part("0.8.1", { changed: true }))[0], /версия прежняя/);
});

test("--final не пропускает кандидата", () => assert.match(checkPart(part("0.9.0-rc.1"), true)[0], /итоговая/));
