import { h, mount } from './dom.js';
import { renderMiniPolyominoSvg } from './template-editor.js';
import { cellTypeMap, templateMatchesRegion } from '../core/strip-templates.js';

export async function loadRecipeLibrary(id) {
  if (!id) throw Error('请先选择模板库。');
  const response = await fetch(`/api/map-pools/pattern?id=${encodeURIComponent(id)}`, { cache: 'no-store' });
  const library = response.ok && (await response.json()).data;
  if (!Array.isArray(library?.stripTemplates) || !library.stripTemplates.length) throw Error(`无法读取模板库「${id}」。`);
  return library;
}

export function openRegionTemplatePicker({ host, entry, index, slot, library, onApply }) {
  const region = entry.regions[index];
  const templates = library.stripTemplates.filter(t => t.id);
  const colors = cellTypeMap(library.cellTypes);
  const category = t => t.role === 'bridge' ? '桥接' : t.spawnEligible || t.cells?.some(c => c.type === 'spawn') ? '出生' : '普通';
  const defaults = templates.filter(t => t.role === 'bridge' || templateMatchesRegion(t, region.regionTypeId)).map(t => t.id);
  const exact = Array.isArray(region.allowedTemplateIds);
  const families = new Set(region.allowedTemplateFamilyIds || []);
  let custom = exact || Array.isArray(region.allowedTemplateFamilyIds);
  let allowed = new Set(exact ? region.allowedTemplateIds : custom
    ? templates.filter(t => families.has(t.parentTemplateId || t.id)).map(t => t.id) : defaults);
  const known = new Set(templates.map(t => t.id));
  const rows = [...templates, ...[...allowed].filter(id => !known.has(id)).map(id => ({ id, name: '库中已缺失', missing: true }))];
  const status = h('div', { class: 'field-hint', 'aria-live': 'polite' });
  const search = h('input', { class: 'input', type: 'search', placeholder: '搜索模板名称或 ID', 'aria-label': '搜索条带', oninput: render });
  const filter = h('select', { class: 'select', 'aria-label': '条带分类', onchange: render }, ['全部','普通','出生','桥接'].map(x => h('option', { value: x }, x)));
  const reset = h('button', { type: 'button', class: 'btn compact', onclick: () => {
    custom = false;
    allowed = new Set(defaults);
    render();
    onApply(undefined);
  } }, '恢复默认');
  const columns = [false, true].map(enabled => ({ enabled, heading: h('strong'), list: h('div', { class: 'rp-list' }) }));
  function render() {
    const q = search.value.trim().toLowerCase();
    const matches = t => (filter.value === '全部' || filter.value === category(t)) && `${t.name} ${t.id}`.toLowerCase().includes(q);
    status.textContent = `${custom ? '已自定义（新增模板默认禁用）' : '跟随库默认'}，可用 ${allowed.size} 个模板。点击条带即可启用或禁用，只修改此区域。`;
    reset.disabled = !custom;
    for (const { enabled, heading, list } of columns) {
      const visible = rows.filter(t => allowed.has(t.id) === enabled && matches(t));
      heading.textContent = `${enabled ? '可用条带' : '禁用条带'}（${visible.length}）`;
      const scroll = list.scrollTop;
      mount(list, visible.map(t => h('button', {
        type: 'button', class: 'tpl-card', disabled: !enabled && t.missing,
        title: `${enabled ? '禁用' : '启用'}：${t.name || t.id}`, 'aria-pressed': String(enabled),
        onclick: () => {
          if (enabled) allowed.delete(t.id); else allowed.add(t.id);
          custom = true;
          render();
          onApply([...allowed].sort());
        },
      }, renderMiniPolyominoSvg(t.cells, colors, 34), h('span', { class: 'tpl-card-main' }, h('strong', null, t.name || t.id), h('span', { class: 'tpl-card-sub' }, `${t.id} / ${category(t)}`)))),
      !visible.length && h('p', { class: 'field-hint' }, '没有匹配的条带'));
      list.scrollTop = scroll;
    }
  }
  mount(host, h('section', { class: 'region-template-picker', 'aria-label': `区域 ${slot} 可用条带` },
    h('div', { class: 'rp-actions' }, search, filter, reset), status,
    h('div', { class: 'rp-columns' }, columns.map(({ heading, list }) => h('section', null, heading, list)))));
  render();
}
