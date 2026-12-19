import path from "node:path";
import { generateApi } from "swagger-typescript-api";

await generateApi({
  input: path.resolve(import.meta.dirname, "../../api/Api/openapi.json"),
  output: path.resolve(import.meta.dirname, "../lib/generated"),
  fileName: "api.ts",
  cleanOutput: true,
  httpClientType: "fetch",
  generateClient: true,
  modular: false,
  moduleNameFirstTag: true,
});
