#!/usr/bin/env node
/**
 * Extracts concise GitHub Release notes for a specific release tag from CHANGELOG.md.
 *
 * Fails with a non-zero exit code if the requested tag section is missing or empty,
 * ensuring GitHub Releases stay strictly synchronized with CHANGELOG.md and never
 * fall back to boilerplate installation manuals or asset tables.
 */

import { existsSync, mkdirSync, readFileSync, writeFileSync } from "node:fs";
import { dirname, resolve } from "node:path";
import { fileURLToPath } from "node:url";

const SCRIPT_DIR = dirname(fileURLToPath(import.meta.url));
const DEFAULT_REPO_ROOT = resolve(SCRIPT_DIR, "..");
const DEFAULT_REPO = "mikenavi/mail-checker";

const HEADING_RE = /^##\s+\[([^\]]+)\](?:\s+-\s+.*)?\s*$/;
const ARM64_CROSS_NOTE =
  "- Apple Silicon (`arm64`) was cross-built on Intel and not launch-tested on Apple Silicon (Mach-O architecture, bundle layout, system-only library linkage, ad-hoc signature, and DMG integrity verified).";

function fail(message) {
  console.error(`Error: ${message}`);
  process.exit(1);
}

function parseArgs(argv) {
  const opts = {
    tag: "",
    changelog: resolve(DEFAULT_REPO_ROOT, "CHANGELOG.md"),
    output: "",
    repo: DEFAULT_REPO,
    prevTag: "",
    includeCompare: true,
    includeFooter: true,
    arm64CrossOnIntel: false,
  };

  for (let i = 0; i < argv.length; i += 1) {
    const arg = argv[i];
    const next = () => {
      if (i + 1 >= argv.length) {
        fail(`Missing value for option '${arg}'.`);
      }
      i += 1;
      return argv[i];
    };

    switch (arg) {
      case "--tag":
        opts.tag = next().trim();
        break;
      case "--changelog":
        opts.changelog = resolve(next());
        break;
      case "--output":
        opts.output = resolve(next());
        break;
      case "--repo":
        opts.repo = next().trim();
        break;
      case "--prev-tag":
        opts.prevTag = next().trim();
        break;
      case "--no-compare":
        opts.includeCompare = false;
        break;
      case "--no-footer":
        opts.includeFooter = false;
        break;
      case "--arm64-cross-on-intel":
        opts.arm64CrossOnIntel = true;
        break;
      case "-h":
      case "--help":
        console.log(
          [
            "Usage: node scripts/extract-release-notes.mjs --tag <tag> [options]",
            "",
            "Options:",
            "  --tag <tag>              Release tag section in CHANGELOG.md (e.g., v1.3.0, macos-v1.3.0-exp.1)",
            "  --changelog <path>       Path to CHANGELOG.md (default: ./CHANGELOG.md)",
            "  --output <path>          Output markdown file path (default: stdout)",
            "  --repo <owner/name>      GitHub repository slug for docs/compare links (default: mikenavi/mail-checker)",
            "  --prev-tag <tag>         Explicit previous tag for compare link (auto-detected if omitted)",
            "  --no-compare             Omit the Full Changelog compare link",
            "  --no-footer              Omit the 1-2 line documentation/compare footer",
            "  --arm64-cross-on-intel   Append a short Intel cross-build caveat under ### Notes if not present",
          ].join("\n"),
        );
        process.exit(0);
        break;
      default:
        fail(`Unknown option: ${arg}`);
    }
  }

  if (!opts.tag) {
    fail("Missing required option --tag <tag>.");
  }

  if (opts.tag.toLowerCase() === "unreleased") {
    fail("Refusing to extract 'Unreleased' as release notes. Specify a concrete release tag (e.g., v1.3.0).");
  }

  if (!/^(v|macos-v)\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$/.test(opts.tag)) {
    fail(`Invalid release tag '${opts.tag}'. Expected vX.Y.Z[-suffix] or macos-vX.Y.Z[-suffix].`);
  }

  return opts;
}

function parseSections(markdown) {
  const lines = markdown.replace(/\r\n/g, "\n").split("\n");
  const sections = [];
  let current = null;

  for (const line of lines) {
    const match = line.match(HEADING_RE);
    if (match) {
      if (current) {
        sections.push({
          tag: current.tag,
          body: current.lines.join("\n").trim(),
        });
      }
      current = { tag: match[1].trim(), lines: [] };
    } else if (current) {
      current.lines.push(line);
    }
  }

  if (current) {
    sections.push({
      tag: current.tag,
      body: current.lines.join("\n").trim(),
    });
  }

  return sections;
}

function isMacosTag(tag) {
  return tag.startsWith("macos-v");
}

function inferPreviousTag(sections, targetIndex, targetTag) {
  const wantMacos = isMacosTag(targetTag);
  for (let i = targetIndex + 1; i < sections.length; i += 1) {
    const candidate = sections[i].tag;
    if (candidate.toLowerCase() === "unreleased") {
      continue;
    }
    if (isMacosTag(candidate) === wantMacos) {
      return candidate;
    }
  }
  return "";
}

function appendCrossBuildNoteIfMissing(body) {
  if (/cross-buil(?:t|d)/i.test(body)) {
    return body;
  }

  const lines = body.split("\n");
  const notesHeadingIdx = lines.findIndex((line) => /^###\s+Notes\s*$/i.test(line.trim()));
  if (notesHeadingIdx < 0) {
    return `${body}\n\n### Notes\n${ARM64_CROSS_NOTE}`;
  }

  let insertAt = lines.length;
  for (let i = notesHeadingIdx + 1; i < lines.length; i += 1) {
    if (/^###\s+/.test(lines[i].trim())) {
      insertAt = i;
      break;
    }
  }

  while (insertAt > notesHeadingIdx + 1 && lines[insertAt - 1].trim() === "") {
    insertAt -= 1;
  }

  lines.splice(insertAt, 0, ARM64_CROSS_NOTE);
  return lines.join("\n").trim();
}

function buildFooter(tag, body, repo, prevTag, includeCompare) {
  const footerLines = [];
  const baseBlob = `https://github.com/${repo}/blob/${tag}`;

  if (isMacosTag(tag)) {
    if (!/docs\/MACOS\.md/i.test(body)) {
      footerLines.push(
        `Installation, checksums, and Gatekeeper notes: [docs/MACOS.md](${baseBlob}/docs/MACOS.md).`,
      );
    }
  } else if (!/README\.md/i.test(body)) {
    const isWindowsOnlyRelease = /^v1\.1\./.test(tag);
    if (isWindowsOnlyRelease) {
      footerLines.push(
        `Installation and checksum verification: [README.md](${baseBlob}/README.md).`,
      );
    } else {
      footerLines.push(
        `Installation and checksum verification: [README.md](${baseBlob}/README.md) · [docs/LINUX.md](${baseBlob}/docs/LINUX.md).`,
      );
    }
  }

  if (includeCompare && prevTag) {
    footerLines.push(`**Full Changelog:** https://github.com/${repo}/compare/${prevTag}...${tag}`);
  }

  return footerLines.join("\n");
}

function main() {
  const opts = parseArgs(process.argv.slice(2));

  if (!existsSync(opts.changelog)) {
    fail(`Changelog file not found: ${opts.changelog}`);
  }

  const raw = readFileSync(opts.changelog, "utf8");
  const sections = parseSections(raw);
  const idx = sections.findIndex((s) => s.tag === opts.tag);
  if (idx < 0) {
    fail(`Changelog section '## [${opts.tag}]' was not found in ${opts.changelog}.`);
  }

  let body = sections[idx].body;
  const meaningfulLines = body
    .split("\n")
    .map((line) => line.trim())
    .filter((line) => line.length > 0 && !line.startsWith("### "));
  if (meaningfulLines.length === 0) {
    fail(`Changelog section '## [${opts.tag}]' in ${opts.changelog} is empty.`);
  }

  if (opts.arm64CrossOnIntel && isMacosTag(opts.tag)) {
    body = appendCrossBuildNoteIfMissing(body);
  }

  let output = body;
  if (opts.includeFooter) {
    const prevTag = opts.prevTag || inferPreviousTag(sections, idx, opts.tag);
    const footer = buildFooter(opts.tag, body, opts.repo, prevTag, opts.includeCompare);
    if (footer) {
      output = `${output}\n\n---\n${footer}`;
    }
  }

  output = `${output.trim()}\n`;

  if (opts.output) {
    mkdirSync(dirname(opts.output), { recursive: true });
    writeFileSync(opts.output, output, "utf8");
  } else {
    process.stdout.write(output);
  }
}

main();
