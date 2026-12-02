import { createHash, randomUUID } from 'node:crypto';
import { mkdir, readFile, readdir, rename, rm, stat, writeFile } from 'node:fs/promises';
import { join } from 'node:path';
import { setTimeout as delay } from 'node:timers/promises';
import { POOL_ID, regionTemplateFields, validateMapPools } from '../src/core/map-pools.js';

import { normalizeRegionRecipe, parseRegionRecipeLibrary, serializeRegionRecipeLibrary } from '../src/core/region-recipes.js';
import { parseTemplateLibrary, serializeTemplateLibrary } from '../src/core/strip-templates.js';

const PREFIX = '/api/map-pools/';
const FILE_NAME = 'SecondFloor.map-pools.json';
const REGION_RECIPES_FILE = 'SecondFloor.region-recipes.json';
const PATTERN_SUFFIX = '.patterns.json';
const MAX_BODY = 512 * 1024;
const MAX_RECIPES_BODY = 2 * 1024 * 1024;
const MAX_PATTERN_BODY = 8 * 1024 * 1024;
const MAX_APPROVALS = 4096;
const REQUEST_TIMEOUT = 12000;
const sha = bytes => createHash('sha256').update(bytes).digest('hex');
const requestId = () => randomUUID().replaceAll('-', '');
const ignoreMissing = async path => {
  try { return await readFile(path); } catch (error) { if (error.code !== 'ENOENT') throw error; return null; }
};
class ApiError extends Error {
  constructor(status, message, details) { super(message); this.status = status; this.details = details; }
}
function reply(response, status, payload) {
  if (response.destroyed) return;
  response.writeHead(status, { 'content-type': 'application/json; charset=utf-8', 'cache-control': 'no-store', 'x-content-type-options': 'nosniff' });
  response.end(JSON.stringify(payload));
}
async function readBody(request, maxBytes = MAX_BODY) {
  if (request.headers['content-type']?.split(';')[0] !== 'application/json') throw new ApiError(415, '需要 JSON 请求。');
  let length = 0;
  const chunks = [];
  for await (const chunk of request) {
    length += chunk.length;
    if (length > maxBytes) throw new ApiError(413, `请求内容超过 ${Math.round(maxBytes / 1024)} KiB 上限。`);
    chunks.push(chunk);
  }
  try { return JSON.parse(Buffer.concat(chunks).toString('utf8')); }
  catch { throw new ApiError(400, '请求不是有效 JSON。'); }
}
const ASSEMBLY = 'plotweave-world-assembly';
const SLOT_FIELDS = ['recipeId','recipeName','recipeRevision','patternLibraryId','topology','budget','guarantees','cellRanges','ringSpacing'];
function slotFields(r, entry, assembly) {
  if (!SLOT_FIELDS.some(k => r[k] !== undefined)) return {};
  if (!assembly) throw new ApiError(422, '含配方槽位的配置必须使用整图组装格式。');
  try {
    const recipe = normalizeRegionRecipe({...r, id:r.recipeId ?? 'slot', name:r.recipeName ?? '区域', revision:r.recipeRevision ?? 1, patternLibraryId:r.patternLibraryId ?? entry.patternLibraryId});
    const values = {...recipe, recipeId:recipe.id, recipeName:recipe.name, recipeRevision:recipe.revision};
    return Object.fromEntries(SLOT_FIELDS.filter(k => r[k] !== undefined).map(k => [k, values[k]]));
  } catch (error) { throw new ApiError(422, `${entry.id} / ${r.regionTypeId}：${error.message}`); }
}
function configForPreview(config) {
  const assembly = config?.kind === ASSEMBLY;
  const issues = validateMapPools(assembly ? {...config, kind:'plotweave-map-pools'} : config);
  if (issues.length) throw new ApiError(422, '地图池配置未通过校验。', issues);
  // A saved configuration may already be pinned. A fresh preview authorizes the current bytes instead.
  return { kind: config.kind, schemaVersion: config.schemaVersion, pools: config.pools.map(p => ({
    id: p.id, name: p.name,
    ...(p.tier !== undefined ? { tier: p.tier } : {}),
    ...(p.level !== undefined ? { level: p.level } : {}),
    entries: p.entries.map(e => ({
      id: e.id, name: e.name, weight: e.weight, patternLibraryId: e.patternLibraryId,
      ...(e.ringSpacing !== undefined ? { ringSpacing: e.ringSpacing } : {}),
      ...(e.spawnRegionSlot !== undefined ? { spawnRegionSlot: e.spawnRegionSlot } : {}),
      ...(e.minCycleLength !== undefined ? { minCycleLength: e.minCycleLength } : {}),
      ...(e.minLoopsPerRegion !== undefined ? { minLoopsPerRegion: e.minLoopsPerRegion } : {}),
      ...(e.extraLoopChance !== undefined ? { extraLoopChance: e.extraLoopChance } : {}),
      ...(e.looseness !== undefined ? { looseness: e.looseness } : {}),
      ...(e.allowCrossing !== undefined ? { allowCrossing: e.allowCrossing } : {}),
      ...(e.crossChance !== undefined ? { crossChance: e.crossChance } : {}),
      ...(e.localClustering !== undefined ? { localClustering: e.localClustering } : {}),
      regions: e.regions.map(r => ({
        regionTypeId: r.regionTypeId, stripMin: r.stripMin, stripMax: r.stripMax, maxNoLoop: r.maxNoLoop,
        ...slotFields(r, e, assembly), ...regionTemplateFields(r),
      })),
      ...(e.regionLinks !== undefined ? { regionLinks: e.regionLinks } : {}),
      ...(e.guarantees !== undefined ? { guarantees: e.guarantees } : {}),
      ...(e.teleportsOut !== undefined ? { teleportsOut: e.teleportsOut } : {}),
      ...(e.entryPoints !== undefined ? { entryPoints: e.entryPoints } : {}),
      budget: { resourceMin: e.budget.resourceMin, resourceMax: e.budget.resourceMax, difficultyMin: e.budget.difficultyMin, difficultyMax: e.budget.difficultyMax },
      progression: { baseLevel: e.progression.baseLevel, levelPerHop: e.progression.levelPerHop, maxLevel: e.progression.maxLevel },
    })),
  })) };
}

export function createMapPoolApi({ projectRoot, host, port }) {
  const maps = join(projectRoot, 'Assets', 'Resources', 'Data', 'Maps');
  const patterns = join(maps, 'Patterns');
  const published = join(maps, FILE_NAME);
  const regionRecipesPath = join(maps, REGION_RECIPES_FILE);
  const spool = join(projectRoot, 'Library', 'Locus', 'tmp', 'plotweave-map-pools');
  const approvals = new Set();
  let publishing = false;
  let savingPattern = false;
  let savingRecipes = false;
  let previewActive = false;
  const patternInfo = async id => {
    if (typeof id !== 'string' || !POOL_ID.test(id)) throw new ApiError(422, '无效 Pattern 库 ID。');
    const bytes = await ignoreMissing(join(patterns, id + PATTERN_SUFFIX));
    if (bytes === null) throw new ApiError(422, `找不到 Patterns/${id}${PATTERN_SUFFIX}，请先在条带模板页保存模板库。`);
    let hasTemplateCellRanges = false;
    try {
      const parsed = JSON.parse(bytes.toString('utf8').replace(/^\uFEFF/, ''));
      hasTemplateCellRanges = Array.isArray(parsed?.stripTemplates) && parsed.stripTemplates.some(t =>
        t?.cellRanges && Object.values(t.cellRanges).some(r => r && (r.min != null || r.max != null)));
    } catch { /* raw mock fixtures in tests may be minimal JSON */ }
    return { hash: sha(bytes), hasTemplateCellRanges };
  };
  async function pinLibraries(entry, kind, cache = new Map()) {
    const useMain = kind !== ASSEMBLY || (entry.regionLinks?.length ?? entry.regions.length - 1) > 0 || entry.regions.some(r => !r.patternLibraryId);
    const libraryId = useMain ? entry.patternLibraryId : entry.regions[0].patternLibraryId;
    const get = id => { if (!cache.has(id)) cache.set(id, patternInfo(id)); return cache.get(id); };
    let needsTemplateCellRanges = false;
    if (useMain) {
      const info = await get(libraryId);
      entry.patternSha256 = info.hash;
      needsTemplateCellRanges ||= info.hasTemplateCellRanges;
    }
    for (const slot of entry.regions) if (slot.patternLibraryId) {
      const info = await get(slot.patternLibraryId);
      slot.patternSha256 = info.hash;
      needsTemplateCellRanges ||= info.hasTemplateCellRanges;
    }
    const primary = await get(libraryId);
    return { libraryId, hash: primary.hash, needsTemplateCellRanges };
  }
  const approved = (client, kind, poolId, pinnedEntry) => sha(JSON.stringify([client, kind, poolId, pinnedEntry]));
  async function generate(config, poolId, entryId, seed, libraryId, hash, response) {
    if (previewActive) throw new ApiError(409, '已有预览请求在运行，请等它完成。');
    previewActive = true;
    const id = requestId();
    const input = join(spool, `${id}.request.json`);
    const claimed = join(spool, `${id}.processing.json`);
    const output = join(spool, `${id}.response.json`);
    const temp = join(spool, `${id}.tmp`);
    try {
      await mkdir(spool, { recursive: true });
      await writeFile(temp, JSON.stringify({ config, poolId, entryId, seed, patternLibraryId: libraryId, patternSha256: hash }), { flag: 'wx' });
      await rename(temp, input);
      const deadline = Date.now() + REQUEST_TIMEOUT;
      while (Date.now() < deadline && !response.destroyed) {
        const result = await ignoreMissing(output);
        if (result !== null) {
          const data = JSON.parse(result.toString('utf8'));
          if (data.error) throw new ApiError(422, data.error);
          if (data.floor?.kind !== 'plotweave-floor-map' || !data.metrics) throw new Error('Unity 返回了无效预览。');
          return data;
        }
        await delay(100);
      }
      throw new ApiError(503, 'Unity 没有响应。请打开此工程并保持在 Edit Mode，等编译完成后再试。');
    } finally {
      try { for (const file of [input, claimed, output, temp]) await rm(file, { force: true }); }
      finally { previewActive = false; }
    }
  }
  return async function route(request, response) {
    const path = request.url?.split('?')[0];
    if (!path?.startsWith(PREFIX)) return false;
    const origin = request.headers.origin;
    const expectedHost = request.headers.host;
    if (host !== '127.0.0.1' || !['127.0.0.1', '::ffff:127.0.0.1', '::1'].includes(request.socket.remoteAddress) ||
        ![`127.0.0.1:${port}`, `localhost:${port}`].includes(expectedHost) ||
        (origin && origin !== `http://${expectedHost}`) || (request.method === 'POST' && origin !== `http://${expectedHost}`)) {
      reply(response, 403, { error: '地图池预览和发布仅允许本机默认服务（npm start / npm run serve）。' });
      return true;
    }
    try {
      if (request.method === 'GET' && path === `${PREFIX}patterns`) {
        const entries = await readdir(patterns, { withFileTypes: true });
        const catalog = [];
        for (const file of entries) {
          if (!file.isFile() || !file.name.endsWith(PATTERN_SUFFIX)) continue;
          const id = file.name.slice(0, -PATTERN_SUFFIX.length);
          if (!POOL_ID.test(id)) continue;
          const fullPath = join(patterns, file.name);
          const [bytes, info] = await Promise.all([readFile(fullPath), stat(fullPath)]);
          let data;
          try { data = JSON.parse(bytes.toString('utf8').replace(/^\uFEFF/, '')); }
          catch (error) { throw new ApiError(422, `${file.name}: ${error.message}`); }
          if (data?.kind !== 'plotweave-strip-templates' || data.schemaVersion !== 3 || !Array.isArray(data.stripTemplates))
            throw new ApiError(422, `${file.name} 不是 v3 条带模板库。`);
          catalog.push({
            id,
            regionTypeIds: [...new Set(data.stripTemplates.flatMap(t => t.regionIds || []))].sort(),
            templateCount: data.stripTemplates.length,
            sha256: sha(bytes),
            mtimeMs: Math.round(info.mtimeMs),
          });
        }
        catalog.sort((a, b) => a.id.localeCompare(b.id));
        const digest = sha(JSON.stringify(catalog.map(c => [c.id, c.sha256])));
        reply(response, 200, { digest, patterns: catalog });
      } else if (request.method === 'GET' && path === `${PREFIX}pattern`) {
        const url = new URL(request.url, `http://${expectedHost}`);
        const id = String(url.searchParams.get('id') || '').trim();
        if (!POOL_ID.test(id)) throw new ApiError(422, '无效 Pattern 库 ID。');
        const bytes = await ignoreMissing(join(patterns, id + PATTERN_SUFFIX));
        if (bytes === null) throw new ApiError(404, `找不到 Patterns/${id}${PATTERN_SUFFIX}。`);
        let data;
        try { data = JSON.parse(bytes.toString('utf8').replace(/^\uFEFF/, '')); }
        catch (error) { throw new ApiError(422, `${id}${PATTERN_SUFFIX}: ${error.message}`); }
        reply(response, 200, { id, sha256: sha(bytes), data });
      } else if (request.method === 'GET' && path === `${PREFIX}patterns-all`) {
        const entries = await readdir(patterns, { withFileTypes: true });
        const files = [];
        for (const file of entries) {
          if (!file.isFile() || !file.name.endsWith(PATTERN_SUFFIX)) continue;
          const id = file.name.slice(0, -PATTERN_SUFFIX.length);
          if (!POOL_ID.test(id)) continue;
          const bytes = await readFile(join(patterns, file.name));
          let data;
          try { data = JSON.parse(bytes.toString('utf8').replace(/^\uFEFF/, '')); }
          catch (error) { throw new ApiError(422, `${file.name}: ${error.message}`); }
          if (data?.kind !== 'plotweave-strip-templates' || data.schemaVersion !== 3 || !Array.isArray(data.stripTemplates)) continue;
          files.push({ id, sha256: sha(bytes), data });
        }
        files.sort((a, b) => a.id.localeCompare(b.id));
        const digest = sha(JSON.stringify(files.map(f => [f.id, f.sha256])));
        reply(response, 200, { digest, files });
      } else if (request.method === 'GET' && path === `${PREFIX}published`) {
        const bytes = await ignoreMissing(published);
        reply(response, 200, { config: bytes === null ? null : JSON.parse(bytes.toString('utf8')), revision: bytes === null ? null : sha(bytes) });
      } else if (request.method === 'GET' && path === `${PREFIX}region-recipes`) {
        const bytes = await ignoreMissing(regionRecipesPath);
        if (bytes === null) {
          reply(response, 200, {
            exists: false,
            path: `Assets/Resources/Data/Maps/${REGION_RECIPES_FILE}`,
            sha256: null,
            mtimeMs: null,
            recipes: [],
          });
        } else {
          const parsed = parseRegionRecipeLibrary(bytes.toString('utf8'));
          if (!parsed.ok) throw new ApiError(422, `${REGION_RECIPES_FILE}: ${parsed.errors[0]}`);
          const info = await stat(regionRecipesPath);
          reply(response, 200, {
            exists: true,
            path: `Assets/Resources/Data/Maps/${REGION_RECIPES_FILE}`,
            sha256: sha(bytes),
            mtimeMs: Math.round(info.mtimeMs),
            recipes: parsed.recipes,
          });
        }
      } else if (request.method === 'POST' && path === `${PREFIX}region-recipes/save`) {
        const client = request.headers['x-plotweave-session'];
        if (typeof client !== 'string' || !/^[0-9a-f-]{36}$/.test(client)) throw new ApiError(400, '缺少本页校验会话，请刷新 PlotWeave。');
        const body = await readBody(request, MAX_RECIPES_BODY);
        if (!Array.isArray(body?.recipes)) throw new ApiError(422, '缺少区域配方列表。');
        let text;
        try {
          text = serializeRegionRecipeLibrary(body.recipes) + '\n';
        } catch (error) {
          throw new ApiError(422, error.message);
        }
        const bytes = Buffer.from(text, 'utf8');
        if (savingRecipes) throw new ApiError(409, '已有区域配方保存请求运行。');
        savingRecipes = true;
        try {
          await mkdir(maps, { recursive: true });
          const old = await ignoreMissing(regionRecipesPath);
          const oldSha = old === null ? null : sha(old);
          if (body.baseSha256 !== undefined && body.baseSha256 !== oldSha) {
            throw new ApiError(409, '区域配方文件已在外部修改，请先同步或合并最新内容再保存。', { currentSha256: oldSha });
          }
          const temp = join(maps, `.${REGION_RECIPES_FILE}.${requestId()}.tmp`);
          try {
            await writeFile(temp, bytes, { flag: 'wx' });
            const current = await ignoreMissing(regionRecipesPath);
            const currentSha = current === null ? null : sha(current);
            if (body.baseSha256 !== undefined && body.baseSha256 !== currentSha) {
              throw new ApiError(409, '区域配方文件已在外部修改，未写入。', { currentSha256: currentSha });
            }
            await rename(temp, regionRecipesPath);
          } finally { await rm(temp, { force: true }); }
          const info = await stat(regionRecipesPath);
          reply(response, 200, {
            exists: true,
            path: `Assets/Resources/Data/Maps/${REGION_RECIPES_FILE}`,
            sha256: sha(bytes),
            recipeCount: body.recipes.length,
            mtimeMs: Math.round(info.mtimeMs),
          });
        } finally { savingRecipes = false; }
      } else if (request.method === 'POST' && path === `${PREFIX}pattern/save`) {
        const client = request.headers['x-plotweave-session'];
        if (typeof client !== 'string' || !/^[0-9a-f-]{36}$/.test(client)) throw new ApiError(400, '缺少本页校验会话，请刷新 PlotWeave。');
        const body = await readBody(request, MAX_PATTERN_BODY);
        const id = String(body?.id || 'Main').trim();
        if (!POOL_ID.test(id)) throw new ApiError(422, '无效 Pattern 库 ID。');
        if (body?.data == null) throw new ApiError(422, '缺少模板库数据。');
        const rawText = typeof body.data === 'string' ? body.data : JSON.stringify(body.data);
        const parsed = parseTemplateLibrary(rawText);
        if (!parsed.ok) throw new ApiError(422, parsed.errors[0] || '模板库校验未通过。', parsed.errors);
        const text = serializeTemplateLibrary({
          cellTypes: parsed.cellTypes,
          stripTemplates: parsed.stripTemplates,
          templateGroups: parsed.templateGroups,
        }) + '\n';
        const bytes = Buffer.from(text, 'utf8');
        const target = join(patterns, id + PATTERN_SUFFIX);
        if (savingPattern) throw new ApiError(409, '已有模板库保存请求运行。');
        savingPattern = true;
        try {
          await mkdir(patterns, { recursive: true });
          const old = await ignoreMissing(target);
          const oldSha = old === null ? null : sha(old);
          if (body.baseSha256 !== undefined && body.baseSha256 !== oldSha) {
            throw new ApiError(409, '模板库已在外部修改，请先同步最新内容再保存。');
          }
          const temp = join(patterns, `.${id}${PATTERN_SUFFIX}.${requestId()}.tmp`);
          try {
            await writeFile(temp, bytes, { flag: 'wx' });
            const current = await ignoreMissing(target);
            const currentSha = current === null ? null : sha(current);
            if (body.baseSha256 !== undefined && body.baseSha256 !== currentSha) {
              throw new ApiError(409, '模板库已在外部修改，未写入。');
            }
            await rename(temp, target);
          } finally { await rm(temp, { force: true }); }
          const info = await stat(target);
          reply(response, 200, {
            id,
            path: `Assets/Resources/Data/Maps/Patterns/${id}${PATTERN_SUFFIX}`,
            sha256: sha(bytes),
            templateCount: parsed.stripTemplates.length,
            mtimeMs: Math.round(info.mtimeMs),
          });
        } finally { savingPattern = false; }
      } else if (request.method === 'POST' && ['preview', 'explore', 'publish'].some((route) => path === `${PREFIX}${route}`)) {
        const client = request.headers['x-plotweave-session'];
        if (typeof client !== 'string' || !/^[0-9a-f-]{36}$/.test(client)) throw new ApiError(400, '缺少本页校验会话，请刷新 PlotWeave。');
        const body = await readBody(request);
        const config = configForPreview(body?.config);
        if (path !== `${PREFIX}publish`) {
          const { poolId, entryId, seed } = body;
          const entry = config.pools.find(p => p.id === poolId)?.entries.find(e => e.id === entryId);
          if (!entry || !Number.isInteger(seed) || seed < -2147483648 || seed > 2147483647) throw new ApiError(422, '配方不存在，或种子不是 32 位整数。');
          const needsCellRanges = entry.regions.some(r => r.cellRanges);
          const { libraryId, hash, needsTemplateCellRanges } = await pinLibraries(entry, config.kind);
          const key = approved(client, config.kind, poolId, entry);
          const data = await generate(config, poolId, entryId, seed, libraryId, hash, response);
          if (config.kind === ASSEMBLY && data.assemblyVersion !== 1) throw new ApiError(422, 'Unity 未确认支持组装格式，不能作为发布预览。');
          if (needsCellRanges && data.cellRangesVersion !== 1) throw new ApiError(422, 'Unity 未确认支持区域格数范围，不能作为发布预览。');
          if (needsTemplateCellRanges && data.templateCellRangesVersion !== 1) throw new ApiError(422, 'Unity 未确认支持单模板地块上下限，不能作为发布预览。');
          if (data.diagnostics?.errors?.length) throw new ApiError(422, 'Unity 预览未通过校验。', data.diagnostics.errors);
          await pinLibraries(entry, config.kind);
          if (key !== approved(client, config.kind, poolId, entry)) throw new ApiError(409, '预览期间 Pattern 库变更，请重新预览。');
          // An exploration reroll is not a release preview and cannot authorize a publish.
          if (path === `${PREFIX}preview`) {
            if (approvals.size >= MAX_APPROVALS) approvals.delete(approvals.values().next().value);
            approvals.add(key);
            reply(response, 200, data);
          } else {
            const { kind, schemaVersion, id, spawn, cells, edges } = data.floor;
            reply(response, 200, { floor: { kind, schemaVersion, id, spawn, cells, edges } });
          }
        } else {
          if (publishing) throw new ApiError(409, '已有发布请求运行。');
          publishing = true;
          try {
            const old = await ignoreMissing(published);
            if (body.revision !== (old === null ? null : sha(old))) throw new ApiError(409, '游戏配置已在外部变化；请刷新已发布状态，确认后重试。');
            const missing = [];
            const hashes = new Map();
            for (const pool of config.pools) for (const entry of pool.entries) {
              await pinLibraries(entry, config.kind, hashes);
              if (!approvals.has(approved(client, config.kind, pool.id, entry))) missing.push(`${pool.id} / ${entry.id}`);
            }
            if (missing.length) throw new ApiError(409, '请先预览所有要发布的当前配方（修改或替换 Pattern 后需重验）。', missing);
            const bytes = Buffer.from(JSON.stringify(config, null, 2) + '\n');
            const temp = join(maps, `.${FILE_NAME}.${requestId()}.tmp`);
            try {
              await writeFile(temp, bytes, { flag: 'wx' });
              const current = await ignoreMissing(published);
              if (body.revision !== (current === null ? null : sha(current))) throw new ApiError(409, '游戏配置已在外部变化，未写入。');
              await rename(temp, published);
            } finally { await rm(temp, { force: true }); }
            reply(response, 200, { path: `Assets/Resources/Data/Maps/${FILE_NAME}`, revision: sha(bytes) });
          } finally { publishing = false; }
        }
      } else reply(response, 404, { error: '未知地图池 API。' });
    } catch (error) {
      if (!error.status) console.error('[PlotWeave 地图池]', error);
      reply(response, error.status || 500, { error: error.message, details: error.details });
    }
    return true;
  };
}
