import {
  mergeRegionRecipeLists,
  normalizeRegionRecipe,
  normalizeRegionRecipeLibrary,
  parseRegionRecipe,
  parseRegionRecipeLibrary,
  serializeRegionRecipe,
  serializeRegionRecipeLibrary,
} from '../core/region-recipes.js';
import { generateRegionPreview } from '../core/floor-generator.js';
import { DEFAULT_CELL_TYPES, DUNGEON_REGION_PRESETS } from '../core/constants.js';
import { h, mount, downloadText, pickFile } from './dom.js';
import { loadRecipeLibrary as fetchPatternLibrary, openRegionTemplatePicker } from './region-template-picker.js';
import { confirmDialog, toast } from './modals.js';

import { REGION_CELL_LABELS } from '../core/region-cell-ranges.js';

const CELL_RANGE_TYPES = Object.entries(REGION_CELL_LABELS);
const REGION_RECIPES_SYNC_META_KEY = 'plotweave:dir-recipes-sync-meta:v1';
const REGION_RECIPES_AUTOSYNC_KEY = 'plotweave:dir-recipes-autosync:v1';

const field = (name, input) => h('label', { class: 'mini-field' }, h('span', null, name), input);
const group = (title, ...items) => h('fieldset', { class: 'recipe-group' }, h('legend', null, title), ...items);
const action = (text, fn, primary = false, extra = {}) => h('button', { type: 'button', class: `btn${primary ? ' primary' : ''}`, ...extra, onclick: async () => { try { await fn(); } catch (e) { toast(e.message, { type: 'error' }); } } }, text);
const select = (options, value, change) => {
  const el = h('select', { class: 'select', onchange: () => change(el.value) }, options.map(([id, name]) => h('option', { value: id }, name)));
  el.value = value;
  return el;
};
import { FloorCanvas } from './floor-canvas.js';

export class RegionRecipeEditor {
  constructor(root, {store, listPatterns, loadRecipeLibrary = null, saveRecipeLibrary = null}) {
    Object.assign(this, {
      root,
      store,
      listPatterns,
      loadRecipeLibrary,
      saveRecipeLibrary,
      patterns: [],
      seed: '1',
      libraries: new Map(),
      libraryHashes: new Map(),
      dirAvailable: false,
      dirExists: false,
      dirSyncing: false,
      dirSaving: false,
      dirPendingUpdate: false,
      dirLibrarySha: null,
      localConflict: false,
      localUnsynced: false,
      latestDiskPayload: null,
      _notifiedDiskSha: null,
    });
    try {
      this.dirAutoSync = localStorage.getItem(REGION_RECIPES_AUTOSYNC_KEY) !== 'false';
    } catch {
      this.dirAutoSync = true;
    }
    root.classList.add('recipe-workspace');
    this.reset();
    this.initDirectoryAutoSync();
  }
  get recipes() { return this.store.project.regionRecipes || []; }
  canonicalFingerprint(list = this.recipes) {
    try {
      return JSON.stringify(normalizeRegionRecipeLibrary(list || []));
    } catch {
      return JSON.stringify(list || []);
    }
  }
  readSyncMeta() {
    try {
      const raw = localStorage.getItem(REGION_RECIPES_SYNC_META_KEY);
      if (!raw) return null;
      const parsed = JSON.parse(raw);
      return parsed && typeof parsed === 'object' ? parsed : null;
    } catch {
      return null;
    }
  }
  writeSyncMeta(sha256, recipes = this.recipes) {
    try {
      localStorage.setItem(REGION_RECIPES_SYNC_META_KEY, JSON.stringify({
        sha256: sha256 || null,
        fingerprint: this.canonicalFingerprint(recipes),
      }));
    } catch {
      /* ignore */
    }
  }
  hasUnsyncedLocalRecipes() {
    if (!this.recipes.length) return false;
    const meta = this.readSyncMeta();
    if (!meta || typeof meta.fingerprint !== 'string') return true;
    return meta.fingerprint !== this.canonicalFingerprint(this.recipes);
  }
  syncFlags() {
    if (!this.dirAvailable) {
      this.localUnsynced = false;
      return;
    }
    this.localUnsynced = this.dirExists ? this.hasUnsyncedLocalRecipes() : this.recipes.length > 0;
  }
  reset() { this.open(this.recipes[0]); }
  open(recipe, imported = false) {
    let i=1; while (this.recipes.some(r => r.id === `region_${i}`)) i++;
    this.draft = normalizeRegionRecipe(recipe || {id:`region_${i}`, name:`区域 ${i}`, patternLibraryId:this.patterns[0]?.id || 'Main', regionTypeId:'city_1'});
    this.original = imported ? this.recipes.find(r => r.id === recipe.id) : recipe;
    this.baseline = JSON.stringify(this.original);
    this.dirty = imported;
    this.map = null;
    this.syncFlags();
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
    if (this.loadRecipeLibrary) await this.pollRecipeLibrary();
    this.render();
  }
  render() {
    this.syncFlags();
    if (!this.dirty && this.original && this.baseline !== JSON.stringify(this.recipes.find(r => r.id === this.original.id))) return this.open(this.recipes.find(r => r.id === this.original.id) || this.recipes[0]);
    this.paint();
  }
  change() { this.dirty=true; this.map=null; if (this.state) this.state.textContent='草稿未保存'; this.drawPreview(); }
  initDirectoryAutoSync() {
    if (typeof window === 'undefined' || !this.loadRecipeLibrary) return;
    if (window.location?.protocol === 'file:') return;
    void this.pollRecipeLibrary({ initial: true });
    this._dirPollTimer = window.setInterval(() => {
      if (document.visibilityState === 'visible') void this.pollRecipeLibrary();
    }, 5000);
    window.addEventListener('focus', () => { void this.pollRecipeLibrary(); });
    document.addEventListener('visibilitychange', () => {
      if (document.visibilityState === 'visible') void this.pollRecipeLibrary();
    });
  }
  async pollRecipeLibrary({ initial = false, forceSync = false } = {}) {
    if (this.dirSyncing || this.dirSaving || !this.loadRecipeLibrary) return;
    const prevKey = `${this.dirAvailable}:${this.dirExists}:${this.dirPendingUpdate}:${this.localConflict}:${this.localUnsynced}:${this.dirLibrarySha}`;
    try {
      const payload = await this.loadRecipeLibrary();
      if (!payload || typeof payload !== 'object') return;
      this.dirAvailable = true;
      this.dirExists = Boolean(payload.exists);

      if (!this.dirExists) {
        this.dirLibrarySha = null;
        this.dirPendingUpdate = false;
        this.localConflict = false;
        this.latestDiskPayload = null;
        this.localUnsynced = this.recipes.length > 0;
        if (initial && this.recipes.length > 0) {
          toast(`项目配方文件尚未建立；已保留浏览器现有的 ${this.recipes.length} 条本地配方，可点左侧「写入项目文件」生成 SecondFloor.region-recipes.json。`, { type: 'info', timeout: 5200 });
        }
      } else {
        const diskRecipes = Array.isArray(payload.recipes) ? payload.recipes : [];
        const diskSha = payload.sha256 || null;
        const diskFp = this.canonicalFingerprint(diskRecipes);
        const localFp = this.canonicalFingerprint(this.recipes);

        if (diskFp === localFp) {
          this.dirLibrarySha = diskSha;
          this.dirPendingUpdate = false;
          this.localConflict = false;
          this.localUnsynced = false;
          this.latestDiskPayload = null;
          this.writeSyncMeta(diskSha, this.recipes);
        } else {
          this.latestDiskPayload = { sha256: diskSha, recipes: diskRecipes };
          if (!this.dirty && !this.hasUnsyncedLocalRecipes() && (this.dirAutoSync || forceSync)) {
            const currentId = this.original?.id || this.draft?.id;
            this.store.commitProject((project) => {
              project.regionRecipes = diskRecipes;
            }, { label: '同步项目区域配方库' });
            this.dirLibrarySha = diskSha;
            this.dirPendingUpdate = false;
            this.localConflict = false;
            this.localUnsynced = false;
            this.latestDiskPayload = null;
            this.writeSyncMeta(diskSha, diskRecipes);
            const target = diskRecipes.find((r) => r.id === currentId) || diskRecipes[0];
            this.open(target);
            toast(`已自动同步区域配方库（${diskRecipes.length} 条）`, { type: 'success' });
            return;
          }
          this.dirPendingUpdate = true;
          this.localConflict = this.hasUnsyncedLocalRecipes();
          this.localUnsynced = this.localConflict;
          if (this._notifiedDiskSha !== diskSha) {
            this._notifiedDiskSha = diskSha;
            if (this.localConflict) {
              toast('检测到浏览器有未写入项目的本地配方，已阻止自动覆盖！请在左侧选择「合并两者并保存」或「导出全部备份」。', { type: 'warning', timeout: 6000 });
            } else if (this.dirty) {
              toast('检测到项目区域配方库有更新，当前草稿未保存，请先保存或点「有更新·同步」。', { type: 'info' });
            }
          }
        }
      }
      const nextKey = `${this.dirAvailable}:${this.dirExists}:${this.dirPendingUpdate}:${this.localConflict}:${this.localUnsynced}:${this.dirLibrarySha}`;
      if (nextKey !== prevKey) this.paint();
    } catch {
      /* 非本地服务启动时静默降级为浏览器草稿模式 */
    }
  }
  async save() {
    let savedRecipe = this.original;
    if (this.dirty || !this.original) {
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
      savedRecipe = recipe;
      this.open(recipe);
    }
    const diskResult = await this.saveLibraryToDirectory({ silentIfOffline: true });
    if (diskResult?.offline) {
      toast('已暂存到浏览器草稿（未连接本地服务，未写入项目文件）。', { type: 'warning' });
    }
    return savedRecipe;
  }
  async saveLibraryToDirectory({ force = false, silentIfOffline = false, silentResultToast = false } = {}) {
    if (!this.dirAvailable || !this.saveRecipeLibrary) {
      this.syncFlags();
      if (!silentIfOffline) {
        toast('未连接本地服务，无法直接写入项目文件，请使用「导出全部备份」。', { type: 'warning' });
      }
      return { ok: false, offline: true };
    }
    if (this.dirSaving) return { ok: false, busy: true };
    this.dirSaving = true;
    this.paint();
    try {
      const payload = {
        recipes: this.recipes,
        ...(force ? {} : { baseSha256: this.dirLibrarySha }),
      };
      const result = await this.saveRecipeLibrary(payload);
      this.dirExists = true;
      this.dirLibrarySha = result.sha256 || null;
      this.dirPendingUpdate = false;
      this.localConflict = false;
      this.localUnsynced = false;
      this.latestDiskPayload = null;
      this.writeSyncMeta(this.dirLibrarySha, this.recipes);
      if (!silentResultToast) {
        toast(`已保存到 SecondFloor.region-recipes.json（共 ${result.recipeCount ?? this.recipes.length} 条配方）`, { type: 'success' });
      }
      return { ok: true, result };
    } catch (error) {
      if (error.status === 409) {
        this.dirPendingUpdate = true;
        this.localConflict = true;
        this.localUnsynced = true;
        const latest = await this.loadRecipeLibrary?.().catch(() => null);
        if (latest?.exists) {
          this.dirExists = true;
          this.latestDiskPayload = { sha256: latest.sha256 || null, recipes: latest.recipes || [] };
        }
        toast('保存冲突：SecondFloor.region-recipes.json 已在外部修改。本地修改仍保留在浏览器，请在左侧选择「合并两者并保存」或「用本地覆盖项目」。', { type: 'error', timeout: 6000 });
        return { ok: false, conflict: true, error };
      }
      this.localUnsynced = true;
      toast(`写入项目文件失败（已暂存浏览器草稿）：${error.message}`, { type: 'error' });
      return { ok: false, error };
    } finally {
      this.dirSaving = false;
      this.paint();
    }
  }
  async syncFromDirectory({ forceConfirm = false } = {}) {
    if (!this.loadRecipeLibrary || this.dirSyncing) return;
    this.dirSyncing = true;
    this.paint();
    try {
      const payload = await this.loadRecipeLibrary();
      this.dirAvailable = true;
      this.dirExists = Boolean(payload?.exists);
      if (!this.dirExists) {
        toast('项目文件 SecondFloor.region-recipes.json 尚未建立。', { type: 'info' });
        return;
      }
      const diskRecipes = Array.isArray(payload.recipes) ? payload.recipes : [];
      if (this.dirty || this.hasUnsyncedLocalRecipes() || forceConfirm) {
        const ok = await confirmDialog({
          title: '用项目文件覆盖本地配方？',
          message: `将用项目中的 SecondFloor.region-recipes.json（${diskRecipes.length} 条）替换当前浏览器里的配方列表${this.dirty ? '与未保存草稿' : ''}（可 Ctrl+Z 撤销）。确定继续？`,
          confirmText: '确认覆盖本地',
          danger: true,
        });
        if (!ok) return;
      }
      const currentId = this.original?.id || this.draft?.id;
      this.store.commitProject((project) => {
        project.regionRecipes = diskRecipes;
      }, { label: '同步项目区域配方库' });
      this.dirLibrarySha = payload.sha256 || null;
      this.dirPendingUpdate = false;
      this.localConflict = false;
      this.localUnsynced = false;
      this.latestDiskPayload = null;
      this.writeSyncMeta(this.dirLibrarySha, diskRecipes);
      this.open(diskRecipes.find((r) => r.id === currentId) || diskRecipes[0]);
      toast(`已从 SecondFloor.region-recipes.json 载入 ${diskRecipes.length} 条配方`, { type: 'success' });
    } catch (error) {
      toast(`同步区域配方库失败：${error.message}`, { type: 'error' });
    } finally {
      this.dirSyncing = false;
      this.paint();
    }
  }
  async mergeWithDirectory() {
    if (!this.loadRecipeLibrary || this.dirSyncing || this.dirSaving) return;
    this.dirSyncing = true;
    this.paint();
    let payload;
    try {
      payload = await this.loadRecipeLibrary();
    } catch (error) {
      this.dirSyncing = false;
      this.paint();
      toast(`读取项目配方库失败：${error.message}`, { type: 'error' });
      return;
    } finally {
      this.dirSyncing = false;
    }
    if (!payload?.exists) {
      await this.saveLibraryToDirectory({ force: false });
      return;
    }
    const diskRecipes = Array.isArray(payload.recipes) ? payload.recipes : [];
    const { recipes, addedCount, conflictCount } = mergeRegionRecipeLists(diskRecipes, this.recipes);
    const currentId = this.original?.id || this.draft?.id;
    this.store.commitProject((project) => {
      project.regionRecipes = recipes;
    }, { label: '合并区域配方库' });
    this.dirExists = true;
    this.dirLibrarySha = payload.sha256 || null;
    this.open(recipes.find((r) => r.id === currentId) || recipes[0]);
    const saved = await this.saveLibraryToDirectory({ silentResultToast: true });
    if (saved?.ok) {
      toast(`已合并并写入项目文件：共 ${recipes.length} 条（新增 ${addedCount} 条，同名冲突保留本地副本 ${conflictCount} 条）`, { type: 'success', timeout: 5000 });
    }
  }
  async deleteCurrent() {
    if (!this.original) return;
    const target = this.original;
    const ok = await confirmDialog({
      title: '删除区域配方',
      message: `确定从配方库中删除「${target.name}」（${target.id}）？可 Ctrl+Z 撤销。`,
      confirmText: '删除',
      danger: true,
    });
    if (!ok) return;
    this.store.commitProject((project) => {
      project.regionRecipes = (project.regionRecipes || []).filter((r) => r.id !== target.id);
    }, { label: '删除区域配方' });
    this.open(this.recipes[0]);
    if (this.dirAvailable) await this.saveLibraryToDirectory();
    else toast(`已从本地列表删除「${target.name}」`, { type: 'success' });
  }
  async library() {
    const id=this.draft.patternLibraryId;
    if (!this.libraries.has(id)) this.libraries.set(id, await fetchPatternLibrary(id));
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
  async importText(text) {
    const clean = String(text).replace(/^\uFEFF/, '');
    let peek = null;
    try { peek = JSON.parse(clean); } catch { /* handled below */ }
    if (peek?.kind === 'plotweave-region-recipes') {
      const parsed = parseRegionRecipeLibrary(clean);
      if (!parsed.ok) throw new Error(parsed.errors[0]);
      const ok = await confirmDialog({
        title: '导入区域配方库',
        message: `解析到 ${parsed.recipes.length} 条区域配方。将与当前配方列表合并（同名不同内容自动保留副本，可 Ctrl+Z 撤销）。继续？`,
        confirmText: '合并导入',
      });
      if (!ok) return;
      const { recipes, addedCount, conflictCount } = mergeRegionRecipeLists(this.recipes, parsed.recipes);
      this.store.commitProject((project) => {
        project.regionRecipes = recipes;
      }, { label: '导入区域配方库' });
      this.open(recipes[0]);
      if (this.dirAvailable) {
        const res = await this.saveLibraryToDirectory({ silentResultToast: true });
        if (res?.ok) {
          toast(`已合并导入并写入项目文件：共 ${recipes.length} 条（新增 ${addedCount}，冲突保留副本 ${conflictCount}）`, { type: 'success' });
          return;
        }
      }
      toast(`已合并导入 ${parsed.recipes.length} 条配方到浏览器（共 ${recipes.length} 条）`, { type: 'success' });
      return;
    }
    this.open(parseRegionRecipe(clean), true);
  }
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
    const allRecipesText=()=>serializeRegionRecipeLibrary(this.recipes);
    const mayReplace=async()=>!this.dirty || confirmDialog({ title:'放弃未保存的配方修改？', message:'当前配方草稿有未保存修改。继续将放弃这些修改。', confirmText:'放弃修改', danger:true });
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
    const syncBar = this.dirAvailable
      ? h('div', { class: 'recipe-sync-bar' },
          h('span', {
            class: 'recipe-sync-label',
            title: '对应项目文件：Assets/Resources/Data/Maps/SecondFloor.region-recipes.json',
          }, this.dirExists
            ? (this.localConflict
                ? `本地与项目有差异（本地 ${this.recipes.length} / 项目 ${this.latestDiskPayload?.recipes?.length ?? '?'}）`
                : `配方库：SecondFloor.region-recipes.json (${this.recipes.length}条)`)
            : `项目文件未创建（浏览器 ${this.recipes.length} 条）`),
          action(
            this.dirSyncing ? '同步中…' : this.dirPendingUpdate ? '有更新·同步' : '同步目录',
            () => this.syncFromDirectory(),
            this.dirPendingUpdate && !this.localConflict,
            { class: `btn small${this.dirPendingUpdate && !this.localConflict ? ' primary' : ''}`, disabled: this.dirSyncing || this.dirSaving, title: '从 SecondFloor.region-recipes.json 重新读取' },
          ),
          h('label', { class: 'checkbox-row recipe-autosync-toggle', title: '仅在无本地未同步修改且无草稿编辑时自动同步项目配方文件' },
            h('input', {
              type: 'checkbox',
              checked: this.dirAutoSync,
              onchange: (e) => {
                this.dirAutoSync = e.target.checked;
                try { localStorage.setItem(REGION_RECIPES_AUTOSYNC_KEY, String(this.dirAutoSync)); } catch { /* ignore */ }
                if (this.dirAutoSync) void this.pollRecipeLibrary({ forceSync: true });
              },
            }),
            h('span', null, '自动更新')))
      : h('div', { class: 'recipe-sync-bar offline' },
          h('span', { class: 'field-hint', style: { margin: 0 } }, '仅浏览器草稿（未连接本地服务，未写入项目文件）'));

    let alertBanner = null;
    if (this.dirAvailable && !this.dirExists && this.recipes.length > 0) {
      alertBanner = h('div', { class: 'recipe-alert-banner' },
        h('p', { class: 'field-hint', style: { margin: 0 } }, `浏览器中有 ${this.recipes.length} 条本地配方尚未写入项目文件。`),
        h('div', { class: 'recipe-banner-actions' },
          action('写入项目文件', () => this.saveLibraryToDirectory(), true, { class: 'btn small primary', disabled: this.dirSaving || this.dirSyncing })));
    } else if (this.dirAvailable && this.localConflict) {
      alertBanner = h('div', { class: 'recipe-alert-banner warn' },
        h('p', { class: 'field-hint', style: { margin: 0 } }, `检测到浏览器有未同步的本地配方（${this.recipes.length} 条），而项目文件有 ${this.latestDiskPayload?.recipes?.length ?? '?'} 条配方。已阻止自动覆盖！`),
        h('div', { class: 'recipe-banner-actions' },
          action('合并两者并保存', () => this.mergeWithDirectory(), true, { class: 'btn small primary', disabled: this.dirSaving || this.dirSyncing }),
          action('用本地覆盖项目', async () => {
            if (await confirmDialog({ title: '用浏览器本地配方覆盖项目文件？', message: '将用当前浏览器里的全部配方直接覆写 SecondFloor.region-recipes.json。确定继续？', confirmText: '覆盖项目文件', danger: true })) {
              await this.saveLibraryToDirectory({ force: true });
            }
          }, false, { class: 'btn small', disabled: this.dirSaving || this.dirSyncing }),
          action('用项目覆盖本地', () => this.syncFromDirectory({ forceConfirm: true }), false, { class: 'btn small', disabled: this.dirSaving || this.dirSyncing })));
    } else if (this.dirAvailable && this.dirExists && this.localUnsynced) {
      alertBanner = h('div', { class: 'recipe-alert-banner' },
        h('p', { class: 'field-hint', style: { margin: 0 } }, '当前浏览器配方列表有尚未写入 SecondFloor.region-recipes.json 的改动。'),
        h('div', { class: 'recipe-banner-actions' },
          action('立即写入项目文件', () => this.saveLibraryToDirectory(), true, { class: 'btn small primary', disabled: this.dirSaving || this.dirSyncing })));
    }

    this.state=h('span',{class:'field-hint',role:'status'},this.dirty?'草稿未保存（仅当前界面）':this.original?`版本 ${d.revision}${this.dirAvailable && !this.localUnsynced && this.dirExists ? ' · 已同步磁盘' : ''}`:'新配方草稿');
    this.output=h('div',{class:'recipe-output'}); this.drawPreview();
    const url=new URL(location.href);url.searchParams.set('legacyPools','1');
    mount(this.root,
      h('aside',{class:'recipe-panel'},h('h2',null,'区域配方'), syncBar, alertBanner, this.state,
        field('配方库中的配方',select([['','新配方'],...this.recipes.map(r=>[r.id,`${r.name} · v${r.revision}`])],this.original?.id || '',async id=>{if(await mayReplace())this.open(this.recipes.find(r=>r.id===id));else this.paint();})),
        h('div',{class:'recipe-actions'},
          action('新建',async()=>{if(await mayReplace())this.open();}),
          action(this.dirSaving?'保存中…':this.dirAvailable?'保存配方':'暂存浏览器草稿',()=>this.save(),true,{disabled:this.dirSaving||this.dirSyncing,title:this.dirAvailable?'保存当前配方并覆写 SecondFloor.region-recipes.json (Ctrl+S)':'未连接本地服务，仅暂存浏览器草稿'}),
          action('删除',()=>this.deleteCurrent(),false,{disabled:!this.original||this.dirSaving||this.dirSyncing})),
        group('外部文件交换（不改项目文件）',
          action('复制配方',async()=>{await navigator.clipboard.writeText(text());toast('已复制当前区域配方。');}),
          action('粘贴配方',async()=>{if(await mayReplace())await this.importText(await navigator.clipboard.readText());}),
          action('导入配方 JSON',async()=>{const f=await pickFile({accept:'.json,application/json'});if(f && await mayReplace())await this.importText(await f.text());}),
          action('导出单条副本',()=>downloadText(`${d.id}.region-recipe.json`,text())),
          action('导出全部备份',()=>{downloadText('SecondFloor.region-recipes.json',allRecipesText());toast(`已导出全部 ${this.recipes.length} 条区域配方备份`,{type:'success'});})),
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
