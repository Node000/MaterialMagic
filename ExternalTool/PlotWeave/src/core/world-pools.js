/**
 * 完整地图三级地图池核心逻辑（不依赖 DOM）。
 *
 * - 固定 3 级地图（1级地图 / 2级地图 / 3级地图·太空），用「级」描述地图层，用「阶」描述区域等级；
 * - 每级地图可自由配置区域数量与区域类型（不同阶视为独立区域类型）、区域间桥接拓扑、
 *   环路/松散度/交叉控制、商店/休整保底、单向跨级传送格与对应入口点；
 * - 1级默认 5 区 6 桥（城市1阶/郊区1阶/工厂1阶 ↔ 郊区2阶/工厂2阶），1阶区传送至 2级城市2阶，2阶区传送至 3级太空；
 * - 2级默认 1 区（城市2阶），保留 3 个对应入口点，传送至 3级太空；
 * - 3级默认 1 区（太空3阶），承接 3 个 2阶区入口，可自由调整区域数与类型；
 * - 兼容导入旧 4 级配置 JSON（自动将原 1+2 级合并为 1级，原 3 级变为 2级，原 4 级变为 3级）。
 */

import { DEFAULT_CELL_TYPES, DUNGEON_REGION_PRESETS, LEGACY_REGION_TYPE_MAP, clamp } from './constants.js';
import {
  generateFloorMap,
  normalizeFloorProfile,
  normalizeSpawnRegionSlot,
} from './floor-generator.js';
import { POOL_KIND, POOL_VERSION, RING_SPACING, defaultRegionLinksForCount, regionTemplateFields } from './map-pools.js';
import { RNG, normalizeSeed, randomSeed } from './rng.js';

export const WORLD_ASSEMBLY_KIND = 'plotweave-world-assembly';
const assemblyFields = ['recipeId', 'recipeName', 'recipeRevision', 'patternLibraryId', 'topology', 'budget', 'guarantees', 'cellRanges', 'ringSpacing'];
export const hasSlotAssembly = region => assemblyFields.some(key => region[key] !== undefined);
export const hasWorldAssembly = world => world.pools.some(pool => pool.entries.some(entry => entry.regions.some(hasSlotAssembly)));
export const WORLD_TIER_COUNT = 3;
export const WORLD_TIER_IDS = Object.freeze(['level-1', 'level-2', 'level-3']);
export const WORLD_TIER_NAMES = Object.freeze(['1级地图', '2级地图', '3级地图（太空）']);

const isObject = (v) => v !== null && typeof v === 'object' && !Array.isArray(v);
const clone = (v) => JSON.parse(JSON.stringify(v));
const PRESET_BY_ID = new Map(DUNGEON_REGION_PRESETS.map((p) => [p.id, p]));

export function slotLetter(index) {
  const i = Math.max(0, Math.round(Number(index) || 0));
  return i < 26 ? String.fromCharCode(65 + i) : `R${i + 1}`;
}

export function spawnSlotToJson(slot, regionCount = 3) {
  if (slot === 'random' || slot === null || slot === undefined || slot === '') return 'random';
  if (typeof slot === 'number' && Number.isInteger(slot) && slot >= 0 && slot < Math.max(1, regionCount)) {
    return slotLetter(slot);
  }
  const str = String(slot).trim().toUpperCase();
  if (/^[A-Z]$/.test(str)) {
    const idx = str.charCodeAt(0) - 65;
    if (idx >= 0 && idx < Math.max(1, regionCount)) return str;
  }
  const num = Number(str);
  if (Number.isInteger(num) && num >= 0 && num < Math.max(1, regionCount)) {
    return slotLetter(num);
  }
  return 'random';
}

function makeRegionSpec(regionTypeId, stripMin, stripMax, maxNoLoop = 1) {
  const resolvedId = LEGACY_REGION_TYPE_MAP[regionTypeId] || regionTypeId;
  const preset = PRESET_BY_ID.get(resolvedId) || DUNGEON_REGION_PRESETS[0];
  return {
    regionTypeId: preset.id,
    name: preset.name,
    shortName: preset.shortName,
    color: preset.color,
    tier: preset.tier ?? 1,
    stripMin,
    stripMax,
    maxNoLoop,
  };
}

export function createWorldMapEntry(levelIndex = 0, existingEntries = [], overrides = {}) {
  const level = clamp(Math.round(Number(levelIndex) || 0), 0, WORLD_TIER_COUNT - 1);
  const occupied = new Set((existingEntries || []).map((e) => e.id));
  let seq = (existingEntries?.length || 0) + 1;
  while (occupied.has(`level${level + 1}_map_${seq}`)) seq += 1;

  const levelPresets = [
    // 1级地图：5区 6桥（城市1阶/郊区1阶/工厂1阶 ↔ 郊区2阶/工厂2阶）
    {
      name: `1级标准五区 ${seq}`,
      spawnRegionSlot: 'random',
      regions: [
        makeRegionSpec('city_1', 6, 8, 1),
        makeRegionSpec('suburb_1', 6, 8, 1),
        makeRegionSpec('factory_1', 6, 8, 1),
        makeRegionSpec('suburb_2', 6, 8, 1),
        makeRegionSpec('factory_2', 6, 8, 1),
      ],
      regionLinks: [[0, 3], [0, 4], [1, 3], [1, 4], [2, 3], [2, 4]],
      teleportsOut: [
        { fromSlot: 0, targetLevel: 2, targetRegionTypeId: 'city_2', entryTag: 'from_city_1' },
        { fromSlot: 1, targetLevel: 2, targetRegionTypeId: 'city_2', entryTag: 'from_suburb_1' },
        { fromSlot: 2, targetLevel: 2, targetRegionTypeId: 'city_2', entryTag: 'from_factory_1' },
        { fromSlot: 3, targetLevel: 3, targetRegionTypeId: 'space_3', entryTag: 'from_suburb_2' },
        { fromSlot: 4, targetLevel: 3, targetRegionTypeId: 'space_3', entryTag: 'from_factory_2' },
      ],
      entryPoints: [],
      guarantees: { shopMin: 2, restMin: 2, perRegionShopMin: 0, perRegionRestMin: 0 },
      baseLevel: 1,
      levelPerHop: 0.5,
      maxLevel: 14,
      minCycleLength: 4,
    },
    // 2级地图：单区（城市2阶），3个对应入口点，单向传送至 3级太空
    {
      name: `2级城市二阶 ${seq}`,
      spawnRegionSlot: 0,
      regions: [
        makeRegionSpec('city_2', 9, 12, 2),
      ],
      regionLinks: [],
      teleportsOut: [
        { fromSlot: 0, targetLevel: 3, targetRegionTypeId: 'space_3', entryTag: 'from_city_2' },
      ],
      entryPoints: [
        { id: 'entry_city_1', entryTag: 'from_city_1', sourceRegionTypeId: 'city_1', regionSlot: 0 },
        { id: 'entry_suburb_1', entryTag: 'from_suburb_1', sourceRegionTypeId: 'suburb_1', regionSlot: 0 },
        { id: 'entry_factory_1', entryTag: 'from_factory_1', sourceRegionTypeId: 'factory_1', regionSlot: 0 },
      ],
      guarantees: { shopMin: 1, restMin: 1, perRegionShopMin: 0, perRegionRestMin: 0 },
      baseLevel: 5,
      levelPerHop: 0.75,
      maxLevel: 20,
      minCycleLength: 4,
      minLoopsPerRegion: 2,
      extraLoopChance: 0.45,
    },
    // 3级地图（太空）：3区全太空（三角 3桥），3个区分别承接 3 个 2阶区入口
    {
      name: `3级太空三区 ${seq}`,
      spawnRegionSlot: 0,
      regions: [
        { ...makeRegionSpec('space_3', 6, 8, 1), name: '太空 3阶 · A区', shortName: '太3A' },
        { ...makeRegionSpec('space_3', 6, 8, 1), name: '太空 3阶 · B区', shortName: '太3B' },
        { ...makeRegionSpec('space_3', 6, 8, 1), name: '太空 3阶 · C区', shortName: '太3C' },
      ],
      regionLinks: [[0, 1], [1, 2], [0, 2]],
      teleportsOut: [],
      entryPoints: [
        { id: 'entry_city_2', entryTag: 'from_city_2', sourceRegionTypeId: 'city_2', regionSlot: 0 },
        { id: 'entry_suburb_2', entryTag: 'from_suburb_2', sourceRegionTypeId: 'suburb_2', regionSlot: 1 },
        { id: 'entry_factory_2', entryTag: 'from_factory_2', sourceRegionTypeId: 'factory_2', regionSlot: 2 },
      ],
      guarantees: { shopMin: 2, restMin: 2, perRegionShopMin: 0, perRegionRestMin: 0 },
      baseLevel: 9,
      levelPerHop: 1.0,
      maxLevel: 25,
      minCycleLength: 4,
      minLoopsPerRegion: 1,
      extraLoopChance: 0.4,
    },
  ][level];

  return normalizeWorldMapEntry(
    {
      id: `level${level + 1}_map_${seq}`,
      name: levelPresets.name,
      weight: 1,
      patternLibraryId: 'test10-midleCUBE',
      ringSpacing: 'balanced',
      spawnRegionSlot: levelPresets.spawnRegionSlot,
      regions: levelPresets.regions,
      regionLinks: levelPresets.regionLinks,
      teleportsOut: levelPresets.teleportsOut,
      entryPoints: levelPresets.entryPoints,
      guarantees: levelPresets.guarantees,
      topology: {
        minLoopsPerRegion: levelPresets.minLoopsPerRegion ?? 1,
        minCycleLength: levelPresets.minCycleLength,
        extraLoopChance: levelPresets.extraLoopChance ?? 0.4,
        allowCrossing: true,
        crossChance: 0.25,
        looseness: 0.55,
        localClustering: true,
      },
      budget: {
        resourceMin: null,
        resourceMax: null,
        difficultyMin: null,
        difficultyMax: null,
      },
      progression: {
        baseLevel: levelPresets.baseLevel,
        levelPerHop: levelPresets.levelPerHop,
        maxLevel: levelPresets.maxLevel,
      },
      ...overrides,
    },
    level,
  );
}

export function normalizeWorldMapEntry(raw, levelIndex = 0) {
  const source = isObject(raw) ? raw : {};
  const level = clamp(Math.round(Number(levelIndex) || 0), 0, WORLD_TIER_COUNT - 1);
  const rawRegionCount = Array.isArray(source.regions) && source.regions.length ? source.regions.length : 3;
  const spawnRegionSlot = normalizeSpawnRegionSlot(source.spawnRegionSlot, {
    defaultToRandom: true,
    regionCount: rawRegionCount,
  });

  // 支持从平铺的 Unity 地图池字段合并到 topology
  const rawTopo = isObject(source.topology) ? { ...source.topology } : {};
  for (const key of ['minCycleLength', 'minLoopsPerRegion', 'extraLoopChance', 'looseness', 'allowCrossing', 'crossChance', 'localClustering']) {
    if (rawTopo[key] === undefined && source[key] !== undefined) {
      rawTopo[key] = source[key];
    }
  }

  const profile = normalizeFloorProfile({
    id: source.id || `level${level + 1}_map_1`,
    name: source.name || `${WORLD_TIER_NAMES[level]} 配置`,
    description: source.description || '',
    spawnRegionSlot,
    regions: Array.isArray(source.regions) && source.regions.length ? source.regions : undefined,
    regionLinks: Array.isArray(source.regionLinks) ? source.regionLinks : undefined,
    teleportsOut: Array.isArray(source.teleportsOut) ? source.teleportsOut : undefined,
    entryPoints: Array.isArray(source.entryPoints) ? source.entryPoints : undefined,
    guarantees: isObject(source.guarantees)
      ? source.guarantees
      : { shopMin: 1, restMin: 1, perRegionShopMin: 0, perRegionRestMin: 0 },
    topology: {
      minLoopsPerRegion: 1,
      minCycleLength: 4,
      extraLoopChance: 0.4,
      allowCrossing: true,
      crossChance: 0.25,
      looseness: 0.55,
      localClustering: true,
      ...rawTopo,
    },
    budget: source.budget,
    progression: source.progression,
  });

  const rawWeight = Number(source.weight);
  const weight = Number.isFinite(rawWeight) && rawWeight > 0 ? Math.round(rawWeight * 1000) / 1000 : 1;
  const patternLibraryId = String(source.patternLibraryId || 'test10-midleCUBE').trim() || 'test10-midleCUBE';
  const ringSpacing = RING_SPACING.includes(source.ringSpacing) ? source.ringSpacing : 'balanced';

  return {
    id: profile.id,
    name: profile.name,
    description: profile.description,
    weight,
    patternLibraryId,
    ringSpacing,
    spawnRegionSlot: profile.spawnRegionSlot,
    regions: profile.regions.map((region, index) => {
      const raw = source.regions?.[index];
      return { ...region,
        ...(typeof raw?.recipeName === 'string' ? { recipeName: raw.recipeName } : {}),
        ...(Number.isSafeInteger(raw?.recipeRevision) ? { recipeRevision: raw.recipeRevision } : {}),
      };
    }),
    regionLinks: profile.regionLinks,
    teleportsOut: profile.teleportsOut,
    entryPoints: profile.entryPoints,
    guarantees: profile.guarantees,
    topology: profile.topology,
    budget: profile.budget,
    progression: profile.progression,
  };
}

export function createDefaultWorldPools() {
  return {
    kind: POOL_KIND,
    schemaVersion: POOL_VERSION,
    pools: WORLD_TIER_IDS.map((id, levelIdx) => ({
      id,
      name: WORLD_TIER_NAMES[levelIdx],
      tier: levelIdx + 1,
      level: levelIdx + 1,
      entries: [createWorldMapEntry(levelIdx, [])],
    })),
  };
}

export function normalizeWorldPools(raw) {
  const source = isObject(raw) ? raw : {};
  const rawPools = Array.isArray(source.pools) ? source.pools : null;
  if (!rawPools) return createDefaultWorldPools();

  // 兼容旧版 4 等级配置：将原 level-1 + level-2 合并进 1级，原 level-3 -> 2级，原 level-4 -> 3级
  const isLegacyFourTier =
    rawPools.length === 4 ||
    rawPools.some((p) => isObject(p) && (p.id === 'level-4' || p.tier === 4));

  const bucketedRawEntries = [[], [], []];
  const bucketNames = [...WORLD_TIER_NAMES];

  if (isLegacyFourTier) {
    const p1 = rawPools.find((p) => isObject(p) && (p.id === 'level-1' || p.tier === 1)) || rawPools[0];
    const p2 = rawPools.find((p) => isObject(p) && (p.id === 'level-2' || p.tier === 2)) || rawPools[1];
    const p3 = rawPools.find((p) => isObject(p) && (p.id === 'level-3' || p.tier === 3)) || rawPools[2];
    const p4 = rawPools.find((p) => isObject(p) && (p.id === 'level-4' || p.tier === 4)) || rawPools[3];
    bucketedRawEntries[0] = [
      ...(Array.isArray(p1?.entries) ? p1.entries.filter(isObject) : []),
      ...(Array.isArray(p2?.entries) ? p2.entries.filter(isObject) : []),
    ];
    bucketedRawEntries[1] = Array.isArray(p3?.entries) ? p3.entries.filter(isObject) : [];
    bucketedRawEntries[2] = Array.isArray(p4?.entries) ? p4.entries.filter(isObject) : [];
  } else {
    WORLD_TIER_IDS.forEach((defaultId, idx) => {
      const matched =
        rawPools.find((p) => isObject(p) && (p.level === idx + 1 || p.tier === idx + 1 || p.id === defaultId)) ||
        (isObject(rawPools[idx]) ? rawPools[idx] : null);
      bucketedRawEntries[idx] = Array.isArray(matched?.entries) ? matched.entries.filter(isObject) : [];
      if (matched?.name && String(matched.name).trim()) {
        bucketNames[idx] = String(matched.name).trim();
      }
    });
  }

  const pools = WORLD_TIER_IDS.map((defaultId, levelIdx) => {
    const seenIds = new Set();
    const entries = bucketedRawEntries[levelIdx].map((item, idx) => {
      const entry = normalizeWorldMapEntry(item, levelIdx);
      let id = entry.id || `level${levelIdx + 1}_map_${idx + 1}`;
      if (seenIds.has(id)) {
        let s = 2;
        while (seenIds.has(`${id}_${s}`)) s += 1;
        id = `${id}_${s}`;
      }
      seenIds.add(id);
      return { ...entry, id };
    });
    return {
      id: defaultId,
      name: bucketNames[levelIdx] || WORLD_TIER_NAMES[levelIdx],
      tier: levelIdx + 1,
      level: levelIdx + 1,
      entries,
    };
  });

  return {
    kind: POOL_KIND,
    schemaVersion: POOL_VERSION,
    pools,
  };
}

export function worldEntryToFloorProfile(entry) {
  const normalized = normalizeWorldMapEntry(entry);
  const profile = normalizeFloorProfile({
    id: normalized.id,
    name: normalized.name,
    description: normalized.description,
    spawnRegionSlot: normalized.spawnRegionSlot,
    regions: normalized.regions,
    regionLinks: normalized.regionLinks,
    teleportsOut: normalized.teleportsOut,
    entryPoints: normalized.entryPoints,
    guarantees: normalized.guarantees,
    topology: normalized.topology,
    budget: normalized.budget,
    progression: normalized.progression,
  });
  return { ...profile, regions: normalized.regions };
}

export function selectWorldEntry(pool, { entryId = '', seed = null } = {}) {
  const entries = Array.isArray(pool?.entries) ? pool.entries : [];
  if (!entries.length) return { entry: null, pickedRandomly: false };
  const wanted = String(entryId || '').trim();
  if (wanted) {
    const exact = entries.find((e) => e.id === wanted);
    if (exact) return { entry: exact, pickedRandomly: false };
  }
  const rng = new RNG(`${normalizeSeed(seed || randomSeed())}:world-pick:${pool.id || 'level'}`);
  const picked = rng.weighted(entries, (e) => Math.max(0.001, Number(e.weight) || 1)) || entries[0];
  return { entry: picked, pickedRandomly: true };
}

export function generateWorldTierMap({
  worldPools,
  tierIndex,
  entryId = '',
  seed = null,
  stripTemplates,
  regionLibraries,
  cellTypes = DEFAULT_CELL_TYPES,
  attempts = 18,
} = {}) {
  const normalized = normalizeWorldPools(worldPools);
  const idx = clamp(Math.round(Number(tierIndex) || 0), 0, WORLD_TIER_COUNT - 1);
  const pool = normalized.pools[idx];
  if (!pool || !pool.entries.length) {
    throw new Error(`${WORLD_TIER_NAMES[idx]} 当前没有任何地图配置，请先在左侧新增配置。`);
  }
  const finalSeed = normalizeSeed(seed || randomSeed());
  const { entry, pickedRandomly } = selectWorldEntry(pool, { entryId, seed: finalSeed });
  const profile = worldEntryToFloorProfile(entry);
  const effectiveAttempts = profile.regions.length >= 4 ? Math.max(attempts, 28) : attempts;
  const map = generateFloorMap({
    profile,
    stripTemplates,
    regionLibraries,
    cellTypes,
    seed: finalSeed,
    attempts: effectiveAttempts,
  });
  return {
    tier: idx + 1,
    level: idx + 1,
    tierIndex: idx,
    poolId: pool.id,
    poolName: pool.name,
    entryId: entry.id,
    entryName: entry.name,
    pickedRandomly,
    seed: map.seed,
    map,
  };
}

export function serializeWorldPools(worldPools) {
  const normalized = normalizeWorldPools(worldPools);
  const payload = {
    kind: hasWorldAssembly(normalized) ? WORLD_ASSEMBLY_KIND : POOL_KIND,
    schemaVersion: POOL_VERSION,
    pools: normalized.pools.map((pool) => ({
      id: pool.id,
      name: pool.name,
      tier: pool.tier,
      level: pool.level ?? pool.tier,
      entries: pool.entries.map((entry) => ({
        id: entry.id,
        name: entry.name,
        weight: entry.weight,
        patternLibraryId: entry.patternLibraryId || 'test10-midleCUBE',
        ringSpacing: entry.ringSpacing || 'balanced',
        spawnRegionSlot: spawnSlotToJson(entry.spawnRegionSlot, entry.regions.length),
        minCycleLength: entry.topology.minCycleLength,
        minLoopsPerRegion: entry.topology.minLoopsPerRegion,
        extraLoopChance: entry.topology.extraLoopChance,
        looseness: entry.topology.looseness,
        allowCrossing: Boolean(entry.topology.allowCrossing),
        crossChance: entry.topology.crossChance,
        localClustering: Boolean(entry.topology.localClustering),
        regions: entry.regions.map((r) => ({
          ...Object.fromEntries(assemblyFields
            .filter(key => r[key] !== undefined).map(key => [key, r[key]])),
          ...regionTemplateFields(r),
          regionTypeId: r.regionTypeId || r.id,
          stripMin: r.stripMin,
          stripMax: r.stripMax,
          maxNoLoop: r.maxNoLoop,
        })),
        regionLinks: clone(entry.regionLinks ?? defaultRegionLinksForCount(entry.regions.length)),
        guarantees: clone(entry.guarantees),
        teleportsOut: clone(entry.teleportsOut || []),
        entryPoints: clone(entry.entryPoints || []),
        budget: {
          resourceMin: entry.budget.resourceMin,
          resourceMax: entry.budget.resourceMax,
          difficultyMin: entry.budget.difficultyMin,
          difficultyMax: entry.budget.difficultyMax,
        },
        progression: {
          baseLevel: entry.progression.baseLevel,
          levelPerHop: entry.progression.levelPerHop,
          maxLevel: entry.progression.maxLevel,
        },
        topology: clone(entry.topology),
      })),
    })),
  };
  return JSON.stringify(payload, null, 2) + '\n';
}

export function validateWorldPools(worldPools) {
  const errors = [];
  if (!isObject(worldPools) || worldPools.kind !== POOL_KIND || worldPools.schemaVersion !== POOL_VERSION) {
    return ['不是受支持的完整地图池配置（plotweave-map-pools v1）。'];
  }
  if (!Array.isArray(worldPools.pools) || worldPools.pools.length !== WORLD_TIER_COUNT) {
    errors.push(`需要恰好 ${WORLD_TIER_COUNT} 级地图池（1级地图 至 3级地图）。`);
    return errors;
  }
  for (let i = 0; i < WORLD_TIER_COUNT; i += 1) {
    const pool = worldPools.pools[i];
    const label = pool?.name || WORLD_TIER_NAMES[i];
    if (!Array.isArray(pool?.entries) || pool.entries.length === 0) {
      errors.push(`${label} 至少需要 1 条地图配置。`);
      continue;
    }
    const seen = new Set();
    for (const entry of pool.entries) {
      const eLabel = `${label} / ${entry?.name || entry?.id || '未命名'}`;
      if (!entry?.id || seen.has(entry.id)) errors.push(`${eLabel}：条目 ID 无效或重复。`);
      seen.add(entry?.id);
      if (!(Number(entry?.weight) > 0)) errors.push(`${eLabel}：权重必须为正数。`);
      if (!Array.isArray(entry?.regions) || entry.regions.length === 0) {
        errors.push(`${eLabel}：至少需要 1 个区域。`);
        continue;
      }
      const minStrips = Math.min(...entry.regions.map((r) => Number(r?.stripMin) || 3));
      const minCycle = Number(entry?.topology?.minCycleLength ?? 3);
      if (minCycle > minStrips) {
        errors.push(`${eLabel}：最小环长度 (${minCycle}) 不能大于区域最少条带数 (${minStrips})。`);
      }
    }
  }
  return errors;
}

export function parseWorldPools(jsonText) {
  let raw;
  try {
    raw = typeof jsonText === 'string' ? JSON.parse(jsonText.replace(/^\uFEFF/, '')) : jsonText;
  } catch (error) {
    return { ok: false, errors: [`JSON 解析失败：${error.message}`], worldPools: null };
  }
  if (!isObject(raw) || ![POOL_KIND, WORLD_ASSEMBLY_KIND].includes(raw.kind) || !Array.isArray(raw.pools) || (raw.kind === WORLD_ASSEMBLY_KIND && raw.schemaVersion !== POOL_VERSION)) {
    return { ok: false, errors: ['请选择地图池或受支持的浏览器整图组装 JSON。'], worldPools: null };
  }
  let worldPools;
  try { worldPools = normalizeWorldPools(raw); } catch (error) { return { ok: false, errors: [error.message], worldPools: null }; }
  return { ok: true, errors: [], warnings: validateWorldPools(worldPools), worldPools };
}

export function formatSpawnRegionLabel(entry) {
  if (!entry) return '随机';
  if (entry.spawnRegionSlot === 'random' || entry.spawnRegionSlot === null || entry.spawnRegionSlot === undefined) {
    return '随机';
  }
  const maxIdx = Math.max(0, (entry.regions?.length || 1) - 1);
  const idx = clamp(Number(entry.spawnRegionSlot) || 0, 0, maxIdx);
  const region = entry.regions?.[idx];
  return `${slotLetter(idx)}·${region?.shortName || region?.name || region?.regionTypeId || ''}`;
}
