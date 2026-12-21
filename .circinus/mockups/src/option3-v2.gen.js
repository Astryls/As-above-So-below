// Generator for .circinus/mockups/option3-v2.html. Re-run with node after editing.
// Option 3 (rock tile on every AB_MountainTop cell) with the two fixes the operator asked for
// after option3-levels.html:
//   1. The plateau must not read as sunk below the rock. The mockup faded the plateau INWARD
//      (a blurred mask shrinking it), which is an inner shadow. The game's meadow fade is
//      vanilla's terrain fan, and that runs OUTWARD: the plateau cell stays full and its texture
//      fades out over the neighbouring rock cell. Modelled that way here.
//   2. The square shadow at rounded rim corners. The rim tile's rounded corners are transparent,
//      and what shows through them today is AB_MountainTop, a near-black terrain, while the drop
//      shadow starts at the cell line. Fixed by the root fill idea applied to ledge cells: under
//      each rim tile, draw what the open neighbour shows (the level below), at the drop shadow's
//      starting tone, so the shadow continues unbroken from the outline outward.
// Textures are Painterly Rim's (astryl.PainterlyRim), downscaled by .circinus/tools/pngscale.js
// into ../tex/pr/. Rock is Painterly Rim's Rock_Atlas tinted to vanilla Marble (132,135,132),
// the terrain textures untinted, as at noon.
const fs = require('fs'), path = require('path');
const tex = f => 'data:image/png;base64,' + fs.readFileSync(path.join(__dirname, '..', 'tex', 'pr', f)).toString('base64');
const C = 32, W = 26, H = 17;
const ATLAS = 256, TILE = 64, PAD = 8, DRAWN = 48, K = C / DRAWN;   // MaterialAtlasPool: 1/32 pad, .1875 scale
const TERR = C * 8;                                                 // one terrain texture repeat, in px
const MARBLE = [132, 135, 132].map(v => v / 255);
const FLAT = `rgb(${[132, 132, 132].map((v, i) => Math.round(v * MARBLE[i])).join(',')})`; // tile 15 texel x marble
const EDGE_SHADOWED = 195 / 255;                                    // the cap's drop fan starts here

// ---- deterministic noise -------------------------------------------------------------------
const hash = (x, z, s) => { let h = (x * 374761393 + z * 668265263 + s * 2147483647) | 0; h = (h ^ (h >>> 13)) * 1274126177 | 0; return ((h ^ (h >>> 16)) >>> 0) / 4294967296; };
const smooth = t => t * t * (3 - 2 * t);
function vnoise(x, z, sc, s) {
  const fx = x / sc, fz = z / sc, x0 = Math.floor(fx), z0 = Math.floor(fz), tx = smooth(fx - x0), tz = smooth(fz - z0);
  const a = hash(x0, z0, s), b = hash(x0 + 1, z0, s), c = hash(x0, z0 + 1, s), d = hash(x0 + 1, z0 + 1, s);
  return (a + (b - a) * tx) + ((c + (d - c) * tx) - (a + (b - a) * tx)) * tz;
}

// ---- the tower (same classification as option3-levels) --------------------------------------
const inb = (x, z) => x >= 0 && z >= 0 && x < W && z < H;
const G = [];
G[0] = [...Array(H)].map((_, z) => [...Array(W)].map((_, x) => {
  const dx = (x - 12.5) / 11.5, dz = (z - 8) / 7.4;
  return dx * dx + dz * dz + (vnoise(x, z, 4, 11) - 0.5) * 0.55 < 1 ? 'R' : 'G';
}));
const rockish = (L, x, z) => { const k = G[L][z][x]; return k === 'R' || k === 'W'; };
function sky(L) {
  const mass = [...Array(H)].map((_, z) => [...Array(W)].map((_, x) => rockish(L - 1, x, z)));
  const ed = [...Array(H)].map(() => Array(W).fill(1e9)), q = [];
  for (let z = 0; z < H; z++) for (let x = 0; x < W; x++) if (!mass[z][x]) { ed[z][x] = 0; q.push([x, z]); }
  while (q.length) {
    const [x, z] = q.shift();
    for (let dz = -1; dz <= 1; dz++) for (let dx = -1; dx <= 1; dx++) {
      const nx = x + dx, nz = z + dz;
      if (inb(nx, nz) && ed[nz][nx] > ed[z][x] + 1) { ed[nz][nx] = ed[z][x] + 1; q.push([nx, nz]); }
    }
  }
  G[L] = [...Array(H)].map((_, z) => [...Array(W)].map((_, x) => {
    if (!mass[z][x]) return 'A';
    if (vnoise(x, z, 4.5, 20 + L) > (L === 1 ? 0.6 : 0.5) && ed[z][x] >= 2) return 'P';
    const terrace = 1 + (vnoise(x, z, 3, 40 + L) > 0.55 ? 1 : 0);
    return ed[z][x] <= terrace ? 'E' : 'W';
  }));
}
sky(1); sky(2);
const kind = (L, x, z) => inb(x, z) ? G[L][z][x] : 'OOB';
const plateauGround = (x, z, L) => { const n = vnoise(x, z, 3, 60 + L); return n < 0.22 ? 'rough' : n < 0.40 ? 'gravel' : 'soil'; };
const groundTex = { soil: 'var(--soil)', gravel: 'var(--gravel)', rough: 'var(--rough)' };

// ---- atlas ---------------------------------------------------------------------------------
const tilePos = i => [(i % 4) * TILE + PAD, (3 - Math.floor(i / 4)) * TILE + PAD];
const DIRS = [[0, -1, 1], [1, 0, 2], [0, 1, 4], [-1, 0, 8]];
function atlasCells(L, want, linked) {
  let s = '';
  for (let z = 0; z < H; z++) for (let x = 0; x < W; x++) {
    if (!want(kind(L, x, z))) continue;
    let m = 0; for (const [dx, dz, b] of DIRS) if (linked(kind(L, x + dx, z + dz))) m |= b;
    const [px, py] = tilePos(m);
    s += `<i class="rk" style="left:${x * C}px;top:${z * C}px;background-position:${-px * K}px ${-py * K}px"></i>`;
    for (const [dx, dz] of [[-1, 1], [-1, -1], [1, -1], [1, 1]]) {
      if (linked(kind(L, x + dx, z + dz)) && linked(kind(L, x + dx, z)) && linked(kind(L, x, z + dz))) {
        const cx = (x + 0.5 + dx * 0.25) * C - C / 4, cz = (z + 0.5 + dz * 0.25) * C - C / 4 - 0.09 * C;
        s += `<i class="fill" style="left:${cx}px;top:${cz}px"></i>`;
      }
    }
  }
  return s;
}
const cellDiv = (cls, x, z, bg) => `<i class="${cls}" style="left:${x * C}px;top:${z * C}px${bg ? `;background-image:${bg};background-position:${-x * C}px ${-z * C}px` : ''}"></i>`;

// ---- plants (Painterly Rim sprites) ----------------------------------------------------------
function plants(L, pick) {
  const list = [];
  for (let z = 0; z < H; z++) for (let x = 0; x < W; x++) {
    const g = pick(kind(L, x, z), x, z); if (!g) continue;
    const h = hash(x, z, 90 + L);
    let spr = null, size = 0;
    if (g === 'soil' && h > 0.87) { spr = h > 0.935 ? 'oak_b' : 'oak_a'; size = 2.0; }
    else if (g === 'soil' && h > 0.3) { spr = h > 0.55 ? 'grass_a' : 'grass_b'; size = 0.95; }
    else if (g === 'gravel' && h > 0.8) { spr = 'bush_a'; size = 1.2; }
    if (!spr) continue;
    const jx = (hash(x, z, 5) - 0.5) * 0.3, jz = (hash(x, z, 6) - 0.5) * 0.3;
    list.push({ x, z, spr, size, jx, jz, flip: hash(x, z, 7) > 0.5 });
  }
  list.sort((a, b) => a.z - b.z);
  let s = '';
  for (const p of list) {
    const px = (p.x + 0.5 + p.jx) * C, pz = (p.z + 0.5 + p.jz) * C, sz = p.size * C;
    if (p.spr.startsWith('oak')) s += `<i class="pshadow" style="left:${px - sz * 0.32}px;top:${pz + sz * 0.02}px;width:${sz * 0.64}px;height:${sz * 0.26}px"></i>`;
    s += `<i class="plant" style="left:${px - sz / 2}px;top:${pz - sz * (p.spr.startsWith('oak') ? 0.78 : 0.62)}px;width:${sz}px;height:${sz}px;background-image:var(--${p.spr})${p.flip ? ';transform:scaleX(-1)' : ''}"></i>`;
  }
  return s;
}

// ---- one level ---------------------------------------------------------------------------------
let uid = 0;
function level(L) {
  if (L === 0) {
    let s = `<div class="full" style="background-image:var(--soil);background-size:${TERR}px ${TERR}px"></div>`;
    s += plants(0, k => k === 'G' ? 'soil' : null);
    s += atlasCells(0, k => k === 'R', k => k === 'R' || k === 'OOB');
    return s;
  }
  const id = ++uid;
  let s = `<div class="full">${level(L - 1)}</div><div class="full dim"></div>`;
  // FIX 2, drop shadow: flat EdgeShadowed tone under every mass cell's footprint (so the
  // rounded corners of the rim tiles show the level below at the fan's starting tone), then
  // vanilla's fan fading out over one cell of air. Built as one mask so overlaps never stack.
  let mass = '', grow = '';
  for (let z = 0; z < H; z++) for (let x = 0; x < W; x++) if (kind(L, x, z) !== 'A') {
    mass += `<rect x="${x * C}" y="${z * C}" width="${C}" height="${C}"/>`;
    grow += `<rect x="${x * C - C * 0.35}" y="${z * C - C * 0.35}" width="${C * 1.7}" height="${C * 1.7}"/>`;
  }
  s += `<svg class="ov" width="${W * C}" height="${H * C}"><defs><mask id="ds${id}"><g fill="#fff" filter="url(#fan)">${grow}</g><g fill="#fff">${mass}</g></mask></defs>` +
    `<rect width="100%" height="100%" fill="#000" opacity="${(1 - EDGE_SHADOWED).toFixed(3)}" mask="url(#ds${id})"/></svg>`;
  // Under standing rock: what its open neighbour shows (the existing root fill). A wall that
  // touches the plateau gets the plateau ground, otherwise the ledge's flat rock.
  for (let z = 0; z < H; z++) for (let x = 0; x < W; x++) if (kind(L, x, z) === 'W') {
    let g = null;
    for (const [dx, dz] of DIRS) if (kind(L, x + dx, z + dz) === 'P') { g = plateauGround(x + dx, z + dz, L); break; }
    s += g ? cellDiv('cell', x, z, groundTex[g]) : cellDiv('cell flat', x, z);
  }
  // OPTION 3: the rock tile on every mountain-top cell. Linked: mass, plateau, map edge.
  s += atlasCells(L, k => k === 'E', k => k !== 'A');
  // Plateau ground at full strength on its own cells...
  for (let z = 0; z < H; z++) for (let x = 0; x < W; x++) if (kind(L, x, z) === 'P') s += cellDiv('cell', x, z, groundTex[plateauGround(x, z, L)]);
  // ...and FIX 1: vanilla's terrain fan runs OUTWARD over the rock beside it.
  let fanRects = '';
  for (let z = 0; z < H; z++) for (let x = 0; x < W; x++) if (kind(L, x, z) === 'P') {
    const g = plateauGround(x, z, L);
    for (const [dx, dz] of DIRS) {
      const k = kind(L, x + dx, z + dz);
      // Onto rock (the cap's meadow fade), and between two plateau grounds (vanilla's own
      // terrain fan: every plateau terrain is natural + FadeRough, so the lower precedence one
      // fades under the higher; which one wins is approximated here by a fixed order).
      const order = { rough: 0, gravel: 1, soil: 2 };
      const other = k === 'P' ? plateauGround(x + dx, z + dz, L) : null;
      if (k !== 'E' && k !== 'W' && !(other && order[other] < order[g])) continue;
      const rx = dx === 0 ? x * C : (dx > 0 ? (x + 1) * C : x * C - C * 0.5), rz = dz === 0 ? z * C : (dz > 0 ? (z + 1) * C : z * C - C * 0.5);
      const w = dx === 0 ? C : C * 0.5, h = dz === 0 ? C : C * 0.5;
      const dir = dx > 0 ? 'to right' : dx < 0 ? 'to left' : dz > 0 ? 'to bottom' : 'to top';
      fanRects += `<i class="fan" style="left:${rx}px;top:${rz}px;width:${w}px;height:${h}px;background-image:${groundTex[g]};background-position:${-rx}px ${-rz}px;-webkit-mask-image:linear-gradient(${dir},#000,transparent);mask-image:linear-gradient(${dir},#000,transparent)"></i>`;
    }
  }
  s += fanRects;
  s += plants(L, (k, x, z) => k === 'P' ? plateauGround(x, z, L) : null);
  // Standing rock: vanilla linking (rock to rock and the map edge).
  s += atlasCells(L, k => k === 'W', k => k === 'W' || k === 'OOB');
  return s;
}

const panels = [
  { L: 2, t: 'Level +2', d: 'The top of the mountain: two small blocks with a pocket of plateau at upper left. The rim tiles meet the drop with the level below showing through their rounded corners, and the drop shadow runs out from the outline with no dark square behind it.' },
  { L: 1, t: 'Level +1', d: 'Plateau ground is drawn at full strength to its edge, and its texture fades out over the rock strip beside it, the way vanilla fades one terrain onto another. Nothing darkens the plateau side, so it reads level with the strip and the standing rock reads as higher.' },
  { L: 0, t: 'Surface', d: 'Vanilla, with Painterly Rim. The mountain every sky level is projected from.' },
];
const t = n => `url(${tex(n)})`;
const html = `<!-- GENERATED by src/option3-v2.gen.js. Edit that and re-run node. -->
<style>
.o3v{--soil:${t('soil.png')};--gravel:${t('gravel.png')};--rough:${t('roughstone_marble.png')};--atlas:${t('rock_atlas.png')};
  --oak_a:${t('oak_a.png')};--oak_b:${t('oak_b.png')};--grass_a:${t('grass_a.png')};--grass_b:${t('grass_b.png')};--bush_a:${t('bush_a.png')}}
.o3v .rw-window{padding:10px;margin-bottom:10px}
.scene{position:relative;width:${W * C}px;height:${H * C}px;overflow:hidden;margin:6px 0}
.scene .full{position:absolute;inset:0}
.scene .dim{background:rgba(8,10,16,.34)}
.scene i{position:absolute;display:block}
.scene .ov{position:absolute;left:0;top:0}
.cell{width:${C}px;height:${C}px;background-size:${TERR}px ${TERR}px}
.cell.flat{background:${FLAT}}
.fan{background-size:${TERR}px ${TERR}px}
.rk{width:${C}px;height:${C}px;background:var(--atlas) no-repeat;background-size:${ATLAS * K}px ${ATLAS * K}px;filter:url(#marble)}
.fill{width:${C / 2}px;height:${C / 2}px;background:${FLAT}}
.plant{background-size:100% 100%;background-repeat:no-repeat}
.pshadow{border-radius:50%;background:rgba(0,0,0,.28);filter:blur(2px)}
.tag{float:right;font-size:11px}
.o3v .rough-note{margin-top:4px}
</style>
<svg width="0" height="0" style="position:absolute"><defs>
<filter id="marble" color-interpolation-filters="sRGB"><feColorMatrix type="matrix" values="${MARBLE[0].toFixed(3)} 0 0 0 0  0 ${MARBLE[1].toFixed(3)} 0 0 0  0 0 ${MARBLE[2].toFixed(3)} 0 0  0 0 0 1 0"/></filter>
<filter id="fan" x="-10%" y="-10%" width="120%" height="120%"><feGaussianBlur stdDeviation="${C * 0.3}"/></filter>
</defs></svg>
<div class="o3v">
<div class="rw-window">
  <div class="rw-title">Option 3, fixed: flat rock strip, plateau on top, no square shadows</div>
  <div class="rw-hint">${W} x ${H} cells at ${C} px, noon. Textures are Painterly Rim: Rock_Atlas tinted to vanilla marble, Soil, Gravel and RoughStone tinted to marble as the game tints a rock's rough terrain (the plateau's bare stone patches), oak, grass and bush sprites. Each sky level is laid out the way the level generator does it, and open air shows the level below, dimmed once per level.</div>
</div>
${panels.map(p => `<div class="rw-window"><div class="rw-section">${p.t}<span class="tag rw-dim">option 3, fixed</span></div><div class="scene">${level(p.L)}</div><div class="rw-hint">${p.d}</div></div>`).join('\n')}
</div>`;
fs.writeFileSync(path.join(__dirname, '..', 'option3-v2.html'), html);
console.log('wrote', html.length, 'bytes');
