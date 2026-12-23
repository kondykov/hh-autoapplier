// Главный цвет (#222): выбор в «Аккаунте», запоминается в браузере, «Как в теме» — без записи
import { afterEach, expect, it } from "vitest";
import { chooseAccent, currentAccent } from "../src/theme";

afterEach(() => chooseAccent("theme"));

it("выбор ставится на страницу и запоминается, цвет темы — исходное состояние", () => {
  expect(currentAccent()).toBe("theme");
  chooseAccent("bordeaux");
  expect([document.documentElement.dataset.accent, localStorage.getItem("accent"), currentAccent()]).toEqual(["bordeaux", "bordeaux", "bordeaux"]);
  chooseAccent("theme");
  expect([document.documentElement.dataset.accent, localStorage.getItem("accent")]).toEqual([undefined, null]);
});

it.each(["red", "blue"])("неизвестный или убранный цвет (%s) — цвет темы", (value) => {
  document.documentElement.dataset.accent = value;
  expect(currentAccent()).toBe("theme");
});
