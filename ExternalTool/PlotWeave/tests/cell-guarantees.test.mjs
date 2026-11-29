import test from 'node:test';
import assert from 'node:assert/strict';
import { planCellGuarantees } from '../src/core/cell-guarantees.js';

import { readFileSync } from 'node:fs';
const fixture = JSON.parse(readFileSync(new URL('./fixtures/guarantees.json', import.meta.url), 'utf8'));
for (const t of fixture.cases) test(t.name, () => {
  const cells = t.cells.map(c => ({...c, stripId:c.strip, normal:true, allowed:c.pool, rolledType:c.rolled}));
  const plan = planCellGuarantees(cells, t.regionCount, t.guarantees);
  assert.deepEqual(plan.patches.map(p => [cells[p.index].x,cells[p.index].y,p.type]).sort(), [...t.expected].sort());
  assert.deepEqual(plan.shortfalls.map(s => [s.region,s.type,s.count]).sort(), [...(t.missing || [])].sort());
});

const cell = (x,type,allowed=[],extra={}) => ({x,y:0,type,allowed,region:0,stripId:x,normal:true,rolledType:type,...extra});

test('reassign flexible legal slot rather than consuming a fixed reward', () => {
  const cells=[cell(0,'empty',['empty','shop','rest']),cell(1,'event',['event','shop']),cell(2,'reward')];
  assert.deepEqual(planCellGuarantees(cells,1,{shopMin:1,restMin:1}),{patches:[{index:1,type:'shop',reason:'template'},{index:0,type:'rest',reason:'empty-room'}],shortfalls:[]});
});
test('prefer different rolled-empty rooms; fixed empty and cleared cells do not confer priority', () => {
  const pool=['empty','rest','combat'];
  const cells=[cell(-2,'empty'),cell(-1,'empty',pool,{rolledType:'combat'}),cell(1,'empty',pool),cell(20,'empty',pool,{stripId:1}),cell(3,'empty',pool)];
  assert.deepEqual(planCellGuarantees(cells,1,{restMin:2}).patches.map(p=>[p.index,p.reason]),[[2,'empty-room'],[4,'empty-room']]);
});
test('strict fallback tiers ignore locks and unknown types', () => {
  const cells=['empty','combat','event','reward','quest','reward'].map((t,i)=>cell(i,t,[],{locked:i===3}));
  for (let n=1;n<=4;n++) assert.deepEqual(planCellGuarantees(cells,1,{shopMin:n}).patches.map(p=>p.index).sort(),[5,2,1,0].slice(0,n).sort());
});
test('impossible local quota still permits global fulfillment elsewhere',()=>{
  const cells=[cell(0,'reward',[],{region:1}),cell(1,'reward',[],{region:1})];
  const plan=planCellGuarantees(cells,2,{perRegionShopMin:1,shopMin:2});
  assert.equal(plan.patches.length,2);
  assert.deepEqual(plan.shortfalls,[{region:0,type:'shop',count:1}]);
});
test('natural facilities satisfy quotas and all-locked map reports both missing scopes',()=>{
  assert.deepEqual(planCellGuarantees([cell(0,'rest')],1,{perRegionRestMin:1,restMin:1}),{patches:[],shortfalls:[]});
  assert.deepEqual(planCellGuarantees([cell(0,'empty',['empty','rest'],{locked:true})],1,{perRegionRestMin:1,restMin:1}),{patches:[],shortfalls:[{region:0,type:'rest',count:1},{region:-1,type:'rest',count:1}]});
});
