import assert from 'node:assert/strict';
import { mkdir, mkdtemp, readdir, readFile, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { setTimeout as delay } from 'node:timers/promises';
import test from 'node:test';
import { defaultMapPools } from '../src/core/map-pools.js';
import { mergePatternLibraryFiles, validateTemplateFamilies } from '../src/core/strip-templates.js';
import { createMapPoolApi } from '../tools/map-pool-api.mjs';

test('exploration API reuses preview generation without returning global metrics or authorizing publication', async () => {
  const projectRoot = await mkdtemp(join(tmpdir(), 'plotweave-exploration-test-'));
  try {
    const maps = join(projectRoot, 'Assets', 'Resources', 'Data', 'Maps');
    const patterns = join(maps, 'Patterns');
    await mkdir(patterns, { recursive: true });
    await writeFile(join(patterns, 'Sample.patterns.json'), '{}');
    const spool = join(projectRoot, 'Library', 'Locus', 'tmp', 'plotweave-map-pools');
    const host = '127.0.0.1', port = 4173;
    const api = createMapPoolApi({ projectRoot, host, port });
    const config = defaultMapPools();
    async function call(route, body) {
      const request = {
        url: `/api/map-pools/${route}`, method: 'POST', socket: { remoteAddress: host },
        headers: { host: `${host}:${port}`, origin: `http://${host}:${port}`, 'content-type': 'application/json',
          'x-plotweave-session': '33333333-3333-4333-8333-333333333333' },
        async *[Symbol.asyncIterator]() { yield Buffer.from(JSON.stringify(body)); },
      };
      const response = { destroyed: false, writeHead(status) { this.status = status; }, end(text) { this.body = JSON.parse(text); } };
      await api(request, response);
      return response;
    }
    const args = { config, poolId: config.pools[0].id, entryId: config.pools[0].entries[0].id, seed: 42 };
    const floor = { kind: 'plotweave-floor-map', schemaVersion: 1, id: 'mock', spawn: { x: 0, y: 0 },
      cells: [{ x: 0, y: 0, type: 'spawn' }], edges: [] };
    const slot = config.pools[0].entries[0].regions[0];
    slot.allowedTemplateIds = ['tpl_1_child'];
    slot.allowedTemplateFamilyIds = ['legacy']; // Concrete selection takes precedence.
    config.pools[0].entries[0].regions[2].allowedTemplateFamilyIds = ['legacy_only'];
    async function answerBridge(route, configOverride = config, capabilities = {}) {
      const pending = call(route, {...args, config:configOverride});
      let requestFile;
      const deadline = Date.now() + 3000;
      while (!requestFile && Date.now() < deadline) {
        const files = await readdir(spool).catch((error) => { if (error.code === 'ENOENT') return []; throw error; });
        requestFile = files.find((file) => file.endsWith('.request.json'));
        if (!requestFile) await delay(15);
      }
      assert.ok(requestFile, `${route} queued a generation request`);
      const request = JSON.parse(await readFile(join(spool, requestFile), 'utf8'));
      assert.equal(request.seed, args.seed);
      assert.equal(request.entryId, args.entryId);
      const regions = request.config.pools[0].entries[0].regions;
      assert.deepEqual(regions[0].allowedTemplateIds, ['tpl_1_child']);
      assert.equal(Object.hasOwn(regions[0], 'allowedTemplateFamilyIds'), false);
      assert.deepEqual(regions[2].allowedTemplateFamilyIds, ['legacy_only']);
      assert.equal(Object.hasOwn(regions[1], 'allowedTemplateIds'), false);
      assert.equal(Object.hasOwn(regions[1], 'allowedTemplateFamilyIds'), false);
      if (configOverride !== config) assert.deepEqual(regions[0].cellRanges, {reward:{min:1,max:null}});
      const answer = JSON.stringify({ ...capabilities, floor: { ...floor, bounds: { width: 100 } }, metrics: { resource: 1000 }, diagnostics: {} });
      await writeFile(join(spool, requestFile.replace('.request.json', '.response.json')), answer);
      return pending;
    }
    const reply = await answerBridge('explore');
    assert.equal(reply.status, 200);
    assert.deepEqual(reply.body, { floor });
    const publish = await call('publish', { config, revision: null });
    assert.equal(publish.status, 409, 'same session is not approved by exploration');
    assert.deepEqual(publish.body.details, [`${args.poolId} / ${args.entryId}`]);
    assert.deepEqual(await readdir(maps), ['Patterns']);
    const rangedConfig = structuredClone(config);
    rangedConfig.kind = 'plotweave-world-assembly';
    rangedConfig.pools[0].entries[0].regions[0].cellRanges = {reward:{min:1}};
    const unsupported = await answerBridge('preview', rangedConfig, {assemblyVersion:1});
    assert.equal(unsupported.status,422);
    assert.match(JSON.stringify(unsupported.body),/区域格数范围/);
    assert.equal((await call('publish',{config:rangedConfig,revision:null})).status,409);
    assert.equal((await answerBridge('preview', rangedConfig, {assemblyVersion:1,cellRangesVersion:1})).status,200);
    assert.equal((await answerBridge('preview')).status, 200);
    slot.allowedTemplateIds = [];
    assert.equal((await call('publish', { config, revision: null })).status, 409, 'approval covers the concrete template selection');
    slot.allowedTemplateIds = ['tpl_1_child'];
    assert.equal((await call('publish', { config, revision: null })).status, 200);
    const saved = JSON.parse(await readFile(join(maps, 'SecondFloor.map-pools.json'), 'utf8'));
    assert.deepEqual(saved.pools[0].entries[0].regions[0].allowedTemplateIds, ['tpl_1_child']);
    assert.equal(Object.hasOwn(saved.pools[0].entries[0].regions[1], 'allowedTemplateFamilyIds'), false);
  } finally {
    await rm(projectRoot, { recursive: true, force: true });
  }
});

test('工作目录 Patterns 自动读取接口（patterns / pattern / patterns-all）与多文件分文件夹合并无冲突', async () => {
  const projectRoot = join(import.meta.dirname, '..', '..', '..');
  const host = '127.0.0.1';
  const port = 4173;
  const api = createMapPoolApi({ projectRoot, host, port });

  async function callGet(url) {
    const request = {
      url,
      method: 'GET',
      socket: { remoteAddress: host },
      headers: { host: `${host}:${port}` },
    };
    const response = { destroyed: false, writeHead(status) { this.status = status; }, end(text) { this.body = JSON.parse(text); } };
    await api(request, response);
    return response;
  }

  const listRes = await callGet('/api/map-pools/patterns');
  assert.equal(listRes.status, 200);
  assert.ok(typeof listRes.body.digest === 'string' && listRes.body.digest.length === 64);
  assert.ok(listRes.body.patterns.length >= 1);
  assert.ok(listRes.body.patterns.every((p) => Number.isInteger(p.templateCount) && typeof p.sha256 === 'string'));

  const firstId = listRes.body.patterns[0].id;
  const singleRes = await callGet(`/api/map-pools/pattern?id=${encodeURIComponent(firstId)}`);
  assert.equal(singleRes.status, 200);
  assert.equal(singleRes.body.id, firstId);
  assert.ok(Array.isArray(singleRes.body.data.stripTemplates));

  const allRes = await callGet('/api/map-pools/patterns-all');
  assert.equal(allRes.status, 200);
  assert.equal(allRes.body.digest, listRes.body.digest);
  assert.equal(allRes.body.files.length, listRes.body.patterns.length);

  const merged = mergePatternLibraryFiles(allRes.body.files);
  const expectedTotal = listRes.body.patterns.reduce((sum, p) => sum + p.templateCount, 0);
  assert.equal(merged.stripTemplates.length, expectedTotal);
  assert.equal(new Set(merged.stripTemplates.map((t) => t.id)).size, expectedTotal, '合并后所有模板 ID 必须唯一');
  assert.deepEqual(validateTemplateFamilies(merged.stripTemplates), [], '合并后父子模板家族结构必须完整有效');
  assert.ok(merged.templateGroups.length >= allRes.body.files.length);
});

test('POST /api/map-pools/pattern/save 支持原地保存、乐观锁防覆盖、无效模板拦截与 templateCellRangesVersion 握手', async () => {
  const projectRoot = await mkdtemp(join(tmpdir(), 'plotweave-pattern-save-test-'));
  try {
    const maps = join(projectRoot, 'Assets', 'Resources', 'Data', 'Maps');
    const patterns = join(maps, 'Patterns');
    await mkdir(patterns, { recursive: true });
    const host = '127.0.0.1', port = 4173;
    const api = createMapPoolApi({ projectRoot, host, port });
    const session = '44444444-4444-4444-8444-444444444444';
    async function post(route, body) {
      const request = {
        url: `/api/map-pools/${route}`, method: 'POST', socket: { remoteAddress: host },
        headers: { host: `${host}:${port}`, origin: `http://${host}:${port}`, 'content-type': 'application/json', 'x-plotweave-session': session },
        async *[Symbol.asyncIterator]() { yield Buffer.from(JSON.stringify(body)); },
      };
      const response = { destroyed: false, writeHead(status) { this.status = status; }, end(text) { this.body = JSON.parse(text); } };
      await api(request, response);
      return response;
    }

    const sample = JSON.parse(await readFile(join(import.meta.dirname, 'fixtures', 'Sample.patterns.json'), 'utf8'));
    const save1 = await post('pattern/save', { id: 'Main', data: sample, baseSha256: null });
    assert.equal(save1.status, 200, JSON.stringify(save1.body));
    assert.equal(save1.body.id, 'Main');
    assert.equal(save1.body.sha256.length, 64);

    // 错误 baseSha256 必须返回 409 防止误覆盖
    const conflict = await post('pattern/save', { id: 'Main', data: sample, baseSha256: '0'.repeat(64) });
    assert.equal(conflict.status, 409);

    // 传入非法单模板上下限必须被 422 拦截且不覆写磁盘
    const invalid = structuredClone(sample);
    invalid.stripTemplates[0].cellRanges = { battle: { min: 99 } };
    const rejected = await post('pattern/save', { id: 'Main', data: invalid, baseSha256: save1.body.sha256 });
    assert.equal(rejected.status, 422);

    // 给单模板加上合法 cellRanges 后保存成功
    const valid = structuredClone(sample);
    const target = valid.stripTemplates.find((t) => t.role === 'normal' && !t.spawnEligible);
    target.cells[0].typePool = [{ type: 'empty', weight: 1 }, { type: 'combat', weight: 1 }];
    target.cells[1].typePool = [{ type: 'empty', weight: 1 }, { type: 'combat', weight: 1 }];
    target.cellRanges = { battle: { min: 1, max: 2 } };
    const save2 = await post('pattern/save', { id: 'Main', data: valid, baseSha256: save1.body.sha256 });
    assert.equal(save2.status, 200, JSON.stringify(save2.body));
    assert.notEqual(save2.body.sha256, save1.body.sha256);

    // 当主库含单模板 cellRanges 时，Unity 未回报 templateCellRangesVersion: 1 必须拒绝预览审批
    const spool = join(projectRoot, 'Library', 'Locus', 'tmp', 'plotweave-map-pools');
    const config = defaultMapPools();
    config.pools[0].entries[0].patternLibraryId = 'Main';
    const args = { config, poolId: config.pools[0].id, entryId: config.pools[0].entries[0].id, seed: 7 };
    const floor = { kind: 'plotweave-floor-map', schemaVersion: 1, id: 'mock', spawn: { x: 0, y: 0 }, cells: [{ x: 0, y: 0, type: 'spawn' }], edges: [] };
    async function answerPreview(capabilities) {
      const pending = post('preview', args);
      let reqFile;
      const deadline = Date.now() + 3000;
      while (!reqFile && Date.now() < deadline) {
        const files = await readdir(spool).catch((e) => (e.code === 'ENOENT' ? [] : (() => { throw e; })()));
        reqFile = files.find((f) => f.endsWith('.request.json'));
        if (!reqFile) await delay(15);
      }
      assert.ok(reqFile);
      await writeFile(join(spool, reqFile.replace('.request.json', '.response.json')), JSON.stringify({ ...capabilities, floor, metrics: { resource: 10 }, diagnostics: {} }));
      return pending;
    }
    const noCap = await answerPreview({});
    assert.equal(noCap.status, 422);
    assert.match(noCap.body.error, /单模板地块上下限/);
    const withCap = await answerPreview({ templateCellRangesVersion: 1 });
    assert.equal(withCap.status, 200);
  } finally {
    await rm(projectRoot, { recursive: true, force: true });
  }
});

test('GET/POST /api/map-pools/region-recipes 支持单文件自动读取、首次创建、乐观锁防覆盖与校验拦截', async () => {
  const projectRoot = await mkdtemp(join(tmpdir(), 'plotweave-region-recipes-test-'));
  try {
    const maps = join(projectRoot, 'Assets', 'Resources', 'Data', 'Maps');
    await mkdir(maps, { recursive: true });
    const host = '127.0.0.1', port = 4173;
    const api = createMapPoolApi({ projectRoot, host, port });
    const session = '55555555-5555-4555-8555-555555555555';
    async function call(method, route, body = null) {
      const request = {
        url: `/api/map-pools/${route}`,
        method,
        socket: { remoteAddress: host },
        headers: method === 'POST'
          ? { host: `${host}:${port}`, origin: `http://${host}:${port}`, 'content-type': 'application/json', 'x-plotweave-session': session }
          : { host: `${host}:${port}` },
        async *[Symbol.asyncIterator]() {
          if (body !== null) yield Buffer.from(JSON.stringify(body));
        },
      };
      const response = { destroyed: false, writeHead(status) { this.status = status; }, end(text) { this.body = JSON.parse(text); } };
      await api(request, response);
      return response;
    }

    // 1. 文件不存在时返回 exists:false，不自动建空文件
    const init = await call('GET', 'region-recipes');
    assert.equal(init.status, 200);
    assert.equal(init.body.exists, false);
    assert.equal(init.body.sha256, null);
    assert.deepEqual(init.body.recipes, []);
    assert.deepEqual(await readdir(maps), []);

    // 2. 首次保存创建 SecondFloor.region-recipes.json
    const recipeA = { id: 'suburb_1', name: '郊区默认', patternLibraryId: 'Main', regionTypeId: 'suburb_1', stripMin: 5, stripMax: 7 };
    const save1 = await call('POST', 'region-recipes/save', { recipes: [recipeA], baseSha256: null });
    assert.equal(save1.status, 200, JSON.stringify(save1.body));
    assert.equal(save1.body.exists, true);
    assert.equal(save1.body.recipeCount, 1);
    assert.equal(save1.body.sha256.length, 64);

    // 3. 再次读取可拿回已落盘配方与 sha256
    const afterSave1 = await call('GET', 'region-recipes');
    assert.equal(afterSave1.status, 200);
    assert.equal(afterSave1.body.exists, true);
    assert.equal(afterSave1.body.sha256, save1.body.sha256);
    assert.equal(afterSave1.body.recipes.length, 1);
    assert.equal(afterSave1.body.recipes[0].id, 'suburb_1');

    // 4. 过期 baseSha256 必须返回 409 阻止静默覆盖
    const conflict = await call('POST', 'region-recipes/save', { recipes: [recipeA], baseSha256: '0'.repeat(64) });
    assert.equal(conflict.status, 409);

    // 5. 重复 ID / 非法数据返回 422 且不覆写磁盘
    const invalid = await call('POST', 'region-recipes/save', {
      recipes: [recipeA, { ...recipeA, name: '重复ID' }],
      baseSha256: save1.body.sha256,
    });
    assert.equal(invalid.status, 422);

    // 6. 携带正确 baseSha256 保存成功
    const recipeB = { id: 'city_1', name: '城市默认', patternLibraryId: 'Main', regionTypeId: 'city_1', stripMin: 6, stripMax: 8 };
    const save2 = await call('POST', 'region-recipes/save', { recipes: [recipeA, recipeB], baseSha256: save1.body.sha256 });
    assert.equal(save2.status, 200);
    assert.equal(save2.body.recipeCount, 2);
    assert.notEqual(save2.body.sha256, save1.body.sha256);

    // 7. 强制覆写（不传 baseSha256）成功
    const forceSave = await call('POST', 'region-recipes/save', { recipes: [recipeB] });
    assert.equal(forceSave.status, 200);
    assert.equal(forceSave.body.recipeCount, 1);
    const disk = JSON.parse(await readFile(join(maps, 'SecondFloor.region-recipes.json'), 'utf8'));
    assert.equal(disk.kind, 'plotweave-region-recipes');
    assert.equal(disk.recipes.length, 1);
    assert.equal(disk.recipes[0].id, 'city_1');
  } finally {
    await rm(projectRoot, { recursive: true, force: true });
  }
});
