// Generator for .circinus/mockups/rock-edge-fill.html. Re-run with node after editing.
// Textures: vanilla Rock_Atlas (Japester's Upscaled Textures, a straight upscale of vanilla),
// Soil (ReGrowth 2), AB_MountainTop (this mod). Downscaled copies live in ../tex/.
const fs = require('fs'), path = require('path');
const tex = f => 'data:' + (f.endsWith('.png') ? 'image/png' : 'image/jpeg') + ';base64,' +
  fs.readFileSync(path.join(__dirname, '..', 'tex', f)).toString('base64');
const C = 48, W = 9, H = 7, ATLAS = 512, TILE = 128, PAD = 16, DRAWN = 96, K = C / DRAWN;
const extent = [4, 5, 3, 3, 2, 3, 1];            // rock cells from the left, per row (row 0 = top)
const rock = (x, z) => {
  if (x < 0) return true;                        // map edge: vanilla links rock to it
  if (z < 0) return x < extent[0];               // mass continues above the view
  if (z >= H || x >= W) return false;
  return x < extent[z];
};
// Graphic_Linked: N=1 E=2 S=4 W=8, screen up = north.
const mask = (x, z) => (rock(x, z - 1) ? 1 : 0) | (rock(x + 1, z) ? 2 : 0) | (rock(x, z + 1) ? 4 : 0) | (rock(x - 1, z) ? 8 : 0);
// MaterialAtlasPool: offset ((i%4)*.25+1/32, (i/4)*.25+1/32), scale .1875, UV origin bottom-left.
const F = 200; // magnification so one atlas texel covers a whole filler quad
const texel = i => { const [px, py] = tilePos(i); return [px + 0.5 * DRAWN, py + 0.4 * DRAWN]; };
// Rendered as the solid colour of that texel: Chromium drops a 100x-magnified data-URL background.
const FLAT = 132; // Rock_Atlas grey at tile 15, sub-UV (0.5, 0.6), read off the texture
const flatBg = () => `rgb(${FLAT},${FLAT},${FLAT})`;
const tilePos = i => [(i % 4) * TILE + PAD, (3 - Math.floor(i / 4)) * TILE + PAD];
function rockSprites() {
  let s = '';
  for (let z = 0; z < H; z++) for (let x = 0; x < W; x++) {
    if (!rock(x, z)) continue;
    const [px, py] = tilePos(mask(x, z));
    s += `<i class="rk" style="left:${x * C}px;top:${z * C}px;background-position:${-px * K}px ${-py * K}px"></i>`;
    // Graphic_LinkedCornerFiller: a half-cell quad over the cell's OWN corner quarter wherever the
    // diagonal and both flanking cardinals link, shifted 0.09 cell north. All four UVs are (0.5,0.6) of
    // the sub-tile, so it is one flat texel of rock colour.
    for (const [dx, dz] of [[-1, 1], [-1, -1], [1, -1], [1, 1]]) {
      if (rock(x + dx, z + dz) && rock(x + dx, z) && rock(x, z + dz)) {
        const cx = (x + 0.5 + dx * 0.25) * C - C / 4, cz = (z + 0.5 + dz * 0.25) * C - C / 4 - 0.09 * C;
        s += `<i class="rk fill" style="left:${cx}px;top:${cz}px"></i>`;
      }
    }
  }
  return s;
}
// Sun shadow: every rock cell throws its footprint along the sun vector; drawn as one opaque
// union inside a translucent group so overlaps do not double-darken (vanilla's shader does not either).
function shadow(withRootFill) {
  const dx = 0.62 * C, dz = 0.28 * C;
  let r = '';
  for (let z = 0; z < H; z++) for (let x = 0; x < W; x++) {
    if (!rock(x, z)) continue;
    // Swept footprint: the cell plus its copy along the vector, joined.
    r += `<polygon points="${x*C},${z*C} ${(x+1)*C},${z*C} ${(x+1)*C+dx},${z*C+dz} ${(x+1)*C+dx},${(z+1)*C+dz} ${x*C+dx},${(z+1)*C+dz} ${x*C},${(z+1)*C}"/>`;
  }
  // Without the root fill, vanilla's shadow roots at the CELL OUTLINE but the sprite is inset,
  // so a strip of lit ground survives between sprite edge and shadow: cut the footprint cells out.
  let cut = '';
  if (!withRootFill) for (let z = 0; z < H; z++) for (let x = 0; x < W; x++)
    if (rock(x, z)) cut += `<rect x="${x*C}" y="${z*C}" width="${C}" height="${C}"/>`;
  return `<svg class="sh" width="${W*C}" height="${H*C}"><defs><mask id="m${withRootFill?1:0}">` +
    `<rect width="100%" height="100%" fill="#fff"/><g fill="#000">${cut}</g></mask></defs>` +
    `<g opacity=".42" fill="#1a1410" mask="url(#m${withRootFill?1:0})">${r}</g></svg>`;
}
function underRock(cls) {
  let s = '';
  for (let z = 0; z < H; z++) for (let x = 0; x < W; x++)
    if (rock(x, z)) s += `<i class="${cls}" style="left:${x*C}px;top:${z*C}px${cls==="u-rock"?"":`;background-position:${-x*C}px ${-z*C}px`}"></i>`;
  return s;
}
function scene({ ground, under, shade, rootFill }) {
  return `<div class="scene ${ground}">${under ? underRock(under) : ''}${shade ? shadow(rootFill) : ''}${rockSprites()}</div>`;
}
const panels = [
  { t: 'Surface, vanilla', tag: 'today', cls: '',
    s: { ground: 'g-soil', shade: true, rootFill: false },
    d: 'The sprite is inset from its cell, so a lit strip of soil shows between the rock and the shadow it casts.' },
  { t: 'Surface, Shadow Fix', tag: 'their mod', cls: '',
    s: { ground: 'g-soil', shade: true, rootFill: true },
    d: 'The cell under the sprite is painted in the shadow colour, so the shadow starts at the rock.' },
  { t: 'Sky level, today', tag: 'your screenshot', cls: 'is-bad',
    s: { ground: 'g-below', under: 'u-top' },
    d: 'The wall stands on AB_MountainTop, near-black stone. Its rounded corners show that, so every edge reads as a black outline with square notches.' },
  { t: 'Sky level, option A: the surface below', tag: 'recommended', cls: 'is-pick',
    s: { ground: 'g-below', under: 'u-below' },
    d: 'Under an edge wall, paint what the open cell beside it shows: the surface, seen from above. The corners open onto the drop, as vanilla rock opens onto the ground it stands in.' },
  { t: 'Sky level, option B: rock carries on', tag: '', cls: '',
    s: { ground: 'g-below', under: 'u-rock' },
    d: 'Under an edge wall, paint the flat rock colour vanilla\'s corner fillers use. The corners fill in with rock, so the edge squares off and the mountain reads as a solid block running down to the surface.' },
];
const html = `<!-- GENERATED by src/rock-edge-fill.gen.js. Edit that and re-run node. -->
<style>
.cmp,.rw-window{--atlas:url(${tex("rock_atlas.png")});--soil:url(${tex("soil.jpg")})}
.cmp{display:grid;grid-template-columns:repeat(auto-fill,minmax(${W*C+24}px,1fr));gap:10px}
.cmp .rw-window{padding:10px}
.cmp .rw-window.is-bad{outline:1px solid var(--rw-danger)}
.cmp .rw-window.is-pick{outline:1px solid var(--rw-good)}
.scene{position:relative;width:${W*C}px;height:${H*C}px;overflow:hidden;margin:6px 0}
.scene i{position:absolute;display:block}
.g-soil{background:var(--soil) 0 0/192px 192px}
.g-below{background:var(--soil) 0 0/192px 192px}
.g-below::before,.u-below::before{content:"";position:absolute;inset:0;background:rgba(8,10,16,.34)}
.g-below::before{z-index:0}
.u-top{width:${C}px;height:${C}px;background:url(${tex('mountaintop.png')}) 0 0/${C}px ${C}px;filter:brightness(.55)}
.u-below{width:${C}px;height:${C}px;background:var(--soil) 0 0/192px 192px}
.u-rock{width:${C}px;height:${C}px;background:${flatBg(15)};filter:url(#tintSand) brightness(.9)}
.sh{position:absolute;left:0;top:0;z-index:1}
.rk{width:${C}px;height:${C}px;z-index:2;background:var(--atlas) no-repeat;background-size:${ATLAS*K}px ${ATLAS*K}px;filter:url(#tintSand)}
.rk.fill{width:${C/2}px;height:${C/2}px;z-index:3;background:${flatBg(15)}}
.tag{float:right;font-size:11px}
</style>
<svg width="0" height="0" style="position:absolute"><filter id="tintSand" color-interpolation-filters="sRGB">
<feColorMatrix type="matrix" values=".494 0 0 0 0  0 .408 0 0 0  0 0 .369 0 0  0 0 0 1 0"/></filter></svg>
<div class="rw-window">
  <div class="rw-title">Rock edges: what shows under the rounded corners</div>
  <div class="rw-hint">Sandstone mountain edge, 48 px per cell. The rock is the real vanilla Rock_Atlas, drawn the way Graphic_Linked draws it (link mask per cell, corner fillers). Soil is ReGrowth 2's texture; the dark stone is this mod's AB_MountainTop. On sky levels the open cells show the surface below with the see-below dimming.</div>
</div>
<div class="cmp">
${panels.map(p => `<div class="rw-window ${p.cls}"><div class="rw-section">${p.t}<span class="tag rw-dim">${p.tag}</span></div>${scene(p.s)}<div class="rw-hint">${p.d}</div></div>`).join('\n')}
</div>`;
fs.writeFileSync(path.join(__dirname, '..', 'rock-edge-fill.html'), html);
console.log('wrote', html.length, 'bytes');
