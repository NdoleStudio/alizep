import { defineConfig, globalIgnores } from "eslint/config";
import { nextVitals, nextTypescript } from "@alizep/eslint-config";
export default defineConfig([
  ...nextVitals,
  ...nextTypescript,
  globalIgnores([
    ".next/**",
    "out/**",
    "lib/generated/**",
    "playwright-report/**",
  ]),
]);
