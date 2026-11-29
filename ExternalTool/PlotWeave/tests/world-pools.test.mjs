import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

import {
  createDefaultFloorProfile,
  generateFloorMap,
} from '../src/core/floor-generator.js';
import { validateFloorMap } from '../src/core/floor-validator.js';
import {
  createDefaultStripTemplates,
  defaultCellTypes,
} from '../src/core/strip-templates.js';
import {
  WORLD_TIER_COUNT,
  createDefaultWorldPools,
  createWorldMapEntry,
  generateWorldTierMap,
  normalizeWorldPools,
  parseWorldPools,
  selectWorldEntry,
  serializeWorldPools,
  validateWorldPools,
} from '../src/core/world-pools.js';

test('区域家族名单在完整地图配置往返中区分继承、空名单和自定义', () => {
  const world = createDefaultWorldPools();
  const regions = world.pools[2].entries[0].regions;
  regions[1].allowedTemplateFamilyIds = [];
  regions[2].allowedTemplateFamilyIds = ['tpl_a', 'tpl_b', 'tpl_a'];
  const roundTrip = parseWorldPools(serializeWorldPools(world)).worldPools.pools[2].entries[0].regions;
  assert.equal(Object.hasOwn(roundTrip[0], 'allowedTemplateFamilyIds'), false);
  assert.deepEqual(roundTrip[1].allowedTemplateFamilyIds, []);
  assert.deepEqual(roundTrip[2].allowedTemplateFamilyIds, ['tpl_a', 'tpl_b']);
});

test('同类型区域独立选家族，桥接只用双方交集；禁用不能绕过原区域限制', () => {
  const stripTemplates = createDefaultStripTemplates().map(t => ({ ...t, regionIds: [] }));
  const normal = stripTemplates.filter(t => t.role === 'normal');
  const bridges = stripTemplates.filter(t => t.role === 'bridge');
  const profile = createDefaultFloorProfile();
  profile.spawnRegionSlot = 0;
  profile.regions = [0, 1].map(i => ({ regionTypeId: 'space_3', stripMin: 5, stripMax: 5,
    allowedTemplateFamilyIds: [...normal.filter((_, idx) => idx % 2 === i).map(t => t.id), bridges[i].id, bridges[2].id] }));
  profile.regionLinks = [[0, 1]];
  const generate = () => generateFloorMap({ profile, stripTemplates, seed: 'SLOT-FAMILIES' });
  const map = generate();
  const bridge = map.strips.filter(s => s.role === 'bridge');
  assert.deepEqual(bridge.map(s => s.familyId), [bridges[2].id]);
  for (const s of map.strips.filter(s => s.role !== 'bridge')) {
    assert.ok(map.regions.find(r => r.id === s.regionId).allowedTemplateFamilyIds.includes(s.familyId));
  }
  bridges[2].regionIds = ['factory'];
  assert.throws(generate, /A.*B.*没有共同可用的桥接条带/);
  profile.regions[0].allowedTemplateFamilyIds = [];
  assert.throws(generate, /没有可用的普通成环条带/);
});

test('精确名单往返保留空名单、子模板 ID，并优先于旧家族名单', () => {
  const world = createDefaultWorldPools();
  const regions = world.pools[0].entries[0].regions;
  regions[1].allowedTemplateIds = [];
  regions[1].allowedTemplateFamilyIds = ['legacy'];
  regions[2].allowedTemplateIds = ['child', 'child'];
  const slots = parseWorldPools(serializeWorldPools(world)).worldPools.pools[0].entries[0].regions;
  assert.equal(Object.hasOwn(slots[0], 'allowedTemplateIds'), false);
  assert.deepEqual(slots[1].allowedTemplateIds, []);
  assert.equal(Object.hasOwn(slots[1], 'allowedTemplateFamilyIds'), false);
  assert.deepEqual(slots[2].allowedTemplateIds, ['child']);
  regions[1].allowedTemplateIds = null;
  assert.throws(() => serializeWorldPools(world), /allowedTemplateIds/);
});

test('精确名单按版本选择出生、普通和桥接条带；同家族不同版本不能桥接', () => {
  const roots = createDefaultStripTemplates().filter(t => !t.parentTemplateId).map(t => ({ ...t, regionIds: [] }));
  const children = roots.map(t => ({ ...structuredClone(t), id: `${t.id}_child`, parentTemplateId: t.id }));
  const normals = children.filter(t => t.role === 'normal');
  const bridge = children.find(t => t.role === 'bridge');
  const profile = createDefaultFloorProfile();
  profile.spawnRegionSlot = 'random';
  profile.regionLinks = [[0, 1]];
  profile.regions = [0, 1].map(i => ({ regionTypeId: 'space_3', stripMin: 5, stripMax: 5,
    allowedTemplateIds: [...normals.filter(t => i || !t.spawnEligible).map(t => t.id), bridge.id],
    allowedTemplateFamilyIds: [] }));
  const generate = () => generateFloorMap({ profile, stripTemplates: [...roots, ...children], seed: 'EXACT-VERSIONS' });
  const map = generate();
  assert.equal(map.spawnRegionSlot, 1);
  for (const strip of map.strips) {
    assert.equal(strip.templateId, `${strip.familyId}_child`);
    if (strip.role === 'bridge') assert.equal(strip.templateId, bridge.id);
  }
  profile.regions[1].allowedTemplateIds = [...normals.map(t => t.id), bridge.parentTemplateId];
  assert.throws(generate, /没有共同可用的桥接条带/);
  delete profile.regions[1].allowedTemplateIds;
  profile.regions[1].allowedTemplateFamilyIds = roots.map(t => t.id);
  assert.equal(generate().strips.find(s => s.role === 'bridge').templateId, bridge.id);
});

test('最小环长度（按条带数）硬约束生效：设为 4 时不存在 3 条带短环', () => {
  const cellTypes = defaultCellTypes();
  const stripTemplates = createDefaultStripTemplates(cellTypes);
  const profile = createDefaultFloorProfile();
  profile.regions.forEach((r) => {
    r.stripMin = 6;
    r.stripMax = 7;
  });
  profile.topology.minCycleLength = 4;
  profile.topology.extraLoopChance = 0.5;
  profile.topology.localClustering = true;

  for (let i = 1; i <= 15; i += 1) {
    const map = generateFloorMap({ profile, stripTemplates, cellTypes, seed: `MIN-CYCLE-4-${i}` });
    const check = validateFloorMap(map);
    assert.equal(check.ok, true, `Seed ${i} 校验失败：${check.errors.map((e) => e.message).join('; ')}`);
    assert.ok(
      map.stats.minCycleLength >= 4,
      `Seed ${i} 出现短环：minCycleLength=${map.stats.minCycleLength}`,
    );
    for (const r of map.stats.regions) {
      assert.ok(r.cycles >= 1);
      assert.ok(r.minCycleLength >= 4, `区域 ${r.name} minCycleLength=${r.minCycleLength}`);
    }
  }
});

test('绿线额外闭合连接与红区局部堆积在满足最小环长度前提下可增加区域环数与局部连接密度', () => {
  const cellTypes = defaultCellTypes();
  const stripTemplates = createDefaultStripTemplates(cellTypes);

  const baseProfile = createDefaultFloorProfile();
  baseProfile.regions.forEach((r) => {
    r.stripMin = 7;
    r.stripMax = 7;
    r.maxNoLoop = 0;
  });
  baseProfile.topology.minCycleLength = 4;
  baseProfile.topology.extraLoopChance = 0;
  baseProfile.topology.localClustering = false;

  const richProfile = structuredClone(baseProfile);
  richProfile.topology.extraLoopChance = 0.85;
  richProfile.topology.localClustering = true;

  let baseCycles = 0;
  let richCycles = 0;
  let maxClusterDeg = 0;
  for (let i = 1; i <= 10; i += 1) {
    const mBase = generateFloorMap({ profile: baseProfile, stripTemplates, cellTypes, seed: `LOOP-CMP-${i}` });
    const mRich = generateFloorMap({ profile: richProfile, stripTemplates, cellTypes, seed: `LOOP-CMP-${i}` });
    assert.equal(validateFloorMap(mBase).ok, true);
    assert.equal(validateFloorMap(mRich).ok, true);
    assert.ok(mRich.stats.minCycleLength >= 4);
    baseCycles += mBase.stats.regions.reduce((s, r) => s + r.cycles, 0);
    richCycles += mRich.stats.regions.reduce((s, r) => s + r.cycles, 0);
    for (const r of mRich.stats.regions) {
      if (r.maxDegree > maxClusterDeg) maxClusterDeg = r.maxDegree;
    }
  }
  assert.ok(richCycles > baseCycles, `额外闭合连接未提升环数：rich=${richCycles}, base=${baseCycles}`);
  assert.ok(maxClusterDeg >= 3, `局部密集堆积未形成多连接节点：maxDegree=${maxClusterDeg}`);
});

test('指定出生点区域（A/B/C）与留空全区随机均正确生效并重算距离', () => {
  const cellTypes = defaultCellTypes();
  const stripTemplates = createDefaultStripTemplates(cellTypes);

  // 指定 B 槽与 C 槽
  for (const slot of [0, 1, 2]) {
    const profile = createDefaultFloorProfile();
    profile.spawnRegionSlot = slot;
    const map = generateFloorMap({ profile, stripTemplates, cellTypes, seed: `SPAWN-SLOT-${slot}` });
    assert.equal(validateFloorMap(map).ok, true);
    assert.equal(map.spawnRegionSlot, slot);
    const spawnStrip = map.strips.find((s) => s.id === map.spawn.stripId);
    assert.equal(spawnStrip.regionId, map.regions[slot].id);
    assert.equal(spawnStrip.distanceFromSpawn, 0);
  }

  // 留空（random）应在多种子下覆盖多个槽位
  const seenSlots = new Set();
  for (let i = 1; i <= 24; i += 1) {
    const profile = createDefaultFloorProfile();
    profile.spawnRegionSlot = 'random';
    const map = generateFloorMap({ profile, stripTemplates, cellTypes, seed: `SPAWN-RAND-${i}` });
    assert.equal(validateFloorMap(map).ok, true);
    seenSlots.add(map.spawnRegionSlot);
    const spawnStrip = map.strips.find((s) => s.id === map.spawn.stripId);
    assert.equal(spawnStrip.regionId, map.regions[map.spawnRegionSlot].id);
  }
  assert.ok(seenSlots.size >= 2, `随机出生区域未覆盖多区：${[...seenSlots].join(',')}`);
});

test('完整地图三级池：5区K3,2(1级)、单区3入口(2级)、太空(3级)、保底与单向传送及旧4级迁移', () => {
  const cellTypes = defaultCellTypes();
  const stripTemplates = createDefaultStripTemplates(cellTypes);
  const wp = createDefaultWorldPools();
  assert.equal(WORLD_TIER_COUNT, 3);
  assert.equal(wp.pools.length, 3);
  assert.deepEqual(validateWorldPools(wp), []);

  // 验证 1级默认 5区6桥，2级默认 1区3入口，3级默认 3区全太空(三角3桥)
  assert.equal(wp.pools[0].entries[0].regions.length, 5);
  assert.equal(wp.pools[0].entries[0].regionLinks.length, 6);
  assert.equal(wp.pools[0].entries[0].teleportsOut.length, 5);
  assert.equal(wp.pools[1].entries[0].regions.length, 1);
  assert.equal(wp.pools[1].entries[0].entryPoints.length, 3);
  assert.equal(wp.pools[1].entries[0].teleportsOut.length, 1);
  assert.equal(wp.pools[2].entries[0].regions.length, 3);
  assert.equal(wp.pools[2].entries[0].regionLinks.length, 3);
  assert.ok(wp.pools[2].entries[0].regions.every((r) => r.regionTypeId === 'space_3'));
  assert.equal(wp.pools[2].entries[0].entryPoints.length, 3);

  // 给 1级追加第二个配置并设更高权重
  const second = createWorldMapEntry(0, wp.pools[0].entries, {
    id: 'level1_heavy',
    name: '1级变体配置',
    weight: 4,
    spawnRegionSlot: 1,
  });
  wp.pools[0].entries.push(second);

  // 指定条目必命中
  const fixed = selectWorldEntry(wp.pools[0], { entryId: 'level1_heavy', seed: 'PICK-1' });
  assert.equal(fixed.entry.id, 'level1_heavy');
  assert.equal(fixed.pickedRandomly, false);

  // 留空时按权重随机抽取
  const hits = new Set();
  for (let i = 0; i < 20; i += 1) {
    const r = selectWorldEntry(wp.pools[0], { entryId: '', seed: `PICK-R-${i}` });
    assert.equal(r.pickedRandomly, true);
    hits.add(r.entry.id);
  }
  assert.equal(hits.size, 2);

  // 一键生成三张（1级 5区6桥 + 2级单区3入口 + 3级太空）
  for (let levelIdx = 0; levelIdx < WORLD_TIER_COUNT; levelIdx += 1) {
    const res = generateWorldTierMap({
      worldPools: wp,
      tierIndex: levelIdx,
      entryId: '',
      seed: `WORLD-L${levelIdx + 1}`,
      stripTemplates,
      cellTypes,
    });
    assert.equal(res.tier, levelIdx + 1);
    const val = validateFloorMap(res.map);
    assert.equal(val.ok, true, `Level ${levelIdx + 1} errors: ${val.errors.map((e) => e.message).join('; ')}`);
    assert.ok(res.map.stats.minCycleLength >= 4);
    assert.ok(res.map.stats.shopCount >= (res.map.guarantees?.shopMin || 1), '商店保底必须达标');
    assert.ok(res.map.stats.restCount >= (res.map.guarantees?.restMin || 1), '休整保底必须达标');
    if (levelIdx === 0) {
      assert.equal(res.map.regions.length, 5);
      assert.equal(res.map.stats.bridges, 6);
      assert.equal(res.map.teleports.length, 5);
    } else if (levelIdx === 1) {
      assert.equal(res.map.regions.length, 1);
      assert.equal(res.map.stats.bridges, 0);
      assert.equal(res.map.entryPoints.length, 3);
      assert.equal(res.map.teleports.length, 1);
    } else if (levelIdx === 2) {
      assert.equal(res.map.regions.length, 3);
      assert.equal(res.map.stats.bridges, 3);
      assert.equal(res.map.entryPoints.length, 3);
    }
  }

  // 导出单份 JSON -> 重新导入往返保持完全一致
  const jsonText = serializeWorldPools(wp);
  const parsed = parseWorldPools(jsonText);
  assert.equal(parsed.ok, true);
  assert.equal(parsed.worldPools.pools.length, 3);
  assert.equal(parsed.worldPools.pools[0].entries.length, 2);
  assert.equal(parsed.worldPools.pools[0].entries[1].spawnRegionSlot, 1);
  assert.equal(parsed.worldPools.pools[0].entries[0].spawnRegionSlot, 'random');
  assert.equal(parsed.worldPools.pools[0].entries[0].topology.minCycleLength, 4);
  assert.equal(parsed.worldPools.pools[0].entries[0].guarantees.shopMin, 2);

  // 旧 4 级 JSON 自动迁移合并为 3 级（1+2合并为1级，3->2级，4->3级）
  const legacy4 = {
    kind: 'plotweave-map-pools',
    schemaVersion: 1,
    pools: [
      { id: 'level-1', name: '等级 1', tier: 1, entries: [{ id: 'old_1', name: '旧1' }] },
      { id: 'level-2', name: '等级 2', tier: 2, entries: [{ id: 'old_2', name: '旧2' }] },
      { id: 'level-3', name: '等级 3', tier: 3, entries: [{ id: 'old_3', name: '旧3' }] },
      { id: 'level-4', name: '等级 4', tier: 4, entries: [{ id: 'old_4', name: '旧4' }] },
    ],
  };
  const migrated = normalizeWorldPools(legacy4);
  assert.equal(migrated.pools.length, 3);
  assert.deepEqual(migrated.pools[0].entries.map((e) => e.id), ['old_1', 'old_2']);
  assert.deepEqual(migrated.pools[1].entries.map((e) => e.id), ['old_3']);
  assert.deepEqual(migrated.pools[2].entries.map((e) => e.id), ['old_4']);

  // 校验非法最小环长度（大于区域最少条带数）
  const bad = normalizeWorldPools(wp);
  bad.pools[0].entries[0].topology.minCycleLength = 9;
  const issues = validateWorldPools(bad);
  assert.ok(issues.some((m) => m.includes('最小环长度')));
});

test('出生点唯一性与A1隔离：多出生模板库下全图仅 1 个出生点格，且普通条带绝不使用带出生点模板', () => {
  const cellTypes = defaultCellTypes();
  const baseTemplates = createDefaultStripTemplates(cellTypes);
  // 模拟生产库（含大量不限区域的预设出生点模板 + 1 个未勾 spawnEligible 但含 spawn 格的模板）
  const extraSpawnTemplates = Array.from({ length: 10 }, (_, idx) => ({
    ...structuredClone(baseTemplates.find((t) => t.spawnEligible)),
    id: `tpl_extra_spawn_${idx + 1}`,
    name: `预设出生点_${idx + 1}`,
    regionIds: [],
    generation: { weight: 8, max: 10, unique: false },
  }));
  const unmarkedSpawn = {
    ...structuredClone(baseTemplates.find((t) => t.spawnEligible)),
    id: 'tpl_unmarked_spawn',
    name: '未标记但含出生格模板',
    spawnEligible: false,
    regionIds: [],
    generation: { weight: 8, max: 10, unique: false },
  };
  const stripTemplates = [...baseTemplates, ...extraSpawnTemplates, unmarkedSpawn];
  const spawnTemplateIds = new Set(
    stripTemplates
      .filter((t) => t.spawnEligible || (t.cells || []).some((c) => c.type === 'spawn'))
      .map((t) => t.id),
  );

  const wp = createDefaultWorldPools();
  for (let levelIdx = 0; levelIdx < WORLD_TIER_COUNT; levelIdx += 1) {
    for (let s = 1; s <= 2; s += 1) {
      const res = generateWorldTierMap({
        worldPools: wp,
        tierIndex: levelIdx,
        entryId: '',
        seed: `SPAWN-UNIQ-L${levelIdx + 1}-${s}`,
        stripTemplates,
        cellTypes,
      });
      const val = validateFloorMap(res.map);
      assert.equal(val.ok, true, `Level ${levelIdx + 1} seed ${s}: ${val.errors.map((e) => e.message).join('; ')}`);

      const spawnCells = [];
      for (const strip of res.map.strips) {
        const isSpawnStrip = strip.id === res.map.spawn.stripId;
        if (!isSpawnStrip) {
          assert.equal(
            spawnTemplateIds.has(strip.templateId),
            false,
            `非出生条带 ${strip.id} 误用了带出生点模板 ${strip.templateId}`,
          );
        }
        for (const cell of strip.cells) {
          if (cell.type === 'spawn') spawnCells.push(`${strip.id}:${cell.index}`);
        }
      }
      assert.equal(spawnCells.length, 1, `Level ${levelIdx + 1} 出生点格数应为 1，实际为 ${spawnCells.length}`);
    }
  }

  assert.equal(wp.pools[0].entries[0].patternLibraryId, 'test10-midleCUBE');
  assert.equal(wp.pools[1].entries[0].patternLibraryId, 'test10-midleCUBE');
  assert.equal(wp.pools[2].entries[0].patternLibraryId, 'test10-midleCUBE');

  // 验证使用项目实际 test10-midleCUBE.patterns.json 生成三级地图与报错种子 -779386330
  const here = path.dirname(fileURLToPath(import.meta.url));
  const test10Path = path.resolve(here, '../../../Assets/Resources/Data/Maps/Patterns/test10-midleCUBE.patterns.json');
  const test10Data = JSON.parse(fs.readFileSync(test10Path, 'utf8').replace(/^\uFEFF/, ''));
  for (let levelIdx = 0; levelIdx < WORLD_TIER_COUNT; levelIdx += 1) {
    const res10 = generateWorldTierMap({
      worldPools: wp,
      tierIndex: levelIdx,
      entryId: '',
      seed: levelIdx === 0 ? '-779386330' : `TEST10-L${levelIdx + 1}`,
      stripTemplates: test10Data.stripTemplates,
      cellTypes: test10Data.cellTypes,
    });
    const val10 = validateFloorMap(res10.map);
    assert.equal(val10.ok, true, `test10 Level ${levelIdx + 1} errors: ${val10.errors.map((e) => e.message).join('; ')}`);
  }
});
