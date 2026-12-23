#!/usr/bin/env bash
# Regenerate Windows and Linux application icons with size-specific folds.
set -eu
cd "$(dirname "$0")/.."
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
npm install --prefix "$tmp" --no-audit --no-fund @resvg/resvg-js@2.6.2
NODE_PATH="$tmp/node_modules" node - <<'JS'
// Wider gaps on small surfaces keep the four folds separate.
const small = ["16,96 49,55 49,96", "64,54 100,98 64,130",
  "66,147 142,71 240,71 100,176", "112,185 144,160 144,221"];
const medium = ["22,96 54,61 54,96", "63,60 101,101 63,137",
  "65,146 137,75 235,75 101,177", "109,183 138,159 138,214"];
function opticalSize(svg, size) {
  if (size >= 64) return svg;
  const points = size < 32 ? small : medium;
  let i = 0;
  return svg.replace(/points="[^"]+"/g, () => 'points="' + points[i++] + '"');
}
const { Resvg } = require("@resvg/resvg-js"),
  fs = require("fs");
const svg = fs.readFileSync("src/MailChecker.App/Assets/MailChecker.svg", "utf8");
const sizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256],
  header = Buffer.alloc(6 + 16 * sizes.length),
  parts = [header];
header.writeUInt16LE(1, 2);
header.writeUInt16LE(sizes.length, 4);
let offset = header.length;
for (const [i, n] of sizes.entries()) {
  const rendered = new Resvg(opticalSize(svg, n), { fitTo: { mode: "width", value: n } }).render();
  if (n === 24) fs.writeFileSync("src/MailChecker.Web/src/MailChecker.svg", opticalSize(svg, n));
  if (n === 48) fs.writeFileSync("src/MailChecker.Core/Icons/Bird.48.rgba", rendered.pixels);
  if (n <= 64) {
    // Crop to the folds, without the launcher tile. Windows scales 32 px down to 16.
    const tray = opticalSize(svg, n <= 32 ? 16 : 48).replace(/<rect[^>]*\/>/, "");
    const bounds = n <= 32 ? "16 25.5 224 224" : "21 30.5 213 213";
    const mask = new Resvg(tray.replace("0 0 256 256", bounds), {
      fitTo: { mode: "width", value: n },
    }).render();
    fs.writeFileSync(`src/MailChecker.Core/Icons/Tray.${n}.alpha`, mask.pixels.filter((_, i) => i % 4 === 3));
  }
  let data = rendered.asPng();
  // Small Windows frames use bottom-up BGRA and a 1-bit transparency mask.
  if (n < 128) {
    const px = rendered.pixels,
      stride = Math.ceil(n / 32) * 4;
    data = Buffer.alloc(40 + n * n * 4 + n * stride);
    [40, n, 2 * n, 0x200001, 0, n * n * 4].forEach((v, j) => data.writeUInt32LE(v, 4 * j));
    for (let y = 0; y < n; y++)
      for (let x = 0; x < n; x++) {
        const k = ((n - 1 - y) * n + x) * 4,
          d = 40 + (y * n + x) * 4,
          a = px[k + 3];
        if (!a) data[40 + n * n * 4 + y * stride + (x >> 3)] |= 128 >> x % 8;
        else
          for (let j = 0; j < 3; j++)
            data[d + j] = Math.min(255, Math.round((px[k + 2 - j] * 255) / a));
        data[d + 3] = a;
      }
  }
  const b = 6 + 16 * i;
  header[b] = header[b + 1] = n % 256;
  header.writeUInt16LE(1, b + 4);
  header.writeUInt16LE(32, b + 6);
  header.writeUInt32LE(data.length, b + 8);
  header.writeUInt32LE(offset, b + 12);
  parts.push(data);
  offset += data.length;
}
fs.writeFileSync("src/MailChecker.App/Assets/MailChecker.ico", Buffer.concat(parts));
JS
