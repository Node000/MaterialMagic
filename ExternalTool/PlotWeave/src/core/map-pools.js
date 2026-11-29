export const POOL_KIND = 'plotweave-map-pools';
export const POOL_VERSION = 1;
export const POOL_ID = /^[A-Za-z0-9_-]{1,64}$/;
export const PATTERN_HASH = /^[0-9a-f]{64}$/;
export const BUDGET_FIELDS = ['resourceMin', 'resourceMax', 'difficultyMin', 'difficultyMax'];
export const RING_SPACING = ['legacy', 'balanced', 'spacious'];
export const MAX_REGION_SLOTS = 12;

// Keep legacy family selection only if exact selection is absent; [] disables all.
export function regionTemplateFields(region) {
  const key = region?.allowedTemplateIds !== undefined ? 'allowedTemplateIds' : 'allowedTemplateFamilyIds';
  const ids = region?.[key];
  if (ids === undefined) return {};
  if (!Array.isArray(ids) || ids.some(id => typeof id !== 'string' || !id.trim())) {
    throw new Error(`区域可用条带 ${key} 必须是非空 ID 组成的数组。`);
  }
  return { [key]: [...new Set(ids.map(id => id.trim()))] };
}

export function defaultRegionLinksForCount(count) {
  const n = Math.max(0, Math.round(Number(count) || 0));
  if (n <= 1) return [];
  if (n === 2) return [[0, 1]];
  if (n === 3) return [[0, 1], [1, 2], [0, 2]];
  if (n === 5) return [[0, 3], [0, 4], [1, 3], [1, 4], [2, 3], [2, 4]];
  const ring = [];
  for (let i = 0; i < n; i += 1) {
    const a = i;
    const b = (i + 1) % n;
    ring.push(a < b ? [a, b] : [b, a]);
  }
  return ring;
}

export function defaultMapPools(profile) {
  const p = profile || {};
  const regions = (p.regions || ['city_1', 'factory_1', 'suburb_1'].map((id) => ({ id }))).map((r) => ({
    ...regionTemplateFields(r),
    regionTypeId: r.regionTypeId || r.id,
    stripMin: r.stripMin ?? 5,
    stripMax: r.stripMax ?? 6,
    maxNoLoop: r.maxNoLoop ?? 1,
  }));
  return {
    kind: POOL_KIND,
    schemaVersion: POOL_VERSION,
    pools: [{
      id: 'level-1',
      name: '1级地图',
      entries: [{
        id: 'standard-triangle',
        name: '标准地图',
        weight: 1,
        patternLibraryId: 'Sample',
        regions,
        regionLinks: Array.isArray(p.regionLinks) ? p.regionLinks : defaultRegionLinksForCount(regions.length),
        guarantees: { shopMin: 1, restMin: 1, perRegionShopMin: 0, perRegionRestMin: 0, ...(p.guarantees || {}) },
        budget: Object.fromEntries(BUDGET_FIELDS.map((key) => [key, p.budget?.[key] ?? null])),
        progression: { baseLevel: 1, levelPerHop: 0.75, maxLevel: 20, ...p.progression },
      }],
    }],
  };
}

export function validateMapPools(config) {
  const errors = [];
  const errorsAt = (label, message) => errors.push(`${label}：${message}`);
  const finite = (n, min) => typeof n === 'number' && Number.isFinite(n) && n >= min;
  const integer = (n, min, max) => Number.isInteger(n) && n >= min && n <= max;
  const isId = (value) => typeof value === 'string' && POOL_ID.test(value);
  const name = (value) => typeof value === 'string' && value.trim().length > 0;
  if (config?.kind !== POOL_KIND || config.schemaVersion !== POOL_VERSION) return ['不是受支持的地图池配置（v1）。'];
  if (!Array.isArray(config.pools) || config.pools.length === 0 || config.pools.length > 64) return ['需要 1–64 个地图级池。'];
  const poolIds = new Set();
  for (const [i, pool] of config.pools.entries()) {
    const pl = `池 ${pool?.id || i + 1}`;
    if (!isId(pool?.id) || poolIds.has(pool.id)) errorsAt(pl, '池 ID 无效或重复。');
    if (!name(pool?.name)) errorsAt(pl, '名称不能为空。');
    poolIds.add(pool?.id);
    if (!Array.isArray(pool?.entries) || pool.entries.length === 0 || pool.entries.length > 64) {
      errorsAt(pl, '需要 1–64 条配方。');
      continue;
    }
    const entryIds = new Set();
    for (const [j, e] of pool.entries.entries()) {
      const el = `${pl} / ${e?.id || j + 1}`;
      if (!isId(e?.id) || entryIds.has(e.id)) errorsAt(el, '配方 ID 无效或重复。');
      if (!name(e?.name)) errorsAt(el, '名称不能为空。');
      entryIds.add(e?.id);
      if (!e) continue;
      if (!finite(e.weight, Number.MIN_VALUE)) errorsAt(el, '权重必须为有限正数。');
      if (!isId(e.patternLibraryId)) errorsAt(el, 'Pattern 库 ID 无效。');
      if (e.ringSpacing !== undefined && !RING_SPACING.includes(e.ringSpacing)) errorsAt(el, '环路留白设置无效。');

      const regionCount = Array.isArray(e.regions) ? e.regions.length : 0;
      if (!Array.isArray(e.regions) || regionCount < 1 || regionCount > MAX_REGION_SLOTS) {
        errorsAt(el, `需要 1–${MAX_REGION_SLOTS} 个区域槽。`);
      } else {
        for (const [k, r] of e.regions.entries()) {
          try { regionTemplateFields(r); } catch (error) { errorsAt(el, `区域槽 ${k + 1}：${error.message}`); }
          if (!isId(r?.regionTypeId) || !integer(r.stripMin, 3, 24) || !integer(r.stripMax, r.stripMin, 24) || !integer(r.maxNoLoop, 0, 20)) {
            errorsAt(el, `区域槽 ${k + 1} 的区域 ID、条带范围或末端数量无效。`);
          }
        }
      }

      if (e.spawnRegionSlot !== undefined && e.spawnRegionSlot !== null && e.spawnRegionSlot !== 'random') {
        const slotLetters = Array.from({ length: Math.max(3, regionCount) }, (_, idx) => String.fromCharCode(65 + idx));
        const validSlot =
          (Number.isInteger(e.spawnRegionSlot) && e.spawnRegionSlot >= 0 && e.spawnRegionSlot < Math.max(1, regionCount)) ||
          (typeof e.spawnRegionSlot === 'string' && slotLetters.includes(e.spawnRegionSlot.toUpperCase()));
        if (!validSlot) errorsAt(el, '出生点区域设置无效。');
      }

      if (e.regionLinks !== undefined) {
        if (!Array.isArray(e.regionLinks)) {
          errorsAt(el, '区域桥接列表必须为数组。');
        } else {
          for (const link of e.regionLinks) {
            const a = Array.isArray(link) ? link[0] : link?.from;
            const b = Array.isArray(link) ? link[1] : link?.to;
            if (!integer(a, 0, Math.max(0, regionCount - 1)) || !integer(b, 0, Math.max(0, regionCount - 1)) || a === b) {
              errorsAt(el, '区域桥接索引无效或首尾相同。');
              break;
            }
          }
        }
      }

      if (e.guarantees !== undefined) {
        if (typeof e.guarantees !== 'object' || e.guarantees === null || Array.isArray(e.guarantees)) {
          errorsAt(el, '功能格保底设置无效。');
        } else {
          for (const gKey of ['shopMin', 'restMin', 'perRegionShopMin', 'perRegionRestMin']) {
            if (e.guarantees[gKey] !== undefined && !integer(e.guarantees[gKey], 0, 20)) {
              errorsAt(el, `保底参数 ${gKey} 必须为 0–20 的整数。`);
            }
          }
        }
      }

      if (e.minCycleLength !== undefined && !integer(e.minCycleLength, 3, 20)) errorsAt(el, '最小环长度必须为 3–20 的整数。');
      if (e.minLoopsPerRegion !== undefined && !integer(e.minLoopsPerRegion, 1, 6)) errorsAt(el, '每区最少环数必须为 1–6 的整数。');
      if (e.extraLoopChance !== undefined && (!finite(e.extraLoopChance, 0) || e.extraLoopChance > 1)) errorsAt(el, '额外成环概率必须在 0–1 之间。');
      if (e.looseness !== undefined && (!finite(e.looseness, 0) || e.looseness > 1)) errorsAt(el, '结构松散度必须在 0–1 之间。');
      if (e.allowCrossing !== undefined && typeof e.allowCrossing !== 'boolean') errorsAt(el, '允许区内交叉必须为布尔值。');
      if (e.crossChance !== undefined && (!finite(e.crossChance, 0) || e.crossChance > 1)) errorsAt(el, '交叉倾向必须在 0–1 之间。');
      if (e.localClustering !== undefined && typeof e.localClustering !== 'boolean') errorsAt(el, '局部密集堆积必须为布尔值。');
      if (e.patternSha256 !== undefined && (typeof e.patternSha256 !== 'string' || !PATTERN_HASH.test(e.patternSha256))) errorsAt(el, 'Pattern 摘要无效。');

      for (const key of ['resource', 'difficulty']) {
        const min = e.budget?.[`${key}Min`];
        const max = e.budget?.[`${key}Max`];
        if ((min !== null && min !== undefined && !finite(min, 0)) || (max !== null && max !== undefined && !finite(max, 0)) || (min !== null && min !== undefined && max !== null && max !== undefined && min > max)) {
          errorsAt(el, `${key === 'resource' ? '资源' : '难度'}目标区间无效；自动值留空。`);
        }
      }
      const p = e.progression;
      if (!integer(p?.baseLevel, 1, 2147483647) || !integer(p.maxLevel, p.baseLevel, 2147483647) || !finite(p.levelPerHop, 0) || p.levelPerHop > 3.4028234e38) {
        errorsAt(el, '等级、每跳等级增长或等级上限无效。');
      }
    }
  }
  return errors;
}
