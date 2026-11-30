// Assign only legal pool alternatives. Start with the original rolls; repair the
// flow imbalance at quota boundaries, so already-valid regions need no patches.
import { REGION_CELL_LABELS } from './region-cell-ranges.js';
import {
  hasTemplateCellRanges,
  repairStripCellTypes,
  templateCellRangeViolations,
} from './template-cell-ranges.js';

const keys = Object.keys(REGION_CELL_LABELS);
const category = (type) => (type === 'combat' ? 'battle' : keys.includes(type) && type !== 'battle' ? type : 'other');
const protectedTypes = new Set(['spawn', 'teleport', 'shop', 'rest']);

export function countRangeCells(cells) {
  const counts = { battle: 0, elite: 0, reward: 0, event: 0 };
  for (const { type } of cells) {
    const key = category(type);
    if (key !== 'other') counts[key]++;
    if (key === 'elite') counts.battle++;
  }
  return counts;
}

export function rangeViolations(counts, ranges) {
  return keys.filter((k) => counts[k] < (ranges?.[k]?.min ?? 0) || counts[k] > (ranges?.[k]?.max ?? Infinity));
}

function getStripRanges(stripRangesById, stripId) {
  if (!stripRangesById || !stripId) return null;
  const r = stripRangesById instanceof Map ? stripRangesById.get(stripId) : stripRangesById[stripId];
  return hasTemplateCellRanges(r) ? r : null;
}

function hasAnyRegionBounds(ranges) {
  return Boolean(ranges && Object.values(ranges).some((r) => (r?.min ?? 0) > 0 || r?.max != null));
}

function runLegacyRegionFlow(cells, ranges) {
  const counts = countRangeCells(cells);
  if (!rangeViolations(counts, ranges).length) return [];
  const graph = [], balance = [];
  const node = () => { graph.push([]); balance.push(0); return graph.length - 1; };
  const sink = node(), start = node(), end = node();
  const bins = Object.fromEntries([...keys, 'other'].map((k) => [k, node()]));
  const edge = (from, to, forward, reverse = 0) => {
    const a = { to, cap: forward, rev: graph[to].length };
    const b = { to: from, cap: reverse, rev: graph[from].length };
    graph[from].push(a); graph[to].push(b);
    return b;
  };
  const choices = [];
  for (const cell of cells) {
    if (cell.locked || protectedTypes.has(cell.type) || !cell.allowed?.includes(cell.type)) continue;
    const byBin = new Map([[category(cell.type), cell.type]]);
    for (const type of cell.allowed) if (!protectedTypes.has(type) && !byBin.has(category(type))) byBin.set(category(type), type);
    if (byBin.size <= 1) continue;
    const n = node();
    for (const [k, type] of byBin) {
      const current = type === cell.type;
      const flow = edge(n, bins[k], current ? 0 : 1, current ? 1 : 0);
      if (!current) choices.push({ index: cell.index, type, flow });
    }
  }
  for (const k of keys) {
    const from = bins[k], to = k === 'elite' ? bins.battle : sink;
    const lo = Math.min(cells.length, ranges?.[k]?.min ?? 0);
    const hi = Math.min(cells.length, ranges?.[k]?.max ?? cells.length);
    const initial = Math.max(lo, Math.min(hi, counts[k]));
    edge(from, to, hi - initial, initial - lo);
    balance[from] += counts[k] - initial; balance[to] -= counts[k] - initial;
  }
  const other = cells.length - counts.battle - counts.reward - counts.event;
  edge(bins.other, sink, cells.length - other, other);
  for (let i = 0; i < balance.length; i++) {
    if (balance[i] > 0) edge(start, i, balance[i]);
    if (balance[i] < 0) edge(i, end, -balance[i]);
  }
  for (;;) {
    const path = new Map([[start, null]]), queue = [start];
    for (let i = 0; i < queue.length && !path.has(end); i++) {
      const from = queue[i];
      for (const e of graph[from]) if (e.cap > 0 && !path.has(e.to)) {
        path.set(e.to, { from, e }); queue.push(e.to);
      }
    }
    if (!path.has(end)) break;
    let amount = Infinity;
    for (let p = path.get(end); p; p = path.get(p.from)) amount = Math.min(amount, p.e.cap);
    for (let p = path.get(end); p; p = path.get(p.from)) {
      p.e.cap -= amount; graph[p.e.to][p.e.rev].cap += amount;
    }
  }
  return choices.filter((c) => c.flow.cap > 0).map(({ index, type }) => ({ index, type, reason: 'cell-range' }));
}

function solveJointFlowOnce(cells, ranges, stripRangesById, { relaxByExempt = false, eliteOverrides = null } = {}) {
  const graph = [], balance = [];
  const node = () => { graph.push([]); balance.push(0); return graph.length - 1; };
  const sink = node(), start = node(), end = node();
  const regionBins = Object.fromEntries([...keys, 'other'].map((k) => [k, node()]));
  const edge = (from, to, forward, reverse = 0) => {
    const a = { to, cap: forward, rev: graph[to].length };
    const b = { to: from, cap: reverse, rev: graph[from].length };
    graph[from].push(a); graph[to].push(b);
    return b;
  };
  const regionHasEliteBound = ranges?.elite?.min != null || ranges?.elite?.max != null;

  const byStrip = new Map();
  for (const cell of cells) {
    const list = byStrip.get(cell.stripId) || [];
    list.push(cell);
    byStrip.set(cell.stripId, list);
  }

  const choices = [];
  const regionCounts = countRangeCells(cells);

  for (const [stripId, stripCells] of byStrip) {
    const sRanges = getStripRanges(stripRangesById, stripId);
    if (!sRanges) {
      for (const cell of stripCells) {
        if (cell.locked || cell.postProcessed || protectedTypes.has(cell.type) || !cell.allowed?.includes(cell.type)) continue;
        const byBin = new Map([[category(cell.type), cell.type]]);
        for (const type of cell.allowed) if (!protectedTypes.has(type) && !byBin.has(category(type))) byBin.set(category(type), type);
        if (byBin.size <= 1) continue;
        const n = node();
        for (const [k, type] of byBin) {
          const current = type === cell.type;
          const flow = edge(n, regionBins[k], current ? 0 : 1, current ? 1 : 0);
          if (!current) choices.push({ index: cell.index, type, flow });
        }
      }
      continue;
    }

    const active = stripCells.filter((c) => !c.postProcessed);
    const exemptCount = relaxByExempt ? stripCells.length - active.length : 0;
    const totalActive = active.length;

    const sTypes = new Set(['combat', 'elite']);
    for (const key of Object.keys(sRanges)) if (key !== 'battle') sTypes.add(key);
    for (const c of active) {
      sTypes.add(c.type);
      for (const t of c.allowed || []) if (!protectedTypes.has(t)) sTypes.add(t);
    }
    const stripTypeBins = new Map();
    for (const t of sTypes) stripTypeBins.set(t, node());

    const sCounts = {};
    for (const c of active) sCounts[c.type] = (sCounts[c.type] || 0) + 1;
    sCounts.battle = (sCounts.combat || 0) + (sCounts.elite || 0);

    for (const cell of active) {
      if (cell.locked || protectedTypes.has(cell.type) || !cell.allowed?.includes(cell.type)) continue;
      const opts = [...new Set(cell.allowed.filter((t) => !protectedTypes.has(t)))];
      if (!opts.includes(cell.type)) opts.unshift(cell.type);
      if (opts.length <= 1) continue;
      const n = node();
      for (const t of opts) {
        const current = t === cell.type;
        const flow = edge(n, stripTypeBins.get(t), current ? 0 : 1, current ? 1 : 0);
        if (!current) choices.push({ index: cell.index, type: t, flow });
      }
    }

    const connectBounded = (from, to, count, loRaw, hiRaw) => {
      const lo = Math.min(totalActive, Math.max(0, loRaw));
      const hi = Math.min(totalActive, Math.max(lo, hiRaw));
      const initial = Math.max(lo, Math.min(hi, count));
      edge(from, to, Math.max(0, hi - initial), Math.max(0, initial - lo));
      balance[from] += count - initial;
      balance[to] -= count - initial;
    };

    const sBound = (k) => {
      const b = sRanges[k];
      return {
        lo: b?.min != null ? Math.max(0, b.min - exemptCount) : 0,
        hi: b?.max != null ? b.max : totalActive,
      };
    };

    const stripHasBattleBound = sRanges.battle?.min != null || sRanges.battle?.max != null;
    if (stripHasBattleBound && !regionHasEliteBound) {
      const stripBattleBin = node();
      const cb = sBound('combat');
      const eb = sBound('elite');
      const bb = sBound('battle');
      connectBounded(stripTypeBins.get('combat'), stripBattleBin, sCounts.combat || 0, cb.lo, cb.hi);
      connectBounded(stripTypeBins.get('elite'), stripBattleBin, sCounts.elite || 0, eb.lo, eb.hi);
      connectBounded(stripBattleBin, regionBins.battle, sCounts.battle || 0, bb.lo, bb.hi);
    } else {
      const cb = sBound('combat');
      const eb = sBound('elite');
      const bb = sBound('battle');
      const override = eliteOverrides?.get(stripId);
      const eliteLo = override?.lo ?? eb.lo;
      const eliteHi = Math.min(override?.hi ?? eb.hi, bb.hi);
      const curElite = override?.targetElite ?? (sCounts.elite || 0);
      const combatLo = stripHasBattleBound ? Math.max(cb.lo, bb.lo - curElite) : cb.lo;
      const combatHi = stripHasBattleBound ? Math.min(cb.hi, Math.max(0, bb.hi - curElite)) : cb.hi;
      connectBounded(stripTypeBins.get('elite'), regionBins.elite, sCounts.elite || 0, eliteLo, eliteHi);
      connectBounded(stripTypeBins.get('combat'), regionBins.battle, sCounts.combat || 0, combatLo, combatHi);
    }

    for (const [t, bin] of stripTypeBins) {
      if (t === 'combat' || t === 'elite') continue;
      const b = sBound(t);
      const dest = regionBins[category(t)];
      connectBounded(bin, dest, sCounts[t] || 0, b.lo, b.hi);
    }
  }

  for (const k of keys) {
    const from = regionBins[k], to = k === 'elite' ? regionBins.battle : sink;
    const lo = Math.min(cells.length, ranges?.[k]?.min ?? 0);
    const hi = Math.min(cells.length, ranges?.[k]?.max ?? cells.length);
    const initial = Math.max(lo, Math.min(hi, regionCounts[k]));
    edge(from, to, Math.max(0, hi - initial), Math.max(0, initial - lo));
    balance[from] += regionCounts[k] - initial;
    balance[to] -= regionCounts[k] - initial;
  }
  const other = cells.length - regionCounts.battle - regionCounts.reward - regionCounts.event;
  edge(regionBins.other, sink, Math.max(0, cells.length - other), Math.max(0, other));
  for (let i = 0; i < balance.length; i++) {
    if (balance[i] > 0) edge(start, i, balance[i]);
    if (balance[i] < 0) edge(i, end, -balance[i]);
  }

  for (;;) {
    const path = new Map([[start, null]]), queue = [start];
    for (let i = 0; i < queue.length && !path.has(end); i++) {
      const from = queue[i];
      for (const e of graph[from]) if (e.cap > 0 && !path.has(e.to)) {
        path.set(e.to, { from, e }); queue.push(e.to);
      }
    }
    if (!path.has(end)) break;
    let amount = Infinity;
    for (let p = path.get(end); p; p = path.get(p.from)) amount = Math.min(amount, p.e.cap);
    for (let p = path.get(end); p; p = path.get(p.from)) {
      p.e.cap -= amount; graph[p.e.to][p.e.rev].cap += amount;
    }
  }

  const nextTypes = new Map(cells.map((c) => [c.index, c.type]));
  for (const c of choices) if (c.flow.cap > 0) nextTypes.set(c.index, c.type);
  const updated = cells.map((c) => ({ ...c, type: nextTypes.get(c.index) }));
  const rViol = rangeViolations(countRangeCells(updated), ranges);
  const sViols = [];
  for (const [stripId, stripCells] of byStrip) {
    const sRanges = getStripRanges(stripRangesById, stripId);
    if (!sRanges) continue;
    const uStrip = stripCells.map((c) => ({ ...c, type: nextTypes.get(c.index) }));
    const v = templateCellRangeViolations(uStrip, sRanges, { exemptCount: relaxByExempt ? null : 0 });
    if (v.length) sViols.push({ stripId, violations: v, cells: uStrip });
  }
  return {
    ok: rViol.length === 0 && sViols.length === 0,
    regionViolations: rViol,
    stripViolations: sViols,
    updated,
    patches: choices
      .filter((c) => c.flow.cap > 0)
      .map(({ index, type }) => ({ index, type, reason: hasAnyRegionBounds(ranges) ? 'cell-range' : 'template-cell-range' })),
  };
}

export function planRangePatches(snapshot, slot, ranges, stripRangesById = null) {
  const cells = snapshot.map((cell, index) => ({ ...cell, index })).filter((c) => c.region === slot);
  const hasRegion = hasAnyRegionBounds(ranges);
  const constrainedStrips = new Set();
  for (const c of cells) {
    if (getStripRanges(stripRangesById, c.stripId)) constrainedStrips.add(c.stripId);
  }

  // 无任何单模板约束时，走原区域最大流快速路径，零行为变化。
  if (constrainedStrips.size === 0) {
    return hasRegion ? runLegacyRegionFlow(cells, ranges) : [];
  }

  // 仅单模板有约束、区域无约束时，逐条带独立修补（先严格，若受后处理影响则按豁免重试）。
  if (!hasRegion) {
    const patches = [];
    const byStrip = new Map();
    for (const c of cells) {
      const list = byStrip.get(c.stripId) || [];
      list.push(c);
      byStrip.set(c.stripId, list);
    }
    for (const [stripId, stripCells] of byStrip) {
      const sRanges = getStripRanges(stripRangesById, stripId);
      if (!sRanges) continue;
      const entries = stripCells.map((c) => ({
        type: c.type,
        allowed: c.allowed || [c.type],
        locked: Boolean(c.locked || protectedTypes.has(c.type)),
        postProcessed: Boolean(c.postProcessed),
        protectedTypes,
      }));
      let res = repairStripCellTypes(entries, sRanges, { relaxByExempt: false });
      if (!res.ok && stripCells.some((c) => c.postProcessed)) {
        res = repairStripCellTypes(entries, sRanges, { relaxByExempt: true });
      }
      for (let i = 0; i < stripCells.length; i += 1) {
        if (res.types[i] !== stripCells[i].type) {
          patches.push({ index: stripCells[i].index, type: res.types[i], reason: 'template-cell-range' });
        }
      }
    }
    return patches;
  }

  // 同时存在区域约束与单模板约束：使用分层最大流联合求解。
  const runWithRelax = (relaxByExempt) => {
    let working = cells;
    let best = solveJointFlowOnce(working, ranges, stripRangesById, { relaxByExempt });
    if (best.ok) return best;
    const regionHasEliteBound = ranges?.elite?.min != null || ranges?.elite?.max != null;
    if (regionHasEliteBound && best.stripViolations.some((sv) => sv.violations.some((v) => v.key === 'battle'))) {
      const overrides = new Map();
      for (let iter = 0; iter < 4 && !best.ok; iter += 1) {
        working = best.updated;
        for (const sv of best.stripViolations) {
          const bv = sv.violations.find((v) => v.key === 'battle');
          if (!bv) continue;
          const curElite = sv.cells.filter((c) => !c.postProcessed && c.type === 'elite').length;
          const curOverride = overrides.get(sv.stripId) || {};
          if (bv.max != null && bv.actual > bv.max && curElite > 0) {
            overrides.set(sv.stripId, { ...curOverride, hi: curElite - 1, targetElite: curElite - 1 });
          } else if (bv.actual < bv.effectiveMin) {
            overrides.set(sv.stripId, { ...curOverride, targetElite: curElite });
          }
        }
        const next = solveJointFlowOnce(working, ranges, stripRangesById, { relaxByExempt, eliteOverrides: overrides });
        const diff = (x) => x.regionViolations.length + x.stripViolations.length;
        if (next.ok || diff(next) < diff(best)) {
          best = {
            ...next,
            patches: cells
              .map((orig, i) => (next.updated[i].type !== orig.type ? { index: orig.index, type: next.updated[i].type, reason: 'cell-range' } : null))
              .filter(Boolean),
          };
        }
      }
    }
    return best;
  };

  let solved = runWithRelax(false);
  if (!solved.ok && cells.some((c) => c.postProcessed)) {
    const relaxed = runWithRelax(true);
    if (relaxed.ok || (relaxed.regionViolations.length + relaxed.stripViolations.length) < (solved.regionViolations.length + solved.stripViolations.length)) {
      solved = relaxed;
    }
  }
  return solved.patches;
}
