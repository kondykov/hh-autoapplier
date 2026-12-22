// Главный цвет (#222): выбор в «Аккаунте», запоминается в браузере, бордовый — без записи
import { afterEach, expect, it } from "vitest";
import { chooseAccent, currentAccent } from "../src/theme";

afterEach(() => chooseAccent("bordeaux"));

it("выбор ставится на страницу и запоминается, бордовый — исходное состояние", () => {
  expect(currentAccent()).toBe("bordeaux");
  chooseAccent("blue");
  expect([document.documentElement.dataset.accent, localStorage.getItem("accent"), currentAccent()]).toEqual(["blue", "blue", "blue"]);
  chooseAccent("bordeaux");
  expect([document.documentElement.dataset.accent, localStorage.getItem("accent")]).toEqual([undefined, null]);
});

it("неизвестный цвет из хранилища — бордовый", () => {
  document.documentElement.dataset.accent = "red";
  expect(currentAccent()).toBe("bordeaux");
});
