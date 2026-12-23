import { existsSync, mkdirSync, readFileSync, writeFileSync } from "node:fs";
import { dirname, isAbsolute, relative, resolve } from "node:path";
import { fileURLToPath, URL } from "node:url";
import tailwindcss from "@tailwindcss/vite";
import react from "@vitejs/plugin-react";
import { defineConfig, type Plugin } from "vite";

const PRODUCTION_CSP = [
  "default-src 'none'",
  "script-src 'self'",
  "style-src 'self' 'unsafe-inline'",
  "img-src 'self' data:",
  "font-src 'self'",
  "connect-src 'none'",
  "media-src 'none'",
  "object-src 'none'",
  "frame-src 'none'",
  "worker-src 'none'",
  "child-src 'none'",
  "form-action 'none'",
  "base-uri 'none'",
].join("; ");

interface BundledNpmPackageEntry {
  name: string;
  version: string;
  path: string;
}

function injectProductionCspPlugin(): Plugin {
  return {
    name: "mailchecker-inject-csp",
    apply: "build",
    transformIndexHtml() {
      return [
        {
          tag: "meta",
          attrs: {
            "http-equiv": "Content-Security-Policy",
            content: PRODUCTION_CSP,
          },
          injectTo: "head-prepend",
        },
      ];
    },
  };
}

function recordBundledPackagesPlugin(): Plugin {
  const webRoot = fileURLToPath(new URL(".", import.meta.url));
  const nodeModulesRoot = resolve(webRoot, "node_modules");
  const manifestPath = process.env.MAILCHECKER_BUNDLE_MANIFEST
    ? resolve(process.env.MAILCHECKER_BUNDLE_MANIFEST)
    : resolve(webRoot, "obj", "bundled-npm-packages.json");

  const findEnclosingPackage = (rawId: string): BundledNpmPackageEntry | null => {
    const cleaned = rawId.replace(/^\0/, "").replace(/[?#].*$/, "");
    if (!cleaned) {
      return null;
    }

    const absPath = resolve(webRoot, cleaned);
    const relToNodeModules = relative(nodeModulesRoot, absPath);
    if (!relToNodeModules || relToNodeModules.startsWith("..") || isAbsolute(relToNodeModules)) {
      return null;
    }

    let dir = dirname(absPath);
    const stopDir = nodeModulesRoot.toLowerCase();
    while (dir && dir.toLowerCase() !== stopDir) {
      const pkgJsonPath = resolve(dir, "package.json");
      if (existsSync(pkgJsonPath)) {
        try {
          const parsed = JSON.parse(readFileSync(pkgJsonPath, "utf8")) as {
            name?: unknown;
            version?: unknown;
          };
          if (typeof parsed.name === "string" && typeof parsed.version === "string") {
            return {
              name: parsed.name,
              version: parsed.version,
              path: relative(webRoot, dir).replace(/\\/g, "/"),
            };
          }
        } catch {
          // Skip malformed stub package.json and continue walking up.
        }
      }

      const parent = dirname(dir);
      if (parent === dir) {
        break;
      }
      dir = parent;
    }

    return null;
  };

  return {
    name: "mailchecker-record-bundled-packages",
    apply: "build",
    generateBundle(_options, bundle) {
      const packagesByPath = new Map<string, BundledNpmPackageEntry>();
      const addFromId = (id: string): void => {
        const entry = findEnclosingPackage(id);
        if (entry) {
          packagesByPath.set(entry.path, entry);
        }
      };

      for (const output of Object.values(bundle)) {
        if (output.type === "chunk") {
          for (const id of Object.keys(output.modules)) {
            addFromId(id);
          }
        } else if (output.type === "asset") {
          for (const orig of output.originalFileNames) {
            addFromId(orig);
          }
        }
      }

      for (const watchedFile of this.getWatchFiles()) {
        addFromId(watchedFile);
      }

      const rootPkgPath = resolve(webRoot, "package.json");
      const rootPkg = JSON.parse(readFileSync(rootPkgPath, "utf8")) as {
        dependencies?: Record<string, string>;
      };
      for (const depName of Object.keys(rootPkg.dependencies ?? {})) {
        const directPkgJson = resolve(nodeModulesRoot, depName, "package.json");
        if (existsSync(directPkgJson)) {
          addFromId(directPkgJson);
        }
      }

      const packages = Array.from(packagesByPath.values()).sort(
        (a, b) => a.name.localeCompare(b.name) || a.version.localeCompare(b.version) || a.path.localeCompare(b.path),
      );

      mkdirSync(dirname(manifestPath), { recursive: true });
      writeFileSync(
        manifestPath,
        `${JSON.stringify({ packages }, null, 2)}\n`,
        "utf8",
      );
    },
  };
}

export default defineConfig({
  base: "/",
  plugins: [react(), tailwindcss(), injectProductionCspPlugin(), recordBundledPackagesPlugin()],
  resolve: {
    alias: {
      "@": fileURLToPath(new URL("./src", import.meta.url)),
    },
  },
  build: {
    outDir: "dist",
    emptyOutDir: true,
    sourcemap: false,
  },
});
