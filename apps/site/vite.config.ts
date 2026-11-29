import { fileURLToPath, URL } from "node:url";
import tailwindcss from "@tailwindcss/vite";
import react from "@vitejs/plugin-react";
import { defineConfig } from "vite";
import { docsPlugin } from "./docs-plugin";
import { REPO_URL } from "./src/config";

export default defineConfig({
  plugins: [
    react(),
    tailwindcss(),
    docsPlugin({ docsDir: fileURLToPath(new URL("../../docs", import.meta.url)), repoUrl: REPO_URL }),
  ],
  resolve: {
    alias: {
      "@": fileURLToPath(new URL("./src", import.meta.url)),
    },
  },
  server: { port: 5174, strictPort: true },
});
