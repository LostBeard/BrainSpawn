// icon.mjs <folder of the playwright package> [sheet.png] : draws BrainSpawn's icon, half brain and half network, into the page's favicon.svg and the app's app.ico.
// Up to 32 pixels it is a simpler drawing with fewer and larger dots: the full one is a smear there.
import fs from 'node:fs'; import path from 'node:path'; import { createRequire } from 'node:module'; import { fileURLToPath } from 'node:url';
const root = path.join(path.dirname(fileURLToPath(import.meta.url)), '..'), { chromium } = createRequire(import.meta.url)(path.join(path.resolve(process.argv[2]), 'index.js'));
const colors = '<radialGradient id="b" cx=".35" cy=".25" r=".95"><stop offset="0" stop-color="#55555c"/><stop offset="1" stop-color="#141416"/></radialGradient><linearGradient id="r" x1="0" y1="0" x2="1" y2="1"><stop offset="0" stop-color="#ff4a3d"/><stop offset="1" stop-color="#d40f0f"/></linearGradient>';
const back = '<rect width="64" height="64" rx="16" fill="url(#b)"/><rect x=".75" y=".75" width="62.5" height="62.5" rx="15.25" fill="none" stroke="#fff" stroke-opacity=".28" stroke-width="1.5"/>';
const net = (dots, lines, width) => `<path d="${lines.map(l => 'M' + l.map(i => dots[i].slice(0, 2).join(' ')).join('L')).join('')}" stroke="#fff" stroke-width="${width}" stroke-linejoin="round" fill="none"/>` + dots.map(([x, y, r]) => `<circle cx="${x}" cy="${y}" r="${r}" fill="#fff"/>`).join('');
const full = '<path d="M30 11C22 8 14 13 14 21C7 24 6 34 11 38C9 46 16 53 23 51C25 54 28 54 30 53Z" fill="url(#r)"/><path d="M30 23C25 22 24 27 19 25M11 38C16 40 20 37 22 34M30 42C26 41 24 44 23 47" fill="none" stroke="#1b1b1e" stroke-width="2.6" stroke-linecap="round"/>'
  + net([[37, 14, 3.5], [48, 21, 4], [54, 33, 3.5], [47, 45, 4], [37, 51, 3.5], [38, 32, 4.5]], [[0, 1, 2, 3, 4], [5, 0], [5, 1], [5, 2], [5, 3], [5, 4]], 2.2);
const small = '<path d="M29 8C19 5 11 11 11 20C4 24 4 35 9 39C7 49 15 57 23 54C25 57 27 57 29 56Z" fill="url(#r)"/><path d="M29 24C24 23 22 28 16 26M29 42C24 41 21 44 19 47" fill="none" stroke="#1b1b1e" stroke-width="4" stroke-linecap="round"/>'
  + net([[40, 13, 6], [54, 32, 6], [40, 51, 6], [38, 32, 5]], [[0, 1, 2], [3, 0], [3, 1], [3, 2]], 4);
const svg = (body, style = '') => `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64">${style}<defs>${colors}</defs>${back}${body}</svg>`;
fs.writeFileSync(path.join(root, 'src/BrainSpawn.Web/wwwroot/favicon.svg'), svg(`<g class="full">${full}</g><g class="small">${small}</g>`, '<style>.small{display:none}@media(max-width:32px){.full{display:none}.small{display:inline}}</style>'));
const browser = await chromium.launch(), page = await browser.newPage();
const draw = async (size, body) => { await page.setViewportSize({ width: size, height: size }); await page.setContent(`<style>*{margin:0}svg{display:block;width:${size}px;height:${size}px}</style>${svg(body)}`); return page.screenshot({ omitBackground: true }); };
const sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256], images = []; for (const s of sizes) images.push(await draw(s, s <= 32 ? small : full));
const head = Buffer.alloc(6 + 16 * sizes.length); head.writeUInt16LE(1, 2); head.writeUInt16LE(sizes.length, 4); let at = head.length;
sizes.forEach((s, i) => { const o = 6 + 16 * i; head[o] = head[o + 1] = s % 256; head.writeUInt16LE(1, o + 4); head.writeUInt16LE(32, o + 6); head.writeUInt32LE(images[i].length, o + 8); head.writeUInt32LE(at, o + 12); at += images[i].length; });
fs.writeFileSync(path.join(root, 'src/BrainSpawn.Desktop/app.ico'), Buffer.concat([head, ...images]));
if (process.argv[3]) { // to look at: each size as it is and enlarged, full and small, and the favicon as a browser shows it
  const olds = []; for (const s of [16, 20, 24, 32]) olds.push([s, await draw(s, full), await draw(s, small)]); const src = b => `data:image/png;base64,${b.toString('base64')}`, fav = 'data:image/svg+xml;base64,' + fs.readFileSync(path.join(root, 'src/BrainSpawn.Web/wwwroot/favicon.svg')).toString('base64');
  await page.setViewportSize({ width: 900, height: 640 }); await page.setContent(`<style>body{font:14px system-ui;margin:12px}div{display:flex;gap:14px;align-items:center;padding:10px}.d{background:#1e1e22;color:#fff}.z{image-rendering:pixelated}</style>` + ['', 'd'].map(c => `<div class="${c}">${olds.map(([s, f, k]) => `<span>${s}<br><img src="${src(f)}"> <img src="${src(k)}"><br><img class="z" width="80" src="${src(f)}"> <img class="z" width="80" src="${src(k)}"></span>`).join('')}</div><div class="${c}">favicon: ${[16, 28, 32, 48, 56, 128].map(s => `<img width="${s}" height="${s}" src="${fav}">`).join(' ')}</div>`).join('')); await page.screenshot({ path: process.argv[3] });
}
// For the website as an app: the icon with its round corners, and one that fills its square, because Android and iPhones cut their own shape out of it. What matters is in the middle 80 percent.
const web = path.join(root, 'src/BrainSpawn.Web/wwwroot/icons'); fs.mkdirSync(web, { recursive: true });
for (const s of [192, 512]) fs.writeFileSync(path.join(web, `icon-${s}.png`), await draw(s, full));
const filled = async (size, part) => { await page.setViewportSize({ width: size, height: size }); await page.setContent(`<style>*{margin:0}svg{display:block;width:${size}px;height:${size}px}</style><svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64"><defs>${colors}</defs><rect width="64" height="64" fill="url(#b)"/><g transform="translate(32 32) scale(${part}) translate(-32 -32)">${full}</g></svg>`); return page.screenshot(); };
fs.writeFileSync(path.join(web, 'icon-512-filled.png'), await filled(512, .76)); fs.writeFileSync(path.join(web, 'icon-180-filled.png'), await filled(180, .88));
await browser.close(); console.log(sizes.map((s, i) => `${s}: ${images[i].length}`).join(', '));
