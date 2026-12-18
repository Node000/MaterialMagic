// Read-only project checks. Keep the input list explicit so backups and local settings stay out.
import { readFileSync, readdirSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { spawnSync } from 'node:child_process';

process.chdir(fileURLToPath(new URL('../', import.meta.url)));
const [mode = 'all', query] = process.argv.slice(2);
if (!['all', 'content', 'map', 'index', 'find'].includes(mode) || (mode === 'find' && !query)) {
  console.error('node Tools/check.mjs [all|content|map|index|find <ID或类名>]');
  process.exit(2);
}
const read = path => readFileSync(path, 'utf8').replace(/^\uFEFF/, '');
const json = path => JSON.parse(read(path));
const data = 'Assets/Resources/Data/';
const config = 'Assets/Resources/Config/';
const files = (dir, suffix) => readdirSync(dir).filter(f => f.endsWith(suffix)).sort().map(f => dir + f);
const errors = [], warnings = [];

function enemies() {
  const rows = new Map();
  for (const file of files(data + 'Enemies/', '.json')) {
    const row = json(file);
    if (rows.has(row.numericId)) errors.push(file + ' 敌人 JSON ID 重复');
    rows.set(row.numericId, { ...row, source: file });
  }
  // Only linked definitions override JSON. This reads the current Unity text serialization layout.
  const assets = new Map(files(config + 'Enemies/', '.asset').map(path =>
    [read(path + '.meta').match(/^guid: (\w+)/m)?.[1], path]));
  const db = read(config + 'GameContentDatabase.asset');
  const refs = db.match(/^  enemies:\s*\r?\n((?:  - [^\n]+\n?)+)/m)?.[1];
  if (!refs) throw Error('无法解析 GameContentDatabase.enemies，请核对序列化格式');
  for (const line of refs.trim().split('\n')) {
    const source = assets.get(line.match(/guid: (\w+)/)?.[1]);
    if (!source) { errors.push('无法定位敌人 Definition ' + line); continue; }
    const text = read(source);
    const field = key => text.match(new RegExp('^    ' + key + ':[ \\t]*(.*)$', 'm'))?.[1].trim();
    const numericId = Number(field('numericId'));
    const old = rows.get(numericId);
    if (old?.source.endsWith('.asset')) errors.push(source + ' 敌人 Definition ID 重复');
    rows.set(numericId, { numericId, string_id: field('string_id'), nameKey: field('nameKey'),
      source, overriddenJson: old?.source });
  }
  return [...rows.values()];
}

function registrations(factory) {
  const code = read(factory).replace(/\/\*[\s\S]*?\*\/|\/\/[^\n]*/g, '');
  const result = new Map();
  // Adjacent numeric cases can share an implementation.
  for (const [, labels, model] of code.matchAll(/((?:case\s+(?:nameof\(\w+\)|\d+)\s*:\s*)+)return\s+[^;]*?\bnew\s+(\w+)\s*\(/g)) {
    for (const [, name, id] of labels.matchAll(/case\s+(?:nameof\((\w+)\)|(\d+))/g))
      result.set(name ?? Number(id), model);
  }
  return result;
}

function content() {
  const index = [];
  const suffixes = read('Assets/Scripts/Data/LocalizationSystem.cs')
    .match(/SupplementalLanguageTables\s*=\s*\{([^}]+)\}/)[1].match(/_\w+/g);
  const keys = new Map(['zh-CN', 'en-US'].map(lang => [lang, new Set(['', ...suffixes].flatMap(s =>
    json(data + 'Localization/' + lang + s + '.json').items.filter(i => i.text?.trim()).map(i => i.key)))]));
  for (const [kind, folder] of [['Magic', 'Magics'], ['Relic', 'Relics'], ['Enemy', 'Enemies']]) {
    const dir = 'Assets/Scripts/' + folder + '/';
    const factory = dir + kind + 'Factory.cs';
    const models = registrations(factory);
    const paths = new Map();
    for (const file of files(dir, '.cs'))
      for (const [, name] of read(file).matchAll(/\bclass\s+(\w+)/g)) paths.set(name, file);
    const source = data + kind + 'Data.json';
    const rows = kind === 'Enemy' ? enemies() : json(source).items.map(item => ({ ...item, source }));
    if (!rows.length) errors.push(kind + ' 数据为空');
    const ids = new Set();
    for (const row of rows) {
      const { numericId, script, nameKey, descriptionKey } = row;
      const id = row.string_id || row.id;
      const tag = kind + '#' + numericId + ' ' + id;
      if (!Number.isInteger(numericId) || numericId <= 0 || !id || ids.has(numericId) || ids.has(id))
        errors.push(tag + ' ID 无效或重复');
      ids.add(numericId);
      ids.add(id);
      const debug = kind === 'Enemy' && numericId === 1003 && id === 'Debug';
      const model = models.get(kind === 'Enemy' ? numericId : script);
      if (!model) (debug ? warnings : errors).push(tag + ' 未找到显式注册 ' + (script ?? ''));
      else if (!paths.has(model) || (kind !== 'Enemy' && model !== script))
        errors.push(tag + ' 请核对实现 ' + model);
      const missing = [];
      if (!debug) for (const [lang, table] of keys) {
        const required = kind === 'Enemy' ? [nameKey] : [nameKey, descriptionKey];
        const absent = required.filter(key => !table.has(key));
        if (absent.length) missing.push(lang + ' ' + absent.map(k => k || '(空键)').join(', '));
      }
      if (missing.length) warnings.push(tag + ' 缺文本 ' + missing.join(' / '));
      index.push({ kind, numericId, id, source: row.source, overriddenJson: row.overriddenJson,
        factory, script, model, file: paths.get(model), nameKey, descriptionKey, missing });
    }
    if (mode !== 'index' && mode !== 'find') console.log(kind, rows.length);
  }
  if (mode === 'index' || mode === 'find') {
    const matches = mode === 'index' ? index : index.filter(row =>
      [row.numericId, row.id, row.script, row.model].some(x => x != null && String(x) === query));
    console.log(JSON.stringify(matches, null, 2));
    if (!matches.length) process.exitCode = 1;
  }
  if (mode === 'content' || mode === 'all')
    for (const message of warnings) console.warn('WARN', message);
  for (const message of errors) console.error('ERROR', message);
  if (errors.length) process.exitCode = 1;
}

if (mode !== 'map') content();
if (mode === 'map' || mode === 'all') {
  const run = spawnSync(process.execPath, ['--test', 'tests/region-cell-ranges.test.mjs'],
    { cwd: 'ExternalTool/PlotWeave', stdio: 'inherit' });
  if (run.error) throw run.error;
  if (run.status !== 0) process.exitCode = 1;
}
