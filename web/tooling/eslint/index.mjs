// typescript-eslint needs TS 6's compiler API. This private workspace isolates
// that parser dependency; the application and generated client still use TS 7.
export { default as nextVitals } from "eslint-config-next/core-web-vitals";
export { default as nextTypescript } from "eslint-config-next/typescript";
