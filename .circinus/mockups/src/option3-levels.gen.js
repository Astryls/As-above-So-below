// Generator for .circinus/mockups/option3-levels.html. Re-run with node after editing.
// Option 3 ("rock everywhere" on AB_MountainTop) across a whole tower: surface, level +1, level +2,
// each sky level classified the way ABSkyBandGen does it (mass projected from the band below,
// 8-way edge distance, meadow noise -> plateau when edgeDist >= 2, ledge within a terrace width,
// wall behind), so plateaus, their ground palette and their flora sit where the generator puts them.
// Air cells show the level below with the see-below dimming, recursively.
const fs = require('fs'), path = require('path');
const tex = f => 'data:' + (f.endsWith('.png') ? 'image/png' : 'image/jpeg') + ';base64,' +
  fs.readFileSync(path.join(__dirname, '..', 'tex', f)).toString('base64');
const C = 30, W = 26, H = 17, ATLAS = 512, TILE = 128, PAD = 16, DRAWN = 96, K = C / DRAWN;

// ---- deterministic noise -------------------------------------------------------------------
const hash = (x, z, s) => { let h = (x * 374761393 + z * 668265263 + s * 2147483647) | 0; h = (h ^ (h >>> 13)) * 1274126177 | 0; return ((h ^ (h >>> 16)) >>> 0) / 4294967296; };
const smooth = t => t * t * (3 - 2 * t);
function vnoise(x, z, sc, s) {
  const fx = x / sc, fz = z / sc, x0 = Math.floor(fx), z0 = Math.floor(fz), tx = smooth(fx - x0), tz = smooth(fz - z0);
  const a = hash(x0, z0, s), b = hash(x0 + 1, z0, s), c = hash(x0, z0 + 1, s), d = hash(x0 + 1, z0 + 1, s);
  return (a + (b - a) * tx) + ((c + (d - c) * tx) - (a + (b - a) * tx)) * tz;
}

// ---- the tower -----------------------------------------------------------------------------
const inb = (x, z) => x >= 0 && z >= 0 && x < W && z < H;
const G = [];                                         // G[level][z][x] = kind
// Surface: 'R' mountain rock, 'G' ground.
G[0] = [...Array(H)].map((_, z) => [...Array(W)].map((_, x) => {
  const dx = (x - 12.5) / 11.5, dz = (z - 8) / 7.4;
  return dx * dx + dz * dz + (vnoise(x, z, 4, 11) - 0.5) * 0.55 < 1 ? 'R' : 'G';
}));
const rockish = (L, x, z) => { const k = G[L][z][x]; return k === 'R' || k === 'W'; };
// Sky level L from level L-1: 'W' wall rock, 'E' ledge (AB_MountainTop), 'P' plateau, 'A' air.
function sky(L) {
  const mass = [...Array(H)].map((_, z) => [...Array(W)].map((_, x) => rockish(L - 1, x, z)));
  const ed = [...Array(H)].map(() => Array(W).fill(0)), q = [];
  for (let z = 0; z < H; z++) for (let x = 0; x < W; x++) if (!mass[z][x]) { ed[z][x] = 0; q.push([x, z]); } else ed[z][x] = 1e9;
  while (q.length) {
    const [x, z] = q.shift();
    for (let dz = -1; dz <= 1; dz++) for (let dx = -1; dx <= 1; dx++) {
      const nx = x + dx, nz = z + dz;
      if (inb(nx, nz) && ed[nz][nx] > ed[z][x] + 1) { ed[nz][nx] = ed[z][x] + 1; q.push([nx, nz]); }
    }
  }
  G[L] = [...Array(H)].map((_, z) => [...Array(W)].map((_, x) => {
    if (!mass[z][x]) return 'A';
    const open = vnoise(x, z, 4.5, 20 + L) > (L === 1 ? 0.6 : 0.5);
    if (open && ed[z][x] >= 2) return 'P';
    const terrace = 1 + (vnoise(x, z, 3, 40 + L) > 0.55 ? 1 : 0);
    return ed[z][x] <= terrace ? 'E' : 'W';
  }));
}
sky(1); sky(2);
const kind = (L, x, z) => inb(x, z) ? G[L][z][x] : 'OOB';

// ---- atlas drawing ---------------------------------------------------------------------------
const tilePos = i => [(i % 4) * TILE + PAD, (3 - Math.floor(i / 4)) * TILE + PAD];
const DIRS = [[0, -1, 1], [1, 0, 2], [0, 1, 4], [-1, 0, 8]];
function atlasCells(L, want, linked, cls) {
  let s = '';
  for (let z = 0; z < H; z++) for (let x = 0; x < W; x++) {
    if (!want(kind(L, x, z))) continue;
    let m = 0; for (const [dx, dz, b] of DIRS) if (linked(kind(L, x + dx, z + dz))) m |= b;
    const [px, py] = tilePos(m);
    s += `<i class="rk ${cls}" style="left:${x * C}px;top:${z * C}px;background-position:${-px * K}px ${-py * K}px"></i>`;
    for (const [dx, dz] of [[-1, 1], [-1, -1], [1, -1], [1, 1]]) {
      if (linked(kind(L, x + dx, z + dz)) && linked(kind(L, x + dx, z)) && linked(kind(L, x, z + dz))) {
        const cx = (x + 0.5 + dx * 0.25) * C - C / 4, cz = (z + 0.5 + dz * 0.25) * C - C / 4 - 0.09 * C;
        s += `<i class="rk fill ${cls}" style="left:${cx}px;top:${cz}px"></i>`;
      }
    }
  }
  return s;
}

// ---- foliage ---------------------------------------------------------------------------------
function tree(cx, cz, s, seed) {
  const r = s * 0.46, greens = ['#34502a', '#3f5d2c', '#4a6a31', '#2e4724'];
  let g = `<ellipse cx="${cx + r * 0.35}" cy="${cz + r * 0.45}" rx="${r * 1.05}" ry="${r * 0.7}" fill="rgba(0,0,0,.35)"/>`;
  for (let i = 0; i < 6; i++) {
    const a = hash(seed, i, 3) * 6.283, d = r * 0.45 * hash(seed, i, 4);
    g += `<circle cx="${cx + Math.cos(a) * d}" cy="${cz + Math.sin(a) * d - r * 0.2}" r="${r * (0.55 + 0.25 * hash(seed, i, 5))}" fill="${greens[i % 4]}"/>`;
  }
  g += `<circle cx="${cx - r * 0.25}" cy="${cz - r * 0.45}" r="${r * 0.28}" fill="#62823c" opacity=".8"/>`;
  return g;
}
const bush = (cx, cz, s) => `<ellipse cx="${cx + 2}" cy="${cz + 3}" rx="${s * .3}" ry="${s * .2}" fill="rgba(0,0,0,.3)"/><circle cx="${cx - s * .1}" cy="${cz}" r="${s * .22}" fill="#4f6b33"/><circle cx="${cx + s * .12}" cy="${cz - s * .05}" r="${s * .18}" fill="#5b7a3a"/>`;
function grass(cx, cz, seed) {
  let g = '';
  for (let i = 0; i < 4; i++) {
    const ox = (hash(seed, i, 7) - 0.5) * 8, lean = (hash(seed, i, 8) - 0.5) * 6;
    g += `<path d="M${cx + ox} ${cz + 4} q${lean * .3} -4 ${lean} -${6 + 4 * hash(seed, i, 9)}" stroke="${i % 2 ? '#6f8c3c' : '#5c7a33'}" stroke-width="1.4" fill="none" stroke-linecap="round"/>`;
  }
  return g;
}
function flora(L, onCell) {
  let g = '';
  for (let z = 0; z < H; z++) for (let x = 0; x < W; x++) {
    const k = kind(L, x, z), t = onCell(k, x, z); if (!t) continue;
    const h = hash(x, z, 90 + L), cx = (x + 0.5) * C, cz = (z + 0.5) * C;
    if (t === 'soil' && h > 0.8) g += tree(cx, cz, C * 1.25, x * 31 + z * 7 + L);
    else if (t === 'soil' && h > 0.35) g += grass(cx + (hash(x, z, 5) - .5) * C * .5, cz + (hash(x, z, 6) - .5) * C * .5, x * 13 + z);
    else if (t === 'gravel' && h > 0.82) g += bush(cx, cz, C);
  }
  return `<svg class="ov" width="${W * C}" height="${H * C}">${g}</svg>`;
}
// Plateau palette, ABSkyBandGen's thresholds: <.22 rough stone, <.40 gravel, else soil.
const plateauGround = (x, z, L) => { const n = vnoise(x, z, 3, 60 + L); return n < 0.22 ? 'rough' : n < 0.40 ? 'gravel' : 'soil'; };

// ---- one level, with everything below it showing through the air ---------------------------
function level(L, pid) {
  if (L === 0) {
    let s = `<div class="ground"></div>`;
    s += flora(0, k => k === 'G' ? 'soil' : null);
    s += atlasCells(0, k => k === 'R', k => k === 'R' || k === 'OOB', 'wall');
    return s;
  }
  let s = `<div class="stack">${level(L - 1, pid)}</div><div class="dim"></div>`;
  // Drop-off shadow ring on the air side.
  let sh = ''; for (let z = 0; z < H; z++) for (let x = 0; x < W; x++) if (kind(L, x, z) !== 'A') sh += `<rect x="${x * C}" y="${z * C}" width="${C}" height="${C}"/>`;
  s += `<svg class="ov" width="${W * C}" height="${H * C}"><g fill="#000" opacity=".6" filter="url(#dropBlur)">${sh}</g></svg>`;
  // Flat rock under the wall sprites (their rounded corners open onto the mountain top).
  for (let z = 0; z < H; z++) for (let x = 0; x < W; x++) if (kind(L, x, z) === 'W') s += `<i class="flat" style="left:${x * C}px;top:${z * C}px"></i>`;
  // OPTION 3: every AB_MountainTop cell gets the rock tile. Linked = mass, meadow, map edge.
  s += atlasCells(L, k => k === 'E', k => k !== 'A', 'ledge');
  // Plateau ground, faded over the rock at its rim (the cap layer's meadow fade fan).
  const id = `pm${pid}${L}`;
  let pr = { rough: '', gravel: '', soil: '' }, mk = '';
  for (let z = 0; z < H; z++) for (let x = 0; x < W; x++) if (kind(L, x, z) === 'P') {
    const r = `<rect x="${x * C}" y="${z * C}" width="${C}" height="${C}"/>`;
    pr[plateauGround(x, z, L)] += r; mk += r;
  }
  s += `<svg class="ov" width="${W * C}" height="${H * C}"><defs><mask id="${id}"><g fill="#fff" filter="url(#fadeBlur)">${mk}</g></mask></defs>` +
    `<g mask="url(#${id})"><g filter="url(#fadeBlur)"><g fill="url(#pSoil)">${pr.soil}</g><g fill="url(#pGravel)">${pr.gravel}</g><g fill="url(#pRough)">${pr.rough}</g></g></g></svg>`;
  s += flora(L, (k, x, z) => k === 'P' ? plateauGround(x, z, L) : null);
  // Standing rock: vanilla linking, rock to rock and the map edge only.
  s += atlasCells(L, k => k === 'W', k => k === 'W' || k === 'OOB', 'wall');
  return s;
}

const scene = (L, pid) => `<div class="scene">${level(L, pid)}</div>`;
const panels = [
  { L: 2, t: 'Level +2', d: 'The top. Its mass is only the standing rock of level +1, so the mountain tapers: two blocks, left and centre, with a small plateau and three trees at upper left and two one-cell hollows in the centre block. Everything else is level +1 seen through the air, dimmed one more step.' },
  { L: 1, t: 'Level +1', d: 'The mountain footprint from the surface. Plateau ground (soil, gravel, bare rough stone) with trees, grass and bushes; the mountain-top strip around it is the flat rock tile with the outline at the drop; standing rock behind. The plateau fades onto the strip with no line.' },
  { L: 0, t: 'Surface', d: 'Vanilla. The mountain every sky level is projected from.' },
];
const K3 = [42 / 132, 32 / 132, 20 / 132];
const html = `<!-- GENERATED by src/option3-levels.gen.js. Edit that and re-run node. -->
<style>
.o3 .rw-window{padding:10px;margin-bottom:10px}
.scene{position:relative;width:${W * C}px;height:${H * C}px;overflow:hidden;margin:6px 0}
.scene .stack,.scene .ground,.scene .dim{position:absolute;inset:0}
.scene i{position:absolute;display:block}
.scene .ov{position:absolute;left:0;top:0;pointer-events:none}
.ground{background:url(${tex('soil.jpg')}) 0 0/${C * 6}px ${C * 6}px;filter:brightness(.72)}
.dim{background:rgba(8,10,16,.34)}
.flat{width:${C}px;height:${C}px;background:rgb(42,32,20)}
.rk{width:${C}px;height:${C}px;background:url(${tex('rock_atlas.png')}) no-repeat;background-size:${ATLAS * K}px ${ATLAS * K}px;filter:url(#tintRock)}
.rk.fill{width:${C / 2}px;height:${C / 2}px;background:rgb(42,32,20);filter:none}
.tag{float:right;font-size:11px}
</style>
<svg width="0" height="0" style="position:absolute">
<defs>
<filter id="tintRock" color-interpolation-filters="sRGB"><feColorMatrix type="matrix" values="${K3[0].toFixed(3)} 0 0 0 0  0 ${K3[1].toFixed(3)} 0 0 0  0 0 ${K3[2].toFixed(3)} 0 0  0 0 0 1 0"/></filter>
<filter id="dropBlur" x="-10%" y="-10%" width="120%" height="120%"><feGaussianBlur stdDeviation="${C * 0.3}"/></filter>
<filter id="fadeBlur" x="-10%" y="-10%" width="120%" height="120%"><feGaussianBlur stdDeviation="${C * 0.16}"/></filter>
<filter id="grain" x="0" y="0" width="100%" height="100%"><feTurbulence type="fractalNoise" baseFrequency=".35" numOctaves="3" seed="4"/><feColorMatrix type="matrix" values="1 0 0 0 0  1 0 0 0 0  1 0 0 0 0  0 0 0 0 1"/></filter>
<pattern id="pSoil" patternUnits="userSpaceOnUse" width="${C * 6}" height="${C * 6}"><image href="${tex('soil.jpg')}" width="${C * 6}" height="${C * 6}"/><rect width="${C * 6}" height="${C * 6}" fill="#000" opacity=".28"/></pattern>
<pattern id="pRough" patternUnits="userSpaceOnUse" width="${1080 * C / 152}" height="${440 * C / 152}"><image href="${tex('rough_marble_m.png')}" width="${1080 * C / 152}" height="${440 * C / 152}"/></pattern>
<pattern id="pGravel" patternUnits="userSpaceOnUse" width="40" height="40"><rect width="40" height="40" fill="rgb(66,58,47)"/><circle cx="9.5" cy="21.8" r="1.3" fill="#4a4238"/><circle cx="25.0" cy="2.6" r="0.8" fill="#4a4238"/><circle cx="10.4" cy="9.4" r="2.2" fill="#4a4238"/><circle cx="21.6" cy="22.0" r="1.4" fill="#3f372d"/><circle cx="9.3" cy="6.1" r="2.1" fill="#4a4238"/><circle cx="29.7" cy="26.9" r="0.9" fill="#5d5347"/><circle cx="12.1" cy="1.2" r="2.0" fill="#4a4238"/><circle cx="23.8" cy="36.8" r="1.3" fill="#4a4238"/><circle cx="15.8" cy="32.0" r="1.4" fill="#3f372d"/><circle cx="35.2" cy="3.9" r="1.0" fill="#3f372d"/><circle cx="10.3" cy="26.9" r="1.9" fill="#6e6456"/><circle cx="16.8" cy="33.3" r="1.6" fill="#4a4238"/><circle cx="23.4" cy="36.2" r="1.8" fill="#5d5347"/><circle cx="34.3" cy="39.6" r="1.7" fill="#3f372d"/><circle cx="27.9" cy="13.1" r="1.6" fill="#5d5347"/><circle cx="28.6" cy="8.4" r="2.0" fill="#6e6456"/><circle cx="11.4" cy="2.5" r="2.0" fill="#4a4238"/><circle cx="3.5" cy="32.0" r="1.4" fill="#3f372d"/><circle cx="0.8" cy="17.1" r="1.4" fill="#5d5347"/><circle cx="1.8" cy="24.6" r="0.9" fill="#6e6456"/><circle cx="22.0" cy="36.9" r="1.2" fill="#3f372d"/><circle cx="39.9" cy="12.4" r="0.9" fill="#5d5347"/><circle cx="38.0" cy="38.9" r="1.2" fill="#6e6456"/><circle cx="6.2" cy="1.7" r="2.0" fill="#6e6456"/><circle cx="14.4" cy="5.5" r="2.0" fill="#4a4238"/><circle cx="18.4" cy="20.8" r="1.7" fill="#5d5347"/><circle cx="24.8" cy="37.6" r="1.5" fill="#4a4238"/><circle cx="25.4" cy="28.6" r="2.1" fill="#4a4238"/><circle cx="39.1" cy="20.8" r="1.6" fill="#5d5347"/><circle cx="31.5" cy="39.5" r="1.2" fill="#4a4238"/><circle cx="24.6" cy="25.3" r="0.9" fill="#6e6456"/><circle cx="18.7" cy="27.2" r="1.3" fill="#6e6456"/><circle cx="29.5" cy="0.9" r="0.9" fill="#5d5347"/><circle cx="38.5" cy="10.0" r="1.4" fill="#6e6456"/><circle cx="7.1" cy="7.4" r="1.9" fill="#6e6456"/><circle cx="12.0" cy="15.1" r="1.9" fill="#5d5347"/><circle cx="38.9" cy="27.3" r="1.0" fill="#3f372d"/><circle cx="26.1" cy="10.8" r="1.3" fill="#4a4238"/><circle cx="26.0" cy="3.9" r="1.6" fill="#6e6456"/><circle cx="27.0" cy="9.0" r="1.9" fill="#3f372d"/><circle cx="3.2" cy="29.7" r="1.1" fill="#4a4238"/><circle cx="10.8" cy="31.5" r="0.8" fill="#3f372d"/><circle cx="12.6" cy="33.4" r="1.6" fill="#6e6456"/><circle cx="13.6" cy="33.1" r="0.9" fill="#6e6456"/><circle cx="23.6" cy="16.9" r="1.5" fill="#6e6456"/><circle cx="18.6" cy="25.4" r="1.2" fill="#4a4238"/><circle cx="1.4" cy="16.5" r="1.1" fill="#4a4238"/><circle cx="37.7" cy="35.2" r="2.2" fill="#4a4238"/><circle cx="22.4" cy="39.4" r="1.8" fill="#5d5347"/><circle cx="29.8" cy="33.5" r="1.7" fill="#6e6456"/><circle cx="21.8" cy="35.6" r="2.0" fill="#6e6456"/><circle cx="4.8" cy="9.8" r="0.8" fill="#3f372d"/><circle cx="35.9" cy="36.0" r="1.6" fill="#5d5347"/><circle cx="19.2" cy="4.8" r="1.5" fill="#3f372d"/><circle cx="26.5" cy="21.0" r="1.4" fill="#5d5347"/><circle cx="13.7" cy="10.1" r="2.0" fill="#4a4238"/><circle cx="32.5" cy="2.5" r="1.1" fill="#5d5347"/><circle cx="21.4" cy="32.7" r="1.0" fill="#6e6456"/><circle cx="36.9" cy="32.2" r="2.0" fill="#5d5347"/><circle cx="19.5" cy="22.8" r="1.4" fill="#6e6456"/><circle cx="9.9" cy="24.7" r="1.5" fill="#5d5347"/><circle cx="18.9" cy="31.1" r="0.8" fill="#5d5347"/><circle cx="31.0" cy="1.8" r="0.9" fill="#4a4238"/><circle cx="39.0" cy="34.2" r="0.9" fill="#4a4238"/><circle cx="12.6" cy="12.6" r="1.3" fill="#4a4238"/><circle cx="23.5" cy="14.4" r="1.1" fill="#6e6456"/><circle cx="17.1" cy="5.1" r="0.8" fill="#4a4238"/><circle cx="31.8" cy="22.7" r="0.9" fill="#4a4238"/><circle cx="24.2" cy="31.3" r="1.3" fill="#5d5347"/><circle cx="24.9" cy="17.3" r="1.3" fill="#4a4238"/></pattern>
</defs></svg>
<div class="o3">
<div class="rw-window">
  <div class="rw-title">Option 3 across the tower: rock tile on every mountain-top cell</div>
  <div class="rw-hint">${W} x ${H} cells at ${C} px. Each sky level is classified the way the level generator does it: mass projected from the level below, ledge strip at least one cell wide, plateau where the meadow noise opens and the cell is two or more from the drop, standing rock behind. Plateau ground uses the generator's palette thresholds. Air shows the level below, dimmed once per level. Lighting matches the run #4 screenshot (hour 6).</div>
</div>
${panels.map((p, i) => `<div class="rw-window"><div class="rw-section">${p.t}<span class="tag rw-dim">option 3</span></div>${scene(p.L, 'p' + i)}<div class="rw-hint">${p.d}</div></div>`).join('\n')}
</div>`;
fs.writeFileSync(path.join(__dirname, '..', 'option3-levels.html'), html);
const count = L => { const c = {}; for (const r of G[L]) for (const k of r) c[k] = (c[k] || 0) + 1; return JSON.stringify(c); };
console.log('wrote', html.length, 'bytes', count(0), count(1), count(2));
