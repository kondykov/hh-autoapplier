// ESLint (#175): ошибки, которых не видит tsc, — прежде всего забытые await. Оформление кода не проверяется.
// Намеренно не ждём — писать void перед вызовом
import tseslint from "typescript-eslint";

export default tseslint.config(
  { ignores: ["**/dist/**", "server/**", ".profile/**", "**/*.mjs", "**/*.js", "**/vitest.config.ts"] },
  {
    files: ["**/*.ts"],
    extends: [tseslint.configs.recommended],
    languageOptions: { parserOptions: { projectService: true, tsconfigRootDir: import.meta.dirname } },
    rules: {
      "@typescript-eslint/no-floating-promises": "error",
      // Асинхронный обработчик события — обычное дело; ловим условие и spread с Promise
      "@typescript-eslint/no-misused-promises": ["error", { checksVoidReturn: false }],
      "@typescript-eslint/await-thenable": "error",
      "@typescript-eslint/no-unused-vars": ["error", { argsIgnorePattern: "^_", varsIgnorePattern: "^_" }],
    },
  },
);
