#!/usr/bin/env node
/**
 * Generates THIRD_PARTY_NOTICES.md for MailChecker binary releases (Windows or Linux)
 * from locally restored packages (npm, NuGet including WebView2 SDK on Windows, and
 * .NET 10 host/runtime packs) plus source-level notices from the repository
 * THIRD_PARTY_NOTICES.md.
 *
 * Performs strict validation checks and exits with a non-zero status code if any
 * expected package, license metadata, license text, or .NET notice file is missing.
 */

import { execFileSync } from "node:child_process";
import { createHash } from "node:crypto";
import { existsSync, mkdirSync, readdirSync, readFileSync, realpathSync, statSync, writeFileSync } from "node:fs";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";

const SCRIPT_DIR = dirname(fileURLToPath(import.meta.url));
const DEFAULT_REPO_ROOT = resolve(SCRIPT_DIR, "..");

const LICENSE_FILE_REGEX = /^(licen[cs]e|copying)(\.[a-z0-9_-]+)?$/i;
const NOTICE_FILE_REGEX = /^(notice|third[-_ ]?party[-_ ]?notices?)(\.[a-z0-9_-]+)?$/i;

function fail(message) {
  console.error(`ERROR: ${message}`);
  process.exit(1);
}

function parseArgs(argv) {
  const opts = {
    output: null,
    repoRoot: DEFAULT_REPO_ROOT,
    baseNotices: null,
    webDir: null,
    webManifest: null,
    appObjDir: null,
    depsJson: null,
    target: null,
    rid: null,
    dotnetRoot: null,
    requireSelfContained: true,
  };

  for (let i = 0; i < argv.length; i += 1) {
    const arg = argv[i];
    const next = () => {
      if (i + 1 >= argv.length) {
        fail(`Missing value for option ${arg}`);
      }
      i += 1;
      return argv[i];
    };

    switch (arg) {
      case "--output":
        opts.output = next();
        break;
      case "--repo-root":
        opts.repoRoot = resolve(next());
        break;
      case "--base-notices":
        opts.baseNotices = next();
        break;
      case "--web-dir":
        opts.webDir = next();
        break;
      case "--web-manifest":
        opts.webManifest = next();
        break;
      case "--app-obj-dir":
        opts.appObjDir = next();
        break;
      case "--deps-json":
        opts.depsJson = next();
        break;
      case "--target":
        opts.target = next().toLowerCase();
        break;
      case "--rid":
        opts.rid = next();
        break;
      case "--dotnet-root":
        opts.dotnetRoot = next();
        break;
      case "--allow-framework-dependent-only":
        opts.requireSelfContained = false;
        break;
      case "--help":
      case "-h":
        console.log(
          [
            "Usage: node scripts/generate-third-party-notices.mjs --output <path> [options]",
            "",
            "Options:",
            "  --output <path>                     Output THIRD_PARTY_NOTICES.md path (required)",
            "  --repo-root <path>                  Repository root directory",
            "  --base-notices <path>               Source THIRD_PARTY_NOTICES.md path",
            "  --web-dir <path>                    MailChecker.Web directory",
            "  --web-manifest <path>               Vite bundled-npm-packages.json manifest path",
            "  --target <windows|linux|macos>      Release target platform (inferred from --rid if omitted)",
            "  --app-obj-dir <path>                Host project obj directory (MailChecker.App, MailChecker.Linux, or MailChecker.Mac)",
            "  --deps-json <path>                  Published deps.json from self-contained publish",
            "  --rid <rid>                         Target Runtime Identifier (default: win-x64, linux-x64, or osx-arm64)",
            "  --dotnet-root <path>                Explicit .NET SDK installation root",
            "  --allow-framework-dependent-only    Skip check for .NET self-contained runtime packs",
          ].join("\n"),
        );
        process.exit(0);
        break;
      default:
        fail(`Unknown argument: ${arg}`);
    }
  }

  if (!opts.output) {
    fail("Missing required option --output <path>.");
  }

  if (!opts.target) {
    if (opts.rid && opts.rid.toLowerCase().startsWith("linux-")) {
      opts.target = "linux";
    } else if (opts.rid && opts.rid.toLowerCase().startsWith("osx-")) {
      opts.target = "macos";
    } else {
      opts.target = "windows";
    }
  }
  if (opts.target !== "windows" && opts.target !== "linux" && opts.target !== "macos") {
    fail(`Unsupported --target '${opts.target}'. Expected 'windows', 'linux', or 'macos'.`);
  }

  if (!opts.rid) {
    opts.rid = opts.target === "linux" ? "linux-x64" : opts.target === "macos" ? "osx-arm64" : "win-x64";
  }

  opts.output = resolve(opts.output);
  opts.baseNotices = opts.baseNotices
    ? resolve(opts.baseNotices)
    : resolve(opts.repoRoot, "THIRD_PARTY_NOTICES.md");
  opts.webDir = opts.webDir
    ? resolve(opts.webDir)
    : resolve(opts.repoRoot, "src", "MailChecker.Web");
  opts.webManifest = opts.webManifest
    ? resolve(opts.webManifest)
    : resolve(opts.webDir, "obj", "bundled-npm-packages.json");
  const defaultProjectDir =
    opts.target === "linux"
      ? "MailChecker.Linux"
      : opts.target === "macos"
        ? "MailChecker.Mac"
        : "MailChecker.App";
  opts.appObjDir = opts.appObjDir
    ? resolve(opts.appObjDir)
    : resolve(opts.repoRoot, "src", defaultProjectDir, "obj");
  if (opts.depsJson) {
    opts.depsJson = resolve(opts.depsJson);
  }
  if (opts.dotnetRoot) {
    opts.dotnetRoot = resolve(opts.dotnetRoot);
  }

  return opts;
}

function normalizeText(raw) {
  return raw
    .replace(/^\uFEFF/, "")
    .replace(/\r\n/g, "\n")
    .replace(/\r/g, "\n")
    .split("\n")
    .map((line) => line.replace(/[ \t]+$/, ""))
    .join("\n")
    .trim();
}

function readNormalizedText(filePath) {
  return normalizeText(readFileSync(filePath, "utf8"));
}

function sha256(text) {
  return createHash("sha256").update(text, "utf8").digest("hex");
}

function escapeTableCell(value) {
  if (!value) {
    return "-";
  }
  return String(value).replace(/\|/g, "\\|").replace(/\r?\n/g, " ").trim();
}

function makeCodeFence(text) {
  const matches = text.match(/`+/g);
  const longest = matches ? Math.max(...matches.map((m) => m.length)) : 0;
  return "`".repeat(Math.max(3, longest + 1));
}

function readRepoMitBody(repoRoot) {
  const licensePath = resolve(repoRoot, "LICENSE");
  if (!existsSync(licensePath)) {
    fail(`Repository LICENSE file not found at ${licensePath}`);
  }
  const text = readNormalizedText(licensePath);
  const marker = "Permission is hereby granted";
  const idx = text.indexOf(marker);
  if (idx < 0) {
    fail(`Could not locate MIT license body in ${licensePath}`);
  }
  return text.slice(idx).trim();
}

function decodeXmlEntities(text) {
  return text
    .replace(/<!\[CDATA\[([\s\S]*?)\]\]>/g, "$1")
    .replace(/&#x([0-9a-fA-F]+);/g, (_m, hex) => String.fromCodePoint(Number.parseInt(hex, 16)))
    .replace(/&#(\d+);/g, (_m, dec) => String.fromCodePoint(Number.parseInt(dec, 10)))
    .replace(/&quot;/g, '"')
    .replace(/&apos;/g, "'")
    .replace(/&lt;/g, "<")
    .replace(/&gt;/g, ">")
    .replace(/&amp;/g, "&");
}

function parseNuspec(nuspecPath) {
  const xml = readFileSync(nuspecPath, "utf8").replace(/^\uFEFF/, "");
  const metaMatch = xml.match(/<(?:[\w.-]+:)?metadata\b[^>]*>([\s\S]*?)<\/(?:[\w.-]+:)?metadata>/i);
  const block = metaMatch ? metaMatch[1] : xml;

  const readTag = (tagName) => {
    const regex = new RegExp(
      `<(?:[\\w.-]+:)?${tagName}\\b([^>]*)>([\\s\\S]*?)<\\/(?:[\\w.-]+:)?${tagName}>`,
      "i",
    );
    const match = block.match(regex);
    if (!match) {
      return null;
    }
    return {
      attrs: match[1] ?? "",
      text: decodeXmlEntities((match[2] ?? "").trim()),
    };
  };

  const readAttr = (attrs, attrName) => {
    const regex = new RegExp(`\\b${attrName}\\s*=\\s*(?:"([^"]*)"|'([^']*)')`, "i");
    const match = attrs.match(regex);
    if (!match) {
      return null;
    }
    return decodeXmlEntities((match[1] ?? match[2] ?? "").trim());
  };

  const licenseTag = readTag("license");
  const repoSelfClosing = block.match(/<(?:[\w.-]+:)?repository\b([^>]*)\/?\s*>/i);

  return {
    id: readTag("id")?.text ?? null,
    version: readTag("version")?.text ?? null,
    authors: readTag("authors")?.text ?? null,
    copyright: readTag("copyright")?.text ?? null,
    projectUrl: readTag("projectUrl")?.text ?? null,
    repositoryUrl: repoSelfClosing ? readAttr(repoSelfClosing[1], "url") : null,
    licenseType: licenseTag ? readAttr(licenseTag.attrs, "type") : null,
    licenseValue: licenseTag ? licenseTag.text : null,
    licenseUrl: readTag("licenseUrl")?.text ?? null,
  };
}

function resolveRelativeCaseInsensitive(baseDir, relPath) {
  const segments = relPath.replace(/\\/g, "/").split("/").filter(Boolean);
  let current = baseDir;
  for (const seg of segments) {
    const exact = join(current, seg);
    if (existsSync(exact)) {
      current = exact;
      continue;
    }
    if (!existsSync(current) || !statSync(current).isDirectory()) {
      return null;
    }
    const entries = readdirSync(current);
    const matched = entries.find((entry) => entry.toLowerCase() === seg.toLowerCase());
    if (!matched) {
      return null;
    }
    current = join(current, matched);
  }
  return existsSync(current) && statSync(current).isFile() ? current : null;
}

function findPackageTextFiles(pkgDir) {
  const entries = readdirSync(pkgDir, { withFileTypes: true })
    .filter((entry) => entry.isFile())
    .map((entry) => entry.name)
    .sort((a, b) => a.localeCompare(b, "en", { sensitivity: "base" }));

  const licenseFiles = [];
  const noticeFiles = [];

  for (const name of entries) {
    if (LICENSE_FILE_REGEX.test(name)) {
      licenseFiles.push(join(pkgDir, name));
    } else if (NOTICE_FILE_REGEX.test(name)) {
      noticeFiles.push(join(pkgDir, name));
    }
  }

  return { licenseFiles, noticeFiles };
}

function parseBaseSourceNotices(baseNoticesPath) {
  if (!existsSync(baseNoticesPath)) {
    fail(`Base THIRD_PARTY_NOTICES.md not found at ${baseNoticesPath}`);
  }
  const raw = readNormalizedText(baseNoticesPath);
  if (!raw) {
    fail(`Base THIRD_PARTY_NOTICES.md is empty: ${baseNoticesPath}`);
  }

  const lines = raw.split("\n");
  const sections = [];
  let currentTitle = null;
  let currentLines = [];

  for (const line of lines) {
    const headingMatch = line.match(/^##\s+(.+?)\s*$/);
    if (headingMatch) {
      if (currentTitle !== null) {
        sections.push({
          title: currentTitle,
          text: currentLines.join("\n").trim(),
        });
      }
      currentTitle = headingMatch[1];
      currentLines = [];
    } else if (currentTitle !== null) {
      currentLines.push(line);
    }
  }
  if (currentTitle !== null) {
    sections.push({
      title: currentTitle,
      text: currentLines.join("\n").trim(),
    });
  }

  if (sections.length === 0) {
    fail(`No '## ' sections found in base notices file: ${baseNoticesPath}`);
  }

  const hasShadcn = sections.some((s) => /shadcn/i.test(s.title) && s.text.length > 0);
  if (!hasShadcn) {
    fail(`Expected shadcn/ui notice section in ${baseNoticesPath}`);
  }

  return sections;
}

function normalizeNpmUrl(pkgJson) {
  if (typeof pkgJson.homepage === "string" && pkgJson.homepage.trim()) {
    return pkgJson.homepage.trim();
  }
  const repo = pkgJson.repository;
  const rawUrl = typeof repo === "string" ? repo : typeof repo?.url === "string" ? repo.url : null;
  if (!rawUrl) {
    return null;
  }
  return rawUrl
    .replace(/^git\+/, "")
    .replace(/\.git$/i, "")
    .replace(/^git:\/\//i, "https://")
    .trim();
}

function normalizeNpmAuthor(pkgJson) {
  const author = pkgJson.author;
  if (typeof author === "string" && author.trim()) {
    return author.trim();
  }
  if (author && typeof author.name === "string" && author.name.trim()) {
    return author.name.trim();
  }
  return null;
}

function normalizeNpmLicenseField(pkgJson) {
  const lic = pkgJson.license;
  if (typeof lic === "string" && lic.trim()) {
    return lic.trim();
  }
  if (lic && typeof lic.type === "string" && lic.type.trim()) {
    return lic.type.trim();
  }
  return null;
}

function collectNpmPackages(opts, mitBody) {
  const distIndexPath = resolve(opts.webDir, "dist", "index.html");
  if (!existsSync(distIndexPath)) {
    fail(`Built web frontend not found (${distIndexPath}). Run 'npm run build' in src/MailChecker.Web first.`);
  }
  if (!existsSync(opts.webManifest)) {
    fail(
      `Vite bundled package manifest not found (${opts.webManifest}). Run 'npm run build' in src/MailChecker.Web first.`,
    );
  }

  const manifest = JSON.parse(readFileSync(opts.webManifest, "utf8"));
  if (!Array.isArray(manifest.packages) || manifest.packages.length === 0) {
    fail(`Vite bundled package manifest is empty or invalid: ${opts.webManifest}`);
  }

  const rootPkgPath = resolve(opts.webDir, "package.json");
  const rootPkg = JSON.parse(readFileSync(rootPkgPath, "utf8"));
  const directDeps = Object.keys(rootPkg.dependencies ?? {});

  const results = [];
  const seenKey = new Set();

  for (const entry of manifest.packages) {
    if (!entry || typeof entry.name !== "string" || typeof entry.version !== "string" || typeof entry.path !== "string") {
      fail(`Invalid entry in ${opts.webManifest}: ${JSON.stringify(entry)}`);
    }

    const pkgDir = resolve(opts.webDir, entry.path);
    const pkgJsonPath = join(pkgDir, "package.json");
    if (!existsSync(pkgJsonPath)) {
      fail(`Restored npm package directory not found: ${pkgDir}`);
    }

    const pkgJson = JSON.parse(readFileSync(pkgJsonPath, "utf8"));
    if (pkgJson.name !== entry.name || pkgJson.version !== entry.version) {
      fail(
        `Manifest mismatch for ${entry.path}: expected ${entry.name}@${entry.version}, found ${pkgJson.name}@${pkgJson.version}`,
      );
    }

    const dedupeKey = `${entry.name}@${entry.version}`;
    if (seenKey.has(dedupeKey)) {
      continue;
    }
    seenKey.add(dedupeKey);

    const licenseExpr = normalizeNpmLicenseField(pkgJson);
    const { licenseFiles, noticeFiles } = findPackageTextFiles(pkgDir);

    const licenseTexts = [];
    for (const file of licenseFiles) {
      const content = readNormalizedText(file);
      if (content) {
        licenseTexts.push({ source: file, text: content });
      }
    }

    if (licenseTexts.length === 0) {
      if (licenseExpr && licenseExpr.toUpperCase() === "MIT") {
        const holder = normalizeNpmAuthor(pkgJson) ?? entry.name;
        licenseTexts.push({
          source: `${pkgJsonPath} (MIT expression)`,
          text: `MIT License\n\nCopyright (c) ${holder}\n\n${mitBody}`,
        });
      } else {
        fail(
          `npm package ${entry.name}@${entry.version} (${pkgDir}) has no LICENSE file and unsupported license expression '${licenseExpr ?? ""}'.`,
        );
      }
    }

    const noticeTexts = [];
    for (const file of noticeFiles) {
      const content = readNormalizedText(file);
      if (content) {
        noticeTexts.push({ source: file, text: content });
      }
    }

    results.push({
      id: entry.name,
      version: entry.version,
      license: licenseExpr ?? "See license text",
      authorOrCopyright: normalizeNpmAuthor(pkgJson),
      url: normalizeNpmUrl(pkgJson),
      licenseTexts,
      noticeTexts,
    });
  }

  results.sort((a, b) => a.id.localeCompare(b.id) || a.version.localeCompare(b.version));

  const names = new Set(results.map((p) => p.id));
  for (const dep of directDeps) {
    if (!names.has(dep)) {
      fail(`Direct npm dependency '${dep}' from package.json is missing from bundled package manifest.`);
    }
  }

  const requiredRuntimeNpm = [
    "react",
    "react-dom",
    "scheduler",
    "lucide-react",
    "@fontsource-variable/geist",
    "tailwindcss",
    "class-variance-authority",
    "clsx",
    "cn",
    "radix-ui",
    "tw-animate-css",
    "shadcn",
  ];
  for (const req of requiredRuntimeNpm) {
    if (!names.has(req)) {
      fail(`Required bundled npm package '${req}' was not found in ${opts.webManifest}.`);
    }
  }

  const hasTransitiveRadix = results.some((p) => p.id.startsWith("@radix-ui/"));
  if (!hasTransitiveRadix) {
    fail("Expected transitive @radix-ui/* packages in bundled npm manifest, but found none.");
  }

  return results;
}

function findDepsJsonPath(appObjDir, rid, target) {
  const releaseDir = join(appObjDir, "Release");
  if (!existsSync(releaseDir)) {
    return null;
  }

  const tfmDirs = readdirSync(releaseDir, { withFileTypes: true })
    .filter((d) => d.isDirectory())
    .map((d) => d.name)
    .sort();

  const fileName =
    target === "linux"
      ? "mailchecker.deps.json"
      : target === "macos"
        ? "MailChecker.Mac.deps.json"
        : "MailChecker.deps.json";
  for (const tfm of tfmDirs) {
    const candidate = join(releaseDir, tfm, rid, fileName);
    if (existsSync(candidate)) {
      return candidate;
    }
  }

  return null;
}

function parseNuGetRangeVersion(versionRange) {
  if (!versionRange || typeof versionRange !== "string") {
    return null;
  }
  const cleaned = versionRange.replace(/[\[\]()]/g, "").trim();
  const first = cleaned.split(",")[0]?.trim();
  return first || null;
}

function hasRedistributedAssets(targetEntry) {
  if (!targetEntry || typeof targetEntry !== "object") {
    return false;
  }
  const fields = ["runtime", "native", "runtimeTargets", "resource", "contentFiles", "frameworkAssemblies"];
  for (const field of fields) {
    const val = targetEntry[field];
    if (Array.isArray(val) && val.length > 0) {
      return true;
    }
    if (val && typeof val === "object") {
      const keys = Object.keys(val).filter((k) => !k.endsWith("/_._") && k !== "_._");
      if (keys.length > 0) {
        return true;
      }
    }
  }
  return false;
}

function discoverDotnetRoots(explicitDotnetRoot, extraRoots = []) {
  const candidates = [];
  const add = (dir) => {
    if (!dir) {
      return;
    }
    const resolved = resolve(dir);
    if (existsSync(resolved) && statSync(resolved).isDirectory()) {
      if (!candidates.some((c) => c.toLowerCase() === resolved.toLowerCase())) {
        candidates.push(resolved);
      }
    }
  };

  add(explicitDotnetRoot);
  add(process.env.DOTNET_ROOT);
  add(process.env.DOTNET_ROOT_X64);
  add(process.env.DOTNET_INSTALL_DIR);
  for (const extra of extraRoots) {
    add(extra);
  }

  try {
    const info = execFileSync("dotnet", ["--info"], {
      encoding: "utf8",
      stdio: ["ignore", "pipe", "ignore"],
    });
    const basePathMatch = info.match(/^\s*Base Path:\s*(.+?)\s*$/m);
    if (basePathMatch) {
      add(resolve(basePathMatch[1], "..", ".."));
    }
    const runtimeMatch = info.match(/Microsoft\.NETCore\.App\s+\S+\s+\[(.+?)\]/);
    if (runtimeMatch) {
      add(resolve(runtimeMatch[1], "..", ".."));
    }
  } catch {
    // dotnet may not be on PATH if --dotnet-root was provided explicitly.
  }

  try {
    const locator = process.platform === "win32" ? "where" : "which";
    const found = execFileSync(locator, ["dotnet"], {
      encoding: "utf8",
      stdio: ["ignore", "pipe", "ignore"],
    })
      .split(/\r?\n/)
      .map((l) => l.trim())
      .filter(Boolean);
    for (const bin of found) {
      try {
        add(dirname(realpathSync(bin)));
      } catch {
        add(dirname(bin));
      }
    }
  } catch {
    // Ignore locator failures.
  }

  if (process.platform === "win32") {
    add("C:\\Program Files\\dotnet");
  }

  return candidates;
}

function findPackageDirInFolders(packageFolders, id, version, assetRelPath) {
  for (const folder of packageFolders) {
    const candidates = [];
    if (assetRelPath) {
      candidates.push(join(folder, assetRelPath));
    }
    candidates.push(join(folder, id.toLowerCase(), version));
    candidates.push(join(folder, id, version));

    for (const candidate of candidates) {
      if (existsSync(candidate) && statSync(candidate).isDirectory()) {
        return candidate;
      }
    }
  }
  return null;
}

function findDotnetPackDir(packageFolders, dotnetRoots, id, version) {
  const inCache = findPackageDirInFolders(packageFolders, id, version, null);
  if (inCache) {
    return { dir: inCache, dotnetRoot: null };
  }

  for (const root of dotnetRoots) {
    const packsDir = join(root, "packs");
    if (!existsSync(packsDir) || !statSync(packsDir).isDirectory()) {
      continue;
    }
    const directCandidates = [
      join(packsDir, id, version),
      join(packsDir, id.toLowerCase(), version),
    ];
    for (const candidate of directCandidates) {
      if (existsSync(candidate) && statSync(candidate).isDirectory()) {
        return { dir: candidate, dotnetRoot: root };
      }
    }

    const packEntries = readdirSync(packsDir, { withFileTypes: true }).filter((d) => d.isDirectory());
    const matchedPack = packEntries.find((d) => d.name.toLowerCase() === id.toLowerCase());
    if (matchedPack) {
      const verDir = join(packsDir, matchedPack.name, version);
      if (existsSync(verDir) && statSync(verDir).isDirectory()) {
        return { dir: verDir, dotnetRoot: root };
      }
    }
  }

  return null;
}

function resolveNuGetPackageLicense(pkgDir, id, version, mitBody, fallbackDotnetRoot) {
  const dirEntries = readdirSync(pkgDir, { withFileTypes: true }).filter((e) => e.isFile());
  const nuspecFile = dirEntries.find((e) => e.name.toLowerCase().endsWith(".nuspec"));
  const meta = nuspecFile ? parseNuspec(join(pkgDir, nuspecFile.name)) : null;

  const { licenseFiles, noticeFiles } = findPackageTextFiles(pkgDir);
  const licenseTexts = [];
  const noticeTexts = [];
  let resolvedFromLocalFile = false;

  if (meta?.licenseType?.toLowerCase() === "file" && meta.licenseValue) {
    const declaredPath = resolveRelativeCaseInsensitive(pkgDir, meta.licenseValue);
    if (!declaredPath) {
      fail(
        `NuGet package ${id}@${version} declares <license type="file">${meta.licenseValue}</license>, but the file was not found in ${pkgDir}.`,
      );
    }
    const text = readNormalizedText(declaredPath);
    if (!text) {
      fail(`Declared license file is empty for ${id}@${version}: ${declaredPath}`);
    }
    licenseTexts.push({ source: declaredPath, text });
    resolvedFromLocalFile = true;
  }

  if (licenseTexts.length === 0) {
    for (const file of licenseFiles) {
      const text = readNormalizedText(file);
      if (text) {
        licenseTexts.push({ source: file, text });
        resolvedFromLocalFile = true;
      }
    }
  }

  for (const file of noticeFiles) {
    const text = readNormalizedText(file);
    if (text) {
      noticeTexts.push({ source: file, text });
    }
  }

  if (fallbackDotnetRoot) {
    if (licenseTexts.length === 0) {
      const rootLicense = resolveRelativeCaseInsensitive(fallbackDotnetRoot, "LICENSE.txt");
      if (rootLicense) {
        const text = readNormalizedText(rootLicense);
        if (text) {
          licenseTexts.push({ source: rootLicense, text });
          resolvedFromLocalFile = true;
        }
      }
    }
    if (noticeTexts.length === 0) {
      const rootNotices =
        resolveRelativeCaseInsensitive(fallbackDotnetRoot, "ThirdPartyNotices.txt") ??
        resolveRelativeCaseInsensitive(fallbackDotnetRoot, "THIRD-PARTY-NOTICES.TXT");
      if (rootNotices) {
        const text = readNormalizedText(rootNotices);
        if (text) {
          noticeTexts.push({ source: rootNotices, text });
        }
      }
    }
  }

  const expr =
    meta?.licenseType?.toLowerCase() === "expression" && meta.licenseValue
      ? meta.licenseValue.trim()
      : null;

  if (licenseTexts.length === 0) {
    if (expr && expr.toUpperCase() === "MIT") {
      const copyrightLine = meta?.copyright?.trim()
        ? meta.copyright.trim()
        : `Copyright (c) ${meta?.authors?.trim() || id}`;
      licenseTexts.push({
        source: `${join(pkgDir, nuspecFile.name)} (MIT expression)`,
        text: `MIT License\n\n${copyrightLine}\n\n${mitBody}`,
      });
    } else {
      fail(
        `Restored package ${id}@${version} (${pkgDir}) has no local license file and unsupported license expression '${expr ?? ""}'.`,
      );
    }
  }

  let licenseLabel = expr;
  if (!licenseLabel) {
    if (meta?.licenseType?.toLowerCase() === "file") {
      licenseLabel =
        id.toLowerCase() === "microsoft.web.webview2"
          ? `Microsoft WebView2 SDK License (${meta.licenseValue})`
          : `Custom (${meta.licenseValue})`;
    } else if (fallbackDotnetRoot) {
      licenseLabel = "MIT";
    } else {
      licenseLabel = "See license text";
    }
  }

  return {
    id,
    version,
    license: licenseLabel,
    authorOrCopyright: meta?.copyright || meta?.authors || (fallbackDotnetRoot ? ".NET Foundation and Contributors" : null),
    url: meta?.projectUrl || meta?.repositoryUrl || (fallbackDotnetRoot ? "https://dot.net/" : null),
    licenseTexts,
    noticeTexts,
    resolvedFromLocalFile,
  };
}

function collectDotnetAndNuGetPackages(opts, mitBody) {
  const projectHint =
    opts.target === "linux"
      ? "src/MailChecker.Linux/MailChecker.Linux.csproj"
      : opts.target === "macos"
        ? "src/MailChecker.Mac/MailChecker.Mac.csproj"
        : "src/MailChecker.App/MailChecker.App.csproj";
  const depsFileHint =
    opts.target === "linux"
      ? "mailchecker.deps.json"
      : opts.target === "macos"
        ? "MailChecker.Mac.deps.json"
        : "MailChecker.deps.json";

  const assetsPath = join(opts.appObjDir, "project.assets.json");
  if (!existsSync(assetsPath)) {
    fail(
      `project.assets.json not found at ${assetsPath}. Run 'dotnet publish ${projectHint} -c Release -r ${opts.rid} --self-contained true' first.`,
    );
  }

  const depsJsonPath = opts.depsJson ?? findDepsJsonPath(opts.appObjDir, opts.rid, opts.target);
  if (!depsJsonPath || !existsSync(depsJsonPath)) {
    fail(
      `Published ${depsFileHint} for RID '${opts.rid}' not found under ${opts.appObjDir}. Run self-contained 'dotnet publish' for ${opts.rid} first.`,
    );
  }

  const assets = JSON.parse(readFileSync(assetsPath, "utf8"));
  const deps = JSON.parse(readFileSync(depsJsonPath, "utf8"));

  const packageFolders = Object.keys(assets.packageFolders ?? {}).filter(
    (dir) => existsSync(dir) && statSync(dir).isDirectory(),
  );
  if (packageFolders.length === 0) {
    fail(`No accessible local NuGet packageFolders found in ${assetsPath}.`);
  }

  const nugetMap = new Map();
  const dotnetPackMap = new Map();

  const addNuGet = (id, version, assetPath) => {
    const key = `${id.toLowerCase()}@${version}`;
    if (!nugetMap.has(key)) {
      nugetMap.set(key, { id, version, path: assetPath ?? null });
    }
  };

  const addDotnetPack = (id, version) => {
    const key = `${id.toLowerCase()}@${version}`;
    if (!dotnetPackMap.has(key)) {
      dotnetPackMap.set(key, { id, version });
    }
  };

  // 1. Collect runtime-included NuGet packages and runtimepacks from MailChecker.deps.json
  const depsTargetKeys = Object.keys(deps.targets ?? {});
  const depsTargetKey =
    depsTargetKeys.find((k) => k.toLowerCase().endsWith(`/${opts.rid.toLowerCase()}`)) ??
    (depsTargetKeys.length === 1 ? depsTargetKeys[0] : null);
  if (!depsTargetKey) {
    fail(`Could not locate target for RID '${opts.rid}' in ${depsJsonPath}.`);
  }

  const depsTarget = deps.targets[depsTargetKey] ?? {};
  const depsLibraries = deps.libraries ?? {};

  for (const libKey of Object.keys(depsTarget)) {
    const libInfo = depsLibraries[libKey];
    if (!libInfo) {
      continue;
    }
    const slashIdx = libKey.lastIndexOf("/");
    if (slashIdx <= 0) {
      continue;
    }
    const rawId = libKey.slice(0, slashIdx);
    const version = libKey.slice(slashIdx + 1);

    if (libInfo.type === "package") {
      addNuGet(rawId, version, libInfo.path ?? null);
    } else if (libInfo.type === "runtimepack") {
      const cleanId = rawId.replace(/^runtimepack\./i, "");
      addDotnetPack(cleanId, version);
    }
  }

  // 2. Cross-check against project.assets.json (catches native-only packages and downloadDependencies like App.Host)
  const assetsTargetKeys = Object.keys(assets.targets ?? {});
  const assetsTargetKey = assetsTargetKeys.find((k) =>
    k.toLowerCase().endsWith(`/${opts.rid.toLowerCase()}`),
  );
  if (!assetsTargetKey) {
    fail(`Could not locate RID '${opts.rid}' target in ${assetsPath}.`);
  }

  const assetsTarget = assets.targets[assetsTargetKey] ?? {};
  const assetsLibraries = assets.libraries ?? {};
  for (const [libKey, targetEntry] of Object.entries(assetsTarget)) {
    if (targetEntry?.type !== "package") {
      continue;
    }
    if (!hasRedistributedAssets(targetEntry)) {
      continue;
    }
    const slashIdx = libKey.lastIndexOf("/");
    if (slashIdx <= 0) {
      continue;
    }
    const id = libKey.slice(0, slashIdx);
    const version = libKey.slice(slashIdx + 1);
    const assetPath = assetsLibraries[libKey]?.path ?? null;
    addNuGet(id, version, assetPath);
  }

  const frameworks = Object.values(assets.project?.frameworks ?? {});
  const ridSuffixLower = `.${opts.rid.toLowerCase()}`;
  const assetSdkRoots = [];
  for (const fw of frameworks) {
    if (typeof fw?.runtimeIdentifierGraphPath === "string" && fw.runtimeIdentifierGraphPath.trim()) {
      assetSdkRoots.push(resolve(dirname(fw.runtimeIdentifierGraphPath), "..", ".."));
    }

    const referencedFrameworkIds = Object.keys(fw?.frameworkReferences ?? {}).map((name) => name.toLowerCase());
    const hasAspNetCoreRef = referencedFrameworkIds.some((name) => name.startsWith("microsoft.aspnetcore."));

    for (const dd of fw?.downloadDependencies ?? []) {
      if (!dd || typeof dd.name !== "string") {
        continue;
      }
      const lowerName = dd.name.toLowerCase();
      if (!lowerName.endsWith(ridSuffixLower)) {
        continue;
      }
      if (!lowerName.includes(".runtime.") && !lowerName.includes(".host.")) {
        continue;
      }
      // .NET SDKs may list Microsoft.AspNetCore.App.Runtime.* in downloadDependencies even when
      // the project does not reference ASP.NET Core and never bundles it into publish output.
      if (lowerName.startsWith("microsoft.aspnetcore.") && !hasAspNetCoreRef) {
        continue;
      }
      const version = parseNuGetRangeVersion(dd.version);
      if (version) {
        addDotnetPack(dd.name, version);
      }
    }
  }

  // 3. Resolve NuGet packages locally
  const nugetPackages = [];
  for (const entry of nugetMap.values()) {
    const pkgDir = findPackageDirInFolders(packageFolders, entry.id, entry.version, entry.path);
    if (!pkgDir) {
      fail(
        `Restored NuGet package ${entry.id}@${entry.version} not found in local packageFolders (${packageFolders.join(", ")}).`,
      );
    }
    nugetPackages.push(resolveNuGetPackageLicense(pkgDir, entry.id, entry.version, mitBody, null));
  }
  nugetPackages.sort((a, b) => a.id.localeCompare(b.id) || a.version.localeCompare(b.version));

  // Verify mandatory NuGet packages (direct + transitive, plus WebView2 on Windows)
  const nugetByLowerId = new Map(nugetPackages.map((p) => [p.id.toLowerCase(), p]));
  const requiredNuGet =
    opts.target === "linux" || opts.target === "macos"
      ? ["mailkit", "mimekit", "bouncycastle.cryptography", "system.security.cryptography.pkcs"]
      : ["microsoft.web.webview2", "mailkit", "mimekit", "bouncycastle.cryptography"];
  for (const req of requiredNuGet) {
    if (!nugetByLowerId.has(req)) {
      fail(`Required NuGet package '${req}' is missing from resolved publish graph.`);
    }
  }

  if (opts.target === "windows") {
    const webView2Pkg = nugetByLowerId.get("microsoft.web.webview2");
    if (!webView2Pkg.resolvedFromLocalFile) {
      fail("Microsoft.Web.WebView2 license must be loaded from its local package LICENSE.txt file.");
    }
    if (!webView2Pkg.licenseTexts.some((l) => /webview2|microsoft/i.test(l.text))) {
      fail("Microsoft.Web.WebView2 license text failed content sanity check.");
    }
  }

  // 4. Resolve .NET host & runtime packs locally
  const dotnetRoots = discoverDotnetRoots(opts.dotnetRoot, assetSdkRoots);
  const hostPackId = `microsoft.netcore.app.host.${opts.rid.toLowerCase()}`;
  const coreRuntimePackId = `microsoft.netcore.app.runtime.${opts.rid.toLowerCase()}`;
  const desktopRuntimePackId = `microsoft.windowsdesktop.app.runtime.${opts.rid.toLowerCase()}`;

  // When building natively on the target OS/arch (e.g. win-x64 on Windows or linux-x64 on Linux),
  // MSBuild uses the SDK's preinstalled Microsoft.NETCore.App.Host.<rid> from <dotnetRoot>/packs/
  // without adding it to project.assets.json downloadDependencies. Discover it locally if absent.
  const hasHostInMap = Array.from(dotnetPackMap.values()).some(
    (entry) => entry.id.toLowerCase() === hostPackId,
  );
  if (!hasHostInMap) {
    const hostCanonicalId = `Microsoft.NETCore.App.Host.${opts.rid}`;
    const coreRuntimeEntry = Array.from(dotnetPackMap.values()).find(
      (entry) => entry.id.toLowerCase() === coreRuntimePackId,
    );
    let discoveredHostVersion = null;

    if (coreRuntimeEntry && findDotnetPackDir(packageFolders, dotnetRoots, hostCanonicalId, coreRuntimeEntry.version)) {
      discoveredHostVersion = coreRuntimeEntry.version;
    } else {
      for (const root of dotnetRoots) {
        const packsDir = join(root, "packs");
        if (!existsSync(packsDir) || !statSync(packsDir).isDirectory()) {
          continue;
        }
        const matchedPack = readdirSync(packsDir, { withFileTypes: true }).find(
          (d) => d.isDirectory() && d.name.toLowerCase() === hostPackId,
        );
        if (!matchedPack) {
          continue;
        }
        const versions = readdirSync(join(packsDir, matchedPack.name), { withFileTypes: true })
          .filter((d) => d.isDirectory() && /^10\./.test(d.name))
          .map((d) => d.name)
          .sort((a, b) => a.localeCompare(b, "en", { numeric: true }));
        if (versions.length > 0) {
          discoveredHostVersion = versions[versions.length - 1];
          break;
        }
      }
    }

    if (discoveredHostVersion) {
      addDotnetPack(hostCanonicalId, discoveredHostVersion);
    }
  }

  const dotnetPacks = [];
  for (const entry of dotnetPackMap.values()) {
    const found = findDotnetPackDir(packageFolders, dotnetRoots, entry.id, entry.version);
    if (!found) {
      fail(
        `Restored .NET pack ${entry.id}@${entry.version} not found in local NuGet cache (${packageFolders.join(", ")}) or .NET SDK packs (${dotnetRoots.join(", ") || "none detected"}).`,
      );
    }
    dotnetPacks.push(
      resolveNuGetPackageLicense(found.dir, entry.id, entry.version, mitBody, found.dotnetRoot),
    );
  }
  dotnetPacks.sort((a, b) => a.id.localeCompare(b.id) || a.version.localeCompare(b.version));

  const packByLowerId = new Map(dotnetPacks.map((p) => [p.id.toLowerCase(), p]));

  if (!packByLowerId.has(hostPackId)) {
    fail(`Required .NET host pack '${hostPackId}' was not found in restored metadata or local .NET SDK packs.`);
  }
  if (opts.requireSelfContained) {
    if (!packByLowerId.has(coreRuntimePackId)) {
      fail(
        `Required self-contained .NET runtime pack '${coreRuntimePackId}' was not found. Publish self-contained (--self-contained true -r ${opts.rid}) before generating release notices.`,
      );
    }
    if (opts.target === "windows" && !packByLowerId.has(desktopRuntimePackId)) {
      fail(
        `Required self-contained .NET Windows Desktop runtime pack '${desktopRuntimePackId}' was not found. Publish self-contained (--self-contained true -r ${opts.rid}) before generating release notices.`,
      );
    }
  }

  const dotnetUpstreamNoticeChars = dotnetPacks.reduce(
    (sum, p) => sum + p.noticeTexts.reduce((s, n) => s + n.text.length, 0),
    0,
  );
  if (dotnetUpstreamNoticeChars < 1000) {
    fail(
      "Expected upstream .NET THIRD-PARTY-NOTICES text from restored .NET host/runtime packs or SDK root, but none was found.",
    );
  }

  return { nugetPackages, dotnetPacks };
}

function buildMarkdown({ sourceSections, npmPackages, nugetPackages, dotnetPacks, rid, target }) {
  const uniqueLicenses = [];
  const licenseHashToEntry = new Map();
  const uniqueNotices = [];
  const noticeHashToEntry = new Map();

  const registerLicenseText = (text, label) => {
    const hash = sha256(text);
    let entry = licenseHashToEntry.get(hash);
    if (!entry) {
      entry = {
        index: uniqueLicenses.length + 1,
        anchor: `license-${uniqueLicenses.length + 1}`,
        text,
        labels: [],
      };
      uniqueLicenses.push(entry);
      licenseHashToEntry.set(hash, entry);
    }
    if (!entry.labels.includes(label)) {
      entry.labels.push(label);
    }
    return entry;
  };

  const registerNoticeText = (text, label) => {
    const hash = sha256(text);
    let entry = noticeHashToEntry.get(hash);
    if (!entry) {
      entry = {
        index: uniqueNotices.length + 1,
        anchor: `upstream-notice-${uniqueNotices.length + 1}`,
        text,
        labels: [],
      };
      uniqueNotices.push(entry);
      noticeHashToEntry.set(hash, entry);
    }
    if (!entry.labels.includes(label)) {
      entry.labels.push(label);
    }
    return entry;
  };

  const mapRefs = (pkg, prefix = "") => {
    const label = pkg.version ? `${prefix}${pkg.id}@${pkg.version}` : `${prefix}${pkg.id}`;
    const licRefs = pkg.licenseTexts.map((item) => {
      const reg = registerLicenseText(item.text, label);
      return `[License ${reg.index}](#${reg.anchor})`;
    });
    const noticeRefs = (pkg.noticeTexts ?? []).map((item) => {
      const reg = registerNoticeText(item.text, label);
      return `[Upstream Notice ${reg.index}](#${reg.anchor})`;
    });
    return [...new Set([...licRefs, ...noticeRefs])].join(", ");
  };

  const isLinux = target === "linux";
  const isMac = target === "macos";
  const lines = [];
  lines.push("# Third-Party Notices (Binary Release)");
  lines.push("");
  if (isLinux) {
    lines.push(
      "This file lists third-party components, licenses, and upstream copyright notices redistributed in MailChecker Linux release packages (self-contained single-file `mailchecker` binary in `.tar.gz` and `.deb`, target RID `" +
        rid +
        "`).",
    );
  } else if (isMac) {
    lines.push(
      "This file lists third-party components, licenses, and upstream copyright notices redistributed in MailChecker macOS experimental DMG packages (self-contained `Mail Checker.app`, target RID `" +
        rid +
        "`).",
    );
  } else {
    lines.push(
      "This file lists third-party components, licenses, and upstream copyright notices redistributed in Mail Checker Windows release binaries (`MailChecker-<version>-win-x64-setup.exe`, `MailChecker-<version>-win-x64-portable.exe`, and `MailChecker-<version>-win-x64-net10.exe`, target RID `" +
        rid +
        "`).",
    );
  }
  lines.push("");
  lines.push(
    "Original MailChecker source code is licensed under the MIT License (see `LICENSE`). Third-party components retain their own licenses.",
  );
  lines.push("");

  // 1. Source-included UI components
  lines.push("## 1. Source-Included UI Components");
  lines.push("");
  lines.push("| Component | Reference |");
  lines.push("| --- | --- |");
  for (const section of sourceSections) {
    const reg = registerLicenseText(section.text, section.title);
    lines.push(`| ${escapeTableCell(section.title)} | [License ${reg.index}](#${reg.anchor}) |`);
  }
  lines.push("");

  // 2. Frontend npm packages
  lines.push("## 2. Bundled Frontend Packages (npm, direct and transitive)");
  lines.push("");
  if (isLinux) {
    lines.push(
      "The web settings interface (`src/MailChecker.Web/dist`) is embedded as a resource in the `mailchecker` binary.",
    );
  } else if (isMac) {
    lines.push(
      "The web settings interface (`src/MailChecker.Web/dist`) is embedded as a resource in `Mail Checker.app/Contents/MacOS/MailChecker`.",
    );
  } else {
    lines.push(
      "The web settings interface (`src/MailChecker.Web/dist`) is embedded as a resource in all Windows release binaries (`MailChecker-<version>-win-x64-setup.exe`, `MailChecker-<version>-win-x64-portable.exe`, and `MailChecker-<version>-win-x64-net10.exe`).",
    );
  }
  lines.push("");
  lines.push("| Package | Version | License | Full Text |");
  lines.push("| --- | --- | --- | --- |");
  for (const pkg of npmPackages) {
    const refs = mapRefs(pkg);
    lines.push(
      `| ${escapeTableCell(pkg.id)} | ${escapeTableCell(pkg.version)} | ${escapeTableCell(pkg.license)} | ${refs} |`,
    );
  }
  lines.push("");

  // 3. NuGet packages
  if (isLinux) {
    lines.push("## 3. Redistributed .NET NuGet Packages (direct and transitive)");
    lines.push("");
    lines.push(
      "Bundled into the self-contained `mailchecker` binary. Linux system libraries (GTK 3, WebKit2GTK, GLib/GIO, libsecret, OpenSSL, ICU, zlib, glibc) are dynamically loaded from the host operating system and are not bundled.",
    );
  } else if (isMac) {
    lines.push("## 3. Redistributed .NET NuGet Packages (direct and transitive)");
    lines.push("");
    lines.push(
      "Bundled into the self-contained `Mail Checker.app` binary. Apple macOS frameworks (Cocoa/AppKit, WebKit, Security, UserNotifications, UniformTypeIdentifiers, CoreGraphics) and standard system libraries are provided by macOS and are not bundled.",
    );
  } else {
    lines.push("## 3. Redistributed .NET NuGet Packages (direct and transitive, including WebView2 SDK)");
    lines.push("");
    lines.push(
      "Bundled into all Windows release binaries. Note that `Microsoft.Web.WebView2` (including `Microsoft.Web.WebView2.Core.dll`, `Microsoft.Web.WebView2.WinForms.dll`, and `WebView2Loader.dll`) is governed by the Microsoft Edge WebView2 SDK license terms reproduced verbatim below. The Microsoft Edge WebView2 Runtime itself is not bundled in the executables and is provided separately by Windows or installed automatically by Setup when missing.",
    );
  }
  lines.push("");
  lines.push("| Package | Version | License | Copyright / Authors | Full Text |");
  lines.push("| --- | --- | --- | --- | --- |");
  for (const pkg of nugetPackages) {
    const refs = mapRefs(pkg);
    lines.push(
      `| ${escapeTableCell(pkg.id)} | ${escapeTableCell(pkg.version)} | ${escapeTableCell(pkg.license)} | ${escapeTableCell(pkg.authorOrCopyright)} | ${refs} |`,
    );
  }
  lines.push("");

  // 4. .NET 10 host & runtime packs
  lines.push("## 4. .NET 10 Host and Runtime Packs");
  lines.push("");
  if (isLinux) {
    lines.push(
      "The self-contained `mailchecker` binary embeds the .NET 10 single-file apphost (`Microsoft.NETCore.App.Host." +
        rid +
        "`) and bundles the self-contained .NET 10 runtime pack (`Microsoft.NETCore.App.Runtime." +
        rid +
        "`).",
    );
  } else if (isMac) {
    lines.push(
      "The self-contained `Mail Checker.app` binary embeds the .NET 10 single-file apphost (`Microsoft.NETCore.App.Host." +
        rid +
        "`) and bundles the self-contained .NET 10 runtime pack (`Microsoft.NETCore.App.Runtime." +
        rid +
        "`).",
    );
  } else {
    lines.push(
      "The compact build (`MailChecker-<version>-win-x64-net10.exe`) embeds the .NET 10 single-file apphost (`Microsoft.NETCore.App.Host." +
        rid +
        "`). The portable build (`MailChecker-<version>-win-x64-portable.exe`) and Windows installer (`MailChecker-<version>-win-x64-setup.exe`) additionally bundle the self-contained .NET 10 runtime and Windows Desktop runtime packs (`Microsoft.NETCore.App.Runtime." +
        rid +
        "` and `Microsoft.WindowsDesktop.App.Runtime." +
        rid +
        "`).",
    );
  }
  lines.push("");
  lines.push("| Pack | Version | License | Copyright / Authors | Full Text & Upstream Notices |");
  lines.push("| --- | --- | --- | --- | --- |");
  for (const pkg of dotnetPacks) {
    const refs = mapRefs(pkg);
    lines.push(
      `| ${escapeTableCell(pkg.id)} | ${escapeTableCell(pkg.version)} | ${escapeTableCell(pkg.license)} | ${escapeTableCell(pkg.authorOrCopyright)} | ${refs} |`,
    );
  }
  lines.push("");

  // 5. Verbatim license texts
  lines.push("## 5. Full License Texts");
  lines.push("");
  for (const entry of uniqueLicenses) {
    lines.push(`### License ${entry.index}`);
    lines.push("");
    lines.push(`Applies to: ${entry.labels.map((l) => `\`${l}\``).join(", ")}`);
    lines.push("");
    const fence = makeCodeFence(entry.text);
    lines.push(`${fence}text`);
    lines.push(entry.text);
    lines.push(fence);
    lines.push("");
  }

  // 6. Upstream third-party notice files (e.g., .NET runtime THIRD-PARTY-NOTICES.TXT)
  if (uniqueNotices.length > 0) {
    lines.push("## 6. Upstream Third-Party Notices");
    lines.push("");
    for (const entry of uniqueNotices) {
      lines.push(`### Upstream Notice ${entry.index}`);
      lines.push("");
      lines.push(`Applies to: ${entry.labels.map((l) => `\`${l}\``).join(", ")}`);
      lines.push("");
      const fence = makeCodeFence(entry.text);
      lines.push(`${fence}text`);
      lines.push(entry.text);
      lines.push(fence);
      lines.push("");
    }
  }

  return {
    content: `${lines.join("\n").trimEnd()}\n`,
    stats: {
      sourceCount: sourceSections.length,
      npmCount: npmPackages.length,
      nugetCount: nugetPackages.length,
      dotnetPackCount: dotnetPacks.length,
      uniqueLicenseCount: uniqueLicenses.length,
      uniqueNoticeCount: uniqueNotices.length,
    },
  };
}

function main() {
  const opts = parseArgs(process.argv.slice(2));
  const mitBody = readRepoMitBody(opts.repoRoot);
  const sourceSections = parseBaseSourceNotices(opts.baseNotices);
  const npmPackages = collectNpmPackages(opts, mitBody);
  const { nugetPackages, dotnetPacks } = collectDotnetAndNuGetPackages(opts, mitBody);

  const { content, stats } = buildMarkdown({
    sourceSections,
    npmPackages,
    nugetPackages,
    dotnetPacks,
    rid: opts.rid,
    target: opts.target,
  });

  mkdirSync(dirname(opts.output), { recursive: true });
  writeFileSync(opts.output, content, "utf8");

  console.log(
    `Generated ${opts.output}: ${stats.sourceCount} source notices, ${stats.npmCount} npm packages, ${stats.nugetCount} NuGet packages, ${stats.dotnetPackCount} .NET packs (${stats.uniqueLicenseCount} unique license texts, ${stats.uniqueNoticeCount} upstream notice files).`,
  );
}

main();
