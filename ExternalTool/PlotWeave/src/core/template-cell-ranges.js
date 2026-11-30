/**
 * 单模板级地块类型上下限（template.cellRanges）。
 *
 * - 支持聚合键 `battle`（普通战斗 + 精英）及所有非结构单类型（排除 spawn / teleport）；
 * - 留空或无有效边界时不序列化，保持 v3 模板库向后兼容；
 * - 提供静态联合可行性校验（残量网络最大流，多项式时间无指数爆炸）；
 * - 提供单条带受限加权抽样（无偏快速路径 + 残量网络最小修补兜底）；
 * - 支持后处理豁免（被传送格/入口点等后处理改写的格子标记 postProcessed，豁免其导致的下限缺口且不计入上限）。
 */

import { DEFAULT_CELL_TYPES } from './constants.js';

const isObject = (v) => v !== null && typeof v === 'object' && !Array.isArray(v);
export const TEMPLATE_RANGE_EXCLUDED = new Set(['spawn', 'teleport']);
export const TEMPLATE_RANGE_PREFERRED_ORDER = ['battle', 'combat', 'elite', 'reward', 'event', 'shop', 'rest', 'empty'];

function toTypeMap(cellTypes) {
  if (cellTypes instanceof Map) return cellTypes;
  const list = Array.isArray(cellTypes) && cellTypes.length ? cellTypes : DEFAULT_CELL_TYPES;
  return new Map(list.map((ct) => [ct.id, ct]));
}

export function isTemplateCellRangeKey(key, cellTypes = DEFAULT_CELL_TYPES) {
  if (key === 'battle') return true;
  if (TEMPLATE_RANGE_EXCLUDED.has(key)) return false;
  return toTypeMap(cellTypes).has(key);
}

export function templateRangeLabel(key, cellTypes = DEFAULT_CELL_TYPES) {
  if (key === 'battle') return '战斗总数（含精英）';
  const def = toTypeMap(cellTypes).get(key);
  if (key === 'empty') return def?.name || '空通道';
  return def?.name || key;
}

export function orderedTemplateRangeKeys(cellTypes = DEFAULT_CELL_TYPES) {
  const tMap = toTypeMap(cellTypes);
  const result = [];
  const seen = new Set();
  for (const key of TEMPLATE_RANGE_PREFERRED_ORDER) {
    if (isTemplateCellRangeKey(key, tMap)) {
      result.push(key);
      seen.add(key);
    }
  }
  for (const id of tMap.keys()) {
    if (!seen.has(id) && isTemplateCellRangeKey(id, tMap)) {
      result.push(id);
      seen.add(id);
    }
  }
  return result;
}

export function hasTemplateCellRanges(ranges) {
  return isObject(ranges) && Object.values(ranges).some((row) => row && (row.min != null || row.max != null));
}

function normalizeBoundValue(val) {
  if (val === null || val === undefined || val === '') return null;
  const n = Number(val);
  return Number.isFinite(n) ? n : NaN;
}

export function normalizeTemplateCellRanges(raw, cellTypes = DEFAULT_CELL_TYPES, { strict = false } = {}) {
  if (raw == null) return undefined;
  const tMap = toTypeMap(cellTypes);
  if (!isObject(raw)) {
    if (strict) throw new Error('单模板地块范围必须是对象。');
    return undefined;
  }
  const result = {};
  for (const [key, row] of Object.entries(raw)) {
    if (row == null) continue;
    if (!isTemplateCellRangeKey(key, tMap)) {
      if (strict) throw new Error(`单模板地块范围包含未知或不支持的类型：${key}`);
      result[key] = row;
      continue;
    }
    if (!isObject(row) || Object.keys(row).some((k) => k !== 'min' && k !== 'max')) {
      if (strict) throw new Error(`单模板「${templateRangeLabel(key, tMap)}」范围格式错误。`);
      result[key] = row;
      continue;
    }
    const min = normalizeBoundValue(row.min);
    const max = normalizeBoundValue(row.max);
    if (strict) {
      for (const n of [min, max]) {
        if (n !== null && (!Number.isSafeInteger(n) || n < 0)) {
          throw new Error(`单模板「${templateRangeLabel(key, tMap)}」上下限必须是非负整数。`);
        }
      }
      if (min !== null && max !== null && min > max) {
        throw new Error(`单模板「${templateRangeLabel(key, tMap)}」下限不能大于上限。`);
      }
    }
    if (min !== null || max !== null) {
      result[key] = { min, max };
    }
  }
  if (strict) {
    const b = result.battle;
    const c = result.combat;
    const e = result.elite;
    if (b?.max != null && (c?.min ?? 0) + (e?.min ?? 0) > b.max) {
      throw new Error('单模板普通战斗与精英下限之和不能大于战斗总数上限。');
    }
    if (b?.min != null && c?.max != null && e?.max != null && b.min > c.max + e.max) {
      throw new Error('单模板战斗总数下限不能大于普通战斗与精英上限之和。');
    }
  }
  return Object.keys(result).length ? result : undefined;
}

function cellAllowedTypes(cell) {
  const pool = Array.isArray(cell?.typePool) ? cell.typePool : [];
  if (pool.length >= 2) {
    const allowed = [...new Set(pool.filter((p) => Number(p.weight) > 0).map((p) => p.type))];
    if (allowed.length) return allowed;
  }
  return [cell?.type || 'empty'];
}

function matchesKey(type, key) {
  if (key === 'battle') return type === 'combat' || type === 'elite';
  return type === key;
}

export function computeTemplateCellRangeCapacity(cells, cellTypes = DEFAULT_CELL_TYPES) {
  const keys = orderedTemplateRangeKeys(cellTypes);
  const cap = {};
  for (const key of keys) {
    cap[key] = { fixed: 0, possible: 0, inPool: false };
  }
  for (const cell of cells || []) {
    const allowed = cellAllowedTypes(cell);
    const isFuzzy = allowed.length >= 2;
    for (const key of keys) {
      const anyMatch = allowed.some((t) => matchesKey(t, key));
      const allMatch = allowed.every((t) => matchesKey(t, key));
      if (allMatch) cap[key].fixed += 1;
      if (anyMatch) {
        cap[key].possible += 1;
        if (isFuzzy) cap[key].inPool = true;
      }
    }
  }
  return cap;
}

export function countTemplateRangeCells(cells) {
  const counts = { battle: 0, combat: 0, elite: 0, reward: 0, event: 0, shop: 0, rest: 0, empty: 0 };
  for (const cell of cells || []) {
    if (cell?.postProcessed) continue;
    const t = cell?.type || 'empty';
    counts[t] = (counts[t] || 0) + 1;
    if (t === 'combat' || t === 'elite') counts.battle += 1;
  }
  return counts;
}

export function templateCellRangeViolations(cells, cellRanges, { exemptCount = null } = {}) {
  if (!hasTemplateCellRanges(cellRanges)) return [];
  const list = Array.isArray(cells) ? cells : [];
  const postProcessedCount = exemptCount != null
    ? exemptCount
    : list.filter((c) => Boolean(c?.postProcessed)).length;
  const counts = countTemplateRangeCells(list);
  const violations = [];
  for (const [key, bound] of Object.entries(cellRanges)) {
    if (!bound) continue;
    const actual = counts[key] || 0;
    const rawMin = bound.min != null ? bound.min : 0;
    const effectiveMin = Math.max(0, rawMin - postProcessedCount);
    const effectiveMax = bound.max != null ? bound.max : Infinity;
    if (actual < effectiveMin || actual > effectiveMax) {
      violations.push({
        key,
        actual,
        min: bound.min ?? null,
        effectiveMin,
        max: bound.max ?? null,
        exemptCount: postProcessedCount,
      });
    }
  }
  return violations;
}

/**
 * 单条带残量网络求解器：
 * 从初始类型出发，仅在未锁定的模糊格允许类型内调整，寻找满足全部 cellRanges 的最小改动解。
 */
export function repairStripCellTypes(entries, cellRanges, { rng = null, relaxByExempt = false } = {}) {
  const types = entries.map((e) => e.type);
  if (!hasTemplateCellRanges(cellRanges)) return { ok: true, types, violations: [] };
  const exemptCount = relaxByExempt ? entries.filter((e) => e.postProcessed).length : 0;
  const activeEntries = entries.map((e, idx) => ({ ...e, idx })).filter((e) => !e.postProcessed);
  const currentAsCells = activeEntries.map((e) => ({ type: types[e.idx], postProcessed: false }));
  const initialViolations = templateCellRangeViolations(currentAsCells, cellRanges, { exemptCount });
  if (!initialViolations.length) return { ok: true, types, violations: [] };

  const graph = [];
  const balance = [];
  const node = () => { graph.push([]); balance.push(0); return graph.length - 1; };
  const sink = node(), start = node(), end = node();
  const edge = (from, to, forward, reverse = 0) => {
    const a = { to, cap: forward, rev: graph[to].length };
    const b = { to: from, cap: reverse, rev: graph[from].length };
    graph[from].push(a);
    graph[to].push(b);
    return b;
  };

  const allTypes = new Set(['combat', 'elite']);
  for (const key of Object.keys(cellRanges)) if (key !== 'battle') allTypes.add(key);
  for (const e of activeEntries) {
    allTypes.add(e.type);
    for (const t of e.allowed || []) allTypes.add(t);
  }
  const typeBin = new Map();
  for (const t of allTypes) typeBin.set(t, node());
  const battleBin = node();

  const counts = {};
  for (const e of activeEntries) {
    counts[e.type] = (counts[e.type] || 0) + 1;
  }
  counts.battle = (counts.combat || 0) + (counts.elite || 0);

  const orderedEntries = rng ? rng.shuffle([...activeEntries]) : activeEntries;
  const choices = [];
  for (const e of orderedEntries) {
    if (e.locked) continue;
    const allowed = Array.isArray(e.allowed) && e.allowed.length >= 2 && e.allowed.includes(e.type)
      ? e.allowed
      : null;
    if (!allowed) continue;
    const others = allowed.filter((t) => t !== e.type && (!e.protectedTypes || !e.protectedTypes.has(t)));
    if (!others.length) continue;
    const n = node();
    edge(n, typeBin.get(e.type), 0, 1);
    const orderedOthers = rng ? rng.shuffle(others) : others;
    for (const t of orderedOthers) {
      choices.push({ idx: e.idx, type: t, flow: edge(n, typeBin.get(t), 1, 0) });
    }
  }

  const totalActive = activeEntries.length;
  const addBoundedEdge = (from, to, count, key) => {
    const bound = cellRanges[key];
    const rawLo = bound?.min != null ? Math.max(0, bound.min - exemptCount) : 0;
    const lo = Math.min(totalActive, rawLo);
    const hi = Math.min(totalActive, bound?.max != null ? bound.max : totalActive);
    const initial = Math.max(lo, Math.min(hi, count));
    edge(from, to, Math.max(0, hi - initial), Math.max(0, initial - lo));
    balance[from] += count - initial;
    balance[to] -= count - initial;
  };

  for (const [t, bin] of typeBin) {
    const to = (t === 'combat' || t === 'elite') ? battleBin : sink;
    addBoundedEdge(bin, to, counts[t] || 0, t);
  }
  addBoundedEdge(battleBin, sink, counts.battle || 0, 'battle');

  for (let i = 0; i < balance.length; i += 1) {
    if (balance[i] > 0) edge(start, i, balance[i]);
    if (balance[i] < 0) edge(i, end, -balance[i]);
  }

  for (;;) {
    const path = new Map([[start, null]]);
    const queue = [start];
    for (let i = 0; i < queue.length && !path.has(end); i += 1) {
      const from = queue[i];
      for (const e of graph[from]) {
        if (e.cap > 0 && !path.has(e.to)) {
          path.set(e.to, { from, e });
          queue.push(e.to);
        }
      }
    }
    if (!path.has(end)) break;
    let amount = Infinity;
    for (let p = path.get(end); p; p = path.get(p.from)) amount = Math.min(amount, p.e.cap);
    for (let p = path.get(end); p; p = path.get(p.from)) {
      p.e.cap -= amount;
      graph[p.e.to][p.e.rev].cap += amount;
    }
  }

  for (const c of choices) {
    if (c.flow.cap > 0) types[c.idx] = c.type;
  }
  const finalCells = activeEntries.map((e) => ({ type: types[e.idx], postProcessed: false }));
  const violations = templateCellRangeViolations(finalCells, cellRanges, { exemptCount });
  return { ok: violations.length === 0, types, violations };
}

export function validateTemplateCellRanges(cells, cellRanges, cellTypes = DEFAULT_CELL_TYPES, templateName = '') {
  const issues = [];
  if (cellRanges == null) return issues;
  const tMap = toTypeMap(cellTypes);
  const prefix = templateName ? `条带「${templateName}」` : '模板';
  const err = (code, message) => issues.push({ level: 'error', code, message });

  if (!isObject(cellRanges)) {
    err('template.cellRanges.format', `${prefix}的单模板地块上下限必须是对象。`);
    return issues;
  }

  const normalized = {};
  for (const [key, row] of Object.entries(cellRanges)) {
    if (row == null) continue;
    if (!isTemplateCellRangeKey(key, tMap)) {
      err('template.cellRanges.key', `${prefix}的地块上下限包含不支持的类型「${key}」。`);
      continue;
    }
    const label = templateRangeLabel(key, tMap);
    if (!isObject(row) || Object.keys(row).some((k) => k !== 'min' && k !== 'max')) {
      err('template.cellRanges.row', `${prefix}的「${label}」范围格式错误。`);
      continue;
    }
    const min = normalizeBoundValue(row.min);
    const max = normalizeBoundValue(row.max);
    let valid = true;
    for (const [boundName, n] of [['下限', min], ['上限', max]]) {
      if (n !== null && (!Number.isSafeInteger(n) || n < 0)) {
        err('template.cellRanges.number', `${prefix}的「${label}」${boundName}必须是非负整数。`);
        valid = false;
      }
    }
    if (valid && min !== null && max !== null && min > max) {
      err('template.cellRanges.order', `${prefix}的「${label}」下限 (${min}) 不能大于上限 (${max})。`);
      valid = false;
    }
    if (valid && (min !== null || max !== null)) {
      normalized[key] = { min, max };
    }
  }

  if (issues.length || !Object.keys(normalized).length) return issues;

  const b = normalized.battle;
  const c = normalized.combat;
  const e = normalized.elite;
  if (b?.max != null && (c?.min ?? 0) + (e?.min ?? 0) > b.max) {
    err('template.cellRanges.battleConflict', `${prefix}的普通战斗与精英下限之和大于战斗总数上限 (${b.max})。`);
  }
  if (b?.min != null && c?.max != null && e?.max != null && b.min > c.max + e.max) {
    err('template.cellRanges.battleConflict', `${prefix}的战斗总数下限 (${b.min}) 大于普通战斗与精英上限之和。`);
  }

  const cap = computeTemplateCellRangeCapacity(cells, tMap);
  for (const [key, bound] of Object.entries(normalized)) {
    const label = templateRangeLabel(key, tMap);
    const info = cap[key] || { fixed: 0, possible: 0 };
    if (bound.max != null && bound.max < info.fixed) {
      err('template.cellRanges.exceedsFixed', `${prefix}的「${label}」上限为 ${bound.max}，但模板内固定格已有 ${info.fixed} 格。`);
    }
    if (bound.min != null && bound.min > info.possible) {
      err('template.cellRanges.exceedsPossible', `${prefix}的「${label}」下限为 ${bound.min}，但模板内最多只能出现 ${info.possible} 格。`);
    }
  }
  if (issues.length) return issues;

  // 联合可行性判定：用单条带残量网络证明存在至少一个合法分配方案。
  const entries = (cells || []).map((cell) => {
    const allowed = cellAllowedTypes(cell);
    return { type: allowed[0], allowed, locked: allowed.length < 2, postProcessed: false };
  });
  const solve = repairStripCellTypes(entries, normalized);
  if (!solve.ok) {
    const labels = solve.violations.map((v) => templateRangeLabel(v.key, tMap)).join('、');
    err('template.cellRanges.infeasible', `${prefix}的地块上下限组合无解（冲突项：${labels}），请放宽部分下限或上限。`);
  }

  return issues;
}

function pickSingleCellType(cell, typeRng) {
  const pool = Array.isArray(cell?.typePool) ? cell.typePool : [];
  if (pool.length < 2 || !typeRng) return cell?.type || 'empty';
  const picked = typeRng.weighted(pool, (entry) => Math.max(0, Number(entry.weight) || 0));
  return picked?.type || cell.type;
}

/**
 * 为单条带按权重抽样各格类型，并在配置了 cellRanges 时确保满足约束。
 * 先尝试最多 16 次无偏独立抽样，未命中则用残量网络按随机序做最小修补。
 */
export function rollConstrainedStripCellTypes(cells, cellRanges, typeRng) {
  const list = Array.isArray(cells) ? cells : [];
  const activeRanges = hasTemplateCellRanges(cellRanges) ? cellRanges : null;
  if (!activeRanges) {
    return list.map((cell) => pickSingleCellType(cell, typeRng));
  }

  const maxDirectAttempts = typeRng ? 16 : 1;
  let lastRoll = null;
  for (let attempt = 0; attempt < maxDirectAttempts; attempt += 1) {
    const rolled = list.map((cell) => pickSingleCellType(cell, typeRng));
    lastRoll = rolled;
    const asCells = rolled.map((type) => ({ type, postProcessed: false }));
    if (templateCellRangeViolations(asCells, activeRanges).length === 0) {
      return rolled;
    }
  }

  const entries = list.map((cell, idx) => {
    const allowed = cellAllowedTypes(cell);
    return {
      type: lastRoll[idx],
      allowed,
      locked: allowed.length < 2,
      postProcessed: false,
    };
  });
  const repaired = repairStripCellTypes(entries, activeRanges, { rng: typeRng });
  return repaired.types;
}
