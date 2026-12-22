// Разделы в шапке: ступень выбирает замер (#222)
import { expect, it } from "vitest";
import { fitNav } from "../src/fit-nav";

// Ширина ряда: подписи, тесные отступы, значки
const setup = (room: number) => {
  const top = document.createElement("div");
  const nav = document.createElement("nav");
  Object.defineProperty(nav, "clientWidth", { value: room });
  Object.defineProperty(nav, "scrollWidth", { get: () => (top.classList.contains("mini") ? 200 : top.classList.contains("icons") ? 300 : top.classList.contains("tight") ? 550 : 600) });
  return { top, fit: () => { fitNav(top, nav); return top.className; } };
};

it("помещается — подписи, чуть не хватает — тесные отступы, мало места — значки", () => {
  expect(setup(600).fit()).toBe("");
  expect(setup(560).fit()).toBe("tight");
  expect(setup(400).fit()).toBe("icons");
  expect(setup(250).fit()).toBe("mini");
  expect(setup(100).fit()).toBe("mini");
});

it("место появилось — подписи возвращаются", () => {
  const { top, fit } = setup(600);
  top.className = "icons";
  expect(fit()).toBe("");
});
