import { readFileSync, writeFileSync } from 'node:fs';
import { Worker, isMainThread, workerData, parentPort } from 'node:worker_threads';
import { normalizeRegionRecipe } from '../src/core/region-recipes.js';
import { generateRegionPreview } from '../src/core/floor-generator.js';
import { makeFloorFile } from '../src/core/floor-file.js';

const root = new URL('../../../Assets/Resources/Data/Maps/', import.meta.url);
const read = name => JSON.parse(readFileSync(new URL(name + '.json', root), 'utf8'));
const recipe = normalizeRegionRecipe(read('SecondFloor.region-recipes').recipes.find(r => r.id === 'region_1'));
if (recipe.revision !== 12) throw Error('Review the updated residential recipe before replacing the demo maps.');

if (isMainThread) {
  const maps = (await Promise.all(Array.from({length: 6}, (_, workerData) => new Promise((resolve, reject) => {
    const worker = new Worker(new URL(import.meta.url), {workerData});
    worker.once('message', resolve);
    worker.once('error', reject);
  })))).flat().sort((a,b) => Number(a.seed) - Number(b.seed));
  if (!maps.length) throw Error('No valid previews');
  const result = {recipeId: recipe.id, revision: recipe.revision, patternLibraryId: recipe.patternLibraryId, maps};
  writeFileSync(new URL('ResidentialDemo.json', root), JSON.stringify(result, null, 0) + '\n');
  console.log('Exported preview seeds:', maps.map(m => m.seed).join(', '));
} else {
  const {stripTemplates, cellTypes} = read('Patterns/' + recipe.patternLibraryId + '.patterns');
  const maps = [];
  for (let i = 1 + workerData; i <= 24; i += 6) {
    const seed = String(i);
    const map = generateRegionPreview({recipe, stripTemplates, cellTypes, seed, isStartRegion:true});
    if (map.errors.length) throw Error('Invalid preview ' + seed + ': ' + JSON.stringify(map.errors));
    const {kind, schemaVersion, id, spawn, cells, edges} = makeFloorFile(map);
    const degree = new Map();
    const add = key => degree.set(key, (degree.get(key) || 0) + 1);
    for (const {x,y,dir} of edges) {
      add(x + ',' + y);
      add((x + Number(dir === 'E')) + ',' + (y + Number(dir === 'S')));
    }
    if (!cells.some(c => c.type === 'empty' && degree.get(c.x + ',' + c.y) === 1))
      throw Error('No empty boss dead end for seed ' + seed);
    maps.push({seed, stripCount:map.strips.length, kind, schemaVersion, id, spawn, cells, edges});
  }
  parentPort.postMessage(maps);
}
