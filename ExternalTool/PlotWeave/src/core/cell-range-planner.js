// Assign only legal pool alternatives. Start with the original rolls; repair the
// flow imbalance at quota boundaries, so already-valid regions need no patches.
import { REGION_CELL_LABELS } from './region-cell-ranges.js';
const keys = Object.keys(REGION_CELL_LABELS);
const category = type => type === 'combat' ? 'battle' : keys.includes(type) && type !== 'battle' ? type : 'other';
const protectedTypes = new Set(['spawn', 'teleport', 'shop', 'rest']);

export function countRangeCells(cells) {
  const counts = {battle: 0, elite: 0, reward: 0, event: 0};
  for (const {type} of cells) {
    const key = category(type);
    if (key !== 'other') counts[key]++;
    if (key === 'elite') counts.battle++;
  }
  return counts;
}

export function rangeViolations(counts, ranges) {
  return keys.filter(k => counts[k] < (ranges?.[k]?.min ?? 0) || counts[k] > (ranges?.[k]?.max ?? Infinity));
}

export function planRangePatches(snapshot, slot, ranges) {
  const cells = snapshot.map((cell,index) => ({...cell,index})).filter(c => c.region === slot);
  const counts = countRangeCells(cells);
  if (!rangeViolations(counts, ranges).length) return [];
  const graph = [], balance = [];
  const node = () => { graph.push([]); balance.push(0); return graph.length - 1; };
  const sink = node(), start = node(), end = node();
  const bins = Object.fromEntries([...keys,'other'].map(k => [k,node()]));
  // A residual edge stores how much its current flow can increase or decrease.
  const edge = (from,to,forward,reverse = 0) => {
    const a = {to, cap: forward, rev: graph[to].length};
    const b = {to: from, cap: reverse, rev: graph[from].length};
    graph[from].push(a); graph[to].push(b);
    return b;
  };
  const choices = [];
  for (const cell of cells) {
    if (cell.locked || protectedTypes.has(cell.type) || !cell.allowed?.includes(cell.type)) continue;
    const byBin = new Map([[category(cell.type), cell.type]]);
    for (const type of cell.allowed) if (!protectedTypes.has(type) && !byBin.has(category(type))) byBin.set(category(type),type);
    if (byBin.size <= 1) continue;
    const n = node();
    for (const [k,type] of byBin) {
      const current = type === cell.type;
      const flow = edge(n,bins[k],current ? 0 : 1,current ? 1 : 0);
      if (!current) choices.push({index:cell.index,type,flow});
    }
  }
  // Elite passes through both its own bound and the combined battle bound.
  for (const k of keys) {
    const from = bins[k], to = k === 'elite' ? bins.battle : sink;
    // Limit solver capacities to the physical number of cells, even for an
    // impossible authored minimum; validation still uses the original bound.
    const lo = Math.min(cells.length, ranges?.[k]?.min ?? 0);
    const hi = Math.min(cells.length, ranges?.[k]?.max ?? cells.length);
    const initial = Math.max(lo, Math.min(hi, counts[k]));
    edge(from,to,hi-initial,initial-lo);
    balance[from] += counts[k]-initial; balance[to] -= counts[k]-initial;
  }
  const other = cells.length - counts.battle - counts.reward - counts.event;
  edge(bins.other,sink,cells.length-other,other);
  for (let i=0; i<balance.length; i++) {
    if (balance[i]>0) edge(start,i,balance[i]);
    if (balance[i]<0) edge(i,end,-balance[i]);
  }
  // Each augmenting path may reassign several competing cells. If infeasible,
  // apply the feasible repairs only; the validator reports remaining gaps.
  for (;;) {
    const path = new Map([[start,null]]), queue = [start];
    for (let i=0; i<queue.length && !path.has(end); i++) {
      const from = queue[i];
      for (const e of graph[from]) if (e.cap > 0 && !path.has(e.to)) {
        path.set(e.to,{from,e}); queue.push(e.to);
      }
    }
    if (!path.has(end)) break;
    let amount = Infinity;
    for (let p=path.get(end); p; p=path.get(p.from)) amount = Math.min(amount,p.e.cap);
    for (let p=path.get(end); p; p=path.get(p.from)) {
      p.e.cap -= amount; graph[p.e.to][p.e.rev].cap += amount;
    }
  }
  return choices.filter(c => c.flow.cap > 0).map(({index,type}) => ({index,type,reason:'cell-range'}));
}
