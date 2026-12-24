// Спрайт значков: сборка (web/scripts/build.mjs) отдаёт его текстом
declare module "*.svg" {
  const text: string;
  export default text;
}

// Файл текстом (vitest): статика и шаблоны, которые сборка копирует как есть
declare module "*?raw" {
  const text: string;
  export default text;
}
