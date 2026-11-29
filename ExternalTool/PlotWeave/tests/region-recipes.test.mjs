import test from 'node:test';
import assert from 'node:assert/strict';
import { normalizeRegionRecipe, parseRegionRecipe, recipeToSlot, serializeRegionRecipe } from '../src/core/region-recipes.js';
import { serializeProject, parseProject } from '../src/core/serialization.js';
import { createDefaultProject } from '../src/core/project.js';
import { createDefaultWorldPools, parseWorldPools, serializeWorldPools } from '../src/core/world-pools.js';
import { generateRegionPreview, generateFloorMap } from '../src/core/floor-generator.js';
import { createDefaultStripTemplates } from '../src/core/strip-templates.js';

const recipe = normalizeRegionRecipe({id:'suburb-open', name:'郊区·疏路', patternLibraryId:'Suburb', regionTypeId:'suburb_1', stripMin:5, stripMax:5});

test('区域库工程往返与单条配方文件保持独立', () => {
  const project = createDefaultProject();
  project.regionRecipes.push(recipe);
  const parsed = parseProject(serializeProject(project));
  assert.deepEqual(parsed.project.regionRecipes, [recipe]);
  assert.deepEqual(parseRegionRecipe(JSON.stringify(serializeRegionRecipe(recipe))), recipe);
  assert.throws(() => parseRegionRecipe(serializeWorldPools(createDefaultWorldPools())), /单区域配方/);
  assert.throws(() => normalizeRegionRecipe({...recipe, stripMax:2}), /最多条带/);
});

test('替换单槽并往返整图文件会保留快照、其他槽与桥线', () => {
  const world = createDefaultWorldPools();
  const entry = world.pools[0].entries[0];
  const otherSlots = structuredClone(entry.regions.filter((_, index) => index !== 1));
  const links = structuredClone(entry.regionLinks);
  entry.regions[1].allowedTemplateFamilyIds = ['old'];
  const next = {...recipe, allowedTemplateIds:[]};
  entry.regions[1] = recipeToSlot(next, entry.regions[1]);
  next.allowedTemplateIds.push('edited-after-apply');
  const parsed = parseWorldPools(serializeWorldPools(world));
  assert.equal(parsed.ok, true, parsed.errors.join('; '));
  const result = parsed.worldPools.pools[0].entries[0];
  assert.deepEqual(result.regionLinks, links);
  assert.deepEqual(result.regions.filter((_, index) => index !== 1), otherSlots);
  assert.equal(result.regions[1].recipeRevision, 1);
  assert.equal(result.regions[1].patternLibraryId, 'Suburb');
  assert.deepEqual(result.regions[1].allowedTemplateIds, []);
  assert.equal(Object.hasOwn(result.regions[1], 'allowedTemplateFamilyIds'), false);
});

const templates = createDefaultStripTemplates().map(t => ({...t, regionIds:[]}));
const normal = templates.filter(t => t.role === 'normal');
const bridges = templates.filter(t => t.role === 'bridge');

test('普通区预览使用本库且提供可接桥的位置', () => {
  const map = generateRegionPreview({recipe, stripTemplates:normal, seed:'RECIPE-PORTS'});
  assert.equal(map.spawn, null);
  assert.ok(map.strips.some(strip => strip.cells.length) && map.ports.length);
  assert.ok(map.strips.every(s => s.role !== 'bridge'));
});

test('独立库提供两端普通条带，组装库只需提供桥', () => {
  const city = {...recipe, id:'city', name:'城市', patternLibraryId:'City', regionTypeId:'city_1'};
  const profile = {regions:[recipeToSlot(city), recipeToSlot(recipe)], regionLinks:[[0,1]], spawnRegionSlot:0};
  const regionLibraries = new Map([['City', normal], ['Suburb', normal]]);
  const generate = () => generateFloorMap({profile, stripTemplates:bridges, regionLibraries, seed:'TWO-LIBRARIES'});
  const map = generate();
  assert.ok(map.spawn);
  assert.equal(map.strips.filter(s => s.role === 'bridge').length, 1);
  regionLibraries.delete('Suburb');
  assert.throws(generate, /Suburb/);
});
