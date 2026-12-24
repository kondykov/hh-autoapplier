import { defineConfig } from "vitest/config";

export default defineConfig({
  test: {
    environment: "happy-dom",
    include: ["tests/**/*.test.ts"],
    // Поддельные таймеры стартуют с полудня по Москве, а не с настоящего времени: тесты, где проходит несколько минут,
    // иначе падали перед полуночью МСК — счётчик дневного лимита сбрасывался посреди теста
    fakeTimers: { now: new Date("2026-01-15T09:00:00Z") },
  },
});
