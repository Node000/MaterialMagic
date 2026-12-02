/**
 * 单层三角类银河城地牢生成器（v2.1）。
 *
 * 四阶段流水线：
 *   1. 三区域（选自 城市/工厂/郊区/太空）各自在局部坐标系独立成环生长：
 *      - 支持无矩形单链条带（直线/折线，明确首尾）、4 向旋转；
 *      - 支持「结构松散度 looseness (0~1)」控制连接倾向中段还是头尾；
 *      - 支持「非环 (noLoop)」端点支路属性及每区「最多非环数 maxNoLoop」限制；
 *      - 支持格子级「出入口 (isPortal)」约束（有出入口格时门与交叉皆仅落于出入口格）；
 *      - 内建预算引导采样与 >=3 节点环路保障；
 *   2. 向量差哈希 O(1) 刚体三角拼装 + 3 条独立跨区桥接条带（跨区仅用门，
 *      桥不挂载非环条带，不同区域严格隔离无直接相邻与重叠）；
 *   3. 双通道预算收敛（同形状模板互换 + 末端叶条带换形），严守 noLoop / isPortal / maxNoLoop；
 *   4. 条带节点图 BFS 距离计算 -> 条带等级 -> 战斗/精英格最终敌人等级（含 difficultyOffset）。
 *
 * 全程使用 RNG(seed) 确定性驱动，不依赖 DOM。
 */

import { exactOpenEdgeKey, needsStrictCross, rotateOpenDirs, straightAxis, stripNeighbors, validateOpenDirs, hasConnectedOpenEdges, isOpenChain } from './strip-edges.js';
import {
  DEFAULT_CELL_TYPES,
  DIRECTIONS,
  DIR_IDS,
  DUNGEON_REGION_PRESETS,
  FLOOR_GENERATOR_ID,
  FLOOR_GENERATOR_VERSION,
  LEGACY_REGION_TYPE_MAP,
  clamp,
  isHexColor,
  tierOfRegionType,
} from './constants.js';
import { defaultRegionLinksForCount, regionTemplateFields } from './map-pools.js';
import {
  adjacentCellPairs,
  boundsOfCells,
  centroidOfCells,
  computeChainOrderMap,
  coordKey,
  exactShapeKey,
  exteriorDoorPorts,
  placeCellsAt,
  rotatePointCW,
  uniqueRotations,
} from './polyomino.js';
import {
  cellTypeMap,
  computeTemplateMetrics,
  createDefaultStripTemplates,
  normalizeCellTypes,
  normalizeStripTemplate,
  stripTemplateStructureKey,
  templateMatchesRegion,
} from './strip-templates.js';
import { validateFloorMap } from './floor-validator.js';
import { normalizeCellRanges } from './region-cell-ranges.js';
import { RNG, normalizeSeed, randomSeed } from './rng.js';

const clone = (v) => JSON.parse(JSON.stringify(v));
const isObject = (v) => v !== null && typeof v === 'object' && !Array.isArray(v);

const CW_DIR = { N: 'E', E: 'S', S: 'W', W: 'N' };
function rotateDirCW(dirId, times) {
  let d = dirId;
  const r = ((times % 4) + 4) % 4;
  for (let i = 0; i < r; i += 1) d = CW_DIR[d] || d;
  return d;
}

function asOptionalBound(v) {
  if (v === null || v === undefined || v === '') return null;
  const n = Number(v);
  return Number.isFinite(n) ? Math.max(0, Math.round(n * 100) / 100) : null;
}

function stripHasPortals(cells) {
  return Array.isArray(cells) && cells.some((c) => Boolean(c.isPortal));
}

function cellAllowsConnection(cells, cellIndex) {
  if (!stripHasPortals(cells)) return true;
  return Boolean(cells?.[cellIndex]?.isPortal);
}

/* ------------------------------------------------------------------ *
 * 单层方案规范化与默认工厂（四种区域类型：城市/工厂/郊区/太空）
 * ------------------------------------------------------------------ */

const PRESET_BY_ID = new Map(DUNGEON_REGION_PRESETS.map((p) => [p.id, p]));
const LEGACY_REGION_MAP = {
  region_a: 'city',
  region_b: 'factory',
  region_c: 'suburb',
};

function lookupRegionPreset(typeId) {
  return PRESET_BY_ID.get(typeId) || PRESET_BY_ID.get(LEGACY_REGION_TYPE_MAP[typeId]) || null;
}

export function normalizeSpawnRegionSlot(raw, { defaultToRandom = false, regionCount = 3 } = {}) {
  const maxSlot = Math.max(0, Math.round(Number(regionCount) || 1) - 1);
  if (raw === 'random' || raw === null || raw === '') return 'random';
  if (raw === undefined) return defaultToRandom ? 'random' : 0;
  if (typeof raw === 'number' && Number.isInteger(raw)) {
    return clamp(raw, 0, maxSlot);
  }
  const str = String(raw).trim();
  if (/^[A-Za-z]$/.test(str)) {
    const idx = str.toUpperCase().charCodeAt(0) - 65;
    if (idx >= 0 && idx <= maxSlot) return idx;
  }
  const num = Number(str);
  if (Number.isInteger(num) && num >= 0 && num <= maxSlot) return num;
  return defaultToRandom ? 'random' : 0;
}

function normalizeRegionLinks(rawLinks, regionCount) {
  const n = Math.max(1, regionCount);
  if (!Array.isArray(rawLinks)) {
    return defaultRegionLinksForCount(n);
  }
  const seen = new Set();
  const result = [];
  for (const item of rawLinks) {
    const a = Number(Array.isArray(item) ? item[0] : item?.from);
    const b = Number(Array.isArray(item) ? item[1] : item?.to);
    if (!Number.isInteger(a) || !Number.isInteger(b) || a === b) continue;
    if (a < 0 || a >= n || b < 0 || b >= n) continue;
    const u = Math.min(a, b);
    const v = Math.max(a, b);
    const key = `${u}:${v}`;
    if (seen.has(key)) continue;
    seen.add(key);
    result.push([u, v]);
  }
  return result;
}

function normalizeGuarantees(raw) {
  const g = isObject(raw) ? raw : {};
  return {
    shopMin: clamp(Math.round(Number(g.shopMin ?? 0) || 0), 0, 20),
    restMin: clamp(Math.round(Number(g.restMin ?? 0) || 0), 0, 20),
    perRegionShopMin: clamp(Math.round(Number(g.perRegionShopMin ?? 0) || 0), 0, 10),
    perRegionRestMin: clamp(Math.round(Number(g.perRegionRestMin ?? 0) || 0), 0, 10),
  };
}

function normalizeTeleportsOut(rawList, regionCount) {
  if (!Array.isArray(rawList)) return [];
  const maxSlot = Math.max(0, regionCount - 1);
  return rawList
    .filter(isObject)
    .map((item, idx) => ({
      id: String(item.id || `tp_out_${idx + 1}`).trim() || `tp_out_${idx + 1}`,
      fromSlot: clamp(Math.round(Number(item.fromSlot ?? 0) || 0), 0, maxSlot),
      targetLevel: clamp(Math.round(Number(item.targetLevel ?? 2) || 2), 1, 9),
      targetRegionTypeId: String(item.targetRegionTypeId || '').trim(),
      entryTag: String(item.entryTag || '').trim(),
      oneWay: true,
    }));
}

function normalizeEntryPoints(rawList, regionCount) {
  if (!Array.isArray(rawList)) return [];
  const maxSlot = Math.max(0, regionCount - 1);
  return rawList
    .filter(isObject)
    .map((item, idx) => ({
      id: String(item.id || `entry_${idx + 1}`).trim() || `entry_${idx + 1}`,
      entryTag: String(item.entryTag || `entry_${idx + 1}`).trim(),
      sourceRegionTypeId: String(item.sourceRegionTypeId || '').trim(),
      regionSlot: clamp(Math.round(Number(item.regionSlot ?? 0) || 0), 0, maxSlot),
    }));
}

export function createDefaultFloorProfile() {
  return normalizeFloorProfile({
    id: 'floor_standard',
    name: '标准三角地牢层',
    description: '从城市/工厂/郊区/太空中选三个区域呈三角形排布，每区至少一环，区域间由唯一独立桥接条带以门相连。',
    spawnRegionSlot: 0,
    regions: [
      { id: 'city', regionTypeId: 'city', name: '城市', shortName: '城市', color: '#d9a441', role: 'start', stripMin: 5, stripMax: 6, maxNoLoop: 1 },
      { id: 'factory', regionTypeId: 'factory', name: '工厂', shortName: '工厂', color: '#d97b6c', role: 'wing', stripMin: 5, stripMax: 6, maxNoLoop: 1 },
      { id: 'suburb', regionTypeId: 'suburb', name: '郊区', shortName: '郊区', color: '#7fb685', role: 'wing', stripMin: 5, stripMax: 6, maxNoLoop: 1 },
    ],
    topology: {
      minLoopsPerRegion: 1,
      minCycleLength: 3,
      extraLoopChance: 0.35,
      allowCrossing: true,
      crossChance: 0.3,
      looseness: 0.55,
      localClustering: false,
    },
    budget: {
      resourceMin: null,
      resourceMax: null,
      difficultyMin: null,
      difficultyMax: null,
    },
    progression: {
      baseLevel: 1,
      levelPerHop: 0.75,
      maxLevel: 20,
    },
  });
}

const SLOT_FALLBACK_COLORS = ['#a78bfa', '#7fb685', '#f0b35a', '#3b8c52', '#d97724', '#7c3aed', '#6aa9c9'];

function localRecipeFields(r, index) {
  const out = {};
  const fail = key => { throw new Error(`区域槽 ${index + 1}（${r.recipeId || r.regionTypeId || ''}）的 ${key} 配置无效。`); };
  const ranges = normalizeCellRanges(r.cellRanges);
  if (ranges) out.cellRanges = ranges;
  for (const key of ['recipeId', 'patternLibraryId', 'ringSpacing', 'topology', 'budget', 'guarantees']) {
    if (r[key] === undefined) continue;
    if (['recipeId', 'patternLibraryId'].includes(key) && (typeof r[key] !== 'string' || !r[key].trim())) fail(key);
    if (key === 'ringSpacing' && !['legacy', 'balanced', 'spacious'].includes(r[key])) fail(key);
    if (['topology', 'budget', 'guarantees'].includes(key) && !isObject(r[key])) fail(key);
    out[key] = clone(r[key]);
  }
  const check = (obj, key, min, max, int = false) => {
    const v = obj?.[key];
    if (v !== undefined && (!Number.isFinite(v) || v < min || v > max || (int && !Number.isInteger(v)))) fail(key);
  };
  if (Object.keys(out).length) {
    check(r, 'stripMin', 3, 24, true); check(r, 'stripMax', r.stripMin ?? 3, 24, true); check(r, 'maxNoLoop', 0, 20, true);
  }
  check(r.topology, 'minLoopsPerRegion', 1, 6, true);
  check(r.topology, 'minCycleLength', 3, Math.min(20, r.stripMax ?? 24), true);
  for (const k of ['crossChance', 'extraLoopChance', 'looseness']) check(r.topology, k, 0, 1);
  for (const k of ['allowCrossing', 'localClustering']) if (r.topology?.[k] !== undefined && typeof r.topology[k] !== 'boolean') fail(k);
  for (const k of ['shopMin', 'restMin']) check(r.guarantees, k, 0, 99, true);
  for (const kind of ['resource', 'difficulty']) {
    const lo = r.budget?.[kind + 'Min'], hi = r.budget?.[kind + 'Max'];
    if (lo != null && (!Number.isFinite(lo) || lo < 0) || hi != null && (!Number.isFinite(hi) || hi < 0) || lo != null && hi != null && lo > hi) fail(kind);
  }
  return out;
}

export function normalizeFloorProfile(raw) {
  const source = isObject(raw) ? raw : {};
  const defaultIds = ['city', 'factory', 'suburb'];
  const rawRegions = Array.isArray(source.regions) && source.regions.length ? source.regions : null;
  const regionCount = rawRegions ? clamp(rawRegions.length, 1, 12) : 3;
  const usedSlotIds = new Set();
  const usedColors = new Set();
  const spawnRegionSlot = normalizeSpawnRegionSlot(source.spawnRegionSlot, {
    defaultToRandom: false,
    regionCount,
  });

  const regions = Array.from({ length: regionCount }, (_, index) => {
    const r = rawRegions && isObject(rawRegions[index]) ? rawRegions[index] : {};
    let typeId = String(r.regionTypeId || r.id || defaultIds[index % defaultIds.length]).trim();
    if (LEGACY_REGION_MAP[typeId]) typeId = LEGACY_REGION_MAP[typeId];
    if (!typeId) typeId = defaultIds[index % defaultIds.length];
    const preset = lookupRegionPreset(typeId);

    let slotId = typeId;
    if (usedSlotIds.has(slotId)) {
      let suffix = 2;
      while (usedSlotIds.has(`${typeId}_${suffix}`)) suffix += 1;
      slotId = `${typeId}_${suffix}`;
    }
    usedSlotIds.add(slotId);

    const stripMin = clamp(Math.round(Number(r.stripMin ?? 5) || 3), 3, 24);
    const stripMax = clamp(Math.round(Number(r.stripMax ?? Math.max(stripMin, 6)) || stripMin), stripMin, 24);
    const maxNoLoop = clamp(Math.round(Number(r.maxNoLoop ?? 1)), 0, 20);
    const migratedLegacy = Boolean(LEGACY_REGION_MAP[String(r.id || '')]);
    const baseName = preset ? preset.name : typeId;
    const baseShort = preset ? preset.shortName : typeId;
    const name = migratedLegacy ? baseName : (String(r.name || baseName).trim() || baseName);
    const shortName = migratedLegacy ? baseShort : (String(r.shortName || r.name || baseShort).trim() || baseShort);
    const tier = clamp(Math.round(Number(r.tier ?? tierOfRegionType(typeId)) || 1), 1, 9);
    let color = !migratedLegacy && isHexColor(r.color)
      ? r.color.toLowerCase()
      : (preset?.color || SLOT_FALLBACK_COLORS[index % SLOT_FALLBACK_COLORS.length]);
    if (usedColors.has(color)) {
      color = SLOT_FALLBACK_COLORS.find((c) => !usedColors.has(c)) || color;
    }
    usedColors.add(color);

    return {
      ...regionTemplateFields(r),
      ...localRecipeFields(r, index),
      id: slotId,
      regionTypeId: typeId,
      tier,
      name,
      shortName,
      color,
      role: spawnRegionSlot === index ? 'start' : 'wing',
      stripMin,
      stripMax,
      maxNoLoop: Number.isFinite(maxNoLoop) ? maxNoLoop : 1,
    };
  });

  const regionLinks = normalizeRegionLinks(source.regionLinks, regions.length);
  const guarantees = normalizeGuarantees(source.guarantees);
  const teleportsOut = normalizeTeleportsOut(source.teleportsOut, regions.length);
  const entryPoints = normalizeEntryPoints(source.entryPoints, regions.length);

  const topo = isObject(source.topology) ? source.topology : {};
  const budget = isObject(source.budget) ? source.budget : {};
  const prog = isObject(source.progression) ? source.progression : {};

  let resourceMin = asOptionalBound(budget.resourceMin);
  let resourceMax = asOptionalBound(budget.resourceMax);
  if (resourceMin !== null && resourceMax !== null && resourceMin > resourceMax) {
    [resourceMin, resourceMax] = [resourceMax, resourceMin];
  }
  let difficultyMin = asOptionalBound(budget.difficultyMin);
  let difficultyMax = asOptionalBound(budget.difficultyMax);
  if (difficultyMin !== null && difficultyMax !== null && difficultyMin > difficultyMax) {
    [difficultyMin, difficultyMax] = [difficultyMax, difficultyMin];
  }

  return {
    id: String(source.id || 'floor_standard').trim() || 'floor_standard',
    name: String(source.name || '单层地图方案').trim() || '单层地图方案',
    description: String(source.description || ''),
    spawnRegionSlot,
    regions,
    regionLinks,
    guarantees,
    teleportsOut,
    entryPoints,
    topology: {
      minLoopsPerRegion: clamp(Math.round(Number(topo.minLoopsPerRegion ?? 1) || 1), 1, 6),
      minCycleLength: clamp(Math.round(Number(topo.minCycleLength ?? 3) || 3), 3, 20),
      extraLoopChance: clamp(Number(topo.extraLoopChance ?? 0.35), 0, 1),
      allowCrossing: topo.allowCrossing !== false,
      crossChance: clamp(Number(topo.crossChance ?? 0.3), 0, 1),
      looseness: clamp(Number(topo.looseness ?? 0.55), 0, 1),
      localClustering: Boolean(topo.localClustering),
    },
    budget: {
      resourceMin,
      resourceMax,
      difficultyMin,
      difficultyMax,
    },
    progression: {
      baseLevel: clamp(Math.round(Number(prog.baseLevel ?? 1) || 1), 1, 99),
      levelPerHop: clamp(Number(prog.levelPerHop ?? 0.75), 0, 10),
      maxLevel: clamp(Math.round(Number(prog.maxLevel ?? 20) || 20), 1, 999),
    },
  };
}

/* ------------------------------------------------------------------ *
 * 自动预算区间估算
 * ------------------------------------------------------------------ */

// 与 Unity 一致：一个根模板 + 直接子模板组成家族；家族共享权重/数量上限，
// 每个条带实例从家族版本里等概率选一个。这里把版本展开为独立候选，并把家族权重
// 平均分给各版本，使“先按家族权重选、再等概率选版本”与扁平池采样等价。
function sourceStripTemplates(rawTemplates, cellTypes) {
  return Array.isArray(rawTemplates) && rawTemplates.length ? rawTemplates : createDefaultStripTemplates(cellTypes);
}

function familyMemberCompatible(root, child) {
  if (child.parentTemplateId !== root.id) return false;
  if (child.visualTypeId && child.visualTypeId !== (root.visualTypeId ?? root.id)) return false;
  return stripTemplateStructureKey(root) === stripTemplateStructureKey(child);
}

function weightedStats(items, valueFn) {
  if (!items.length) return { mean: 20, min: 0, max: 40 };
  let wSum = 0;
  let vSum = 0;
  let min = Infinity;
  let max = -Infinity;
  for (const item of items) {
    const w = Math.max(0.05, Number(item.template.generation?.weight) || 1);
    const v = valueFn(item);
    wSum += w;
    vSum += w * v;
    if (v < min) min = v;
    if (v > max) max = v;
  }
  return {
    mean: wSum > 0 ? vSum / wSum : 0,
    min: Number.isFinite(min) ? min : 0,
    max: Number.isFinite(max) ? max : 0,
  };
}

export function estimateFloorBudget(rawProfile, rawTemplates, rawCellTypes = DEFAULT_CELL_TYPES) {
  const profile = normalizeFloorProfile(rawProfile);
  const cellTypes = normalizeCellTypes(rawCellTypes);
  return estimatePreparedBudget(profile, prepareTemplates(rawTemplates, cellTypes));
}

function estimatePreparedBudget(profile, templates) {
  const normalPool = templates.filter((x) => x.template.role !== 'bridge' && x.template.generation.max > 0);
  const bridgePool = templates.filter((x) => x.template.role === 'bridge' && x.template.generation.max > 0);
  const effectiveNormal = normalPool.length ? normalPool : templates;
  const effectiveBridge = bridgePool.length ? bridgePool : effectiveNormal;

  const expectedRegionStrips = profile.regions.reduce(
    (sum, r) => sum + (r.stripMin + r.stripMax) / 2,
    0,
  );
  const nStatsR = weightedStats(effectiveNormal, (x) => x.metrics.resource);
  const nStatsD = weightedStats(effectiveNormal, (x) => x.metrics.difficulty);
  const bStatsR = weightedStats(effectiveBridge, (x) => x.metrics.resource);
  const bStatsD = weightedStats(effectiveBridge, (x) => x.metrics.difficulty);

  const bridgeCount = profile.regionLinks.length;
  const estimateNormals = (kind, mean) => {
    if (!profile.regions.some(r => r.patternLibraryId)) return expectedRegionStrips * mean;
    return profile.regions.reduce((sum, region) => {
      const pool = normalPool.filter(entry => slotAllows(region, entry));
      const typical = weightedStats(pool, entry => entry.metrics[kind]).mean * (region.stripMin + region.stripMax) / 2;
      return sum + clamp(typical, region.budget?.[kind + 'Min'] ?? 0, region.budget?.[kind + 'Max'] ?? Infinity);
    }, 0);
  };
  const expectedR = estimateNormals('resource', nStatsR.mean) + bridgeCount * bStatsR.mean;
  const expectedD = estimateNormals('difficulty', nStatsD.mean) + bridgeCount * bStatsD.mean;
  const padR = Math.max(25, expectedR * 0.16, nStatsR.mean * 0.8);
  const padD = Math.max(25, expectedD * 0.16, nStatsD.mean * 0.8);

  const autoResourceMin = Math.max(0, Math.floor(expectedR - padR));
  const autoResourceMax = Math.max(autoResourceMin + 10, Math.ceil(expectedR + padR));
  const autoDifficultyMin = Math.max(0, Math.floor(expectedD - padD));
  const autoDifficultyMax = Math.max(autoDifficultyMin + 10, Math.ceil(expectedD + padD));

  const manualRMin = profile.budget.resourceMin;
  const manualRMax = profile.budget.resourceMax;
  const manualDMin = profile.budget.difficultyMin;
  const manualDMax = profile.budget.difficultyMax;

  let resourceMin = manualRMin !== null ? manualRMin : autoResourceMin;
  let resourceMax = manualRMax !== null ? manualRMax : autoResourceMax;
  if (manualRMin !== null && manualRMax === null) {
    resourceMax = Math.max(resourceMin + Math.ceil(padR * 2), autoResourceMax);
  } else if (manualRMin === null && manualRMax !== null) {
    resourceMin = Math.min(Math.max(0, resourceMax - Math.ceil(padR * 2)), autoResourceMin);
  }

  let difficultyMin = manualDMin !== null ? manualDMin : autoDifficultyMin;
  let difficultyMax = manualDMax !== null ? manualDMax : autoDifficultyMax;
  if (manualDMin !== null && manualDMax === null) {
    difficultyMax = Math.max(difficultyMin + Math.ceil(padD * 2), autoDifficultyMax);
  } else if (manualDMin === null && manualDMax !== null) {
    difficultyMin = Math.min(Math.max(0, difficultyMax - Math.ceil(padD * 2)), autoDifficultyMin);
  }

  return {
    resourceMin,
    resourceMax,
    difficultyMin,
    difficultyMax,
    autoResourceMin,
    autoResourceMax,
    autoDifficultyMin,
    autoDifficultyMax,
    autoResource: manualRMin === null && manualRMax === null,
    autoDifficulty: manualDMin === null && manualDMax === null,
    expectedResource: Math.round(expectedR),
    expectedDifficulty: Math.round(expectedD),
  };
}

function rangeDist(value, min, max) {
  if (value < min) return min - value;
  if (value > max) return value - max;
  return 0;
}

/* ------------------------------------------------------------------ *
 * 模板预处理缓存（含链序端点系数 endFactors 与出入口标记）
 * ------------------------------------------------------------------ */

function prepareTemplateVersion(template, cellTypes, familyId, familyVersionCount) {
  const metrics = computeTemplateMetrics(template, cellTypes);
  const rotations = uniqueRotations(template.cells, template.allowRotate, {
    preserveContentOrientation: false,
  }).map((variant) => {
    const orderMap = computeChainOrderMap(variant.cells);
    const neighbors = stripNeighbors(variant.cells);
    const strictCross = needsStrictCross(variant.cells);
    const axes = variant.cells.map((_, i) => straightAxis(variant.cells, i, neighbors));
    const endFactors = variant.cells.map((_, idx) => orderMap.get(idx)?.endFactor ?? 0.5);
    const hasPortals = variant.cells.some((c) => Boolean(c.isPortal));
    let headIdx = 0;
    let tailIdx = Math.max(0, variant.cells.length - 1);
    for (const [idx, info] of orderMap) {
      if (info.isHead) headIdx = idx;
      if (info.isTail) tailIdx = idx;
    }
    return {
      ...variant,
      endFactors,
      strictCross,
      axes,
      hasPortals,
      headIdx,
      tailIdx,
    };
  });

  const spawnCellCount = template.cells.filter((c) => c.type === 'spawn').length;
  const hasSpawnCell = spawnCellCount > 0;
  const isValidSpawnTemplate = template.role === 'normal' && Boolean(template.spawnEligible) && spawnCellCount === 1;
  const isSpawnExcluded = Boolean(template.spawnEligible) || hasSpawnCell;

  return {
    familyId,
    familyVersionCount,
    typeMap: cellTypeMap(cellTypes),
    template,
    metrics,
    rotations,
    signature: metrics.shapeSignature,
    spawnCellCount,
    hasSpawnCell,
    isValidSpawnTemplate,
    isSpawnExcluded,
  };
}

function prepareTemplates(rawTemplates, cellTypes) {
  const normalized = sourceStripTemplates(rawTemplates, cellTypes)
    .map((raw, i) => normalizeStripTemplate(raw, cellTypes, i));

  const byId = new Map();
  for (const template of normalized) {
    if (!byId.has(template.id)) byId.set(template.id, template);
  }

  const roots = normalized.filter(
    (template) => !template.parentTemplateId && byId.get(template.id) === template,
  );
  const childrenByParent = new Map();
  for (const template of normalized) {
    if (!template.parentTemplateId || byId.get(template.id) !== template) continue;
    const parent = byId.get(template.parentTemplateId);
    if (!parent || parent.parentTemplateId) continue;
    const list = childrenByParent.get(parent.id) || [];
    list.push(template);
    childrenByParent.set(parent.id, list);
  }

  const prepared = [];
  for (const root of roots) {
    const usable = (template) => validateOpenDirs(template.cells) && hasConnectedOpenEdges(template.cells)
      && (template.role !== 'bridge' || isOpenChain(template.cells));
    if (!usable(root)) continue;

    const versions = [root];
    for (const child of childrenByParent.get(root.id) || []) {
      if (!usable(child)) continue;
      if (!familyMemberCompatible(root, child)) continue;
      versions.push(child);
    }

    // Unity 先按家族根权重选家族，再在 FamilyVersions 里等概率选内容版本。
    // 展开成扁平池时把根权重平均分给版本，就能保持同样的家族总权重。
    const familyWeight = root.generation.weight;
    for (const template of versions) {
      template.generation = {
        ...template.generation,
        weight: familyWeight / versions.length,
      };
    }

    for (const template of versions) {
      prepared.push(prepareTemplateVersion(template, cellTypes, root.id, versions.length));
    }
  }

  return prepared;
}

function slotAllows(region, entry) {
  if (!region || !templateMatchesRegion(entry.template, region.regionTypeId || region.id)) return false;
  if (entry.template.role === 'bridge' && region.patternLibraryId) return !entry.libraryId;
  if (entry.libraryId !== region.patternLibraryId) return false;
  return (region.allowedTemplateIds !== undefined
      ? region.allowedTemplateIds.includes(entry.template.id)
      : region.allowedTemplateFamilyIds === undefined || region.allowedTemplateFamilyIds.includes(entry.rootId ?? entry.familyId));
}

function eligiblePoolForRegion(
  prepared,
  regionId,
  role,
  usedCounts,
  { relaxMax = false, spawnOnly = false, excludeSpawn = !spawnOnly, allowNoLoop = true } = {},
) {
  return prepared.filter((entry) => {
    if (entry.template.role !== role) return false;
    if (role === 'normal' && !templateMatchesRegion(entry.template, regionId)) return false;
    if (spawnOnly && !entry.isValidSpawnTemplate) return false;
    if (excludeSpawn && entry.isSpawnExcluded) return false;
    if (!allowNoLoop && entry.template.noLoop) return false;
    if (entry.template.generation.max <= 0) return false;
    if (!relaxMax) {
      const cap = entry.template.generation.unique
        ? Math.min(1, entry.template.generation.max)
        : entry.template.generation.max;
      if (cap <= 0) return false;
      if ((usedCounts.get(entry.familyId) || 0) >= cap) return false;
    }
    return true;
  });
}

import { planCellGuarantees } from './cell-guarantees.js';
import { planRangePatches } from './cell-range-planner.js';
import {
  hasTemplateCellRanges,
  rollConstrainedStripCellTypes,
} from './template-cell-ranges.js';

// Enumerable during generation so placement transforms and budget rollbacks preserve provenance.
// Removed before exposing the generated map.
function guaranteeSource(cell, rolledType) {
  const pool = cell.typePool || [];
  const allowed = [...new Set(pool.filter(p => Number(p.weight) > 0).map(p => p.type))];
  return allowed.length >= 2 ? { allowed, rolledType } : null;
}

function pickCellType(cell, typeMap, typeRng) {
  const pool = Array.isArray(cell?.typePool) ? cell.typePool : [];
  if (pool.length < 2 || !typeRng) return cell?.type;
  const picked = typeRng.weighted(pool, (entry) => Math.max(0, Number(entry.weight) || 0));
  return picked?.type || cell.type;
}

function resolvedStripMetrics(cells, entry) {
  if (entry.metrics.isResourceOverridden && entry.metrics.isDifficultyOverridden) {
    return { resource: entry.metrics.resource, difficulty: entry.metrics.difficulty };
  }
  let autoResource = 0;
  let autoDifficulty = 0;
  for (const cell of cells) {
    const def = entry.typeMap.get(cell.type) || entry.typeMap.get('empty');
    autoResource += Number(def?.resource) || 0;
    autoDifficulty += Number(def?.difficulty) || 0;
  }
  return {
    resource: entry.metrics.isResourceOverridden
      ? entry.metrics.resource
      : Math.round(autoResource * 100) / 100,
    difficulty: entry.metrics.isDifficultyOverridden
      ? entry.metrics.difficulty
      : Math.round(autoDifficulty * 100) / 100,
  };
}

function buildStripInstance({ id, entry, variant, origin, regionId, role, bridgeBetween = null, typeRng }) {
  const placed = placeCellsAt(variant.cells, origin.x, origin.y);
  const rolledTypes = rollConstrainedStripCellTypes(placed, entry.template.cellRanges, typeRng);
  const cells = placed.map((cell, idx) => {
    const rawType = rolledTypes[idx];
    const type = role !== 'spawn' && rawType === 'spawn' ? 'empty' : rawType;
    const def = entry.typeMap.get(type) || entry.typeMap.get('empty');
    return {
      index: cell.index,
      rx: cell.rx,
      ry: cell.ry,
      x: cell.x,
      y: cell.y,
      type,
      _guaranteeSource: guaranteeSource(cell, rawType),
      difficultyOffset: def?.supportsOffset ? (cell.difficultyOffset || 0) : 0,
      isPortal: Boolean(cell.isPortal),
      openDirs: cell.openDirs,
      endFactor: variant.endFactors?.[idx] ?? 0.5,
      enemyLevel: null,
    };
  });
  const resolved = resolvedStripMetrics(cells, entry);
  return {
    id,
    familyId: entry.familyId,
    templateId: entry.template.id,
    templateName: entry.template.name,
    role,
    noLoop: Boolean(entry.template.noLoop) && role === 'normal',
    ...(hasTemplateCellRanges(entry.template.cellRanges) ? { cellRanges: clone(entry.template.cellRanges) } : {}),
    regionId,
    bridgeBetween,
    origin: { x: origin.x, y: origin.y },
    rotation: variant.rotation,
    shapeSignature: entry.signature,
    resource: resolved.resource,
    difficulty: resolved.difficulty,
    distanceFromSpawn: 0,
    level: 1,
    cells,
  };
}

/* ------------------------------------------------------------------ *
 * 阶段 1：区域内局部成环生长（松散度 + 非环 + 出入口格 + 单格交叉）
 * ------------------------------------------------------------------ */

const SPECIAL_TYPES = new Set(['shop', 'elite', 'reward', 'rest', 'spawn']);

function crossCellPenalty(typeA, typeB) {
  if (typeA === 'empty' && typeB === 'empty') return 0;
  if (typeA === 'empty' || typeB === 'empty') return 3;
  if (SPECIAL_TYPES.has(typeA) && SPECIAL_TYPES.has(typeB)) return 36;
  if (SPECIAL_TYPES.has(typeA) || SPECIAL_TYPES.has(typeB)) return 22;
  return 12;
}

function shortestStripPath(adj, fromId, toId) {
  if (fromId === toId) return 0;
  const visited = new Set([fromId]);
  const queue = [[fromId, 0]];
  for (let i = 0; i < queue.length; i += 1) {
    const [cur, d] = queue[i];
    for (const nxt of adj.get(cur) || []) {
      if (nxt === toId) return d + 1;
      if (!visited.has(nxt)) {
        visited.add(nxt);
        queue.push([nxt, d + 1]);
      }
    }
  }
  return Infinity;
}

function generateLocalRegion({
  region,
  targetCount,
  isStartRegion,
  prepared,
  topology,
  budgetHint,
  globalCounts,
  rng,
  typeRng,
  idPrefix,
}) {
  const regionTypeId = region.regionTypeId || region.id;
  const localCounts = new Map(globalCounts);
  const strips = [];
  const stripById = new Map();
  const links = [];
  const adj = new Map();
  const cellOwners = new Map(); // coordKey -> [{ stripId, cellIndex, type, endFactor, isPortal }]
  const looseness = clamp(Number(topology.looseness ?? 0.55), 0, 1);
  const effectiveMinCycle = clamp(Math.round(Number(topology.minCycleLength ?? 3) || 3), 3, Math.max(3, targetCount));
  const useLocalClustering = Boolean(topology.localClustering) && targetCount >= 5;
  const clusterQuota = useLocalClustering ? Math.min(3, Math.max(2, Math.floor(targetCount * 0.4))) : 0;
  const clusterAnchorIds = new Set();
  let clusterCenter = null;
  let clusterPlaced = 0;
  const maxNoLoop = Math.max(0, Number(region.maxNoLoop ?? 0));
  let noLoopPlaced = 0;

  const crossInfo = new Map();
  const addStripState = (strip) => {
    const neighbors = stripNeighbors(strip.cells);
    crossInfo.set(strip.id, { strict: needsStrictCross(strip.cells), axes: strip.cells.map((_, i) => straightAxis(strip.cells, i, neighbors)) });
    strips.push(strip);
    stripById.set(strip.id, strip);
    adj.set(strip.id, new Set());
    if (strip.noLoop) noLoopPlaced += 1;
    for (const cell of strip.cells) {
      const k = coordKey(cell.x, cell.y);
      const list = cellOwners.get(k) || [];
      list.push({
        stripId: strip.id,
        cellIndex: cell.index,
        type: cell.type,
        endFactor: cell.endFactor ?? 0.5,
        isPortal: Boolean(cell.isPortal),
      });
      cellOwners.set(k, list);
    }
    localCounts.set(strip.familyId, (localCounts.get(strip.familyId) || 0) + 1);
  };

  const addLinkState = (link) => {
    const a = link.a.stripId;
    const b = link.b.stripId;
    if (a === b || adj.get(a)?.has(b)) return false;
    links.push(link);
    adj.get(a).add(b);
    adj.get(b).add(a);
    return true;
  };

  // 1. 放置区域起始条带（出生区只从预设带出生点模板中抽取，其他区域严格排除带出生点模板）
  let startPool = [];
  if (isStartRegion) {
    startPool = eligiblePoolForRegion(prepared, regionTypeId, 'normal', localCounts, {
      spawnOnly: true,
      allowNoLoop: false,
    });
    if (!startPool.length) {
      startPool = eligiblePoolForRegion(prepared, regionTypeId, 'normal', localCounts, {
        relaxMax: true,
        spawnOnly: true,
        allowNoLoop: false,
      });
    }
  }
  if (isStartRegion && !startPool.length) throw new Error(`区域 ${region.id} 没有可用的出生条带。`);
  if (!startPool.length) {
    startPool = eligiblePoolForRegion(prepared, regionTypeId, 'normal', localCounts, {
      excludeSpawn: true,
      allowNoLoop: false,
    });
  }
  if (!startPool.length) {
    startPool = eligiblePoolForRegion(prepared, regionTypeId, 'normal', localCounts, {
      relaxMax: true,
      excludeSpawn: true,
      allowNoLoop: false,
    });
  }
  if (!startPool.length) throw new Error(`区域 ${region.id} 没有可用的普通起始条带。`);

  const startEntry = rng.weighted(startPool, (e) => e.template.generation.weight) || startPool[0];
  const startVariant = rng.pick(startEntry.rotations) || startEntry.rotations[0];
  const firstStrip = buildStripInstance({
    id: `${idPrefix}_s1`,
    entry: startEntry,
    variant: startVariant,
    origin: { x: 0, y: 0 },
    regionId: region.id,
    role: isStartRegion ? 'spawn' : 'normal',
    typeRng,
  });
  addStripState(firstStrip);

  let curR = firstStrip.resource;
  let curD = firstStrip.difficulty;

  // 2. 逐步生长其余条带
  for (let step = 1; step < targetCount; step += 1) {
    const cycleCount = links.length - strips.length + 1;
    const canCloseMinCycle = strips.length >= effectiveMinCycle - 1;
    const needCycleNow =
      cycleCount < topology.minLoopsPerRegion &&
      canCloseMinCycle &&
      (strips.length >= targetCount - 2 || strips.length >= effectiveMinCycle - 1);
    const inClusterPhase =
      useLocalClustering &&
      clusterAnchorIds.size > 0 &&
      clusterPlaced < clusterQuota &&
      !(needCycleNow && strips.length >= targetCount - 1);
    // 只有成环后且未达该区 maxNoLoop 上限时，才允许抽取非环模板
    const allowNoLoopNow = cycleCount >= topology.minLoopsPerRegion && noLoopPlaced < maxNoLoop;

    let pool = eligiblePoolForRegion(prepared, regionTypeId, 'normal', localCounts, {
      excludeSpawn: true,
      allowNoLoop: allowNoLoopNow,
    });
    if (!pool.length) {
      pool = eligiblePoolForRegion(prepared, regionTypeId, 'normal', localCounts, {
        relaxMax: true,
        excludeSpawn: true,
        allowNoLoop: allowNoLoopNow,
      });
    }
    if (!pool.length) break;

    // 预算引导采样排序
    const rem = Math.max(1, targetCount - strips.length);
    const wantR = (budgetHint.targetR - curR) / rem;
    const wantD = (budgetHint.targetD - curD) / rem;

    const scoredPool = pool.map((entry) => {
      const dist =
        Math.abs(entry.metrics.resource - wantR) / Math.max(10, Math.abs(wantR) + 10) +
        Math.abs(entry.metrics.difficulty - wantD) / Math.max(10, Math.abs(wantD) + 10);
      const budgetFactor = 1 / (0.35 + dist);
      // 若允许非环且本区还没放非环条带，适度提升非环模板抽样机会
      const noLoopBoost = allowNoLoopNow && entry.template.noLoop && noLoopPlaced === 0 ? 1.45 : 1;
      return {
        entry,
        weight: Math.max(0.05, entry.template.generation.weight * budgetFactor * noLoopBoost),
      };
    });

    const sampleEntries = [];
    const poolCopy = [...scoredPool];
    while (sampleEntries.length < Math.min(7, scoredPool.length) && poolCopy.length > 0) {
      const pick = rng.weighted(poolCopy, (item) => item.weight);
      if (!pick) break;
      sampleEntries.push(pick.entry);
      poolCopy.splice(poolCopy.indexOf(pick), 1);
    }

    const allExistingCells = strips.flatMap((s) => s.cells);
    const regionCenter = centroidOfCells(allExistingCells);
    const preferCross = topology.allowCrossing && rng.chance(topology.crossChance);
    // 根据松散度动态调节向心拉拢（紧凑强聚集，松散鼓励舒展外扩）
    const centerPull = (1 - looseness) * 3.6 - looseness * 0.85;

    const candidates = [];
    const seenPlacements = new Set();
    let hasClosingCandidate = false;

    const evaluatePlacement = (entry, variant, ox, oy) => {
      const pKey = `${entry.template.id}:${variant.rotation}:${ox}:${oy}`;
      if (seenPlacements.has(pKey)) return;
      seenPlacements.add(pKey);

      const isNoLoopTemplate = Boolean(entry.template.noLoop);
      const placedCells = placeCellsAt(variant.cells, ox, oy);
      const overlapByStrip = new Map();

      for (const cell of placedCells) {
        const k = coordKey(cell.x, cell.y);
        const owners = cellOwners.get(k);
        if (!owners || owners.length === 0) continue;
        if (!topology.allowCrossing) return;
        if (owners.length >= 2) return;
        const owner = owners[0];
        const ownerStrip = stripById.get(owner.stripId);
        // 已有非环条带不能再增加连接；交叉也必须满足双方出入口格限制（选项 A）
        if (!ownerStrip || ownerStrip.noLoop) return;
        if (!cellAllowsConnection(ownerStrip.cells, owner.cellIndex)) return;
        if (!cellAllowsConnection(placedCells, cell.index)) return;
        // 方案 1 硬约束：禁止两个非空格交叉（至少一方必须是通道/空）
        if (cell.type !== 'empty' && owner.type !== 'empty') return;
        const info = crossInfo.get(owner.stripId);
        if (variant.strictCross || info?.strict) {
          const axis = variant.axes[cell.index], otherAxis = info?.axes[owner.cellIndex];
          if (!axis || !otherAxis || axis === otherAxis) return;
        }

        const list = overlapByStrip.get(owner.stripId) || [];
        list.push({
          newIdx: cell.index,
          oldIdx: owner.cellIndex,
          x: cell.x,
          y: cell.y,
          newType: cell.type,
          oldType: owner.type,
          newEnd: variant.endFactors[cell.index] ?? 0.5,
          oldEnd: owner.endFactor ?? 0.5,
        });
        if (list.length > 1) return;
        overlapByStrip.set(owner.stripId, list);
      }

      // 非环条带绝不允许同时交叉 >=2 条已有条带
      if (isNoLoopTemplate && overlapByStrip.size > 1) return;

      // 收集可开门的相邻已有条带（过滤掉非环宿主与非出入口格）
      const doorTargets = new Map();
      let clusterWallContacts = 0;
      let wallContacts = 0;
      for (const cell of placedCells) {
        const canConnectHere = cellAllowsConnection(placedCells, cell.index);
        for (const dirId of DIR_IDS) {
          const d = DIRECTIONS[dirId];
          const nk = coordKey(cell.x + d.dx, cell.y + d.dy);
          const owners = cellOwners.get(nk);
          if (!owners) continue;
          wallContacts += 1;
          for (const owner of owners) {
            if (clusterAnchorIds.has(owner.stripId)) clusterWallContacts += 1;
            if (!canConnectHere) continue;
            if (overlapByStrip.has(owner.stripId)) continue;
            const ownerStrip = stripById.get(owner.stripId);
            if (!ownerStrip || ownerStrip.noLoop) continue;
            if (!cellAllowsConnection(ownerStrip.cells, owner.cellIndex)) continue;
            const list = doorTargets.get(owner.stripId) || [];
            list.push({
              newIdx: cell.index,
              oldIdx: owner.cellIndex,
              dirFromOld: DIRECTIONS[dirId].opposite,
              newEnd: variant.endFactors[cell.index] ?? 0.5,
              oldEnd: owner.endFactor ?? 0.5,
            });
            doorTargets.set(owner.stripId, list);
          }
        }
      }

      const crossIds = [...overlapByStrip.keys()];
      const doorIds = [...doorTargets.keys()];
      if (crossIds.length === 0 && doorIds.length === 0) return;

      // 校验交叉组合本身是否形成违背最小环长度的短环
      if (crossIds.length >= 2 && effectiveMinCycle > 3) {
        for (let i = 0; i < crossIds.length; i += 1) {
          for (let j = i + 1; j < crossIds.length; j += 1) {
            if (shortestStripPath(adj, crossIds[i], crossIds[j]) + 2 < effectiveMinCycle) return;
          }
        }
      }

      // 按松散度偏好在同对条带的多个可选门中择优
      const pickBestDoor = (list) => {
        const sorted = [...list].sort((a, b) => {
          const da = Math.abs((a.newEnd + a.oldEnd) / 2 - looseness);
          const db = Math.abs((b.newEnd + b.oldEnd) / 2 - looseness);
          return da - db;
        });
        return sorted[0];
      };

      const chosenLinks = [];
      let penalty = 0;
      for (const sid of crossIds) {
        const hit = overlapByStrip.get(sid)[0];
        chosenLinks.push({
          type: 'cross',
          targetStripId: sid,
          oldIdx: hit.oldIdx,
          newIdx: hit.newIdx,
          x: hit.x,
          y: hit.y,
          avgEnd: (hit.newEnd + hit.oldEnd) / 2,
        });
        penalty += crossCellPenalty(hit.newType, hit.oldType);
      }

      // 将候选门按松散度匹配度与局部堆积偏好排序
      const rankedDoorIds = doorIds
        .map((sid) => {
          const bestChoice = pickBestDoor(doorTargets.get(sid));
          const avgEnd = (bestChoice.newEnd + bestChoice.oldEnd) / 2;
          const clusterBonus = inClusterPhase && clusterAnchorIds.has(sid) ? 0.8 : 0;
          return {
            sid,
            choice: bestChoice,
            avgEnd,
            fit: 1 - Math.abs(avgEnd - looseness) + clusterBonus + rng.float(0, 0.12),
          };
        })
        .sort((a, b) => b.fit - a.fit);

      const canCloseWith = (sid) =>
        chosenLinks.every((lk) => shortestStripPath(adj, lk.targetStripId, sid) + 2 >= effectiveMinCycle);

      if (chosenLinks.length === 0 && rankedDoorIds.length > 0) {
        // 如果急需闭合大环，优先选能配对形成合法最小环的第一条门
        let firstIdx = 0;
        if (!isNoLoopTemplate && (needCycleNow || topology.extraLoopChance > 0) && rankedDoorIds.length >= 2) {
          outerPair: for (let i = 0; i < rankedDoorIds.length; i += 1) {
            for (let j = i + 1; j < rankedDoorIds.length; j += 1) {
              if (shortestStripPath(adj, rankedDoorIds[i].sid, rankedDoorIds[j].sid) + 2 >= effectiveMinCycle) {
                firstIdx = i;
                break outerPair;
              }
            }
          }
        }
        const [picked] = rankedDoorIds.splice(firstIdx, 1);
        chosenLinks.push({
          type: 'door',
          targetStripId: picked.sid,
          oldIdx: picked.choice.oldIdx,
          newIdx: picked.choice.newIdx,
          dirFromOld: picked.choice.dirFromOld,
          avgEnd: picked.avgEnd,
        });
      }

      // 非环条带严格保持度数 = 1，绝不补第二条门；且第二条门必须满足最小环长度
      let closedCycleLen = 0;
      let closedLeafCount = 0;
      if (!isNoLoopTemplate && chosenLinks.length === 1 && rankedDoorIds.length > 0) {
        const validClosures = rankedDoorIds.filter((cand) => canCloseWith(cand.sid));
        if (validClosures.length > 0 && (needCycleNow || rng.chance(topology.extraLoopChance))) {
          // 优先连接末端支路或更远条带以形成有趣的绿线回环
          validClosures.sort((a, b) => {
            const leafA = (adj.get(a.sid)?.size || 0) <= 1 ? 1 : 0;
            const leafB = (adj.get(b.sid)?.size || 0) <= 1 ? 1 : 0;
            if (leafA !== leafB) return leafB - leafA;
            const dA = shortestStripPath(adj, chosenLinks[0].targetStripId, a.sid);
            const dB = shortestStripPath(adj, chosenLinks[0].targetStripId, b.sid);
            return dB - dA;
          });
          const picked = validClosures[0];
          closedCycleLen = shortestStripPath(adj, chosenLinks[0].targetStripId, picked.sid) + 2;
          closedLeafCount =
            ((adj.get(chosenLinks[0].targetStripId)?.size || 0) <= 1 ? 1 : 0) +
            ((adj.get(picked.sid)?.size || 0) <= 1 ? 1 : 0);
          chosenLinks.push({
            type: 'door',
            targetStripId: picked.sid,
            oldIdx: picked.choice.oldIdx,
            newIdx: picked.choice.newIdx,
            dirFromOld: picked.choice.dirFromOld,
            avgEnd: picked.avgEnd,
          });
        }
      }

      if (isNoLoopTemplate && chosenLinks.length !== 1) return;

      const closesLoop = chosenLinks.length >= 2;
      if (closesLoop) hasClosingCandidate = true;
      const meanEndFactor =
        chosenLinks.reduce((sum, lk) => sum + (lk.avgEnd ?? 0.5), 0) / Math.max(1, chosenLinks.length);
      const loosenessScore = (1 - Math.abs(meanEndFactor - looseness)) * 88;
      const cCenter = centroidOfCells(placedCells);
      const distCenter = Math.hypot(cCenter.x - regionCenter.x, cCenter.y - regionCenter.y);

      const spacingPenalty = region.ringSpacing === 'spacious' ? 12 : region.ringSpacing === 'balanced' ? 4 : 0;
      let score = loosenessScore - spacingPenalty * Math.max(0, wallContacts - chosenLinks.length);
      if (needCycleNow && closesLoop) score += 1000 + closedCycleLen * 12;
      else if (closesLoop) score += 42 + closedLeafCount * 18 + Math.min(closedCycleLen, 8) * 4;

      // 局部密集堆积（红区效果）：在聚集阶段把多条带拉到聚集核心附近紧密相连，外围阶段则适度舒展
      if (useLocalClustering && clusterCenter) {
        const distCluster = Math.hypot(cCenter.x - clusterCenter.x, cCenter.y - clusterCenter.y);
        const connectsToCluster = chosenLinks.some((lk) => clusterAnchorIds.has(lk.targetStripId));
        if (inClusterPhase) {
          if (connectsToCluster) score += 68;
          score += Math.min(clusterWallContacts, 5) * 8;
          score -= distCluster * 4.2;
        } else if (!needCycleNow) {
          score += Math.min(distCluster, 10) * 1.6;
        }
      }

      const hasCross = crossIds.length > 0;
      if (hasCross === preferCross) score += 14;
      if (crossIds.length > 1) score -= 14;
      score -= penalty;
      score -= distCenter * centerPull;
      score += rng.float(0, 6);

      candidates.push({
        entry,
        variant,
        ox,
        oy,
        chosenLinks,
        closesLoop,
        connectsToCluster: chosenLinks.some((lk) => clusterAnchorIds.has(lk.targetStripId)),
        score,
      });
    };

    // 仅从非 noLoop 的已有条带向外生长
    const growableHosts = rng.shuffle(strips.filter((s) => !s.noLoop));
    if (inClusterPhase) {
      growableHosts.sort((a, b) => Number(clusterAnchorIds.has(b.id)) - Number(clusterAnchorIds.has(a.id)));
    }
    const candCap = needCycleNow ? 360 : 160;
    for (const entry of sampleEntries) {
      for (const variant of rng.shuffle([...entry.rotations])) {
        // 预先筛选并按松散度排序新条带的可连接格
        const newConnectCells = variant.cells
          .map((c, idx) => ({ c, idx, end: variant.endFactors[idx] ?? 0.5 }))
          .filter((item) => !variant.hasPortals || item.c.isPortal)
          .sort((a, b) => Math.abs(a.end - looseness) - Math.abs(b.end - looseness));

        for (const host of growableHosts) {
          if (candidates.length >= candCap && (!needCycleNow || hasClosingCandidate)) break;
          // 宿主可开门端口（过滤出入口格 + 按松散度优先排序）
          const hostPorts = exteriorDoorPorts(host.cells, cellOwners)
            .filter((p) => cellAllowsConnection(host.cells, p.cellIndex))
            .map((p) => ({
              p,
              diff: Math.abs((host.cells[p.cellIndex]?.endFactor ?? 0.5) - looseness) + rng.float(0, 0.15),
            }))
            .sort((a, b) => a.diff - b.diff)
            .slice(0, 10)
            .map((x) => x.p);

          for (const port of hostPorts) {
            for (const { c } of newConnectCells) {
              evaluatePlacement(entry, variant, port.nx - c.rx, port.ny - c.ry);
            }
          }

          // 宿主单格交叉候选（过滤出入口格 + 按松散度优先排序）
          if (topology.allowCrossing) {
            const hostCells = host.cells
              .filter((hc) => cellAllowsConnection(host.cells, hc.index))
              .filter((hc) => (cellOwners.get(coordKey(hc.x, hc.y)) || []).length < 2)
              .map((hc) => ({
                hc,
                diff: Math.abs((hc.endFactor ?? 0.5) - looseness) + rng.float(0, 0.15),
              }))
              .sort((a, b) => a.diff - b.diff)
              .slice(0, 6)
              .map((x) => x.hc);

            for (const hc of hostCells) {
              for (const { c } of newConnectCells) {
                if (hc.type !== 'empty' && c.type !== 'empty') continue;
                evaluatePlacement(entry, variant, hc.x - c.rx, hc.y - c.ry);
              }
            }
          }
        }
      }
    }

    if (!candidates.length) break;
    candidates.sort((a, b) => b.score - a.score);
    const topK = candidates.slice(0, Math.min(3, candidates.length));
    const best = needCycleNow && topK[0].closesLoop ? topK[0] : rng.pick(topK);

    const newStrip = buildStripInstance({
      id: `${idPrefix}_s${strips.length + 1}`,
      entry: best.entry,
      variant: best.variant,
      origin: { x: best.ox, y: best.oy },
      regionId: region.id,
      role: 'normal',
      typeRng,
    });
    addStripState(newStrip);
    curR += newStrip.resource;
    curD += newStrip.difficulty;

    for (const lk of best.chosenLinks) {
      if (lk.type === 'door') {
        addLinkState({
          id: `${idPrefix}_l${links.length + 1}`,
          type: 'door',
          a: { stripId: lk.targetStripId, cellIndex: lk.oldIdx },
          b: { stripId: newStrip.id, cellIndex: lk.newIdx },
          dir: lk.dirFromOld,
          isBridgeLink: false,
        });
      } else {
        addLinkState({
          id: `${idPrefix}_l${links.length + 1}`,
          type: 'cross',
          a: { stripId: lk.targetStripId, cellIndex: lk.oldIdx },
          b: { stripId: newStrip.id, cellIndex: lk.newIdx },
          cell: { x: lk.x, y: lk.y },
          isBridgeLink: false,
        });
      }
    }

    // 局部密集堆积锚点初始化与推进
    if (useLocalClustering && !newStrip.noLoop) {
      if (clusterAnchorIds.size === 0 && strips.length >= 2) {
        clusterAnchorIds.add(newStrip.id);
        clusterCenter = centroidOfCells(newStrip.cells);
      } else if (inClusterPhase && best.connectsToCluster) {
        clusterAnchorIds.add(newStrip.id);
        clusterPlaced += 1;
        const clusterCells = strips.filter((s) => clusterAnchorIds.has(s.id)).flatMap((s) => s.cells);
        clusterCenter = centroidOfCells(clusterCells);
      }
    }
  }

  // 3. 后置贴墙补门成环（绿线效果：先满足最少环数，再按 extraLoopChance 补连邻近支路，严格遵守最小环长度、非环与出入口格）
  let cycleCount = links.length - strips.length + 1;
  const collectAdjacentDoorCandidates = () => {
    const pairs = [];
    for (let i = 0; i < strips.length; i += 1) {
      const a = strips[i];
      if (a.noLoop) continue;
      for (let j = i + 1; j < strips.length; j += 1) {
        const b = strips[j];
        if (b.noLoop || adj.get(a.id).has(b.id)) continue;
        const cellPairs = adjacentCellPairs(a.cells, b.cells).filter(
          (p) => cellAllowsConnection(a.cells, p.aIndex) && cellAllowsConnection(b.cells, p.bIndex),
        );
        if (!cellPairs.length) continue;
        const d = shortestStripPath(adj, a.id, b.id);
        if (d + 1 < effectiveMinCycle) continue;
        const leafBonus = ((adj.get(a.id)?.size || 0) <= 1 ? 1 : 0) + ((adj.get(b.id)?.size || 0) <= 1 ? 1 : 0);
        pairs.push({ a, b, cellPairs, dist: d, leafBonus });
      }
    }
    pairs.sort((p1, p2) => p2.leafBonus - p1.leafBonus || p2.dist - p1.dist);
    return pairs;
  };

  if (cycleCount < topology.minLoopsPerRegion) {
    for (const cand of collectAdjacentDoorCandidates()) {
      if (cycleCount >= topology.minLoopsPerRegion) break;
      if (adj.get(cand.a.id).has(cand.b.id)) continue;
      if (shortestStripPath(adj, cand.a.id, cand.b.id) + 1 < effectiveMinCycle) continue;
      const pick = rng.pick(cand.cellPairs);
      if (
        addLinkState({
          id: `${idPrefix}_l${links.length + 1}`,
          type: 'door',
          a: { stripId: cand.a.id, cellIndex: pick.aIndex },
          b: { stripId: cand.b.id, cellIndex: pick.bIndex },
          dir: pick.dir,
          isBridgeLink: false,
        })
      ) {
        cycleCount += 1;
      }
    }
  }

  if (topology.extraLoopChance > 0) {
    for (const cand of collectAdjacentDoorCandidates()) {
      if (adj.get(cand.a.id).has(cand.b.id)) continue;
      if (shortestStripPath(adj, cand.a.id, cand.b.id) + 1 < effectiveMinCycle) continue;
      if (!rng.chance(topology.extraLoopChance)) continue;
      const pick = rng.pick(cand.cellPairs);
      if (
        addLinkState({
          id: `${idPrefix}_l${links.length + 1}`,
          type: 'door',
          a: { stripId: cand.a.id, cellIndex: pick.aIndex },
          b: { stripId: cand.b.id, cellIndex: pick.bIndex },
          dir: pick.dir,
          isBridgeLink: false,
        })
      ) {
        cycleCount += 1;
      }
    }
  }

  return {
    region,
    strips,
    links,
    cycles: Math.max(0, links.length - strips.length + 1),
    localCounts,
  };
}

/* ------------------------------------------------------------------ *
 * 阶段 2：区域整体旋转/平移 + 向量差哈希 O(1) 三角刚体拼装
 * ------------------------------------------------------------------ */

function transformLocalRegion(local, rotation, dx = 0, dy = 0) {
  const strips = local.strips.map((strip) => {
    const newCells = strip.cells.map((cell) => {
      const pt = rotatePointCW(cell.x, cell.y, rotation);
      return { ...cell, x: pt.rx + dx, y: pt.ry + dy, openDirs: rotateOpenDirs(cell.openDirs, rotation) };
    });
    const b = boundsOfCells(newCells);
    return {
      ...strip,
      rotation: (strip.rotation + rotation) % 4,
      origin: { x: b.minX, y: b.minY },
      cells: newCells,
    };
  });
  const links = local.links.map((link) => {
    if (link.type === 'door') {
      return {
        ...link,
        a: { ...link.a },
        b: { ...link.b },
        dir: rotateDirCW(link.dir, rotation),
      };
    }
    const pt = rotatePointCW(link.cell.x, link.cell.y, rotation);
    return {
      ...link,
      a: { ...link.a },
      b: { ...link.b },
      cell: { x: pt.rx + dx, y: pt.ry + dy },
    };
  });
  return { ...local, strips, links };
}

function occupiedSetOfStrips(strips) {
  const set = new Set();
  for (const s of strips) {
    for (const c of s.cells) set.add(coordKey(c.x, c.y));
  }
  return set;
}

function paddedHaloOfSet(occSet) {
  const halo = new Set(occSet);
  for (const k of occSet) {
    const [xs, ys] = k.split(',');
    const x = Number(xs);
    const y = Number(ys);
    for (const dirId of DIR_IDS) {
      const d = DIRECTIONS[dirId];
      halo.add(coordKey(x + d.dx, y + d.dy));
    }
  }
  return halo;
}

/**
 * 收集区域可挂载跨区桥接条带的外边界门端口：
 * - 跳过 noLoop 非环条带（桥接绝不连到非环条带上）；
 * - 严格遵循出入口格（isPortal）限制。
 */
function regionExteriorPorts(local) {
  const occ = occupiedSetOfStrips(local.strips);
  const ports = [];
  for (const strip of local.strips) {
    if (strip.noLoop) continue;
    for (const cell of strip.cells) {
      if (!cellAllowsConnection(strip.cells, cell.index)) continue;
      for (const dirId of DIR_IDS) {
        const d = DIRECTIONS[dirId];
        const nx = cell.x + d.dx;
        const ny = cell.y + d.dy;
        if (occ.has(coordKey(nx, ny))) continue;
        ports.push({
          stripId: strip.id,
          cellIndex: cell.index,
          x: cell.x,
          y: cell.y,
          dir: dirId,
          nx,
          ny,
        });
      }
    }
  }
  return ports;
}

/**
 * 在 hostOcc 之外放置一座独立桥接条带（仅用门）：
 * - 若桥无出入口格（!hasPortals）：严格强制一端（首/尾）接区域1，另一端（尾/首）接区域2；
 * - 若桥有出入口格（hasPortals）：两端均须落在出入口格上，且严格分属不同格（若首尾均是出入口格，则强制首尾对端）。
 */
function candidateBridgePlacements(bridgeEntry, hostPort, forbiddenOcc, forbiddenHalo, rng) {
  const results = [];
  const dirOut = hostPort.dir;
  for (const variant of rng.shuffle([...bridgeEntry.rotations])) {
    const len = variant.cells.length;
    const hasPortals = variant.hasPortals;
    const portalIndices = variant.cells
      .map((c, idx) => (c.isPortal ? idx : -1))
      .filter((idx) => idx >= 0);
    const headIdx = variant.headIdx ?? 0;
    const tailIdx = variant.tailIdx ?? Math.max(0, len - 1);

    // 决定合法的 (anchorIdx, allowedExitSet) 对
    const anchorExitPairs = [];
    if (len <= 1) {
      anchorExitPairs.push({ anchorIdx: 0, exitSet: new Set([0]) });
    } else if (!hasPortals) {
      // 无出入口格：严格首接一区、尾接另一区（绝不连在同一端或中段）
      anchorExitPairs.push({ anchorIdx: headIdx, exitSet: new Set([tailIdx]) });
      if (tailIdx !== headIdx) {
        anchorExitPairs.push({ anchorIdx: tailIdx, exitSet: new Set([headIdx]) });
      }
    } else if (portalIndices.length >= 2) {
      // 有 >=2 个出入口格：若首尾恰为出入口格则首尾对端；否则任选两个不同出入口格
      const headIsPortal = Boolean(variant.cells[headIdx]?.isPortal);
      const tailIsPortal = Boolean(variant.cells[tailIdx]?.isPortal);
      if (headIsPortal && tailIsPortal && portalIndices.length === 2) {
        anchorExitPairs.push({ anchorIdx: headIdx, exitSet: new Set([tailIdx]) });
        anchorExitPairs.push({ anchorIdx: tailIdx, exitSet: new Set([headIdx]) });
      } else {
        for (const aIdx of portalIndices) {
          const others = portalIndices.filter((idx) => idx !== aIdx);
          if (others.length) anchorExitPairs.push({ anchorIdx: aIdx, exitSet: new Set(others) });
        }
      }
    } else {
      // 极端容错：只标了 1 个出入口格时，兜底取其对侧端点
      const aIdx = portalIndices[0];
      const opp = aIdx === headIdx ? tailIdx : headIdx;
      anchorExitPairs.push({ anchorIdx: aIdx, exitSet: new Set([opp]) });
    }

    for (const { anchorIdx, exitSet } of rng.shuffle(anchorExitPairs)) {
      const anchorCell = variant.cells[anchorIdx];
      const ox = hostPort.nx - anchorCell.rx;
      const oy = hostPort.ny - anchorCell.ry;
      const placed = placeCellsAt(variant.cells, ox, oy);
      let ok = true;
      for (const c of placed) {
        const k = coordKey(c.x, c.y);
        if (forbiddenOcc.has(k) || (forbiddenHalo && forbiddenHalo.has(k))) {
          ok = false;
          break;
        }
      }
      if (!ok) continue;

      const bridgeOcc = new Set(placed.map((c) => coordKey(c.x, c.y)));
      const exits = [];
      for (const c of placed) {
        if (!exitSet.has(c.index)) continue;
        for (const dId of DIR_IDS) {
          const d = DIRECTIONS[dId];
          const nx = c.x + d.dx;
          const ny = c.y + d.dy;
          const nk = coordKey(nx, ny);
          if (bridgeOcc.has(nk) || forbiddenOcc.has(nk)) continue;
          if (forbiddenHalo && forbiddenHalo.has(nk)) continue;
          exits.push({
            cellIndex: c.index,
            x: c.x,
            y: c.y,
            dir: dId,
            nx,
            ny,
          });
        }
      }
      if (!exits.length) continue;
      results.push({
        entry: bridgeEntry,
        variant,
        ox,
        oy,
        cells: placed,
        bridgeOcc,
        hostLink: {
          hostStripId: hostPort.stripId,
          hostCellIndex: hostPort.cellIndex,
          bridgeCellIndex: anchorIdx,
          dirFromHost: dirOut,
        },
        exits,
      });
    }
  }
  return results;
}

function buildRegionCDeltaIndex(localC, rng) {
  const rotatedVariants = [];
  for (let rot = 0; rot < 4; rot += 1) {
    const transformed = transformLocalRegion(localC, rot, 0, 0);
    const ports = regionExteriorPorts(transformed);
    const occ = occupiedSetOfStrips(transformed.strips);
    const deltaMap = new Map();
    const shuffledPorts = rng.shuffle([...ports]);
    const sampled = shuffledPorts.slice(0, Math.min(96, shuffledPorts.length));
    for (let i = 0; i < sampled.length; i += 1) {
      const p1 = sampled[i];
      for (let j = 0; j < sampled.length; j += 1) {
        if (i === j) continue;
        const p2 = sampled[j];
        const dist = Math.abs(p2.x - p1.x) + Math.abs(p2.y - p1.y);
        if (dist < 1) continue;
        const dk = `${p2.x - p1.x},${p2.y - p1.y}`;
        let bucket = deltaMap.get(dk);
        if (!bucket) {
          bucket = [];
          deltaMap.set(dk, bucket);
        }
        if (bucket.length < 10) {
          bucket.push({ p1, p2, dist });
        }
      }
    }
    rotatedVariants.push({ rot, region: transformed, occ, deltaMap });
  }
  return rotatedVariants;
}

function assembleTriangle({ localA, localB, localC, bridgeEntries, rng }) {
  const [tplAB, tplBC, tplCA] = bridgeEntries;
  const regA = transformLocalRegion(localA, 0, 0, 0);
  const occA = occupiedSetOfStrips(regA.strips);
  const haloA = paddedHaloOfSet(occA);
  const portsA = rng.shuffle(regionExteriorPorts(regA));
  const centerA = centroidOfCells(regA.strips.flatMap((s) => s.cells));

  const cIndex = buildRegionCDeltaIndex(localC, rng);

  const abAttempts = [];
  for (const portA of portsA.slice(0, 24)) {
    const bABList = candidateBridgePlacements(tplAB, portA, occA, null, rng);
    for (const bAB of bABList.slice(0, 5)) {
      const occAB = new Set([...occA, ...bAB.bridgeOcc]);
      let placedB = null;
      for (const exitAB of rng.shuffle([...bAB.exits])) {
        const rotsB = rng.shuffle([0, 1, 2, 3]);
        for (const rotB of rotsB) {
          const candB = transformLocalRegion(localB, rotB, 0, 0);
          const portsB = rng.shuffle(regionExteriorPorts(candB));
          const needDir = DIRECTIONS[exitAB.dir].opposite;
          for (const pB of portsB) {
            if (pB.dir !== needDir) continue;
            const ox = exitAB.nx - pB.x;
            const oy = exitAB.ny - pB.y;
            let ok = true;
            for (const s of candB.strips) {
              for (const c of s.cells) {
                const k = coordKey(c.x + ox, c.y + oy);
                if (occAB.has(k) || haloA.has(k)) {
                  ok = false;
                  break;
                }
              }
              if (!ok) break;
            }
            if (!ok) continue;
            placedB = {
              region: transformLocalRegion(candB, 0, ox, oy),
              exitAB,
              portB: { ...pB, x: pB.x + ox, y: pB.y + oy, nx: pB.nx + ox, ny: pB.ny + oy },
            };
            break;
          }
          if (placedB) break;
        }
        if (placedB) break;
      }
      if (placedB) {
        abAttempts.push({ bAB, ...placedB });
        if (abAttempts.length >= 12) break;
      }
    }
    if (abAttempts.length >= 12) break;
  }

  let bestAssembly = null;

  for (const ab of abAttempts) {
    const regB = ab.region;
    const occB = occupiedSetOfStrips(regB.strips);
    const haloB = paddedHaloOfSet(occB);
    const occA_B_AB = new Set([...occA, ...occB, ...ab.bAB.bridgeOcc]);
    const haloAB = paddedHaloOfSet(ab.bAB.bridgeOcc);
    const centerB = centroidOfCells(regB.strips.flatMap((s) => s.cells));

    const portsAC = regionExteriorPorts(regA)
      .filter((p) => !occA_B_AB.has(coordKey(p.nx, p.ny)) && !haloB.has(coordKey(p.nx, p.ny)))
      .sort((p1, p2) => {
        const cross1 = Math.abs((p1.nx - centerA.x) * (centerB.y - centerA.y) - (p1.ny - centerA.y) * (centerB.x - centerA.x));
        const cross2 = Math.abs((p2.nx - centerA.x) * (centerB.y - centerA.y) - (p2.ny - centerA.y) * (centerB.x - centerA.x));
        return cross2 - cross1;
      });
    const portsBC = regionExteriorPorts(regB)
      .filter((p) => !occA_B_AB.has(coordKey(p.nx, p.ny)) && !haloA.has(coordKey(p.nx, p.ny)))
      .sort((p1, p2) => {
        const cross1 = Math.abs((p1.nx - centerB.x) * (centerA.y - centerB.y) - (p1.ny - centerB.y) * (centerA.x - centerB.x));
        const cross2 = Math.abs((p2.nx - centerB.x) * (centerA.y - centerB.y) - (p2.ny - centerB.y) * (centerA.x - centerB.x));
        return cross2 - cross1;
      });

    const candAC = [];
    for (const pA of portsAC.slice(0, 16)) {
      const list = candidateBridgePlacements(tplCA, pA, occA_B_AB, haloB, rng);
      for (const item of list.slice(0, 3)) {
        let touchesAB = false;
        for (const c of item.cells) {
          if (haloAB.has(coordKey(c.x, c.y))) {
            touchesAB = true;
            break;
          }
        }
        if (!touchesAB) candAC.push(item);
      }
      if (candAC.length >= 18) break;
    }

    const candBC = [];
    for (const pB of portsBC.slice(0, 16)) {
      const list = candidateBridgePlacements(tplBC, pB, occA_B_AB, haloA, rng);
      for (const item of list.slice(0, 3)) {
        let touchesAB = false;
        for (const c of item.cells) {
          if (haloAB.has(coordKey(c.x, c.y))) {
            touchesAB = true;
            break;
          }
        }
        if (!touchesAB) candBC.push(item);
      }
      if (candBC.length >= 18) break;
    }

    for (const bAC of candAC) {
      const haloAC = paddedHaloOfSet(bAC.bridgeOcc);
      for (const bBC of candBC) {
        let bridgesConflict = false;
        for (const c of bBC.cells) {
          if (haloAC.has(coordKey(c.x, c.y))) {
            bridgesConflict = true;
            break;
          }
        }
        if (bridgesConflict) continue;

        const occAllSoFar = new Set([...occA_B_AB, ...bAC.bridgeOcc, ...bBC.bridgeOcc]);
        const forbiddenHaloForC = new Set([...haloA, ...haloB, ...haloAB]);

        for (const q1 of bAC.exits.slice(0, 6)) {
          if (forbiddenHaloForC.has(coordKey(q1.nx, q1.ny)) || occAllSoFar.has(coordKey(q1.nx, q1.ny))) continue;
          const needDir1 = DIRECTIONS[q1.dir].opposite;
          for (const q2 of bBC.exits.slice(0, 6)) {
            if (forbiddenHaloForC.has(coordKey(q2.nx, q2.ny)) || occAllSoFar.has(coordKey(q2.nx, q2.ny))) continue;
            const needDir2 = DIRECTIONS[q2.dir].opposite;
            const dk = `${q2.nx - q1.nx},${q2.ny - q1.ny}`;

            for (const cVar of cIndex) {
              const matches = cVar.deltaMap.get(dk);
              if (!matches) continue;
              for (const pair of matches) {
                if (pair.p1.dir !== needDir1 || pair.p2.dir !== needDir2) continue;
                const ox = q1.nx - pair.p1.x;
                const oy = q1.ny - pair.p1.y;
                let ok = true;
                for (const s of cVar.region.strips) {
                  for (const c of s.cells) {
                    const k = coordKey(c.x + ox, c.y + oy);
                    if (occAllSoFar.has(k) || forbiddenHaloForC.has(k)) {
                      ok = false;
                      break;
                    }
                  }
                  if (!ok) break;
                }
                if (!ok) continue;

                const regC = transformLocalRegion(cVar.region, 0, ox, oy);
                const centerC = centroidOfCells(regC.strips.flatMap((s) => s.cells));

                const dAB = Math.hypot(centerA.x - centerB.x, centerA.y - centerB.y);
                const dBC = Math.hypot(centerB.x - centerC.x, centerB.y - centerC.y);
                const dCA = Math.hypot(centerC.x - centerA.x, centerC.y - centerA.y);
                const avgEdge = (dAB + dBC + dCA) / 3;
                const variance =
                  Math.abs(dAB - avgEdge) + Math.abs(dBC - avgEdge) + Math.abs(dCA - avgEdge);
                const allCells = [
                  ...regA.strips.flatMap((s) => s.cells),
                  ...regB.strips.flatMap((s) => s.cells),
                  ...regC.strips.flatMap((s) => s.cells),
                  ...ab.bAB.cells,
                  ...bAC.cells,
                  ...bBC.cells,
                ];
                const bBox = boundsOfCells(allCells);
                const aspect = Math.max(bBox.width, bBox.height) / Math.max(1, Math.min(bBox.width, bBox.height));
                const score = 200 - variance * 3 - aspect * 18 - (bBox.width + bBox.height) * 0.45;

                if (!bestAssembly || score > bestAssembly.score) {
                  bestAssembly = {
                    score,
                    regA,
                    regB,
                    regC,
                    bAB: ab.bAB,
                    bAB_B: { exitAB: ab.exitAB, portB: ab.portB },
                    bAC,
                    bAC_C: {
                      exitAC: q1,
                      portC: { ...pair.p1, x: pair.p1.x + ox, y: pair.p1.y + oy },
                    },
                    bBC,
                    bBC_C: {
                      exitBC: q2,
                      portC: { ...pair.p2, x: pair.p2.x + ox, y: pair.p2.y + oy },
                    },
                  };
                }
              }
            }
          }
        }
        if (bestAssembly && bestAssembly.score > 120) break;
      }
      if (bestAssembly && bestAssembly.score > 120) break;
    }
    if (bestAssembly && bestAssembly.score > 120) break;
  }

  return bestAssembly;
}

/* ------------------------------------------------------------------ *
 * 阶段 2B：通用区域图刚体拼装（支持 1区 / 2区 / 3区三角 / 5区 K3,2 / 自定义图）
 * ------------------------------------------------------------------ */

function attachSingleBridgeAndRegion({
  hostReg,
  newLocal,
  bridgeEntry,
  occAll,
  forbiddenHaloForBridge,
  forbiddenHaloForNew,
  rng,
  preferDirection = null,
}) {
  let hostPorts = regionExteriorPorts(hostReg).filter((p) => {
    const k = coordKey(p.nx, p.ny);
    return !occAll.has(k) && (!forbiddenHaloForBridge || !forbiddenHaloForBridge.has(k));
  });
  if (preferDirection) {
    hostPorts = [...hostPorts].sort((a, b) => {
      const da = a.x * preferDirection.dx + a.y * preferDirection.dy + (a.dir === preferDirection.dir ? 4 : 0);
      const db = b.x * preferDirection.dx + b.y * preferDirection.dy + (b.dir === preferDirection.dir ? 4 : 0);
      return db - da;
    });
  } else {
    hostPorts = rng.shuffle(hostPorts);
  }

  for (const portHost of hostPorts.slice(0, 32)) {
    const bList = candidateBridgePlacements(bridgeEntry, portHost, occAll, forbiddenHaloForBridge, rng);
    for (const bObj of bList.slice(0, 6)) {
      const occWithB = new Set([...occAll, ...bObj.bridgeOcc]);
      const exits = preferDirection
        ? [...bObj.exits].sort((a, b) => (b.nx * preferDirection.dx + b.ny * preferDirection.dy) - (a.nx * preferDirection.dx + a.ny * preferDirection.dy))
        : rng.shuffle([...bObj.exits]);
      for (const exitB of exits.slice(0, 8)) {
        const needDir = DIRECTIONS[exitB.dir].opposite;
        for (const rot of rng.shuffle([0, 1, 2, 3])) {
          const cand = transformLocalRegion(newLocal, rot, 0, 0);
          const portsNew = rng.shuffle(regionExteriorPorts(cand));
          for (const pNew of portsNew) {
            if (pNew.dir !== needDir) continue;
            const ox = exitB.nx - pNew.x;
            const oy = exitB.ny - pNew.y;
            let ok = true;
            for (const s of cand.strips) {
              for (const c of s.cells) {
                const k = coordKey(c.x + ox, c.y + oy);
                if (occWithB.has(k) || forbiddenHaloForNew.has(k)) {
                  ok = false;
                  break;
                }
              }
              if (!ok) break;
            }
            if (!ok) continue;
            const placedReg = transformLocalRegion(cand, 0, ox, oy);
            return {
              regNew: placedReg,
              bridge: bObj,
              exitB,
              portNew: { ...pNew, x: pNew.x + ox, y: pNew.y + oy, nx: pNew.nx + ox, ny: pNew.ny + oy },
            };
          }
        }
      }
    }
  }
  return null;
}

function closeDualBridgeAndRegion({
  regU,
  regV,
  newLocal,
  bridgeEntryU,
  bridgeEntryV,
  occAll,
  haloExceptU,
  haloExceptV,
  haloAllSoFar,
  rng,
  sideSign = 0, // +1 / -1 偏好轴线某一侧，0 不限
}) {
  const centerU = centroidOfCells(regU.strips.flatMap((s) => s.cells));
  const centerV = centroidOfCells(regV.strips.flatMap((s) => s.cells));
  const axisDx = centerV.x - centerU.x;
  const axisDy = centerV.y - centerU.y;
  const crossScore = (px, py) => (px - centerU.x) * axisDy - (py - centerU.y) * axisDx;

  const sortPorts = (ports, targetCenter) => {
    if (sideSign === 0) {
      return [...ports].sort((a, b) => {
        const da = Math.hypot(a.nx - targetCenter.x, a.ny - targetCenter.y);
        const db = Math.hypot(b.nx - targetCenter.x, b.ny - targetCenter.y);
        return da - db;
      });
    }
    // 兼顾轴线同侧与朝向对端核区的距离，避免只选最远端点导致 4 格区跨度不够
    const bySide = [...ports].filter((p) => sideSign * crossScore(p.nx, p.ny) >= -2);
    const pool = bySide.length >= 6 ? bySide : [...ports];
    return pool.sort((a, b) => {
      const da = Math.hypot(a.nx - targetCenter.x, a.ny - targetCenter.y);
      const db = Math.hypot(b.nx - targetCenter.x, b.ny - targetCenter.y);
      return da - db;
    });
  };

  const portsU = sortPorts(
    regionExteriorPorts(regU).filter((p) => {
      const k = coordKey(p.nx, p.ny);
      return !occAll.has(k) && !haloExceptU.has(k);
    }),
    centerV,
  );
  const portsV = sortPorts(
    regionExteriorPorts(regV).filter((p) => {
      const k = coordKey(p.nx, p.ny);
      return !occAll.has(k) && !haloExceptV.has(k);
    }),
    centerU,
  );

  const candU = [];
  for (const pU of portsU.slice(0, 32)) {
    const list = candidateBridgePlacements(bridgeEntryU, pU, occAll, haloExceptU, rng);
    for (const item of list.slice(0, 3)) candU.push(item);
    if (candU.length >= 30) break;
  }

  const candV = [];
  for (const pV of portsV.slice(0, 32)) {
    const list = candidateBridgePlacements(bridgeEntryV, pV, occAll, haloExceptV, rng);
    for (const item of list.slice(0, 3)) candV.push(item);
    if (candV.length >= 30) break;
  }

  if (!candU.length || !candV.length) return null;
  const deltaIndex = buildRegionCDeltaIndex(newLocal, rng);

  let best = null;
  for (const bU of candU) {
    const haloBU = paddedHaloOfSet(bU.bridgeOcc);
    for (const bV of candV) {
      let bridgesTouch = false;
      for (const c of bV.cells) {
        if (haloBU.has(coordKey(c.x, c.y))) {
          bridgesTouch = true;
          break;
        }
      }
      if (bridgesTouch) continue;

      const occWithBridges = new Set([...occAll, ...bU.bridgeOcc, ...bV.bridgeOcc]);
      for (const q1 of bU.exits.slice(0, 8)) {
        const k1 = coordKey(q1.nx, q1.ny);
        if (occWithBridges.has(k1) || haloAllSoFar.has(k1)) continue;
        const needDir1 = DIRECTIONS[q1.dir].opposite;
        for (const q2 of bV.exits.slice(0, 8)) {
          const k2 = coordKey(q2.nx, q2.ny);
          if (occWithBridges.has(k2) || haloAllSoFar.has(k2)) continue;
          const needDir2 = DIRECTIONS[q2.dir].opposite;
          const dk = `${q2.nx - q1.nx},${q2.ny - q1.ny}`;

          for (const cVar of deltaIndex) {
            const matches = cVar.deltaMap.get(dk);
            if (!matches) continue;
            for (const pair of matches) {
              if (pair.p1.dir !== needDir1 || pair.p2.dir !== needDir2) continue;
              const ox = q1.nx - pair.p1.x;
              const oy = q1.ny - pair.p1.y;
              let ok = true;
              for (const s of cVar.region.strips) {
                for (const c of s.cells) {
                  const k = coordKey(c.x + ox, c.y + oy);
                  if (occWithBridges.has(k) || haloAllSoFar.has(k)) {
                    ok = false;
                    break;
                  }
                }
                if (!ok) break;
              }
              if (!ok) continue;

              const regNew = transformLocalRegion(cVar.region, 0, ox, oy);
              const cNew = centroidOfCells(regNew.strips.flatMap((s) => s.cells));
              const sideBonus = sideSign !== 0 ? Math.sign(crossScore(cNew.x, cNew.y)) * sideSign * 40 : 0;
              const distSpread = Math.abs(
                Math.hypot(cNew.x - centerU.x, cNew.y - centerU.y) -
                Math.hypot(cNew.x - centerV.x, cNew.y - centerV.y),
              );
              const score = 100 + sideBonus - distSpread * 2;
              if (!best || score > best.score) {
                best = {
                  score,
                  regNew,
                  bU,
                  exitU: q1,
                  portU: { ...pair.p1, x: pair.p1.x + ox, y: pair.p1.y + oy },
                  bV,
                  exitV: q2,
                  portV: { ...pair.p2, x: pair.p2.x + ox, y: pair.p2.y + oy },
                };
              }
            }
          }
        }
      }
      if (best && best.score > 110) break;
    }
    if (best && best.score > 110) break;
  }
  return best;
}

function detectK32(n, regionLinks) {
  if (n !== 5 || regionLinks.length !== 6) return null;
  const deg = Array(n).fill(0);
  const adj = Array.from({ length: n }, () => new Set());
  for (const [u, v] of regionLinks) {
    deg[u] += 1;
    deg[v] += 1;
    adj[u].add(v);
    adj[v].add(u);
  }
  const cores = [];
  const leaves = [];
  for (let i = 0; i < n; i += 1) {
    if (deg[i] === 3) cores.push(i);
    else if (deg[i] === 2) leaves.push(i);
    else return null;
  }
  if (cores.length !== 2 || leaves.length !== 3) return null;
  for (const l of leaves) {
    if (!adj[l].has(cores[0]) || !adj[l].has(cores[1])) return null;
  }
  return { cores, leaves };
}

function assembleRegionGraph({ localRegions, regionLinks, pickBridge, rng }) {
  const n = localRegions.length;
  if (n === 1) {
    return {
      placedRegions: [transformLocalRegion(localRegions[0], 0, 0, 0)],
      bridges: [],
    };
  }

  // 3 区完整三角形：直接复用经过 60+ 种子验证的 assembleTriangle
  if (n === 3 && regionLinks.length === 3) {
    const bridgeUsed = new Map();
    const bridgeEntries = [pickBridge(bridgeUsed, 0, 1), pickBridge(bridgeUsed, 1, 2), pickBridge(bridgeUsed, 0, 2)];
    const tri = assembleTriangle({
      localA: localRegions[0],
      localB: localRegions[1],
      localC: localRegions[2],
      bridgeEntries,
      rng,
    });
    if (!tri) return null;
    return {
      placedRegions: [tri.regA, tri.regB, tri.regC],
      bridges: [
        {
          u: 0, v: 1, bObj: tri.bAB,
          linkA: { hostStripId: tri.bAB.hostLink.hostStripId, hostCellIndex: tri.bAB.hostLink.hostCellIndex, bridgeCellIndex: tri.bAB.hostLink.bridgeCellIndex, dir: tri.bAB.hostLink.dirFromHost },
          linkB: { bridgeCellIndex: tri.bAB_B.exitAB.cellIndex, targetStripId: tri.bAB_B.portB.stripId, targetCellIndex: tri.bAB_B.portB.cellIndex, dir: tri.bAB_B.exitAB.dir },
        },
        {
          u: 1, v: 2, bObj: tri.bBC,
          linkA: { hostStripId: tri.bBC.hostLink.hostStripId, hostCellIndex: tri.bBC.hostLink.hostCellIndex, bridgeCellIndex: tri.bBC.hostLink.bridgeCellIndex, dir: tri.bBC.hostLink.dirFromHost },
          linkB: { bridgeCellIndex: tri.bBC_C.exitBC.cellIndex, targetStripId: tri.bBC_C.portC.stripId, targetCellIndex: tri.bBC_C.portC.cellIndex, dir: tri.bBC_C.exitBC.dir },
        },
        {
          u: 0, v: 2, bObj: tri.bAC,
          linkA: { hostStripId: tri.bAC.hostLink.hostStripId, hostCellIndex: tri.bAC.hostLink.hostCellIndex, bridgeCellIndex: tri.bAC.hostLink.bridgeCellIndex, dir: tri.bAC.hostLink.dirFromHost },
          linkB: { bridgeCellIndex: tri.bAC_C.exitAC.cellIndex, targetStripId: tri.bAC_C.portC.stripId, targetCellIndex: tri.bAC_C.portC.cellIndex, dir: tri.bAC_C.exitAC.dir },
        },
      ],
    };
  }

  // 5 区 6 桥 K3,2 二分图（1级地图默认结构）：
  // 先拼出 core0 — leaf0 — core1 中轴，再在轴线上下两侧分别用 O(1) 双桥闭合挂接 leaf1、leaf2
  const k32 = detectK32(n, regionLinks);
  if (k32) {
    const [core0, core1] = k32.cores;
    // 关键几何优化：将包围盒最紧凑的叶区优先放在中轴（leaf0），让 core0 与 core1 间距尽可能紧凑，
    // 这样更大的 leaf1 / leaf2 在上下两侧双桥闭合时跨度绰绰有余，大幅提升 K3,2 拼装成功率。
    const regionSpan = (idx) => {
      const b = boundsOfCells(localRegions[idx].strips.flatMap((s) => s.cells));
      return b.width + b.height;
    };
    const baseLeaves = [...k32.leaves].sort((a, b) => regionSpan(a) - regionSpan(b));
    const bridgeUsed = new Map();
    const chainDirs = [
      { dx: 1, dy: 0, dir: 'E' },
      { dx: 0, dy: 1, dir: 'S' },
      null,
    ];

    const tryCloseWithRetries = ({ regU, regV, leaf, state, sideSign }) => {
      for (let bTry = 0; bTry < 3; bTry += 1) {
        const res = closeDualBridgeAndRegion({
          regU,
          regV,
          newLocal: localRegions[leaf],
          bridgeEntryU: pickBridge(bridgeUsed, core0, leaf),
          bridgeEntryV: pickBridge(bridgeUsed, core1, leaf),
          occAll: state.occAll,
          haloExceptU: state.haloExcept(core0),
          haloExceptV: state.haloExcept(core1),
          haloAllSoFar: state.haloAll,
          rng,
          sideSign: bTry === 0 ? sideSign : 0,
        });
        if (res) return res;
      }
      return null;
    };

    for (let chainTry = 0; chainTry < 9; chainTry += 1) {
      // 前 6 次优先把最紧凑叶区放中间，后 3 次轮换兜底
      const rotShift = chainTry < 6 ? 0 : (chainTry - 5) % 3;
      const leaf0 = baseLeaves[rotShift];
      const leaf1 = baseLeaves[(rotShift + 1) % 3];
      const leaf2 = baseLeaves[(rotShift + 2) % 3];
      const prefDir = chainDirs[chainTry % chainDirs.length];
      const placedRegions = Array(n).fill(null);
      const bridges = [];
      const regCore0 = transformLocalRegion(localRegions[core0], chainTry % 4, 0, 0);
      placedRegions[core0] = regCore0;

      const occ0 = occupiedSetOfStrips(regCore0.strips);
      const halo0 = paddedHaloOfSet(occ0);

      // Step 1: core0 --(b0)--> leaf0
      const step1 = attachSingleBridgeAndRegion({
        hostReg: regCore0,
        newLocal: localRegions[leaf0],
        bridgeEntry: pickBridge(bridgeUsed, core0, leaf0),
        occAll: occ0,
        forbiddenHaloForBridge: null,
        forbiddenHaloForNew: halo0,
        rng,
        preferDirection: prefDir,
      });
      if (!step1) continue;
      placedRegions[leaf0] = step1.regNew;
      bridges.push({
        u: core0, v: leaf0, bObj: step1.bridge,
        linkA: { hostStripId: step1.bridge.hostLink.hostStripId, hostCellIndex: step1.bridge.hostLink.hostCellIndex, bridgeCellIndex: step1.bridge.hostLink.bridgeCellIndex, dir: step1.bridge.hostLink.dirFromHost },
        linkB: { bridgeCellIndex: step1.exitB.cellIndex, targetStripId: step1.portNew.stripId, targetCellIndex: step1.portNew.cellIndex, dir: step1.exitB.dir },
      });

      const occLeaf0 = occupiedSetOfStrips(step1.regNew.strips);
      const occ01 = new Set([...occ0, ...step1.bridge.bridgeOcc, ...occLeaf0]);
      const haloExceptLeaf0 = new Set([...halo0, ...paddedHaloOfSet(step1.bridge.bridgeOcc)]);
      const halo01 = new Set([...haloExceptLeaf0, ...paddedHaloOfSet(occLeaf0)]);

      // Step 2: leaf0 --(b1)--> core1
      const step2 = attachSingleBridgeAndRegion({
        hostReg: step1.regNew,
        newLocal: localRegions[core1],
        bridgeEntry: pickBridge(bridgeUsed, leaf0, core1),
        occAll: occ01,
        forbiddenHaloForBridge: haloExceptLeaf0,
        forbiddenHaloForNew: halo01,
        rng,
        preferDirection: prefDir,
      });
      if (!step2) continue;
      placedRegions[core1] = step2.regNew;
      bridges.push({
        u: leaf0, v: core1, bObj: step2.bridge,
        linkA: { hostStripId: step2.bridge.hostLink.hostStripId, hostCellIndex: step2.bridge.hostLink.hostCellIndex, bridgeCellIndex: step2.bridge.hostLink.bridgeCellIndex, dir: step2.bridge.hostLink.dirFromHost },
        linkB: { bridgeCellIndex: step2.exitB.cellIndex, targetStripId: step2.portNew.stripId, targetCellIndex: step2.portNew.cellIndex, dir: step2.exitB.dir },
      });

      const rebuildOccAndHalos = () => {
        const regOccs = new Map();
        const occAll = new Set();
        const bridgeHalo = new Set();
        for (let i = 0; i < n; i += 1) {
          if (!placedRegions[i]) continue;
          const o = occupiedSetOfStrips(placedRegions[i].strips);
          regOccs.set(i, o);
          for (const k of o) occAll.add(k);
        }
        for (const br of bridges) {
          for (const k of br.bObj.bridgeOcc) occAll.add(k);
          for (const k of paddedHaloOfSet(br.bObj.bridgeOcc)) bridgeHalo.add(k);
        }
        const haloAll = new Set(bridgeHalo);
        for (const [, o] of regOccs) {
          for (const k of paddedHaloOfSet(o)) haloAll.add(k);
        }
        const haloExcept = (skipIdx) => {
          const h = new Set(bridgeHalo);
          for (const [idx, o] of regOccs) {
            if (idx === skipIdx) continue;
            for (const k of paddedHaloOfSet(o)) h.add(k);
          }
          return h;
        };
        return { occAll, haloAll, haloExcept };
      };

      // Step 3: leaf1 在轴线一侧 (+1) 双桥闭合 (core0, core1)，失败则换桥模板并放开方向限制重试
      let state = rebuildOccAndHalos();
      const close1 = tryCloseWithRetries({
        regU: placedRegions[core0],
        regV: placedRegions[core1],
        leaf: leaf1,
        state,
        sideSign: 1,
      });
      if (!close1) continue;
      placedRegions[leaf1] = close1.regNew;
      bridges.push(
        {
          u: core0, v: leaf1, bObj: close1.bU,
          linkA: { hostStripId: close1.bU.hostLink.hostStripId, hostCellIndex: close1.bU.hostLink.hostCellIndex, bridgeCellIndex: close1.bU.hostLink.bridgeCellIndex, dir: close1.bU.hostLink.dirFromHost },
          linkB: { bridgeCellIndex: close1.exitU.cellIndex, targetStripId: close1.portU.stripId, targetCellIndex: close1.portU.cellIndex, dir: close1.exitU.dir },
        },
        {
          u: core1, v: leaf1, bObj: close1.bV,
          linkA: { hostStripId: close1.bV.hostLink.hostStripId, hostCellIndex: close1.bV.hostLink.hostCellIndex, bridgeCellIndex: close1.bV.hostLink.bridgeCellIndex, dir: close1.bV.hostLink.dirFromHost },
          linkB: { bridgeCellIndex: close1.exitV.cellIndex, targetStripId: close1.portV.stripId, targetCellIndex: close1.portV.cellIndex, dir: close1.exitV.dir },
        },
      );

      // Step 4: leaf2 在轴线另一侧 (-1) 双桥闭合 (core0, core1)，失败则换桥模板并放开方向限制重试
      state = rebuildOccAndHalos();
      const close2 = tryCloseWithRetries({
        regU: placedRegions[core0],
        regV: placedRegions[core1],
        leaf: leaf2,
        state,
        sideSign: -1,
      });
      if (!close2) continue;
      placedRegions[leaf2] = close2.regNew;
      bridges.push(
        {
          u: core0, v: leaf2, bObj: close2.bU,
          linkA: { hostStripId: close2.bU.hostLink.hostStripId, hostCellIndex: close2.bU.hostLink.hostCellIndex, bridgeCellIndex: close2.bU.hostLink.bridgeCellIndex, dir: close2.bU.hostLink.dirFromHost },
          linkB: { bridgeCellIndex: close2.exitU.cellIndex, targetStripId: close2.portU.stripId, targetCellIndex: close2.portU.cellIndex, dir: close2.exitU.dir },
        },
        {
          u: core1, v: leaf2, bObj: close2.bV,
          linkA: { hostStripId: close2.bV.hostLink.hostStripId, hostCellIndex: close2.bV.hostLink.hostCellIndex, bridgeCellIndex: close2.bV.hostLink.bridgeCellIndex, dir: close2.bV.hostLink.dirFromHost },
          linkB: { bridgeCellIndex: close2.exitV.cellIndex, targetStripId: close2.portV.stripId, targetCellIndex: close2.portV.cellIndex, dir: close2.exitV.dir },
        },
      );

      return { placedRegions, bridges };
    }
    return null;
  }

  // 通用 N 区增量拼装（2区单桥、自定义链/星/环等）
  const adj = Array.from({ length: n }, () => new Set());
  for (const [u, v] of regionLinks) {
    adj[u].add(v);
    adj[v].add(u);
  }
  const bridgeUsed = new Map();
  const placedRegions = Array(n).fill(null);
  const bridges = [];
  placedRegions[0] = transformLocalRegion(localRegions[0], 0, 0, 0);
  const placedSet = new Set([0]);

  while (placedSet.size < n) {
    let nextIdx = -1;
    let connectedNeighbors = [];
    for (let i = 0; i < n; i += 1) {
      if (placedSet.has(i)) continue;
      const nbrs = [...adj[i]].filter((u) => placedSet.has(u));
      if (nbrs.length > connectedNeighbors.length) {
        connectedNeighbors = nbrs;
        nextIdx = i;
      }
    }
    if (nextIdx < 0) {
      nextIdx = Array.from({ length: n }, (_, i) => i).find((i) => !placedSet.has(i));
      connectedNeighbors = [];
    }

    const regOccs = new Map();
    const occAll = new Set();
    const bridgeHalo = new Set();
    for (const idx of placedSet) {
      const o = occupiedSetOfStrips(placedRegions[idx].strips);
      regOccs.set(idx, o);
      for (const k of o) occAll.add(k);
    }
    for (const br of bridges) {
      for (const k of br.bObj.bridgeOcc) occAll.add(k);
      for (const k of paddedHaloOfSet(br.bObj.bridgeOcc)) bridgeHalo.add(k);
    }
    const haloAll = new Set(bridgeHalo);
    for (const [, o] of regOccs) for (const k of paddedHaloOfSet(o)) haloAll.add(k);
    const haloExcept = (skipIdx) => {
      const h = new Set(bridgeHalo);
      for (const [idx, o] of regOccs) {
        if (idx === skipIdx) continue;
        for (const k of paddedHaloOfSet(o)) h.add(k);
      }
      return h;
    };

    if (connectedNeighbors.length === 0) {
      const bAll = boundsOfCells([...placedSet].flatMap((i) => placedRegions[i].strips.flatMap((s) => s.cells)));
      placedRegions[nextIdx] = transformLocalRegion(localRegions[nextIdx], 0, bAll.maxX + 6, bAll.minY);
      placedSet.add(nextIdx);
    } else if (connectedNeighbors.length === 1) {
      const u = connectedNeighbors[0];
      const step = attachSingleBridgeAndRegion({
        hostReg: placedRegions[u],
        newLocal: localRegions[nextIdx],
        bridgeEntry: pickBridge(bridgeUsed, u, nextIdx),
        occAll,
        forbiddenHaloForBridge: haloExcept(u),
        forbiddenHaloForNew: haloAll,
        rng,
      });
      if (!step) return null;
      placedRegions[nextIdx] = step.regNew;
      bridges.push({
        u, v: nextIdx, bObj: step.bridge,
        linkA: { hostStripId: step.bridge.hostLink.hostStripId, hostCellIndex: step.bridge.hostLink.hostCellIndex, bridgeCellIndex: step.bridge.hostLink.bridgeCellIndex, dir: step.bridge.hostLink.dirFromHost },
        linkB: { bridgeCellIndex: step.exitB.cellIndex, targetStripId: step.portNew.stripId, targetCellIndex: step.portNew.cellIndex, dir: step.exitB.dir },
      });
      placedSet.add(nextIdx);
    } else {
      const [u, v] = connectedNeighbors;
      const closed = closeDualBridgeAndRegion({
        regU: placedRegions[u],
        regV: placedRegions[v],
        newLocal: localRegions[nextIdx],
        bridgeEntryU: pickBridge(bridgeUsed, u, nextIdx),
        bridgeEntryV: pickBridge(bridgeUsed, v, nextIdx),
        occAll,
        haloExceptU: haloExcept(u),
        haloExceptV: haloExcept(v),
        haloAllSoFar: haloAll,
        rng,
      });
      if (!closed) return null;
      placedRegions[nextIdx] = closed.regNew;
      bridges.push(
        {
          u, v: nextIdx, bObj: closed.bU,
          linkA: { hostStripId: closed.bU.hostLink.hostStripId, hostCellIndex: closed.bU.hostLink.hostCellIndex, bridgeCellIndex: closed.bU.hostLink.bridgeCellIndex, dir: closed.bU.hostLink.dirFromHost },
          linkB: { bridgeCellIndex: closed.exitU.cellIndex, targetStripId: closed.portU.stripId, targetCellIndex: closed.portU.cellIndex, dir: closed.exitU.dir },
        },
        {
          u: v, v: nextIdx, bObj: closed.bV,
          linkA: { hostStripId: closed.bV.hostLink.hostStripId, hostCellIndex: closed.bV.hostLink.hostCellIndex, bridgeCellIndex: closed.bV.hostLink.bridgeCellIndex, dir: closed.bV.hostLink.dirFromHost },
          linkB: { bridgeCellIndex: closed.exitV.cellIndex, targetStripId: closed.portV.stripId, targetCellIndex: closed.portV.cellIndex, dir: closed.exitV.dir },
        },
      );
      placedSet.add(nextIdx);
    }
  }

  return { placedRegions, bridges };
}

/* ------------------------------------------------------------------ *
 * 阶段 3：预算区间双通道收敛（严守 noLoop / maxNoLoop / isPortal）
 * ------------------------------------------------------------------ */

function findMatchingRotation(entry, targetCells) {
  const targetKey = exactShapeKey(targetCells);
  const targetEdges = exactOpenEdgeKey(targetCells);
  for (const variant of entry.rotations) {
    if (variant.shapeKey === targetKey && exactOpenEdgeKey(variant.cells) === targetEdges) return variant;
  }
  return null;
}

function variantCompatibleWithLinks(strip, variant, links, allStrips) {
  const b = boundsOfCells(strip.cells);
  const placed = placeCellsAt(variant.cells, b.minX, b.minY);
  const byCoord = new Map(placed.map((c) => [coordKey(c.x, c.y), c]));
  const stripById = new Map((allStrips || []).map((s) => [s.id, s]));

  for (const link of links) {
    const isA = link.a.stripId === strip.id;
    const isB = link.b.stripId === strip.id;
    if (!isA && !isB) continue;
    const myEnd = isA ? link.a : link.b;
    const otherEnd = isA ? link.b : link.a;
    const oldCell = strip.cells[myEnd.cellIndex];
    const mapped = oldCell ? byCoord.get(coordKey(oldCell.x, oldCell.y)) : null;
    if (!mapped) return false;

    if (variant.hasPortals && !mapped.isPortal) return false;

    // 方案 1：交叉连接要求至少一方是通道/空
    if (link.type === 'cross' && mapped.type !== 'empty') {
      const otherStrip = stripById.get(otherEnd.stripId);
      const otherCell = otherStrip?.cells?.[otherEnd.cellIndex];
      if (otherCell && otherCell.type !== 'empty') return false;
    }
  }
  return true;
}

function applyTemplateToStripSameShape(strip, entry, variant, typeRng) {
  const b = boundsOfCells(strip.cells);
  const newPlaced = placeCellsAt(variant.cells, b.minX, b.minY);
  const byCoord = new Map(newPlaced.map((c) => [coordKey(c.x, c.y), c]));
  const hitCells = strip.cells.map((oldCell) => byCoord.get(coordKey(oldCell.x, oldCell.y)) || oldCell);
  const rolledTypes = rollConstrainedStripCellTypes(hitCells, entry.template.cellRanges, typeRng);
  const remappedCells = strip.cells.map((oldCell, idx) => {
    const hit = byCoord.get(coordKey(oldCell.x, oldCell.y));
    const type = hit ? rolledTypes[idx] : oldCell.type;
    const def = entry.typeMap.get(type) || entry.typeMap.get('empty');
    return {
      ...oldCell,
      index: idx,
      rx: hit ? hit.rx : oldCell.rx,
      ry: hit ? hit.ry : oldCell.ry,
      type,
      _guaranteeSource: hit ? guaranteeSource(hit, type) : oldCell._guaranteeSource,
      difficultyOffset: hit && def?.supportsOffset ? (hit.difficultyOffset || 0) : 0,
      isPortal: hit ? Boolean(hit.isPortal) : false,
      openDirs: hit?.openDirs ?? oldCell.openDirs,
      endFactor: hit ? (variant.endFactors?.[hit.index] ?? oldCell.endFactor ?? 0.5) : (oldCell.endFactor ?? 0.5),
      enemyLevel: null,
    };
  });
  const resolved = resolvedStripMetrics(remappedCells, entry);
  strip.familyId = entry.familyId;
  strip.templateId = entry.template.id;
  strip.templateName = entry.template.name;
  strip.noLoop = Boolean(entry.template.noLoop) && strip.role === 'normal';
  if (hasTemplateCellRanges(entry.template.cellRanges)) strip.cellRanges = clone(entry.template.cellRanges);
  else delete strip.cellRanges;
  strip.rotation = variant.rotation;
  strip.resource = resolved.resource;
  strip.difficulty = resolved.difficulty;
  strip.cells = remappedCells;
}

function localBudgetDistance(totals, budget) {
  return ['resource', 'difficulty'].reduce((sum, kind) => sum + rangeDist(totals[kind], budget?.[kind + 'Min'] ?? 0, budget?.[kind + 'Max'] ?? Infinity), 0);
}

function convergeFloorBudget(map, targetBudget, prepared, profile, rng, typeRng) {
  const { resourceMin, resourceMax, difficultyMin, difficultyMax } = targetBudget;
  const regionMap = new Map(profile.regions.map((r) => [r.id, r]));

  const totalError = () => {
    let r = 0, d = 0, localError = 0;
    const totals = new Map();
    for (const s of map.strips) {
      r += s.resource;
      d += s.difficulty;
      if (s.role === 'bridge' || !regionMap.get(s.regionId)?.budget) continue;
      const local = totals.get(s.regionId) || { resource: 0, difficulty: 0 };
      local.resource += s.resource;
      local.difficulty += s.difficulty;
      totals.set(s.regionId, local);
    }
    for (const [id, local] of totals) localError += localBudgetDistance(local, regionMap.get(id).budget);
    return { r, d, totals, localError, err: localError + rangeDist(r, resourceMin, resourceMax) + rangeDist(d, difficultyMin, difficultyMax) };
  };

  let cur = totalError();
  const projectedError = (strip, entry) => {
    const dr = entry.metrics.resource - strip.resource, dd = entry.metrics.difficulty - strip.difficulty;
    const local = strip.role !== 'bridge' && cur.totals.get(strip.regionId);
    let localError = cur.localError;
    if (local) {
      const budget = regionMap.get(strip.regionId).budget;
      localError += localBudgetDistance({ resource: local.resource + dr, difficulty: local.difficulty + dd }, budget) - localBudgetDistance(local, budget);
    }
    return localError + rangeDist(cur.r + dr, resourceMin, resourceMax) + rangeDist(cur.d + dd, difficultyMin, difficultyMax);
  };
  if (cur.err === 0) return;

  const counts = new Map();
  const noLoopByRegion = new Map();
  for (const s of map.strips) {
    counts.set(s.familyId, (counts.get(s.familyId) || 0) + 1);
    if (s.noLoop) noLoopByRegion.set(s.regionId, (noLoopByRegion.get(s.regionId) || 0) + 1);
  }

  const computeDegrees = () => {
    const deg = new Map(map.strips.map((s) => [s.id, 0]));
    for (const l of map.links) {
      deg.set(l.a.stripId, (deg.get(l.a.stripId) || 0) + 1);
      deg.set(l.b.stripId, (deg.get(l.b.stripId) || 0) + 1);
    }
    return deg;
  };

  // Pass 1：同形状签名模板互换
  for (let iter = 0; iter < 40 && cur.err > 0; iter += 1) {
    const deg = computeDegrees();
    let bestMove = null;
    for (const strip of rng.shuffle([...map.strips])) {
      const role = strip.role === 'bridge' ? 'bridge' : 'normal';
      const mustSpawn = strip.id === map.spawn?.stripId;
      const stripDeg = deg.get(strip.id) || 0;
      const regionMaxNoLoop = regionMap.get(strip.regionId)?.maxNoLoop ?? 0;

      for (const entry of prepared) {
        if (entry.familyId === strip.familyId) continue;
        if (entry.template.role !== role) continue;
        const owners = role === 'bridge' ? strip.bridgeBetween : [strip.regionId];
        if (!owners.every(id => slotAllows(regionMap.get(id), entry))) continue;
        if (mustSpawn && !entry.isValidSpawnTemplate) continue;
        if (!mustSpawn && entry.isSpawnExcluded) continue;
        if (entry.signature !== strip.shapeSignature) continue;
        // 非环硬约束检查
        if (entry.template.noLoop) {
          if (stripDeg !== 1 || mustSpawn || role !== 'normal') continue;
          const nextNoLoop = (noLoopByRegion.get(strip.regionId) || 0) + (strip.noLoop ? 0 : 1);
          if (nextNoLoop > regionMaxNoLoop) continue;
        }
        const cap = entry.template.generation.unique
          ? Math.min(1, entry.template.generation.max)
          : entry.template.generation.max;
        if ((counts.get(entry.familyId) || 0) >= cap) continue;

        const variant = findMatchingRotation(entry, strip.cells);
        if (!variant) continue;
        if (!variantCompatibleWithLinks(strip, variant, map.links, map.strips)) continue;

        const nextErr = projectedError(strip, entry);
        if (nextErr < cur.err && (!bestMove || nextErr < bestMove.nextErr)) {
          bestMove = { strip, entry, variant, nextErr };
        }
      }
    }
    if (!bestMove) break;
    const { strip, entry, variant } = bestMove;
    counts.set(strip.familyId, Math.max(0, (counts.get(strip.familyId) || 1) - 1));
    if (strip.noLoop) noLoopByRegion.set(strip.regionId, Math.max(0, (noLoopByRegion.get(strip.regionId) || 1) - 1));
    applyTemplateToStripSameShape(strip, entry, variant, typeRng);
    counts.set(strip.familyId, (counts.get(strip.familyId) || 0) + 1);
    if (strip.noLoop) noLoopByRegion.set(strip.regionId, (noLoopByRegion.get(strip.regionId) || 0) + 1);
    if (strip.id === map.spawn?.stripId) {
      const spIdx = Math.max(0, strip.cells.findIndex((c) => c.type === 'spawn'));
      map.spawn = {
        stripId: strip.id,
        cellIndex: spIdx,
        x: strip.cells[spIdx].x,
        y: strip.cells[spIdx].y,
      };
    }
    cur = totalError();
  }

  if (cur.err === 0) return;

  // Pass 2：末端叶条带（degree === 1 且非桥非出生）换形替换
  for (let iter = 0; iter < 16 && cur.err > 0; iter += 1) {
    const degree = computeDegrees();
    const leaves = rng.shuffle(
      map.strips.filter(
        (s) => s.role === 'normal' && s.id !== map.spawn?.stripId && degree.get(s.id) === 1,
      ),
    );
    let improved = false;

    for (const leaf of leaves) {
      const linkIdx = map.links.findIndex((l) => l.a.stripId === leaf.id || l.b.stripId === leaf.id);
      if (linkIdx < 0) continue;
      const oldLink = map.links[linkIdx];
      const hostId = oldLink.a.stripId === leaf.id ? oldLink.b.stripId : oldLink.a.stripId;
      const host = map.strips.find((s) => s.id === hostId);
      if (!host || host.role === 'bridge' || host.noLoop) continue;

      const regionMaxNoLoop = regionMap.get(leaf.regionId)?.maxNoLoop ?? 0;
      const otherStrips = map.strips.filter((s) => s.id !== leaf.id);
      const otherOcc = occupiedSetOfStrips(otherStrips);
      const foreignStrips = otherStrips.filter((s) => s.role === 'bridge' || s.regionId !== leaf.regionId);
      const foreignHalo = paddedHaloOfSet(occupiedSetOfStrips(foreignStrips));

      const betterTemplates = prepared
        .filter((entry) => {
          if (entry.familyId === leaf.familyId) return false;
          if (entry.template.role !== 'normal') return false;
          if (entry.isSpawnExcluded) return false;
          if (!slotAllows(regionMap.get(leaf.regionId), entry)) return false;
          if (entry.template.noLoop) {
            const nextNoLoop = (noLoopByRegion.get(leaf.regionId) || 0) + (leaf.noLoop ? 0 : 1);
            if (nextNoLoop > regionMaxNoLoop) return false;
          }
          const cap = entry.template.generation.unique
            ? Math.min(1, entry.template.generation.max)
            : entry.template.generation.max;
          if ((counts.get(entry.familyId) || 0) >= cap) return false;
          return projectedError(leaf, entry) < cur.err;
        })
        .sort((a, b) => projectedError(leaf, a) - projectedError(leaf, b));

      const hostPorts = rng
        .shuffle(exteriorDoorPorts(host.cells, otherOcc))
        .filter((p) => cellAllowsConnection(host.cells, p.cellIndex));
      let replaced = false;

      for (const entry of betterTemplates.slice(0, 8)) {
        for (const variant of entry.rotations) {
          for (const port of hostPorts.slice(0, 10)) {
            for (let cIdx = 0; cIdx < variant.cells.length; cIdx += 1) {
              const c = variant.cells[cIdx];
              if (variant.hasPortals && !c.isPortal) continue;
              const ox = port.nx - c.rx;
              const oy = port.ny - c.ry;
              const placed = placeCellsAt(variant.cells, ox, oy);
              let ok = true;
              for (const pc of placed) {
                const k = coordKey(pc.x, pc.y);
                if (otherOcc.has(k) || foreignHalo.has(k)) {
                  ok = false;
                  break;
                }
              }
              if (!ok) continue;

              counts.set(leaf.familyId, Math.max(0, (counts.get(leaf.familyId) || 1) - 1));
              if (leaf.noLoop) noLoopByRegion.set(leaf.regionId, Math.max(0, (noLoopByRegion.get(leaf.regionId) || 1) - 1));
              leaf.familyId = entry.familyId;
              leaf.templateId = entry.template.id;
              leaf.templateName = entry.template.name;
              leaf.noLoop = Boolean(entry.template.noLoop);
              if (hasTemplateCellRanges(entry.template.cellRanges)) leaf.cellRanges = clone(entry.template.cellRanges);
              else delete leaf.cellRanges;
              leaf.rotation = variant.rotation;
              leaf.shapeSignature = entry.signature;
              leaf.origin = { x: ox, y: oy };
              const rolledLeafTypes = rollConstrainedStripCellTypes(placed, entry.template.cellRanges, typeRng);
              leaf.cells = placed.map((pc, pi) => {
                const type = rolledLeafTypes[pi];
                const def = entry.typeMap.get(type) || entry.typeMap.get('empty');
                return {
                  index: pc.index,
                  rx: pc.rx,
                  ry: pc.ry,
                  x: pc.x,
                  y: pc.y,
                  type,
                  _guaranteeSource: guaranteeSource(pc, type),
                  difficultyOffset: def?.supportsOffset ? (pc.difficultyOffset || 0) : 0,
                  isPortal: Boolean(pc.isPortal),
                  openDirs: pc.openDirs,
                  endFactor: variant.endFactors?.[pi] ?? 0.5,
                  enemyLevel: null,
                };
              });
              const leafMetrics = resolvedStripMetrics(leaf.cells, entry);
              leaf.resource = leafMetrics.resource;
              leaf.difficulty = leafMetrics.difficulty;
              map.links[linkIdx] = {
                id: oldLink.id,
                type: 'door',
                a: { stripId: host.id, cellIndex: port.cellIndex },
                b: { stripId: leaf.id, cellIndex: cIdx },
                dir: port.dir,
                isBridgeLink: false,
              };
              counts.set(leaf.familyId, (counts.get(leaf.familyId) || 0) + 1);
              if (leaf.noLoop) noLoopByRegion.set(leaf.regionId, (noLoopByRegion.get(leaf.regionId) || 0) + 1);
              cur = totalError();
              replaced = true;
              improved = true;
              break;
            }
            if (replaced) break;
          }
          if (replaced) break;
        }
        if (replaced) break;
      }
      if (cur.err === 0) break;
    }
    if (!improved) break;
  }
}

/* ------------------------------------------------------------------ *
 * 阶段 3B：商店/休整保底 + 单向跨级传送格与多入口点注入
 * ------------------------------------------------------------------ */

function crossCellCoordSet(map) {
  const set = new Set();
  for (const link of map.links || []) {
    if (link.type === 'cross' && link.cell) {
      set.add(coordKey(link.cell.x, link.cell.y));
    }
  }
  return set;
}

function recalcStripMetricsFromCells(strip, tMap) {
  let r = 0;
  let d = 0;
  for (const cell of strip.cells || []) {
    const def = tMap.get(cell.type);
    if (def) {
      r += Number(def.resource) || 0;
      d += Number(def.difficulty) || 0;
    }
  }
  strip.resource = Math.round(r * 100) / 100;
  strip.difficulty = Math.round(d * 100) / 100;
}

function assignTeleportsAndEntries(map, profile, cellTypes, rng) {
  const tMap = cellTypeMap(cellTypes);
  const crossCoords = crossCellCoordSet(map);
  const stripsByRegion = new Map();
  for (const s of map.strips) {
    if (s.role === 'bridge') continue;
    const list = stripsByRegion.get(s.regionId) || [];
    list.push(s);
    stripsByRegion.set(s.regionId, list);
  }

  const protectedKeys = new Set();
  if (map.spawn) protectedKeys.add(`${map.spawn.stripId}:${map.spawn.cellIndex}`);

  // 1. 多入口点分配（如 2级地图的 3 个对应入口点）
  const entrySpecs = Array.isArray(profile.entryPoints) ? profile.entryPoints : [];
  const resolvedEntries = [];
  if (entrySpecs.length > 0) {
    for (let idx = 0; idx < entrySpecs.length; idx += 1) {
      const spec = entrySpecs[idx];
      const targetRegion = map.regions[spec.regionSlot] || map.regions[0];
      const candidates = (stripsByRegion.get(targetRegion?.id) || map.strips.filter((s) => s.role !== 'bridge'));
      let chosen = null;

      if (idx === 0 && map.spawn) {
        const spStrip = map.strips.find((s) => s.id === map.spawn.stripId);
        if (spStrip && (!targetRegion || spStrip.regionId === targetRegion.id)) {
          chosen = {
            strip: spStrip,
            cell: spStrip.cells[map.spawn.cellIndex],
            cellIndex: map.spawn.cellIndex,
          };
        }
      }

      if (!chosen) {
        let bestScore = -Infinity;
        for (const strip of candidates) {
          for (const cell of strip.cells) {
            const pk = `${strip.id}:${cell.index}`;
            if (protectedKeys.has(pk)) continue;
            if (crossCoords.has(coordKey(cell.x, cell.y))) continue;
            if (cell.type === 'teleport') continue;
            // 最大化到已有入口点的最小曼哈顿距离，保证 3 个入口尽量分散
            let minDist = Infinity;
            for (const prev of resolvedEntries) {
              const d = Math.abs(cell.x - prev.x) + Math.abs(cell.y - prev.y);
              if (d < minDist) minDist = d;
            }
            if (!Number.isFinite(minDist)) minDist = 10;
            const typeBonus = cell.type === 'empty' ? 6 : cell.type === 'spawn' ? 10 : cell.type === 'event' ? 2 : -4;
            const endBonus = (cell.endFactor ?? 0.5) * 3;
            const score = minDist * 4 + typeBonus + endBonus + rng.float() * 0.5;
            if (score > bestScore) {
              bestScore = score;
              chosen = { strip, cell, cellIndex: cell.index };
            }
          }
        }
      }

      if (chosen && chosen.cell) {
        const isPrimarySpawn =
          map.spawn &&
          chosen.strip.id === map.spawn.stripId &&
          chosen.cellIndex === map.spawn.cellIndex;
        // A1：全图仅保留 1 个出生点格（来自预设出生点模板）；额外入口点作为安全落脚空格并挂 entryTag，不再改写为 spawn
        if (isPrimarySpawn) {
          chosen.cell.type = 'spawn';
        } else {
          chosen.cell.type = 'empty';
          chosen.cell.postProcessed = true;
        }
        chosen.cell.difficultyOffset = 0;
        chosen.cell.enemyLevel = null;
        chosen.cell.entryTag = spec.entryTag;
        recalcStripMetricsFromCells(chosen.strip, tMap);
        protectedKeys.add(`${chosen.strip.id}:${chosen.cellIndex}`);
        resolvedEntries.push({
          id: spec.id,
          entryTag: spec.entryTag,
          sourceRegionTypeId: spec.sourceRegionTypeId,
          regionId: chosen.strip.regionId,
          stripId: chosen.strip.id,
          cellIndex: chosen.cellIndex,
          x: chosen.cell.x,
          y: chosen.cell.y,
        });
      }
    }
  }
  map.entryPoints = resolvedEntries;

  // 2. 单向跨级传送格注入
  const tpSpecs = Array.isArray(profile.teleportsOut) ? profile.teleportsOut : [];
  const resolvedTeleports = [];
  const claimedTpKeys = new Set();

  for (const spec of tpSpecs) {
    const srcRegion = map.regions[spec.fromSlot];
    if (!srcRegion) continue;
    const regionStrips = stripsByRegion.get(srcRegion.id) || [];
    if (!regionStrips.length) continue;

    // 优先使用模板中已手绘的 teleport 格
    let chosen = null;
    for (const strip of regionStrips) {
      for (const cell of strip.cells) {
        const pk = `${strip.id}:${cell.index}`;
        if (cell.type === 'teleport' && !claimedTpKeys.has(pk)) {
          chosen = { strip, cell, cellIndex: cell.index };
          break;
        }
      }
      if (chosen) break;
    }

    // 否则在目标区域挑选远离出生点/入口点、优先非环末端的安全格注入
    if (!chosen) {
      const anchors = resolvedEntries.length ? resolvedEntries : (map.spawn ? [map.spawn] : []);
      let bestScore = -Infinity;
      for (const strip of regionStrips) {
        for (const cell of strip.cells) {
          const pk = `${strip.id}:${cell.index}`;
          if (protectedKeys.has(pk) || claimedTpKeys.has(pk)) continue;
          if (crossCoords.has(coordKey(cell.x, cell.y))) continue;
          if (cell.type === 'spawn') continue;
          let minAnchorDist = 0;
          if (anchors.length) {
            minAnchorDist = Math.min(...anchors.map((a) => Math.abs(cell.x - a.x) + Math.abs(cell.y - a.y)));
          }
          const typeBonus =
            cell.type === 'empty' ? 12 :
            cell.type === 'event' ? 5 :
            cell.type === 'combat' ? 1 :
            (cell.type === 'shop' || cell.type === 'rest') ? -20 : -5;
          const noLoopBonus = strip.noLoop ? 8 : 0;
          const endBonus = (cell.endFactor ?? 0.5) * 4;
          const score = minAnchorDist * 1.5 + typeBonus + noLoopBonus + endBonus + rng.float() * 0.5;
          if (score > bestScore) {
            bestScore = score;
            chosen = { strip, cell, cellIndex: cell.index };
          }
        }
      }
    }

    if (chosen && chosen.cell) {
      const pk = `${chosen.strip.id}:${chosen.cellIndex}`;
      claimedTpKeys.add(pk);
      protectedKeys.add(pk);
      chosen.cell.type = 'teleport';
      chosen.cell.postProcessed = true;
      chosen.cell.difficultyOffset = 0;
      chosen.cell.enemyLevel = null;
      chosen.cell.teleport = {
        targetLevel: spec.targetLevel,
        targetRegionTypeId: spec.targetRegionTypeId,
        entryTag: spec.entryTag,
        oneWay: true,
      };
      recalcStripMetricsFromCells(chosen.strip, tMap);
      resolvedTeleports.push({
        id: spec.id,
        fromRegionId: srcRegion.id,
        fromRegionTypeId: srcRegion.regionTypeId || srcRegion.id,
        stripId: chosen.strip.id,
        cellIndex: chosen.cellIndex,
        x: chosen.cell.x,
        y: chosen.cell.y,
        targetLevel: spec.targetLevel,
        targetRegionTypeId: spec.targetRegionTypeId,
        entryTag: spec.entryTag,
        oneWay: true,
      });
    }
  }
  map.teleports = resolvedTeleports;
}

function hasCellBounds(ranges) {
  return ranges && Object.values(ranges).some(r => (r?.min ?? 0) > 0 || r?.max != null);
}

function enforceCellGuarantees(map, guarantees, cellTypes, prepared) {

  const tMap = cellTypeMap(cellTypes);
  const crossCoords = crossCellCoordSet(map);
  const lockedKeys = new Set();
  if (map.spawn) lockedKeys.add(`${map.spawn.stripId}:${map.spawn.cellIndex}`);
  for (const ep of map.entryPoints || []) lockedKeys.add(`${ep.stripId}:${ep.cellIndex}`);
  for (const tp of map.teleports || []) lockedKeys.add(`${tp.stripId}:${tp.cellIndex}`);

  const regions = new Map(map.regions.map((r, i) => [r.id, i]));
  const stripRangesById = new Map();
  for (const strip of map.strips) {
    if (hasTemplateCellRanges(strip.cellRanges)) stripRangesById.set(strip.id, strip.cellRanges);
  }
  const refs = [], snapshot = [];
  for (const strip of map.strips) for (const cell of strip.cells) {
    const region = strip.role === 'bridge' ? -1 : (regions.get(strip.regionId) ?? -1);
    refs.push({strip, cell});
    snapshot.push({ x: cell.x, y: cell.y, type: cell.type, stripId: strip.id,
      region, poolOnly: hasCellBounds(map.regions[region]?.cellRanges), normal: strip.role === 'normal',
      postProcessed: Boolean(cell.postProcessed),
      locked: strip.role === 'bridge' || lockedKeys.has(`${strip.id}:${cell.index}`) || crossCoords.has(coordKey(cell.x, cell.y)),
      ...cell._guaranteeSource });
    delete cell._guaranteeSource;
  }
  const plan = planCellGuarantees(snapshot, regions.size, guarantees, map.regions.map(r => r.guarantees), stripRangesById);
  for (const p of plan.patches) snapshot[p.index].type = p.type;
  map.regions.forEach((region, slot) => {
    const slotHasTemplateRanges = map.strips.some((s) => s.role !== 'bridge' && regions.get(s.regionId) === slot && stripRangesById.has(s.id));
    if (hasCellBounds(region.cellRanges) || slotHasTemplateRanges) {
      const rangePatches = planRangePatches(snapshot, slot, region.cellRanges, stripRangesById);
      for (const p of rangePatches) snapshot[p.index].type = p.type;
      plan.patches.push(...rangePatches);
    }
  });
  const touched = new Set();
  map.guaranteePlan = { patches: plan.patches.map(p => {
    const {strip, cell} = refs[p.index];
    const before = cell.type;
    cell.type = p.type;
    cell.difficultyOffset = 0;
    cell.enemyLevel = null;
    touched.add(strip);
    return {stripId: strip.id, cellIndex: cell.index, x: cell.x, y: cell.y, before, type: p.type, reason: p.reason};
  }), shortfalls: plan.shortfalls };
  for (const strip of touched) {
    // Preserve author overrides when recomputing the configured slot's budget.
    const slot = regions.get(strip.regionId);
    const entry = hasCellBounds(map.regions[slot]?.cellRanges) && prepared.find(e => e.familyId === strip.familyId && e.template.id === strip.templateId);
    if (entry) Object.assign(strip, resolvedStripMetrics(strip.cells, entry));
    else recalcStripMetricsFromCells(strip, tMap);
  }
}

/* ------------------------------------------------------------------ *
 * 阶段 4：节点图距离、条带等级与敌人等级计算
 * ------------------------------------------------------------------ */

export function recomputeFloorProgression(map, progression = null, cellTypes = DEFAULT_CELL_TYPES) {
  const prog = progression || map?.progression || { baseLevel: 1, levelPerHop: 0.75, maxLevel: 20 };
  const tMap = cellTypeMap(cellTypes);
  const strips = Array.isArray(map?.strips) ? map.strips : [];
  const links = Array.isArray(map?.links) ? map.links : [];
  const adj = new Map(strips.map((s) => [s.id, new Set()]));
  for (const link of links) {
    const a = link?.a?.stripId;
    const b = link?.b?.stripId;
    if (adj.has(a) && adj.has(b)) {
      adj.get(a).add(b);
      adj.get(b).add(a);
    }
  }

  const distMap = new Map();
  const queue = [];
  const seedIds = Array.isArray(map?.entryPoints) && map.entryPoints.length > 0
    ? map.entryPoints.map((ep) => ep.stripId).filter((id) => adj.has(id))
    : [map?.spawn?.stripId || strips[0]?.id].filter((id) => adj.has(id));

  for (const sid of seedIds) {
    if (!distMap.has(sid)) {
      distMap.set(sid, 0);
      queue.push(sid);
    }
  }
  while (queue.length) {
    const cur = queue.shift();
    const d = distMap.get(cur);
    for (const next of adj.get(cur) || []) {
      if (!distMap.has(next)) {
        distMap.set(next, d + 1);
        queue.push(next);
      }
    }
  }

  for (const strip of strips) {
    const dist = distMap.has(strip.id) ? distMap.get(strip.id) : 0;
    const level = clamp(
      Math.round(prog.baseLevel) + Math.floor(dist * (Number(prog.levelPerHop) || 0)),
      1,
      Math.max(1, Math.round(prog.maxLevel || 99)),
    );
    strip.distanceFromSpawn = dist;
    strip.level = level;
    for (const cell of strip.cells || []) {
      const def = tMap.get(cell.type);
      if (def?.supportsOffset) {
        cell.enemyLevel = Math.max(1, level + Math.round(Number(cell.difficultyOffset) || 0));
      } else {
        cell.enemyLevel = null;
      }
    }
  }

  if (map) {
    map.progression = {
      baseLevel: prog.baseLevel,
      levelPerHop: prog.levelPerHop,
      maxLevel: prog.maxLevel,
    };
  }
  return map;
}

export function recomputeFloorMetrics(map, cellTypes = DEFAULT_CELL_TYPES) {
  let totalResource = 0;
  let totalDifficulty = 0;
  for (const strip of map?.strips || []) {
    totalResource += Number(strip.resource) || 0;
    totalDifficulty += Number(strip.difficulty) || 0;
  }
  totalResource = Math.round(totalResource * 100) / 100;
  totalDifficulty = Math.round(totalDifficulty * 100) / 100;
  if (map?.budget) {
    map.budget.actual = { resource: totalResource, difficulty: totalDifficulty };
  }
  const validation = validateFloorMap(map);
  map.stats = validation.stats;
  map.issues = validation.issues;
  map.warnings = validation.warnings;
  map.errors = validation.errors;
  return map;
}

/* ------------------------------------------------------------------ *
 * 单次尝试与多轮重试择优入口
 * ------------------------------------------------------------------ */

function generateFloorOnce({ profile, prepared, cellTypes, targetBudget, seed, attempt, createdAt, previewStart }) {
  const rng = new RNG(seed);
  const typeRng = new RNG(`${seed}:types:${attempt}`);
  const regions = profile.regions;
  const regionCount = regions.length;
  const regionLinks = profile.regionLinks || [];
  const counts = regions.map((r) => rng.int(Math.max(r.stripMin, r.topology?.minCycleLength ?? 0), r.stripMax));
  const totalStrips = counts.reduce((s, c) => s + c, 0) + regionLinks.length;

  const targetMidR = (targetBudget.resourceMin + targetBudget.resourceMax) / 2;
  const targetMidD = (targetBudget.difficultyMin + targetBudget.difficultyMax) / 2;

  const makeRegionWithCycle = (region, count, isStart, prefix, globalCounts) => {
    const slotPrepared = prepared.filter(e => slotAllows(region, e) && e.template.role === 'normal' && e.template.generation.max > 0);
    if (!slotPrepared.some(e => !e.isSpawnExcluded && !e.template.noLoop)) throw new Error(`区域 ${region.id} 没有可用的普通成环条带。`);
    const topology = { ...profile.topology, ...region.topology };
    const targetFor = (kind, midpoint) => {
      const fallback = midpoint * count / Math.max(1, totalStrips);
      const lo = region.budget?.[kind + 'Min'], hi = region.budget?.[kind + 'Max'];
      return lo != null && hi != null ? (lo + hi) / 2 : clamp(fallback, lo ?? 0, hi ?? Infinity);
    };
    let bestLocal = null;
    for (let retry = 0; retry < 10; retry += 1) {
      const subRng = retry === 0 ? rng : new RNG(`${seed}:${prefix}:r${retry}`);
      const local = generateLocalRegion({
        region,
        targetCount: count,
        isStartRegion: isStart,
        prepared: slotPrepared,
        topology,
        budgetHint: { targetR: targetFor('resource', targetMidR), targetD: targetFor('difficulty', targetMidD) },
        globalCounts,
        rng: subRng,
        typeRng,
        idPrefix: prefix,
      });
      if (
        !bestLocal ||
        local.cycles > bestLocal.cycles ||
        (local.cycles === bestLocal.cycles && local.strips.length > bestLocal.strips.length)
      ) {
        bestLocal = local;
      }
      if (local.cycles >= topology.minLoopsPerRegion && local.strips.length >= count) return local;
    }
    return bestLocal;
  };

  const globalCounts = new Map();
  let resolvedSpawnSlot = 0;
  if (profile.spawnRegionSlot === 'random') {
    const allSlots = Array.from({ length: regionCount }, (_, idx) => idx);
    // 若存在 1阶区域，优先在 1阶区域中随机出生（例如 1级五区地图出生在 1阶区而非直接出生在 2阶区）
    const tier1Slots = allSlots.filter((idx) => (regions[idx].tier ?? 1) === 1);
    const candidateSlots = tier1Slots.length > 0 && tier1Slots.length < regionCount ? tier1Slots : allSlots;
    const eligibleSlots = candidateSlots.filter((idx) => {
      return prepared.some((e) => e.isValidSpawnTemplate && !e.template.noLoop && e.template.generation.max > 0 && slotAllows(regions[idx], e));
    });
    const pool = eligibleSlots.length ? eligibleSlots : candidateSlots;
    resolvedSpawnSlot = rng.pick(pool) ?? 0;
  } else {
    resolvedSpawnSlot = clamp(Math.round(Number(profile.spawnRegionSlot) || 0), 0, Math.max(0, regionCount - 1));
  }

  if (previewStart === false) resolvedSpawnSlot = -1;
  const localRegions = regions.map((region, idx) => {
    const local = makeRegionWithCycle(region, counts[idx], resolvedSpawnSlot === idx, `r${idx}`, globalCounts);
    for (const s of local.strips) globalCounts.set(s.familyId, (globalCounts.get(s.familyId) || 0) + 1);
    return local;
  });

  const bridgeCandidates = prepared.filter(e => e.template.role === 'bridge' && !e.isSpawnExcluded && e.template.generation.max > 0);
  const pairKey = (u, v) => `${Math.min(u, v)}:${Math.max(u, v)}`;
  const poolsByEdge = new Map();
  for (const [u, v] of regionLinks) {
    const pool = bridgeCandidates.filter(e => slotAllows(regions[u], e) && slotAllows(regions[v], e));
    if (!pool.length) throw new Error(`区域 ${String.fromCharCode(65 + u)}（${regions[u].id}）与 ${String.fromCharCode(65 + v)}（${regions[v].id}）没有共同可用的桥接条带。`);
    poolsByEdge.set(pairKey(u, v), pool);
  }
  const pickBridge = (usedMap, u, v) => {
    const bridgePool = poolsByEdge.get(pairKey(u, v));
    const avail = bridgePool.filter((e) => {
      const cap = e.template.generation.unique ? Math.min(1, e.template.generation.max) : e.template.generation.max;
      return (usedMap.get(e.familyId) || 0) < Math.max(1, cap);
    });
    const pool = avail.length ? avail : bridgePool;
    const picked = rng.weighted(pool, (e) => e.template.generation.weight) || pool[0];
    usedMap.set(picked.familyId, (usedMap.get(picked.familyId) || 0) + 1);
    return picked;
  };

  const assembly = assembleRegionGraph({ localRegions, regionLinks, pickBridge, rng });
  if (!assembly) return null;

  const rawStrips = assembly.placedRegions.flatMap((reg) => reg.strips);
  const rawLinks = assembly.placedRegions.flatMap((reg) => reg.links);

  const makeBridgeStrip = (id, bObj, pairRegions) =>
    buildStripInstance({
      id,
      entry: bObj.entry,
      variant: bObj.variant,
      origin: { x: bObj.ox, y: bObj.oy },
      regionId: 'bridge',
      role: 'bridge',
      bridgeBetween: pairRegions,
      typeRng,
    });

  let bridgeLinkSeq = 1;
  assembly.bridges.forEach((br, idx) => {
    const bridgeStrip = makeBridgeStrip(`br_${idx + 1}`, br.bObj, [regions[br.u].id, regions[br.v].id]);
    rawStrips.push(bridgeStrip);
    rawLinks.push(
      {
        id: `lb_${bridgeLinkSeq++}`,
        type: 'door',
        a: { stripId: br.linkA.hostStripId, cellIndex: br.linkA.hostCellIndex },
        b: { stripId: bridgeStrip.id, cellIndex: br.linkA.bridgeCellIndex },
        dir: br.linkA.dir,
        isBridgeLink: true,
      },
      {
        id: `lb_${bridgeLinkSeq++}`,
        type: 'door',
        a: { stripId: bridgeStrip.id, cellIndex: br.linkB.bridgeCellIndex },
        b: { stripId: br.linkB.targetStripId, cellIndex: br.linkB.targetCellIndex },
        dir: br.linkB.dir,
        isBridgeLink: true,
      },
    );
  });

  const allBounds = boundsOfCells(rawStrips.flatMap((s) => s.cells));
  const shiftX = 2 - allBounds.minX;
  const shiftY = 2 - allBounds.minY;

  const idMap = new Map();
  const strips = rawStrips.map((strip, idx) => {
    const newId = `s${idx + 1}`;
    idMap.set(strip.id, newId);
    const shiftedCells = strip.cells.map((c) => ({
      ...c,
      x: c.x + shiftX,
      y: c.y + shiftY,
    }));
    const b = boundsOfCells(shiftedCells);
    return {
      ...strip,
      id: newId,
      origin: { x: b.minX, y: b.minY },
      cells: shiftedCells,
    };
  });

  const links = rawLinks.map((link, idx) => {
    const base = {
      id: `l${idx + 1}`,
      type: link.type,
      a: { stripId: idMap.get(link.a.stripId), cellIndex: link.a.cellIndex },
      b: { stripId: idMap.get(link.b.stripId), cellIndex: link.b.cellIndex },
      isBridgeLink: Boolean(link.isBridgeLink),
    };
    if (link.type === 'door') base.dir = link.dir;
    else base.cell = { x: link.cell.x + shiftX, y: link.cell.y + shiftY };
    return base;
  });

  const spawnStrip = strips.find((s) => s.role === 'spawn') || strips[0];
  const spawnCellIdx = Math.max(0, spawnStrip.cells.findIndex((c) => c.type === 'spawn'));
  const spawnCell = spawnStrip.cells[spawnCellIdx];

  const resolvedRegions = clone(profile.regions).map((r, idx) => ({
    ...r,
    role: idx === resolvedSpawnSlot ? 'start' : 'wing',
  }));

  const map = {
    id: '',
    kind: 'plotweave-floor-map',
    seed: '',
    profileId: profile.id,
    profileName: profile.name,
    generator: FLOOR_GENERATOR_ID,
    generatorVersion: FLOOR_GENERATOR_VERSION,
    createdAt: createdAt || new Date().toISOString(),
    attempt,
    spawnRegionSlot: resolvedSpawnSlot,
    regions: resolvedRegions,
    regionLinks: clone(regionLinks),
    guarantees: clone(profile.guarantees),
    teleportsOut: clone(profile.teleportsOut || []),
    teleports: [],
    entryPoints: [],
    topology: clone(profile.topology),
    progression: clone(profile.progression),
    strips,
    links,
    ...(previewStart !== null ? { regionPreview: true } : {}),
    spawn: previewStart === false ? null : {
      stripId: spawnStrip.id,
      regionId: spawnStrip.regionId,
      cellIndex: spawnCellIdx,
      x: spawnCell.x,
      y: spawnCell.y,
    },
    budget: {
      target: clone(targetBudget),
      actual: { resource: 0, difficulty: 0 },
    },
    stats: null,
    issues: [],
    warnings: [],
    errors: [],
  };

function resolveCrossOverlapConflicts(map, cellTypes) {
  const tMap = cellTypeMap(cellTypes);
  const stripMap = new Map((map.strips || []).map((s) => [s.id, s]));
  const protectedType = (t) => t === 'spawn' || t === 'teleport' || t === 'shop' || t === 'rest';
  for (const link of map.links || []) {
    if (link.type !== 'cross') continue;
    const sa = stripMap.get(link.a?.stripId);
    const sb = stripMap.get(link.b?.stripId);
    const ca = sa?.cells?.[link.a?.cellIndex];
    const cb = sb?.cells?.[link.b?.cellIndex];
    if (!ca || !cb) continue;
    if (ca.type !== 'empty' && cb.type !== 'empty') {
      // 模糊类型池抽签或预算换形导致交叉点双方均非空时，将优先级较低的一方清为空通道
      const clearB = protectedType(ca.type) && !protectedType(cb.type);
      const targetStrip = clearB ? sb : sa;
      const targetCell = clearB ? cb : ca;
      targetCell.type = 'empty';
      targetCell.difficultyOffset = 0;
      targetCell.enemyLevel = null;
      recalcStripMetricsFromCells(targetStrip, tMap);
    }
  }
}

  convergeFloorBudget(map, targetBudget, prepared, profile, rng, typeRng);
  resolveCrossOverlapConflicts(map, cellTypes);
  assignTeleportsAndEntries(map, profile, cellTypes, rng);
  enforceCellGuarantees(map, profile.guarantees, cellTypes, prepared);
  recomputeFloorProgression(map, profile.progression, cellTypes);
  recomputeFloorMetrics(map, cellTypes);

  return map;
}

export function generateRegionPreview({ recipe, stripTemplates, cellTypes, seed, isStartRegion = false } = {}) {
  if (!recipe || !Array.isArray(stripTemplates) || !stripTemplates.length) throw new Error('区域预览需要配方和非空 Pattern 库。');
  const slot = { ...recipe, recipeId: recipe.recipeId || recipe.id };
  const map = generateMap({ profile: { regions: [slot], regionLinks: [], budget: recipe.budget },
    regionLibraries: new Map([[slot.patternLibraryId, stripTemplates]]), stripTemplates, cellTypes, seed }, Boolean(isStartRegion));
  // Exclude enclosed courtyards: a free adjacent cell alone cannot lead outside the region.
  const occupied = occupiedSetOfStrips(map.strips);
  const { minX, minY, maxX, maxY } = map.stats.bounds;
  const queue = [[minX - 1, minY - 1]];
  const exterior = new Set([coordKey(...queue[0])]);
  for (let i = 0; i < queue.length; i++) {
    const [x, y] = queue[i];
    for (const dir of DIR_IDS) {
      const nx = x + DIRECTIONS[dir].dx, ny = y + DIRECTIONS[dir].dy;
      if (nx < minX - 1 || nx > maxX + 1 || ny < minY - 1 || ny > maxY + 1) continue;
      const key = coordKey(nx, ny);
      if (occupied.has(key) || exterior.has(key)) continue;
      exterior.add(key);
      queue.push([nx, ny]);
    }
  }
  map.ports = regionExteriorPorts(map).filter(port => exterior.has(coordKey(port.nx, port.ny)));
  return map;
}

export function generateFloorMap(options) { return generateMap(options); }

function generateMap({
  profile: rawProfile,
  stripTemplates: rawTemplates,
  cellTypes: rawCellTypes = DEFAULT_CELL_TYPES,
  seed: rawSeed = null,
  attempts = 18,
  createdAt = null,
  regionLibraries = new Map(),
} = {}, previewStart = null) {
  const profile = normalizeFloorProfile(rawProfile);
  const cellTypes = normalizeCellTypes(rawCellTypes);
  const prepared = Array.isArray(rawTemplates) && !rawTemplates.length ? [] : prepareTemplates(rawTemplates, cellTypes);
  for (const libraryId of new Set(profile.regions.map(r => r.patternLibraryId).filter(Boolean))) {
    const raw = regionLibraries instanceof Map && regionLibraries.get(libraryId);
    if (!Array.isArray(raw) || !raw.length) throw new Error(`区域 Pattern 库「${libraryId}」缺失或没有条带。`);
    for (const entry of prepareTemplates(raw, cellTypes)) {
      if (entry.template.role === 'normal') prepared.push({ ...entry, libraryId, rootId: entry.familyId,
        familyId: JSON.stringify([libraryId, entry.familyId]) });
    }
  }
  if (!prepared.length) {
    throw new Error('没有可用的条带模板，请先在「条带模板」中创建模板。');
  }

  const seed = normalizeSeed(rawSeed || randomSeed());
  const targetBudget = estimatePreparedBudget(profile, prepared);

  let best = null;
  let bestRank = -Infinity;

  const evaluateAttempts = (activeProfile, count, seedPrefix) => {
    for (let attempt = 0; attempt < count; attempt += 1) {
      const attemptSeed = seedPrefix ? `${seed}#${seedPrefix}-${attempt + 1}` : (attempt === 0 ? seed : `${seed}#${attempt + 1}`);
      const candidate = generateFloorOnce({
        profile: activeProfile,
        prepared,
        cellTypes,
        targetBudget,
        previewStart,
        seed: attemptSeed,
        attempt,
        createdAt,
      });
      if (!candidate) continue;

      candidate.seed = seed;
      candidate.id = `floor_${seed.replace(/[^A-Za-z0-9_-]+/g, '_').slice(0, 48)}`;

      const errCount = candidate.errors.length;
      const localDist = candidate.stats.regions.reduce((sum, stats, i) => sum + localBudgetDistance(stats, activeProfile.regions[i].budget), 0);
      const budgetDist = localDist + rangeDist(candidate.stats.totalResource, targetBudget.resourceMin, targetBudget.resourceMax) +
        rangeDist(candidate.stats.totalDifficulty, targetBudget.difficultyMin, targetBudget.difficultyMax);
      const inBudget = budgetDist === 0;
      const rank =
        (errCount === 0 ? 100000 : -errCount * 10000) +
        (inBudget ? 10000 : -budgetDist * 20) +
        candidate.stats.maxDistance * 2;

      // With per-slot or per-template hard bounds, a budget improvement cannot displace an
      // otherwise valid candidate with an invalid one. Preserve legacy ranking.
      const hasHardRanges = activeProfile.regions.some(r => hasCellBounds(r.cellRanges))
        || candidate.strips.some(s => hasTemplateCellRanges(s.cellRanges));
      const hardErrorDiff = hasHardRanges && best
        ? best.errors.length - errCount : 0;
      if (hardErrorDiff > 0 || (hardErrorDiff === 0 && rank > bestRank)) {
        bestRank = rank;
        best = candidate;
      }
      if (errCount === 0 && inBudget) break;
    }
  };

  evaluateAttempts(profile, attempts, '');

  // Deterministic progressive fallback when the full topology fails to assemble:
  // 1) Compact regions to stripMin + legacy spacing; 2) Spanning-tree bridges keeping all regions connected.
  if (!best) {
    const compactProfile = {
      ...profile,
      ringSpacing: 'legacy',
      regions: profile.regions.map(r => ({
        ...r,
        stripMax: r.stripMin,
        ...(r.ringSpacing ? { ringSpacing: 'legacy' } : {}),
      })),
    };
    evaluateAttempts(compactProfile, Math.min(6, Math.max(3, attempts)), 'compact');
    if (!best && (profile.regionLinks?.length || 0) > Math.max(0, profile.regions.length - 1)) {
      const parent = Array.from({ length: profile.regions.length }, (_, i) => i);
      const find = (x) => (parent[x] === x ? x : (parent[x] = find(parent[x])));
      const treeLinks = [];
      for (const [u, v] of profile.regionLinks) {
        const ru = find(u), rv = find(v);
        if (ru !== rv) {
          parent[ru] = rv;
          treeLinks.push([u, v]);
        }
      }
      evaluateAttempts({ ...compactProfile, regionLinks: treeLinks }, Math.min(6, Math.max(3, attempts)), 'tree');
    }
  }

  if (!best) {
    throw new Error('无法将当前条带模板按设定拓扑拼装成完整地图，请增加条带模板多样性或检查区域与桥接配置。');
  }
  return best;
}
