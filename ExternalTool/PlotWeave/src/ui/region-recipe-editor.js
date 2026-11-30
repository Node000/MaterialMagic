import { normalizeRegionRecipe, parseRegionRecipe, serializeRegionRecipe } from '../core/region-recipes.js';
import { generateRegionPreview } from '../core/floor-generator.js';
import { DEFAULT_CELL_TYPES, DUNGEON_REGION_PRESETS } from '../core/constants.js';
import { h, mount, downloadText, pickFile } from './dom.js';
import { loadRecipeLibrary, openRegionTemplatePicker } from './region-template-picker.js';
import { toast } from './modals.js';

import { REGION_CELL_LABELS } from '../core/region-cell-ranges.js';

const CELL_RANGE_TYPES = Object.entries(REGION_CELL_LABELS);

const field = (name, input) => h('label', { class: 'mini-field' }, h('span', null, name), input);
const group = (title, ...items) => h('fieldset', { class: 'recipe-group' }, h('legend', null, title), ...items);
const action = (text, fn, primary = false) => h('button', { type: 'button', class: `btn${primary ? ' primary' : ''}`, onclick: async () => { try { await fn(); } catch (e) { toast(e.message, { type: 'error' }); } } }, text);
const select = (options, value, change) => {
  const el = h('select', { class: 'select', onchange: () => change(el.value) }, options.map(([id, name]) => h('option', { value: id }, name)));
  el.value = value;
  return el;
};
import { FloorCanvas } from './floor-canvas.js';

export class RegionRecipeEditor {
  constructor(root, {store, listPatterns}) {
    Object.assign(this, {root, store, listPatterns, patterns: [], seed: '1', libraries: new Map(), libraryHashes: new Map()});
    root.classList.add('recipe-workspace');
    this.reset();
  }
  get recipes() { return this.store.project.regionRecipes || []; }
  reset() { this.open(this.recipes[0]); }
  open(recipe, imported = false) {
    let i=1; while (this.recipes.some(r => r.id === `region_${i}`)) i++;
    this.draft = normalizeRegionRecipe(recipe || {id:`region_${i}`, name:`区域 ${i}`, patternLibraryId:this.patterns[0]?.id || 'Main', regionTypeId:'city_1'});
    this.original = imported ? this.recipes.find(r => r.id === recipe.id) : recipe;
    this.baseline = JSON.stringify(this.original);
    this.dirty = imported;
    this.map = null;
    this.paint();
  }
  invalidateLibrary(id) {
    if (!id) { this.libraries.clear(); this.libraryHashes.clear(); }
    else { this.libraries.delete(id); this.libraryHashes.delete(id); }
  }
  async refresh({reset = false, fetchCatalog = true} = {}) {
    if (reset) { this.libraries.clear(); this.libraryHashes.clear(); this.patterns=[]; this.reset(); }
    if (!fetchCatalog) return;
    try {
      const next = (await this.listPatterns()).patterns || [];
      const activeId = this.draft?.patternLibraryId;
      let activeInvalidated = false;
      for (const p of next) {
        if (this.libraryHashes.has(p.id) && this.libraryHashes.get(p.id) !== p.sha256) {
          this.libraries.delete(p.id);
          if (p.id === activeId) activeInvalidated = true;
        }
        this.libraryHashes.set(p.id, p.sha256);
      }
      this.patterns = next;
      this.catalogError = '';
      if (activeId && this.patterns.some(p => p.id === activeId) && (activeInvalidated || !this.libraries.has(activeId))) {
        await this.library().catch(() => {});
      }
    }
    catch (err) { this.catalogError=err.message; }
    this.render();
  }
  render() {
    if (!this.dirty && this.original && this.baseline !== JSON.stringify(this.recipes.find(r => r.id === this.original.id))) return this.open(this.recipes.find(r => r.id === this.original.id) || this.recipes[0]);
    this.paint();
  }
  change() { this.dirty=true; this.map=null; this.state.textContent='草稿未保存'; this.drawPreview(); }
  save() {
    const recipe = normalizeRegionRecipe(this.draft);
    const old = this.recipes.find(r => r.id === recipe.id);
    if (old && old.id !== this.original?.id) throw Error('配方 ID 已被使用。');
    if (this.original && this.baseline !== JSON.stringify(this.recipes.find(r => r.id === this.original.id))) throw Error('工程中的配方已变更，请重新选择配方或导出此草稿。');
    if (old && this.dirty) recipe.revision=Math.max(recipe.revision, old.revision+1);
    this.store.commitProject(project => {
      const recipes = project.regionRecipes ??= [];
      const index=recipes.findIndex(r => r.id === this.original?.id);
      if (index<0) recipes.push(recipe); else recipes[index]=recipe;
    }, {label:'保存区域配方'});
    this.open(recipe); toast('区域配方已保存到工程。');
  }
  async library() {
    const id=this.draft.patternLibraryId;
    if (!this.libraries.has(id)) this.libraries.set(id, await loadRecipeLibrary(id));
    return this.libraries.get(id);
  }
  async preview(start) {
    const draft=this.draft, recipe=normalizeRegionRecipe(draft), snapshot=JSON.stringify(draft), seed=this.seed;
    if (!seed.trim()) throw Error('请输入预览种子。');
    const lib=await this.library();
    if (draft!==this.draft || snapshot!==JSON.stringify(draft) || seed!==this.seed) return;
    this.map=generateRegionPreview({recipe, stripTemplates:lib.stripTemplates, cellTypes:lib.cellTypes || DEFAULT_CELL_TYPES, seed, isStartRegion:start});
    this.paint();
  }
  drawPreview() {
    const m=this.map;
    if (!m) {
      mount(this.output, h('p', {class:'field-hint'}, '选择预览角色，查看当前草稿的区域形状与外接口。'));
      return;
    }
    if (!this.canvas) {
      const surface = h('canvas', {'aria-label':'区域地图，滚轮缩放，拖动平移'});
      const hoverCard = h('div', {class:'hover-card', hidden:true});
      this.canvasHost = h('div', {class:'canvas-host recipe-map-canvas'}, surface, hoverCard);
      this.canvas = new FloorCanvas({canvas:surface, host:this.canvasHost, hoverCard,
        getMap:() => this.map,
        getCellTypes:() => this.libraries.get(this.draft.patternLibraryId)?.cellTypes || DEFAULT_CELL_TYPES,
        getSelectedStripId:() => this.selectedStripId,
        onSelectStrip:id => { this.selectedStripId = id; },
      });
    }
    const types = m.stats?.cellTypeCounts;
    const counts = types && {...types, battle:(types.combat ?? 0) + (types.elite ?? 0)};
    const countLabels = [['shop','商店'], ['rest','休整'], ...CELL_RANGE_TYPES];
    mount(this.output,
      m.errors?.length ? h('section',{role:'alert'}, h('strong',null,'区域预览未通过校验'), h('ul',null,m.errors.map(e=>h('li',null,e?.message || String(e))))) : null,
      this.canvasHost, h('p',null,`${m.spawn?'出生区域':'普通区域'} · ${m.strips.length} 条带 · ${(m.ports || []).length} 个外接口（圆点） · 种子 ${this.seed}`),
      counts && h('p', null, `本次实际计数：${countLabels.map(([key,label]) => `${label} ${counts[key] ?? 0}`).join(' · ')}`),
      (m.warnings || []).map(w => h('p', {class:'field-hint'}, w.message || String(w))));
    requestAnimationFrame(() => {
      if (this.map !== m || !this.canvasHost.isConnected) return;
      this.canvas.resize();
      if (this.displayedMap !== m && this.canvasHost.clientWidth) {
        this.displayedMap = m;
        this.selectedStripId = null;
        this.canvas.fit();
        if (this.canvas.view.scale < 24) this.canvas.zoomBy(24 / this.canvas.view.scale);
      }
    });
  }
  importText(text) { this.open(parseRegionRecipe(text), true); }
  paint() {
    const d=this.draft;
    const input=(obj,key,label,type='text',attrs={}) => field(label,h('input',{class:'input',type,value:obj[key] ?? '',...attrs,oninput:e=>{ obj[key]=type==='number' ? (e.target.value==='' ? null : e.target.valueAsNumber) : e.target.value; this.change(); }, ...(key==='regionTypeId'?{onchange:()=>this.paint()}: {})}));
    const num=(obj,key,label,attrs={})=>input(obj,key,label,'number',attrs);
    const rangeInput=(key,bound,label) => field(label,h('input',{
      class:'input',type:'number',min:0,step:1,placeholder:'不限',value:d.cellRanges?.[key]?.[bound] ?? '',
      oninput:({target})=>{
        if (target.value !== '' || target.validity.badInput) {
          ((d.cellRanges ??= {})[key] ??= {})[bound] = target.valueAsNumber;
        } else if (d.cellRanges?.[key]) {
          delete d.cellRanges[key][bound];
          if (!Object.keys(d.cellRanges[key]).length) delete d.cellRanges[key];
          if (!Object.keys(d.cellRanges).length) delete d.cellRanges;
        }
        this.change();
      },
    }));
    const applyFirstPreset=()=>{
      d.guarantees.shopMin=1;
      d.guarantees.restMin=0;
      d.cellRanges={reward:{min:1}};
      this.change(); this.paint();
    };
    const check=(key,label)=>field(label,h('input',{type:'checkbox',checked:d.topology[key],onchange:e=>{d.topology[key]=e.target.checked;this.change();}}));
    const libraryIds=[...new Set([d.patternLibraryId,...this.patterns.map(p=>p.id)])];
    const library=this.libraries.get(d.patternLibraryId);
    const picker=h('div',{class:'recipe-picker'});
    if (library) {
      const bridgeIds = new Set(library.stripTemplates.filter(t => t.role === 'bridge').map(t => t.id));
      const region = {...d, allowedTemplateIds: d.allowedTemplateIds?.filter(id => !bridgeIds.has(id))};
      const regionLibrary = {...library, stripTemplates: library.stripTemplates.filter(t => t.role !== 'bridge')};
      openRegionTemplatePicker({host:picker, entry:{regions:[region]}, index:0, slot:d.name, library:regionLibrary, onApply:ids=>{
        delete d.allowedTemplateFamilyIds;
        if (ids === undefined) delete d.allowedTemplateIds; else d.allowedTemplateIds=ids;
        this.change();
      }});
    }
    const text=()=>JSON.stringify(serializeRegionRecipe(d),null,2);
    const mayReplace=()=>!this.dirty || window.confirm('放弃当前未保存的配方修改？');
    const librarySelect=select(libraryIds.map(id=>[id,id]),d.patternLibraryId,async id=>{
      if (id === d.patternLibraryId) return;
      d.patternLibraryId = id;
      try {
        const nextLib = await this.library();
        if (Array.isArray(d.allowedTemplateIds)) {
          const valid = new Set((nextLib.stripTemplates || []).map(t => t.id));
          const kept = d.allowedTemplateIds.filter(tid => valid.has(tid));
          const dropped = d.allowedTemplateIds.length - kept.length;
          d.allowedTemplateIds = kept;
          if (dropped > 0) toast(`已切换到「${id}」，保留 ${kept.length} 个同名条带，移除了 ${dropped} 个新库中不存在的条带。`, { type: 'info' });
        }
      } catch (err) {
        toast(err.message, { type: 'error' });
      }
      this.change(); this.paint();
    });
    const regionTypes=new Set([...DUNGEON_REGION_PRESETS.map(r=>r.id), ...(this.patterns.find(p=>p.id===d.patternLibraryId)?.regionTypeIds || [])]);
    this.state=h('span',{class:'field-hint',role:'status'},this.dirty?'草稿未保存':this.original?`工程版本 ${d.revision}`:'新配方草稿');
    this.output=h('div',{class:'recipe-output'}); this.drawPreview();
    const url=new URL(location.href);url.searchParams.set('legacyPools','1');
    mount(this.root,
      h('aside',{class:'recipe-panel'},h('h2',null,'区域配方'), this.state,
        field('工程中的配方',select([['','新配方'],...this.recipes.map(r=>[r.id,`${r.name} · v${r.revision}`])],this.original?.id || '',id=>{if(mayReplace())this.open(this.recipes.find(r=>r.id===id));else this.paint();})),
        h('div',{class:'recipe-actions'},action('新建',()=>{if(mayReplace())this.open();}),action('保存到工程',()=>this.save(),true)),
        group('配方交换',action('复制配方',async()=>{await navigator.clipboard.writeText(text());toast('已复制区域配方。');}),action('粘贴配方',async()=>{if(mayReplace())this.importText(await navigator.clipboard.readText());}),action('导入文件',async()=>{const f=await pickFile();if(f && mayReplace())this.importText(await f.text());}),action('导出文件',()=>downloadText(`${d.id}.region-recipe.json`,text()))),
        h('a',{href:url.href,target:'_blank',rel:'noopener'},'打开旧版地图生成池 ↗')),
      h('section',{class:'recipe-panel'},h('h2',null,'配方设置'),group('区域',input(d,'name','名称'),input(d,'id','配方 ID','text',{readOnly:!!this.original}),field('模板库',librarySelect),action('加载模板库',async()=>{await this.library();this.paint();}),this.catalogError && h('p',{class:'field-hint'},this.catalogError),input(d,'regionTypeId','区域类型','text',{list:'recipe-region-types'}),h('datalist',{id:'recipe-region-types'},[...regionTypes].map(value=>h('option',{value})))),
        group('条带与环路',num(d,'stripMin','最少条带'),num(d,'stripMax','最多条带'),num(d,'maxNoLoop','最多末端'),num(d.topology,'minLoopsPerRegion','最少环路'),num(d.topology,'minCycleLength','最短环长'),num(d.topology,'extraLoopChance','额外成环概率',{step:.05}),num(d.topology,'looseness','疏松度',{step:.05}),check('allowCrossing','允许交叉'),num(d.topology,'crossChance','交叉概率',{step:.05}),check('localClustering','局部聚集'),field('环路留白',select([['legacy','现有'],['balanced','均衡'],['spacious','舒展']],d.ringSpacing,v=>{d.ringSpacing=v;this.change();}))),
        group('预算和保底',num(d.budget,'resourceMin','资源下限'),num(d.budget,'resourceMax','资源上限'),num(d.budget,'difficultyMin','难度下限'),num(d.budget,'difficultyMax','难度上限'),num(d.guarantees,'shopMin','商店保底'),num(d.guarantees,'restMin','休息点保底')),
        group('区域格数范围',h('p',{class:'field-hint recipe-wide'},'留空表示不限；最多填 0 表示不允许出现。'),
          CELL_RANGE_TYPES.map(([key,label])=>h('div',{class:'recipe-range-row'},rangeInput(key,'min',`${label}最少`),rangeInput(key,'max',`${label}最多`))),
          h('p',{class:'field-hint recipe-wide'},'第一版测试预设：商店和奖励各至少 1 格；取消休整保底，清空其余格数范围。只修改草稿。'),
          action('应用第一版测试预设',applyFirstPreset))),
      h('section',{class:'recipe-panel'},h('h2',null,'浏览器预览'),field('种子',h('input',{class:'input',value:this.seed,oninput:e=>{this.seed=e.target.value;this.map=null;this.drawPreview();}})),h('div',{class:'recipe-actions'},action('普通区域预览',()=>this.preview(false),true),action('出生区域预览',()=>this.preview(true))),this.output,h('h3',null,'区域内可用条带'),h('p',{class:'field-hint'},'这里只选择区域内部的普通条带与出生条带。连接不同区域的桥接条带在完整地图中选择。'),library?picker:h('p',{class:'field-hint'},'加载模板库以选择可用条带。')));
  }
}
