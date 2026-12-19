import { fileURLToPath } from "node:url";
import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";

export default defineConfig({
  plugins: [react()],
  resolve: {
    alias: {
      "@clerk/react": fileURLToPath(new URL("./clerk.tsx", import.meta.url)),
      "@": fileURLToPath(new URL("../../", import.meta.url)),
    },
  },
  define: {
    "process.env.NEXT_PUBLIC_API_URL": JSON.stringify(
      "https://api.alizep.test",
    ),
  },
  server: { host: "127.0.0.1", port: 4178, strictPort: true },
});
