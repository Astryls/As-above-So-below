// Generator for .circinus/mockups/ledge-rim.html. Re-run with node after editing.
// Question: how should the mountain cap draw a sky-level LEDGE (bare AB_MountainTop, walkable)
// where it meets open air? Today the rim cells get an opaque rock-atlas tile and the cells behind
// them get the rough-stone field, and the two meet on the cell grid (run #4 probe, cell (4,476)).
// Textures: Rock_Atlas (Japester upscale of vanilla), rough marble cropped from the run #4
// screenshot (so it carries that frame's lighting), ReGrowth soil for the surface below.
const fs = require('fs'), path = require('path');
const tex = f => 'data:' + (f.endsWith('.png') ? 'image/png' : 'image/jpeg') + ';base64,' +
  fs.readFileSync(path.join(__dirname, '..', 'tex', f)).toString('base64');
const C = 52, W = 9, H = 7, ATLAS = 512, TILE = 128, PAD = 16, DRAWN = 96, K = C / DRAWN;
// Rough marble crop: 540x220 at ~152 px per cell in game, mirrored 2x2 so it repeats without seams.
const RM = C / 152, RMW = 1080 * RM, RMH = 440 * RM;
const extent = [8, 7, 6, 6, 4, 3, 2];            // ledge cells from the left, per row (row 0 = top)
const ledge = (x, z) => {
  if (x < 0) return true;                        // map edge links
  if (z < 0) return x < extent[0];
  if (z >= H || x >= W) return false;
  return x < extent[z];
};
// The cap's Linked(): mass continues there. N=1 E=2 S=4 W=8, screen up = north.
const mask = (x, z) => (ledge(x, z - 1) ? 1 : 0) | (ledge(x + 1, z) ? 2 : 0) | (ledge(x, z + 1) ? 4 : 0) | (ledge(x - 1, z) ? 8 : 0);
const tilePos = i => [(i % 4) * TILE + PAD, (3 - Math.floor(i / 4)) * TILE + PAD];
// Flat interior measured in game at this hour: (42,32,20); the atlas interior is grey 132.
const TINT = [42 / 132, 32 / 132, 20 / 132];
const FLAT = 'rgb(42,32,20)';

const cells = f => { let s = ''; for (let z = 0; z < H; z++) for (let x = 0; x < W; x++) if (ledge(x, z)) s += f(x, z); return s; };
const at = (x, z) => `left:${x * C}px;top:${z * C}px`;
const field = () => cells((x, z) => `<i class="fld" style="${at(x, z)};background-position:${-x * C}px ${-z * C}px"></i>`);
const tileStyle = (x, z, m) => { const [px, py] = tilePos(m); return `${at(x, z)};background-position:${-px * K}px ${-py * K}px`; };
function fillers(x, z) {
  let s = '';
  for (const [dx, dz] of [[-1, 1], [-1, -1], [1, -1], [1, 1]]) {
    if (ledge(x + dx, z + dz) && ledge(x + dx, z) && ledge(x, z + dz)) {
      const cx = (x + 0.5 + dx * 0.25) * C - C / 4, cz = (z + 0.5 + dz * 0.25) * C - C / 4 - 0.09 * C;
      s += `<i class="rk fill" style="left:${cx}px;top:${cz}px"></i>`;
    }
  }
  return s;
}
// Whole atlas tile on a cell (today on rim cells; option 3 on every cell).
const wholeTile = (x, z) => `<i class="rk" style="${tileStyle(x, z, mask(x, z))}"></i>` + fillers(x, z);
// Option 1: only the band of the tile along each side that faces air: the lip and outline.
// Per side, because the atlas is drawn in top-down perspective: only the SOUTH side carries the
// pale rock face; north, east and west are the black outline with a thin lip. Fractions of a cell.
const RIM = { 1: 0.14, 2: 0.13, 4: 0.34, 8: 0.13 };
function rimOnly(x, z) {
  const m = mask(x, z); let s = '';
  const k = b => (100 - RIM[b] * 100).toFixed(0);
  const band = { 1: `inset(0 0 ${k(1)}% 0)`, 2: `inset(0 0 0 ${k(2)}%)`,
    4: `inset(${k(4)}% 0 0 0)`, 8: `inset(0 ${k(8)}% 0 0)` };
  // The band's inner edge fades out over its inner half, so the lip dissolves into the stone
  // instead of stopping on a straight line. In game: the atlas sub-material cloned onto a
  // transparent shader, vertex alpha 0 on the band's inner edge.
  const dir = { 1: 'to bottom', 2: 'to left', 4: 'to top', 8: 'to right' };
  const fade = b => { const e = RIM[b] * 100, h = e * 0.5; const from = { 1: 0, 2: 100 - e, 4: 100 - e, 8: 0 }[b];
    const lo = b === 1 || b === 8 ? [from + e - h, from + e] : [100 - e + h, 100 - e];
    return `linear-gradient(${dir[b]},#000 ${b === 1 || b === 8 ? lo[0] : 100 - lo[0]}%,transparent ${b === 1 || b === 8 ? lo[1] : 100 - lo[1]}%)`; };
  for (const bit of [1, 2, 4, 8]) if (!(m & bit)) {
    const f = fade(bit);
    s += `<i class="rk" style="${tileStyle(x, z, m)};clip-path:${band[bit]};-webkit-mask-image:${f};mask-image:${f}"></i>`;
  }
  return s;
}
// Drop-off shadow on the air side of the rim: the cap's EdgeShadow ring, in every panel.
function dropShadow() {
  let r = ''; cells((x, z) => { r += `<rect x="${x * C}" y="${z * C}" width="${C}" height="${C}"/>`; return ''; });
  return `<svg class="sh" width="${W * C}" height="${H * C}"><defs><filter id="blur"><feGaussianBlur stdDeviation="${C * 0.28}"/></filter></defs>` +
    `<g fill="#000" opacity=".6" filter="url(#blur)">${r}</g></svg>`;
}
function scene(kind) {
  let top = '';
  if (kind === 'today') top = cells((x, z) => mask(x, z) === 15 ? '' : wholeTile(x, z));
  if (kind === 'rim') top = cells(rimOnly);
  if (kind === 'rock') top = cells(wholeTile);
  return `<div class="scene">${dropShadow()}${kind === 'rock' ? '' : field()}${top}</div>`;
}
const panels = [
  { t: 'Today', tag: 'run #4', cls: 'is-bad', k: 'today',
    d: 'Rim cells get the whole rock tile, flat dark middle included. The cells behind them get rough stone. The two meet on the cell grid, which is the square pattern.' },
  { t: 'Option 1: rough stone, rock rim', tag: 'recommended', cls: 'is-pick', k: 'rim',
    d: 'Every ledge cell shows rough stone. Only the band of the tile facing the drop is drawn: the lip and the black outline, fading into the stone on its inner side so there is no straight line. The top reads as one surface ending in a rock edge.' },
  { t: 'Option 2: rough stone, no rim', tag: '', cls: '', k: 'none',
    d: 'Rough stone everywhere. The drop is marked only by the soft shadow on the air side. Cleanest, but the edge is harder to see at a distance.' },
  { t: 'Option 3: rock everywhere', tag: '', cls: '', k: 'rock',
    d: 'Every ledge cell gets the rock tile, the fully linked one inside. One flat colour with an outline at the drop. No seams, but walkable ground now looks like standing rock.' },
];
const html = `<!-- GENERATED by src/ledge-rim.gen.js. Edit that and re-run node. -->
<style>
.cmp{display:grid;grid-template-columns:repeat(auto-fill,minmax(${W * C + 24}px,1fr));gap:10px}
.cmp .rw-window{padding:10px}
.cmp .rw-window.is-bad{outline:1px solid var(--rw-danger)}
.cmp .rw-window.is-pick{outline:1px solid var(--rw-good)}
.scene{position:relative;width:${W * C}px;height:${H * C}px;overflow:hidden;margin:6px 0;
  background:url(${tex('soil.jpg')}) 0 0/208px 208px}
.scene::before{content:"";position:absolute;inset:0;background:rgba(8,10,16,.34)}
.scene i{position:absolute;display:block}
.sh{position:absolute;left:0;top:0}
.fld{width:${C}px;height:${C}px;background-image:url(${tex('rough_marble_m.png')});background-size:${RMW}px ${RMH}px}
.rk{width:${C}px;height:${C}px;background:url(${tex('rock_atlas.png')}) no-repeat;background-size:${ATLAS * K}px ${ATLAS * K}px;filter:url(#tintRim)}
.rk.fill{width:${C / 2}px;height:${C / 2}px;background:${FLAT};filter:none}
.tag{float:right;font-size:11px}
</style>
<svg width="0" height="0" style="position:absolute"><filter id="tintRim" color-interpolation-filters="sRGB">
<feColorMatrix type="matrix" values="${TINT[0].toFixed(3)} 0 0 0 0  0 ${TINT[1].toFixed(3)} 0 0 0  0 0 ${TINT[2].toFixed(3)} 0 0  0 0 0 1 0"/></filter></svg>
<div class="rw-window">
  <div class="rw-title">Sky-level ledge rim: how the mountain top meets the drop</div>
  <div class="rw-hint">Bare mountain top (walkable) at upper left, open air showing the surface below at lower right, ${C} px per cell. Rock tiles are the real Rock_Atlas picked by link mask the way the cap layer picks them, tinted to the colour measured in run #4. The rough marble is cropped from the same screenshot. The soft shadow on the air side is the cap's existing drop-off ring and is the same in every panel.</div>
</div>
<div class="cmp">
${panels.map(p => `<div class="rw-window ${p.cls}"><div class="rw-section">${p.t}<span class="tag rw-dim">${p.tag}</span></div>${scene(p.k)}<div class="rw-hint">${p.d}</div></div>`).join('\n')}
</div>`;
fs.writeFileSync(path.join(__dirname, '..', 'ledge-rim.html'), html);
console.log('wrote', html.length, 'bytes');
