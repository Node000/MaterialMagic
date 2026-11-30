// Deterministic matching over a snapshot; never mutate templates or consume floor RNG.
const kinds = ['shop', 'rest'];
const fallback = ['reward', 'event', 'combat', 'empty'];
const protectedTypes = new Set(['spawn', 'teleport', ...kinds]);

export function regionGuaranteeMinimum(g, local, type) {
  return Math.max(g?.[type === 'shop' ? 'perRegionShopMin' : 'perRegionRestMin'] || 0, local?.[type + 'Min'] || 0);
}

export function planCellGuarantees(cells, regionCount, g = {}, localGuarantees = [], stripRangesById = null) {
  const demands = [], owner = new Map(), placed = new Map();
  const regions = Array.from({ length: regionCount }, (_, i) => i);
  const target = (region, type) => region < 0 ? (g[type + 'Min'] || 0) : regionGuaranteeMinimum(g, localGuarantees[region], type);
  const within = (c, region) => region < 0 || c.region === region;
  const existing = Object.fromEntries(kinds.map(type => [type, cells.filter(c => c.type === type)]));
  const count = (region, type) => existing[type].filter(c => within(c, region)).length;
  function append(region, type, n) {
    for (let i = 0; i < n; i++) demands.push({region, type});
  }
  for (const region of regions) for (const type of kinds) append(region, type, target(region, type) - count(region, type));
  for (const type of kinds) append(-1, type, target(-1, type) - count(-1, type) - demands.filter(d => d.type === type).length);

  const emptyRooms = new Set(), nonempty = new Set();
  for (const c of cells) {
    if (c.type !== 'empty') nonempty.add(c.stripId);
    if (c.normal && c.rolledType === 'empty' && c.allowed?.includes('empty') && c.allowed.some(t => t !== 'empty')) emptyRooms.add(c.stripId);
  }
  for (const id of nonempty) emptyRooms.delete(id);
  const legal = (c, type) => c.allowed?.length >= 2 && c.allowed.includes(type);
  const getStripRanges = (stripId) => (stripRangesById instanceof Map ? stripRangesById.get(stripId) : stripRangesById?.[stripId]) || null;
  function augment(d, ceiling, seen) {
    const {region,type} = demands[d];
    const filled = new Set(), peers = [...existing[type]];
    const stripPlacedOfType = new Map();
    for (const [other, i] of placed) if (other !== d) {
      filled.add(cells[i].stripId);
      if (demands[other].type === type) {
        peers.push(cells[i]);
        stripPlacedOfType.set(cells[i].stripId, (stripPlacedOfType.get(cells[i].stripId) || 0) + 1);
      }
    }
    const options = [];
    cells.forEach((c, i) => {
      if (seen.has(i) || c.locked || protectedTypes.has(c.type) || !within(c, region)) return;
      if (c.poolOnly && !legal(c, type)) return;
      const sRanges = getStripRanges(c.stripId);
      if (sRanges?.[type]?.max != null) {
        const curInStrip = existing[type].filter(x => x.stripId === c.stripId && !x.postProcessed).length + (stripPlacedOfType.get(c.stripId) || 0);
        if (curInStrip + 1 > sRanges[type].max) return;
      }
      const f = fallback.indexOf(c.type);
      const tier = legal(c, type) ? (emptyRooms.has(c.stripId) && !filled.has(c.stripId) ? 0 : 1) : f < 0 ? Infinity : f + 2;
      if (tier > ceiling) return;
      const distance = peers.length ? Math.min(...peers.map(p => Math.abs(p.x-c.x) + Math.abs(p.y-c.y))) : 0;
      options.push({i, tier, distance, occupied: owner.has(i) ? 1 : 0, x:c.x, y:c.y});
    });
    options.sort((a,b) => a.tier-b.tier || a.occupied-b.occupied || b.distance-a.distance || a.x-b.x || a.y-b.y);
    for (const {i} of options) {
      if (seen.has(i)) continue;
      seen.add(i);
      if (!owner.has(i) || augment(owner.get(i), ceiling, seen)) {
        owner.set(i,d); placed.set(d,i); return true;
      }
    }
    return false;
  }
  function match(first = 0) {
    for (let tier=1; tier<=5; tier++) for (let d=first; d<demands.length; d++) {
      if (!placed.has(d)) augment(d,tier,new Set());
    }
  }
  match();
  // An impossible local quota must not prevent an achievable whole-floor minimum.
  const previousLength = demands.length;
  for (const type of kinds) append(-1,type,target(-1,type)-count(-1,type)-[...placed.keys()].filter(d=>demands[d].type===type).length);
  if (previousLength < demands.length) match(previousLength);

  const patches = [], used = new Set(), shortfalls = [];
  demands.forEach(({type}, d) => {
    if (!placed.has(d)) return;
    const index = placed.get(d), c = cells[index];
    const reason = !legal(c,type) ? 'fallback' : emptyRooms.has(c.stripId) && !used.has(c.stripId) ? 'empty-room' : 'template';
    patches.push({index,type,reason}); used.add(c.stripId);
  });
  for (const region of [...regions,-1]) for (const type of kinds) {
    const missing = target(region,type)-count(region,type)-patches.filter(p => p.type===type && within(cells[p.index],region)).length;
    if (missing>0) shortfalls.push({region,type,count:missing});
  }
  return {patches, shortfalls};
}
