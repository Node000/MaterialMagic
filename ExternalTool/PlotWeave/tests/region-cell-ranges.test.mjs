import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { normalizeRegionRecipe, parseRegionRecipe, serializeRegionRecipe, recipeToSlot } from '../src/core/region-recipes.js';
import { createDefaultWorldPools, parseWorldPools, serializeWorldPools } from '../src/core/world-pools.js';
import { generateRegionPreview } from '../src/core/floor-generator.js';

import { planRangePatches, countRangeCells, rangeViolations } from '../src/core/cell-range-planner.js';

test('同时约束四项：固定格/桥/其他槽不动；精英占战斗名额，0 上限生效', () => {
  const cell = (region,type,...allowed) => ({region,type,allowed});
  const cells=[cell(0,'combat'),cell(0,'combat','combat','elite'),cell(0,'event','event','reward'),cell(0,'combat','combat','empty'),cell(-1,'reward'),cell(1,'elite')];
  const ranges={battle:{min:2,max:2},elite:{min:1,max:1},event:{max:0},reward:{min:1}};
  const patches=planRangePatches(cells,0,ranges);
  for (const p of patches) { assert.ok([1,2,3].includes(p.index)); cells[p.index].type=p.type; }
  const counts=countRangeCells(cells.filter(c=>c.region===0));
  assert.deepEqual(counts,{battle:2,elite:1,event:0,reward:1});
  assert.deepEqual(rangeViolations(counts,ranges),[]);
  assert.deepEqual(planRangePatches([cell(0,'elite')],0,{elite:{max:0}}),[]);
  assert.deepEqual(rangeViolations(countRangeCells([cell(0,'elite')]),{elite:{max:0}}),['elite']);
});

const read = p => readFileSync(new URL(p, import.meta.url), 'utf8');
const recipe = parseRegionRecipe(read('../examples/suburb-shop-reward.region-recipe.json'));
test('第一版只填商店和奖励保底；配方和整图快照不丢空侧或零上限', () => {
  assert.deepEqual(recipe.guarantees, {shopMin:1,restMin:0});
  assert.deepEqual(recipe.cellRanges,{reward:{min:1,max:null}});
  const enriched = normalizeRegionRecipe({...recipe,cellRanges:{...recipe.cellRanges,elite:{max:0},event:{min:0,max:2},battle:{min:1}}});
  assert.deepEqual(parseRegionRecipe(JSON.stringify(serializeRegionRecipe(enriched))), enriched);
  const world = createDefaultWorldPools(), slots = world.pools[0].entries[0].regions;
  slots[1] = recipeToSlot(enriched,slots[1]);
  const result = parseWorldPools(serializeWorldPools(world));
  assert.equal(result.ok,true,result.errors.join('; '));
  assert.deepEqual(result.worldPools.pools[0].entries[0].regions[1].cellRanges,enriched.cellRanges);
  assert.ok(!('cellRanges' in slots[0]));
  assert.ok(!('cellRanges' in recipeToSlot({...recipe,cellRanges:{reward:{min:null}}},slots[1])));
});
for (const { valid, ranges } of JSON.parse(read('./fixtures/region-bounds.json'))) {
  test(`Unity 共享区域约束 ${JSON.stringify(ranges)}`, () => {
    const normalize = () => normalizeRegionRecipe({ ...recipe, cellRanges: ranges });
    if (valid) assert.doesNotThrow(normalize);
    else assert.throws(normalize);
  });
}
test('实际郊区库：普通区与出生区均满足首测保底', () => {
  const lib = JSON.parse(read('../../../Assets/Resources/Data/Maps/Patterns/Main.patterns.json'));
  for(const isStartRegion of [false,true]) {
    const map = generateRegionPreview({recipe,stripTemplates:lib.stripTemplates,cellTypes:lib.cellTypes,seed:'1',isStartRegion});
    assert.deepEqual(map.errors,[]);
    const counts=map.stats.cellTypeCounts;
    assert.ok(counts.shop>=1 && counts.reward>=1,JSON.stringify(counts));
    const local=map.stats.regions[0].cellCounts;
    assert.deepEqual(local,{battle:(counts.combat||0)+(counts.elite||0),elite:counts.elite||0,reward:counts.reward||0,event:counts.event||0});
  }
});
