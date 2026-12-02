import { normalizeCellRanges } from './region-cell-ranges.js';
import { POOL_ID, RING_SPACING, regionTemplateFields, BUDGET_FIELDS } from './map-pools.js';

function id(value, label) {
  if (typeof value !== 'string' || !POOL_ID.test(value)) throw new Error(`${label}需要 1–64 个字母、数字、下划线或连字符。`);
  return value;
}
function number(value, fallback, min, max, label, integer = true) {
  const n = value ?? fallback;
  if (!Number.isFinite(n) || (integer && !Number.isSafeInteger(n)) || n < min || n > max) throw new Error(`${label}必须在 ${min}–${max} 之间。`);
  return n;
}
function flag(value, fallback, label) {
  if (value === undefined) return fallback;
  if (typeof value !== 'boolean') throw new Error(`${label}必须为开关值。`);
  return value;
}
export function normalizeRegionRecipe(raw) {
  if (!raw || typeof raw !== 'object' || Array.isArray(raw)) throw new Error('缺少区域配方。');
  const name = typeof raw.name === 'string' ? raw.name.trim() : '';
  if (!name) throw new Error('区域配方名称不能为空。');
  const stripMin = number(raw.stripMin, 5, 3, 24, '最少条带');
  const stripMax = number(raw.stripMax, Math.max(stripMin, 6), stripMin, 24, '最多条带');
  const t = raw.topology ?? {}, g = raw.guarantees ?? {}, b = raw.budget ?? {};
  for (const item of [t,g,b]) if (!item || typeof item !== 'object' || Array.isArray(item)) throw new Error('区域形态、预算或保底格式不正确。');
  const budget = Object.fromEntries(BUDGET_FIELDS.map(k => [k, b[k] == null ? null : number(b[k], 0, 0, Number.MAX_SAFE_INTEGER, k, false)]));
  for (const prefix of ['resource','difficulty']) {
    const lo = budget[prefix+'Min'], hi = budget[prefix+'Max'];
    if (lo !== null && hi !== null && lo > hi) throw new Error('预算下限不能大于上限。');
  }
  const cellRanges = normalizeCellRanges(raw.cellRanges);
  const ringSpacing = raw.ringSpacing ?? 'balanced';
  if (!RING_SPACING.includes(ringSpacing)) throw new Error('无法识别环路留白。');
  return {
    id: id(raw.id, '配方 ID'), name, revision: number(raw.revision, 1, 1, Number.MAX_SAFE_INTEGER, '配方版本'),
    patternLibraryId: id(raw.patternLibraryId, '模板库 ID'), regionTypeId: id(raw.regionTypeId, '区域类型'),
    ...(cellRanges ? {cellRanges} : {}), stripMin, stripMax, maxNoLoop: number(raw.maxNoLoop, 1, 0, 20, '最多末端'),
    ...regionTemplateFields(raw), ringSpacing,
    topology: {
      minLoopsPerRegion: number(t.minLoopsPerRegion, 1, 1, 6, '最少环路'), minCycleLength: number(t.minCycleLength, 3, 3, Math.min(20, stripMax), '最短环长'),
      extraLoopChance: number(t.extraLoopChance, .35, 0, 1, '额外成环概率', false), allowCrossing: flag(t.allowCrossing, true, '允许交叉'),
      crossChance: number(t.crossChance, .3, 0, 1, '交叉概率', false), looseness: number(t.looseness, .55, 0, 1, '疏松度', false), localClustering: flag(t.localClustering, false, '局部聚集'),
    }, budget, guarantees: {shopMin: number(g.shopMin, 0, 0, 20, '区域商店保底'), restMin: number(g.restMin, 0, 0, 20, '区域休息点保底')},
  };
}
export const REGION_RECIPE_LIBRARY_KIND = 'plotweave-region-recipes';
export const REGION_RECIPE_LIBRARY_VERSION = 1;

export function normalizeRegionRecipeLibrary(rawRecipes) {
  if (!Array.isArray(rawRecipes)) throw new Error('区域配方列表格式无效。');
  const seen = new Set();
  return rawRecipes.map((item) => {
    const recipe = normalizeRegionRecipe(item);
    if (seen.has(recipe.id)) throw new Error(`区域配方 ID 重复：${recipe.id}`);
    seen.add(recipe.id);
    return recipe;
  });
}

export function serializeRegionRecipeLibrary(recipes) {
  return JSON.stringify({
    kind: REGION_RECIPE_LIBRARY_KIND,
    schemaVersion: REGION_RECIPE_LIBRARY_VERSION,
    recipes: normalizeRegionRecipeLibrary(recipes),
  }, null, 2);
}

export function parseRegionRecipeLibrary(input) {
  try {
    const data = typeof input === 'string'
      ? JSON.parse(input.replace(/^\uFEFF/, ''))
      : input;
    if (data?.kind !== REGION_RECIPE_LIBRARY_KIND || data?.schemaVersion !== REGION_RECIPE_LIBRARY_VERSION || !Array.isArray(data?.recipes)) {
      return { ok: false, errors: ['请选择区域配方库文件（plotweave-region-recipes v1）。'], recipes: [] };
    }
    return { ok: true, recipes: normalizeRegionRecipeLibrary(data.recipes) };
  } catch (error) {
    return { ok: false, errors: [error?.message || '区域配方库 JSON 解析失败。'], recipes: [] };
  }
}

export function mergeRegionRecipeLists(diskRecipes, localRecipes) {
  const disk = normalizeRegionRecipeLibrary(diskRecipes);
  const local = normalizeRegionRecipeLibrary(localRecipes);
  const merged = [...disk];
  const diskById = new Map(disk.map((r) => [r.id, r]));
  const usedIds = new Set(diskById.keys());
  let addedCount = 0;
  let conflictCount = 0;

  for (const item of local) {
    const existing = diskById.get(item.id);
    if (!existing) {
      merged.push(item);
      usedIds.add(item.id);
      addedCount += 1;
      continue;
    }
    if (JSON.stringify(existing) === JSON.stringify(item)) continue;
    let index = 1;
    let nextId;
    do {
      const suffix = index === 1 ? '_local' : `_local_${index}`;
      const base = item.id.slice(0, Math.max(1, 64 - suffix.length));
      nextId = `${base}${suffix}`;
      index += 1;
    } while (usedIds.has(nextId));
    usedIds.add(nextId);
    merged.push({ ...item, id: nextId, name: `${item.name} (本地副本)` });
    conflictCount += 1;
  }

  return { recipes: merged, addedCount, conflictCount };
}

export function serializeRegionRecipe(recipe) {
  return {format:'plotweave-region-recipe', version:1, recipe: normalizeRegionRecipe(recipe)};
}
export function parseRegionRecipe(text) {
  const data = JSON.parse(String(text).replace(/^\uFEFF/, ''));
  if (data?.format !== 'plotweave-region-recipe' || data.version !== 1) throw new Error('请选择单区域配方文件（版本 1），不要选择整图配置。');
  return normalizeRegionRecipe(data.recipe);
}
export function recipeToSlot(recipe, previous = {}) {
  const {id: recipeId, name: recipeName, revision: recipeRevision, ...settings} = normalizeRegionRecipe(recipe);
  const {allowedTemplateIds, allowedTemplateFamilyIds, cellRanges, ...slot} = previous;
  return {...slot, ...settings, recipeId, recipeName, recipeRevision};
}
