#!/usr/bin/env node
/**
 * Exports deterministic Freedesktop hicolor icons (scalable SVG + multi-size PNGs)
 * from the checked-in MailChecker.svg and MailChecker.ico assets with zero external
 * dependencies and zero network access.
 */

import { copyFileSync, existsSync, mkdirSync, readFileSync, writeFileSync } from "node:fs";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { deflateSync } from "node:zlib";

const SCRIPT_DIR = dirname(fileURLToPath(import.meta.url));
const DEFAULT_REPO_ROOT = resolve(SCRIPT_DIR, "..");
const PNG_SIGNATURE = Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]);
const EXPORT_PNG_SIZES = [16, 24, 32, 48, 64, 96, 128, 256];

const CRC32_TABLE = (() => {
  const table = new Uint32Array(256);
  for (let n = 0; n < 256; n += 1) {
    let c = n;
    for (let k = 0; k < 8; k += 1) {
      c = (c & 1) !== 0 ? (0xedb88320 ^ (c >>> 1)) >>> 0 : c >>> 1;
    }
    table[n] = c >>> 0;
  }
  return table;
})();

function fail(message) {
  console.error(`ERROR: ${message}`);
  process.exit(1);
}

function parseArgs(argv) {
  const opts = {
    outputDir: null,
    repoRoot: DEFAULT_REPO_ROOT,
    icoPath: null,
    svgPath: null,
    iconName: "mailchecker",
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
      case "--output-dir":
        opts.outputDir = next();
        break;
      case "--repo-root":
        opts.repoRoot = resolve(next());
        break;
      case "--ico":
        opts.icoPath = next();
        break;
      case "--svg":
        opts.svgPath = next();
        break;
      case "--name":
        opts.iconName = next();
        break;
      case "-h":
      case "--help":
        console.log(
          [
            "Usage: node scripts/export-linux-icons.mjs --output-dir <hicolor-dir> [options]",
            "",
            "Exports MailChecker scalable SVG and multi-size PNG icons into a Freedesktop",
            "hicolor icon theme directory (<output-dir>/<size>/apps/<name>.{png,svg}).",
            "",
            "Options:",
            "  --output-dir <dir>   Target hicolor root directory (required)",
            "  --repo-root <dir>    Repository root directory",
            "  --ico <path>         Source MailChecker.ico path",
            "  --svg <path>         Source MailChecker.svg path",
            "  --name <icon-name>   Base icon name without extension (default: mailchecker)",
          ].join("\n"),
        );
        process.exit(0);
        break;
      default:
        fail(`Unknown argument: ${arg}`);
    }
  }

  if (!opts.outputDir) {
    fail("Missing required option --output-dir <dir>.");
  }

  opts.outputDir = resolve(opts.outputDir);
  opts.icoPath = opts.icoPath
    ? resolve(opts.icoPath)
    : resolve(opts.repoRoot, "src", "MailChecker.App", "Assets", "MailChecker.ico");
  opts.svgPath = opts.svgPath
    ? resolve(opts.svgPath)
    : resolve(opts.repoRoot, "src", "MailChecker.App", "Assets", "MailChecker.svg");

  return opts;
}

function crc32(buffers) {
  let crc = 0xffffffff;
  for (const buf of buffers) {
    for (let i = 0; i < buf.length; i += 1) {
      crc = CRC32_TABLE[(crc ^ buf[i]) & 0xff] ^ (crc >>> 8);
    }
  }
  return (crc ^ 0xffffffff) >>> 0;
}

function makePngChunk(type, data) {
  const typeBuf = Buffer.from(type, "ascii");
  const lenBuf = Buffer.alloc(4);
  lenBuf.writeUInt32BE(data.length, 0);

  const crcBuf = Buffer.alloc(4);
  crcBuf.writeUInt32BE(crc32([typeBuf, data]), 0);

  return Buffer.concat([lenBuf, typeBuf, data, crcBuf]);
}

function encodeRgbaToPng(rgba, width, height) {
  const ihdr = Buffer.alloc(13);
  ihdr.writeUInt32BE(width, 0);
  ihdr.writeUInt32BE(height, 4);
  ihdr[8] = 8; // bit depth
  ihdr[9] = 6; // color type RGBA
  ihdr[10] = 0; // compression method
  ihdr[11] = 0; // filter method
  ihdr[12] = 0; // interlace method

  const rowStride = width * 4;
  const raw = Buffer.alloc((rowStride + 1) * height);
  for (let y = 0; y < height; y += 1) {
    const rowStart = y * (rowStride + 1);
    raw[rowStart] = 0; // filter type None
    rgba.copy(raw, rowStart + 1, y * rowStride, (y + 1) * rowStride);
  }

  const compressed = deflateSync(raw, { level: 9 });
  return Buffer.concat([
    PNG_SIGNATURE,
    makePngChunk("IHDR", ihdr),
    makePngChunk("IDAT", compressed),
    makePngChunk("IEND", Buffer.alloc(0)),
  ]);
}

function decodeIcoEntryToPng(icoBuf, entry) {
  const payload = icoBuf.subarray(entry.offset, entry.offset + entry.size);
  if (payload.length !== entry.size) {
    fail(`Truncated ICO entry for ${entry.width}x${entry.height}.`);
  }

  if (payload.length >= 8 && payload.subarray(0, 8).equals(PNG_SIGNATURE)) {
    const pngWidth = payload.readUInt32BE(16);
    const pngHeight = payload.readUInt32BE(20);
    if (pngWidth !== entry.width || pngHeight !== entry.height) {
      fail(
        `Embedded PNG dimensions (${pngWidth}x${pngHeight}) do not match ICO entry (${entry.width}x${entry.height}).`,
      );
    }
    return Buffer.from(payload);
  }

  if (payload.length < 40) {
    fail(`Invalid DIB payload size (${payload.length}) for ${entry.width}x${entry.height}.`);
  }

  const headerSize = payload.readUInt32LE(0);
  const dibWidth = payload.readInt32LE(4);
  const dibHeight = payload.readInt32LE(8);
  const bitCount = payload.readUInt16LE(14);
  const compression = payload.readUInt32LE(16);

  if (headerSize !== 40 || dibWidth !== entry.width || Math.abs(dibHeight) !== entry.height * 2 || bitCount !== 32 || compression !== 0) {
    fail(
      `Unsupported DIB format for ${entry.width}x${entry.height} (header=${headerSize}, ${dibWidth}x${dibHeight}, bpp=${bitCount}, comp=${compression}).`,
    );
  }

  const topDown = dibHeight < 0;
  const pixelBytes = entry.width * entry.height * 4;
  if (payload.length < headerSize + pixelBytes) {
    fail(`DIB pixel data too short for ${entry.width}x${entry.height}.`);
  }

  const rgba = Buffer.alloc(pixelBytes);
  for (let y = 0; y < entry.height; y += 1) {
    const srcRow = topDown ? y : entry.height - 1 - y;
    for (let x = 0; x < entry.width; x += 1) {
      const src = headerSize + (srcRow * entry.width + x) * 4;
      const dst = (y * entry.width + x) * 4;
      rgba[dst] = payload[src + 2]; // R
      rgba[dst + 1] = payload[src + 1]; // G
      rgba[dst + 2] = payload[src]; // B
      rgba[dst + 3] = payload[src + 3]; // A
    }
  }

  return encodeRgbaToPng(rgba, entry.width, entry.height);
}

function parseIcoDirectory(icoBuf) {
  if (icoBuf.length < 6) {
    fail("ICO file is too small.");
  }
  const reserved = icoBuf.readUInt16LE(0);
  const type = icoBuf.readUInt16LE(2);
  const count = icoBuf.readUInt16LE(4);
  if (reserved !== 0 || type !== 1 || count === 0) {
    fail(`Invalid ICO header (reserved=${reserved}, type=${type}, count=${count}).`);
  }
  if (icoBuf.length < 6 + count * 16) {
    fail("ICO directory is truncated.");
  }

  const entries = new Map();
  for (let i = 0; i < count; i += 1) {
    const base = 6 + i * 16;
    const width = icoBuf[base] || 256;
    const height = icoBuf[base + 1] || 256;
    const size = icoBuf.readUInt32LE(base + 8);
    const offset = icoBuf.readUInt32LE(base + 12);
    if (width === height) {
      entries.set(width, { width, height, size, offset });
    }
  }
  return entries;
}

function verifyPngBuffer(pngBuf, expectedSize) {
  if (pngBuf.length < 33 || !pngBuf.subarray(0, 8).equals(PNG_SIGNATURE)) {
    fail(`Generated ${expectedSize}x${expectedSize} icon is not a valid PNG.`);
  }
  const ihdrType = pngBuf.subarray(12, 16).toString("ascii");
  const w = pngBuf.readUInt32BE(16);
  const h = pngBuf.readUInt32BE(20);
  if (ihdrType !== "IHDR" || w !== expectedSize || h !== expectedSize) {
    fail(`Generated PNG IHDR mismatch: expected ${expectedSize}x${expectedSize}, got ${ihdrType} ${w}x${h}.`);
  }
}

function main() {
  const opts = parseArgs(process.argv.slice(2));

  if (!existsSync(opts.svgPath)) {
    fail(`Source SVG icon not found: ${opts.svgPath}`);
  }
  if (!existsSync(opts.icoPath)) {
    fail(`Source ICO icon not found: ${opts.icoPath}`);
  }

  const scalableDir = join(opts.outputDir, "scalable", "apps");
  mkdirSync(scalableDir, { recursive: true });
  copyFileSync(opts.svgPath, join(scalableDir, `${opts.iconName}.svg`));

  const icoBuf = readFileSync(opts.icoPath);
  const entries = parseIcoDirectory(icoBuf);

  for (const size of EXPORT_PNG_SIZES) {
    const entry = entries.get(size);
    if (!entry) {
      fail(`Expected ${size}x${size} frame not found in ${opts.icoPath}.`);
    }
    const pngBuf = decodeIcoEntryToPng(icoBuf, entry);
    verifyPngBuffer(pngBuf, size);

    const outDir = join(opts.outputDir, `${size}x${size}`, "apps");
    mkdirSync(outDir, { recursive: true });
    writeFileSync(join(outDir, `${opts.iconName}.png`), pngBuf);
  }

  console.log(
    `Exported hicolor icons to ${opts.outputDir} (scalable SVG + PNG sizes: ${EXPORT_PNG_SIZES.join(", ")}).`,
  );
}

main();
