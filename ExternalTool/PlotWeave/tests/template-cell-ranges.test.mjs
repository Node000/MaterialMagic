import test from 'node:test';
import assert from 'node:assert/strict';
import { DEFAULT_CELL_TYPES } from '../src/core/constants.js';
import { RNG } from '../src/core/rng.js';
import {
  normalizeStripTemplate,
  parseTemplateLibrary,
  serializeTemplateLibrary,
  validateStripTemplate,
} from '../src/core/strip-templates.js';
import {
  computeTemplateCellRangeCapacity,
  rollConstrainedStripCellTypes,
  templateCellRangeViolations,
  validateTemplateCellRanges,
} from '../src/core/template-cell-ranges.js';
import { planCellGuarantees } from '../src/core/cell-guarantees.js';
import { countRangeCells, planRangePatches, rangeViolations } from '../src/core/cell-range-planner.js';

function makeFuzzyTemplate(cellRanges) {
  const pool = [
    { type: 'empty', weight: 1 },
    { type: 'combat', weight: 3 },
    { type: 'elite', weight: 1 },
    { type: 'reward', weight: 1 },
    { type: 'event', weight: 1 },
  ];
  return normalizeStripTemplate({
    id: 'tpl_fuzzy5',
    name: '五格模糊条带',
    role: 'normal',
    cells: [
      { rx: 0, ry: 0, type: 'empty', typePool: pool },
      { rx: 1, ry: 0, type: 'combat', typePool: pool },
      { rx: 2, ry: 0, type: 'empty', typePool: pool },
      { rx: 3, ry: 0, type: 'combat', typePool: pool },
      { rx: 4, ry: 0, type: 'empty', typePool: pool },
    ],
    cellRanges,
  }, DEFAULT_CELL_TYPES);
}

test('单模板 cellRanges 序列化往返与静态可行性校验', () => {
  const tpl = makeFuzzyTemplate({
    battle: { min: 1, max: 2 },
    elite: { min: null, max: 1 },
    empty: { min: 1, max: 2 },
  });
  const check = validateStripTemplate(tpl, DEFAULT_CELL_TYPES);
  assert.equal(check.ok, true, check.errors.map((e) => e.message).join('; '));

  const json = serializeTemplateLibrary({ cellTypes: DEFAULT_CELL_TYPES, stripTemplates: [tpl] });
  const parsed = parseTemplateLibrary(json);
  assert.equal(parsed.ok, true, parsed.errors.join('; '));
  assert.deepEqual(parsed.stripTemplates[0].cellRanges, {
    battle: { min: 1, max: 2 },
    elite: { min: null, max: 1 },
    empty: { min: 1, max: 2 },
  });

  // 联合无解（5 格却要求 battle>=3 且 reward>=3）必须在保存期拦截
  const impossible = makeFuzzyTemplate({ battle: { min: 3 }, reward: { min: 3 } });
  const badCheck = validateStripTemplate(impossible, DEFAULT_CELL_TYPES);
  assert.equal(badCheck.ok, false);
  assert.ok(badCheck.errors.some((e) => e.code === 'template.cellRanges.infeasible'));

  // 固定格超过上限必须拦截
  const fixedCombat = normalizeStripTemplate({
    id: 'tpl_fixed',
    name: '固定双战',
    role: 'normal',
    cells: [
      { rx: 0, ry: 0, type: 'combat' },
      { rx: 1, ry: 0, type: 'combat' },
      { rx: 2, ry: 0, type: 'empty' },
      { rx: 3, ry: 0, type: 'empty' },
    ],
    cellRanges: { battle: { max: 1 } },
  }, DEFAULT_CELL_TYPES);
  assert.equal(validateStripTemplate(fixedCombat, DEFAULT_CELL_TYPES).ok, false);

  const cap = computeTemplateCellRangeCapacity(tpl.cells, DEFAULT_CELL_TYPES);
  assert.equal(cap.battle.fixed, 0);
  assert.equal(cap.battle.possible, 5);
  assert.equal(cap.battle.inPool, true);
});

test('单条带受限加权抽样在多种子下 100% 满足单模板上下限', () => {
  const tpl = makeFuzzyTemplate({
    battle: { min: 1, max: 2 },
    elite: { max: 1 },
    empty: { max: 2 },
  });
  for (let i = 1; i <= 40; i += 1) {
    const rng = new RNG(`SEED-${i}`);
    const types = rollConstrainedStripCellTypes(tpl.cells, tpl.cellRanges, rng);
    const cells = types.map((type) => ({ type, postProcessed: false }));
    assert.deepEqual(templateCellRangeViolations(cells, tpl.cellRanges), [], `seed ${i} violated: ${types.join(',')}`);
  }
});

test('分层最大流同时满足区域上下限与单模板上下限，防止战斗扎堆在单条带', () => {
  const pool = ['combat', 'elite', 'empty', 'event', 'reward'];
  const sRanges = new Map([
    ['s0', { battle: { min: 1, max: 1 }, elite: { max: 1 } }],
    ['s1', { battle: { min: 1, max: 1 }, elite: { max: 1 } }],
  ]);
  // 初始抽样：s0 扎堆了 3 场战斗，s1 全空；区域要求 battle=2, elite=1
  const snapshot = [
    { region: 0, stripId: 's0', type: 'combat', allowed: pool },
    { region: 0, stripId: 's0', type: 'combat', allowed: pool },
    { region: 0, stripId: 's0', type: 'elite', allowed: pool },
    { region: 0, stripId: 's1', type: 'empty', allowed: pool },
    { region: 0, stripId: 's1', type: 'empty', allowed: pool },
    { region: 0, stripId: 's1', type: 'empty', allowed: pool },
  ];
  const regionRanges = { battle: { min: 2, max: 2 }, elite: { min: 1, max: 1 } };
  const patches = planRangePatches(snapshot, 0, regionRanges, sRanges);
  for (const p of patches) snapshot[p.index].type = p.type;

  assert.deepEqual(rangeViolations(countRangeCells(snapshot), regionRanges), []);
  for (const sid of ['s0', 's1']) {
    const sc = snapshot.filter((c) => c.stripId === sid);
    assert.deepEqual(templateCellRangeViolations(sc, sRanges.get(sid)), []);
  }
});

test('商店/休整保底尊重单模板上限，后处理注入格豁免单模板下限', () => {
  const sRanges = new Map([
    ['s0', { shop: { max: 0 } }],
    ['s1', { shop: { max: 1 } }],
  ]);
  const cells = [
    { x: 0, y: 0, region: 0, stripId: 's0', type: 'empty', rolledType: 'empty', normal: true, allowed: ['empty', 'shop'] },
    { x: 5, y: 0, region: 0, stripId: 's1', type: 'empty', rolledType: 'empty', normal: true, allowed: ['empty', 'shop'] },
  ];
  const plan = planCellGuarantees(cells, 1, { shopMin: 1 }, [], sRanges);
  assert.equal(plan.patches.length, 1);
  assert.equal(plan.patches[0].index, 1, 's0 禁止商店，保底必须落到 s1');

  // 后处理注入（如传送格）标记 postProcessed 后，豁免导致的下限缺口，但仍严格检查上限
  const ranges = { battle: { min: 1, max: 1 } };
  assert.deepEqual(templateCellRangeViolations([
    { type: 'teleport', postProcessed: true },
    { type: 'empty', postProcessed: false },
  ], ranges), []);
  assert.equal(templateCellRangeViolations([
    { type: 'teleport', postProcessed: true },
    { type: 'combat', postProcessed: false },
    { type: 'combat', postProcessed: false },
  ], ranges).length, 1);
  assert.equal(validateTemplateCellRanges([{ type: 'combat' }], { bogus: { min: 1 } }, DEFAULT_CELL_TYPES).length, 1);
});
