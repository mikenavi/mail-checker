#!/usr/bin/env node
/**
 * Exports a deterministic macOS application icon (.icns) from the checked-in
 * MailChecker.ico (16..256 optical-size frames) and MailChecker.svg (analytically
 * rasterized 512 and 1024 Retina frames) with zero external npm dependencies and
 * zero network access.
 *
 * On macOS with iconutil available, compiles a standard .iconset via iconutil -c icns;
 * otherwise writes a standards-compliant PNG-chunk .icns directly.
 */

import { execFileSync } from "node:child_process";
import { existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { deflateSync } from "node:zlib";

const SCRIPT_DIR = dirname(fileURLToPath(import.meta.url));
const DEFAULT_REPO_ROOT = resolve(SCRIPT_DIR, "..");
const PNG_SIGNATURE = Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]);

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
    output: null,
    repoRoot: DEFAULT_REPO_ROOT,
    icoPath: null,
    svgPath: null,
    pureNode: false,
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
      case "--ico":
        opts.icoPath = next();
        break;
      case "--svg":
        opts.svgPath = next();
        break;
      case "--pure-node":
        opts.pureNode = true;
        break;
      case "-h":
      case "--help":
        console.log(
          [
            "Usage: node scripts/export-macos-icns.mjs --output <path/to/MailChecker.icns> [options]",
            "",
            "Options:",
            "  --output <file>      Target .icns file path (required)",
            "  --repo-root <dir>    Repository root directory",
            "  --ico <path>         Source MailChecker.ico path",
            "  --svg <path>         Source MailChecker.svg path",
            "  --pure-node          Always pack .icns directly in Node (skip iconutil)",
          ].join("\n"),
        );
        process.exit(0);
        break;
      default:
        fail(`Unknown argument: ${arg}`);
    }
  }

  if (!opts.output) {
    fail("Missing required option --output <file>.");
  }

  opts.output = resolve(opts.output);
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
  ihdr[8] = 8;
  ihdr[9] = 6;
  ihdr[10] = 0;
  ihdr[11] = 0;
  ihdr[12] = 0;

  const rowStride = width * 4;
  const raw = Buffer.alloc((rowStride + 1) * height);
  for (let y = 0; y < height; y += 1) {
    const rowStart = y * (rowStride + 1);
    raw[rowStart] = 0;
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

function decodeIcoEntryToPng(icoBuf, entry) {
  const payload = icoBuf.subarray(entry.offset, entry.offset + entry.size);
  if (payload.length >= 8 && payload.subarray(0, 8).equals(PNG_SIGNATURE)) {
    return Buffer.from(payload);
  }

  const headerSize = payload.readUInt32LE(0);
  const dibWidth = payload.readInt32LE(4);
  const dibHeight = payload.readInt32LE(8);
  const bitCount = payload.readUInt16LE(14);
  const compression = payload.readUInt32LE(16);
  if (headerSize !== 40 || dibWidth !== entry.width || Math.abs(dibHeight) !== entry.height * 2 || bitCount !== 32 || compression !== 0) {
    fail(`Unsupported DIB format for ${entry.width}x${entry.height}.`);
  }

  const topDown = dibHeight < 0;
  const rgba = Buffer.alloc(entry.width * entry.height * 4);
  for (let y = 0; y < entry.height; y += 1) {
    const srcRow = topDown ? y : entry.height - 1 - y;
    for (let x = 0; x < entry.width; x += 1) {
      const src = headerSize + (srcRow * entry.width + x) * 4;
      const dst = (y * entry.width + x) * 4;
      rgba[dst] = payload[src + 2];
      rgba[dst + 1] = payload[src + 1];
      rgba[dst + 2] = payload[src];
      rgba[dst + 3] = payload[src + 3];
    }
  }
  return encodeRgbaToPng(rgba, entry.width, entry.height);
}

function parseSvgGeometry(svgText) {
  const rectMatch = svgText.match(/<rect\b[^>]*x="([0-9.]+)"[^>]*y="([0-9.]+)"[^>]*width="([0-9.]+)"[^>]*height="([0-9.]+)"[^>]*rx="([0-9.]+)"/i);
  const rect = rectMatch
    ? {
        x: Number(rectMatch[1]),
        y: Number(rectMatch[2]),
        w: Number(rectMatch[3]),
        h: Number(rectMatch[4]),
        rx: Number(rectMatch[5]),
      }
    : { x: 8, y: 8, w: 240, h: 240, rx: 56 };

  const mirrored = /scale\(-1\s+1\)/.test(svgText);
  const polygons = [];
  for (const match of svgText.matchAll(/<polygon\b[^>]*points="([^"]+)"/gi)) {
    const pts = match[1]
      .trim()
      .split(/\s+/)
      .map((pair) => {
        const [rawX, rawY] = pair.split(",").map(Number);
        return [mirrored ? 256 - rawX : rawX, rawY];
      });
    if (pts.length >= 3) {
      polygons.push(pts);
    }
  }
  if (polygons.length === 0) {
    fail("Failed to parse bird polygon geometry from MailChecker.svg.");
  }
  return { rect, polygons };
}

function insideRoundedRect(x, y, rect) {
  if (x < rect.x || x > rect.x + rect.w || y < rect.y || y > rect.y + rect.h) {
    return false;
  }
  const r = rect.rx;
  const xMin = rect.x + r;
  const xMax = rect.x + rect.w - r;
  const yMin = rect.y + r;
  const yMax = rect.y + rect.h - r;

  let cx = x;
  let cy = y;
  if (x < xMin) cx = xMin;
  else if (x > xMax) cx = xMax;
  if (y < yMin) cy = yMin;
  else if (y > yMax) cy = yMax;

  const dx = x - cx;
  const dy = y - cy;
  return dx * dx + dy * dy <= r * r;
}

function insidePolygon(x, y, pts) {
  let inside = false;
  for (let i = 0, j = pts.length - 1; i < pts.length; j = i++) {
    const xi = pts[i][0];
    const yi = pts[i][1];
    const xj = pts[j][0];
    const yj = pts[j][1];
    const intersect = yi > y !== yj > y && x < ((xj - xi) * (y - yi)) / (yj - yi) + xi;
    if (intersect) inside = !inside;
  }
  return inside;
}

function rasterizeSvgToPng(geometry, size) {
  const rgba = Buffer.alloc(size * size * 4);
  const scale = 256 / size;
  const samples = 4; // 4x4 supersampling for crisp edges
  const invTotal = 1 / (samples * samples);

  for (let py = 0; py < size; py += 1) {
    for (let px = 0; px < size; px += 1) {
      let rectHits = 0;
      let birdHits = 0;
      for (let sy = 0; sy < samples; sy += 1) {
        const y = (py + (sy + 0.5) / samples) * scale;
        for (let sx = 0; sx < samples; sx += 1) {
          const x = (px + (sx + 0.5) / samples) * scale;
          if (!insideRoundedRect(x, y, geometry.rect)) {
            continue;
          }
          rectHits += 1;
          for (let p = 0; p < geometry.polygons.length; p += 1) {
            if (insidePolygon(x, y, geometry.polygons[p])) {
              birdHits += 1;
              break;
            }
          }
        }
      }

      if (rectHits === 0) {
        continue;
      }

      const alpha = Math.round(rectHits * invTotal * 255);
      // Straight RGB: white bird over black tile within covered tile area.
      const gray = Math.round((birdHits / rectHits) * 255);
      const off = (py * size + px) * 4;
      rgba[off] = gray;
      rgba[off + 1] = gray;
      rgba[off + 2] = gray;
      rgba[off + 3] = alpha;
    }
  }

  return encodeRgbaToPng(rgba, size, size);
}

function packIcnsPureNode(pngBySize) {
  const chunks = [];
  const entries = [
    ["icp4", 16],
    ["ic11", 32],
    ["icp5", 32],
    ["ic12", 64],
    ["ic07", 128],
    ["ic13", 256],
    ["ic08", 256],
    ["ic14", 512],
    ["ic09", 512],
    ["ic10", 1024],
  ];

  for (const [osType, size] of entries) {
    const png = pngBySize.get(size);
    if (!png) continue;
    const header = Buffer.alloc(8);
    header.write(osType, 0, 4, "ascii");
    header.writeUInt32BE(8 + png.length, 4);
    chunks.push(header, png);
  }

  const bodyLen = chunks.reduce((sum, buf) => sum + buf.length, 0);
  const fileHeader = Buffer.alloc(8);
  fileHeader.write("icns", 0, 4, "ascii");
  fileHeader.writeUInt32BE(8 + bodyLen, 4);
  return Buffer.concat([fileHeader, ...chunks]);
}

function verifyIcns(icnsPath) {
  const buf = readFileSync(icnsPath);
  if (buf.length < 16 || buf.subarray(0, 4).toString("ascii") !== "icns") {
    fail(`Invalid ICNS output header at ${icnsPath}`);
  }
  const declaredLen = buf.readUInt32BE(4);
  if (declaredLen !== buf.length) {
    fail(`ICNS length mismatch at ${icnsPath}: declared ${declaredLen}, actual ${buf.length}`);
  }
}

function main() {
  const opts = parseArgs(process.argv.slice(2));
  if (!existsSync(opts.icoPath)) fail(`Source ICO not found: ${opts.icoPath}`);
  if (!existsSync(opts.svgPath)) fail(`Source SVG not found: ${opts.svgPath}`);

  const icoBuf = readFileSync(opts.icoPath);
  const icoEntries = parseIcoDirectory(icoBuf);
  const svgGeometry = parseSvgGeometry(readFileSync(opts.svgPath, "utf8"));

  const pngBySize = new Map();
  for (const size of [16, 32, 64, 128, 256]) {
    const entry = icoEntries.get(size);
    if (!entry) {
      fail(`Expected ${size}x${size} frame not found in ${opts.icoPath}`);
    }
    pngBySize.set(size, decodeIcoEntryToPng(icoBuf, entry));
  }
  pngBySize.set(512, rasterizeSvgToPng(svgGeometry, 512));
  pngBySize.set(1024, rasterizeSvgToPng(svgGeometry, 1024));

  mkdirSync(dirname(opts.output), { recursive: true });

  let usedIconutil = false;
  if (!opts.pureNode && process.platform === "darwin") {
    const workDir = mkdtempSync(join(tmpdir(), "mailchecker-icns-"));
    const iconsetDir = join(workDir, "MailChecker.iconset");
    try {
      mkdirSync(iconsetDir, { recursive: true });
      const iconsetFiles = [
        ["icon_16x16.png", 16],
        ["icon_16x16@2x.png", 32],
        ["icon_32x32.png", 32],
        ["icon_32x32@2x.png", 64],
        ["icon_128x128.png", 128],
        ["icon_128x128@2x.png", 256],
        ["icon_256x256.png", 256],
        ["icon_256x256@2x.png", 512],
        ["icon_512x512.png", 512],
        ["icon_512x512@2x.png", 1024],
      ];
      for (const [fileName, size] of iconsetFiles) {
        writeFileSync(join(iconsetDir, fileName), pngBySize.get(size));
      }
      execFileSync("iconutil", ["-c", "icns", iconsetDir, "-o", opts.output], {
        stdio: "inherit",
      });
      usedIconutil = true;
    } finally {
      rmSync(workDir, { recursive: true, force: true });
    }
  }

  if (!usedIconutil) {
    writeFileSync(opts.output, packIcnsPureNode(pngBySize));
  }

  verifyIcns(opts.output);
  console.log(
    `Exported macOS icon to ${opts.output} (${usedIconutil ? "iconutil" : "pure-node"}, sizes 16..1024 px).`,
  );
}

main();
