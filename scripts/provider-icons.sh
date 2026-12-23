#!/usr/bin/env bash
# Regenerate native menu assets from the settings UI after changing ProviderLogo.
set -eu
cd "$(dirname "$0")/../src/MailChecker.Web"
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
npm install --prefix "$tmp" --no-audit --no-fund @resvg/resvg-js@2.6.2
node_modules/.bin/esbuild --bundle --platform=node --jsx=automatic --loader=tsx --external:@resvg/resvg-js --outfile="$tmp/icons.cjs" <<'JS'
import { renderToStaticMarkup } from "react-dom/server";
import { Resvg } from "@resvg/resvg-js";
import { mkdirSync, writeFileSync } from "node:fs";
import { ProviderLogo } from "./src/components/ProviderLogo";
import { PRESET_IDS } from "./src/lib/presets";

const dir = "../MailChecker.Core/Presets/Icons";
mkdirSync(dir, {recursive: true});
for (const id of Object.values(PRESET_IDS)) {
  const svg = renderToStaticMarkup(<ProviderLogo presetId={id}/>).replaceAll("currentColor", "#808080");
  for (const size of [14, 16, 18, 36]) {
    const { pixels } = new Resvg(svg, {fitTo: {mode: "width", value: size}}).render();
    // Convert premultiplied RGBA to straight alpha for GDI+ and GdkPixbuf.
    for (let i = 0; i < pixels.length; i += 4) {
      const alpha = pixels[i + 3];
      if (!alpha || alpha === 255) continue;
      for (let c = i; c < i + 3; c++) pixels[c] = Math.min(255, Math.round(pixels[c] * 255 / alpha));
    }
    writeFileSync(dir + "/" + id + "." + size + ".rgba", pixels);
  }
}
JS
node "$tmp/icons.cjs"
