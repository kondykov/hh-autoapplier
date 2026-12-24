// Тема оформления (#248): выбор в «Аккаунте», запоминается в браузере, «Газета» — основная, без записи
import { LOOKS } from "@hh-autoapplier/ui";
import { afterEach, expect, it } from "vitest";
import indexHtml from "../index.html?raw";
import { isAppLink as oldIsAppLink } from "../old/src/router";
import { isAppLink } from "../src/router";
import { fitNav } from "../src/fit-nav";
import { chooseLook, currentLook, setTheme } from "../src/theme";
import offline from "../offline.html?raw";
import themeScript from "../static/theme.js?raw";

afterEach(() => {
  chooseLook("gazette");
  setTheme("system");
  document.head.replaceChildren();
  document.body.replaceChildren();
});

it("выбор ставится на страницу и запоминается, вместе с ним меняется полоса окна", () => {
  document.head.innerHTML = '<meta name="theme-color" media="(prefers-color-scheme: light)"><meta name="theme-color" media="(prefers-color-scheme: dark)">';
  const bar = () => [...document.querySelectorAll<HTMLMetaElement>("meta")].map((m) => m.content);
  expect(currentLook()).toBe("gazette");
  chooseLook("conveyor");
  expect([document.documentElement.dataset.look, localStorage.getItem("look"), currentLook()]).toEqual(["conveyor", "conveyor", "conveyor"]);
  expect(bar()).toEqual(["#f0f2f5", "#0e1013"]);
  setTheme("dark");
  expect(bar()).toEqual(["#0e1013", "#0e1013"]);
  chooseLook("gazette");
  expect([localStorage.getItem("look"), bar()[0]]).toEqual([null, "#0f1114"]);
});

it("неизвестная тема — основная", () => {
  document.documentElement.dataset.look = "old";
  expect(currentLook()).toBe("gazette");
});

it("каждую тему, кроме основной, знают скрипт до отрисовки и страница без связи", () => {
  for (const text of [themeScript, offline])
    for (const look of LOOKS.slice(1)) expect(text).toContain(`"${look.value}"`);
});

it("меню столбцом по ширине не подгоняется", () => {
  const top = document.createElement("div"), nav = document.createElement("nav");
  document.body.append(top);
  top.append(nav);
  Object.defineProperties(nav, { scrollWidth: { value: 200 }, clientWidth: { value: 90 } });
  fitNav(top, nav);
  expect(top.className).toBe("mini");
  top.style.flexDirection = "column";
  fitNav(top, nav);
  expect(top.className).toBe("");
});

// Прежний интерфейс на время перехода: переключает сервер, поэтому ссылки не должны перехватываться внутренними переходами
it("/ui/old и /ui/new — обычные ссылки, а в странице есть запасной выход без скриптов", () => {
  const click = (href: string) => ({ href, target: "", download: false, button: 0, modified: false });
  for (const [isLink, name] of [[isAppLink, "new"], [oldIsAppLink, "old"]] as const) {
    expect(isLink(click("/ui/old"), "http://localhost"), name).toBe(false);
    expect(isLink(click("/ui/new"), "http://localhost"), name).toBe(false);
    expect(isLink(click("/review"), "http://localhost"), name).toBe(true);
  }
  expect(indexHtml).toContain('<a href="/ui/old">');
});
