/**
 * 模式三：完整地图生成视图（四等级地图池 + 左侧分栏列表 + 单条配置编辑 + 右侧四框预览与一键生成）。
 *
 * 与「地图生成池」标签页并存；本页使用网页端单层生成器直接生成与预览，并导出包含全部四等级配置的单份 JSON。
 */

import { DUNGEON_REGION_PRESETS, clamp } from '../core/constants.js';
import { estimateFloorBudget } from '../core/floor-generator.js';
import { MAX_REGION_SLOTS, RING_SPACING, defaultRegionLinksForCount, regionTemplateFields } from '../core/map-pools.js';
import { normalizeRegionRecipe, parseRegionRecipe, recipeToSlot, serializeRegionRecipe } from '../core/region-recipes.js';
import { randomSeed } from '../core/rng.js';
import {
  WORLD_TIER_COUNT,
  WORLD_TIER_NAMES,
  createDefaultWorldPools,
  createWorldMapEntry,
  formatSpawnRegionLabel,
  generateWorldTierMap,
  hasSlotAssembly,
  hasWorldAssembly,
  normalizeWorldMapEntry,
  normalizeWorldPools,
  selectWorldEntry,
  parseWorldPools,
  serializeWorldPools,
  slotLetter,
  validateWorldPools,
  worldEntryToFloorProfile,
} from '../core/world-pools.js';
import {
  downloadText,
  h,
  icon,
  mount,
  pickFile,
  readFileText,
  slugify,
} from './dom.js';
import { FloorCanvas } from './floor-canvas.js';
import { confirmDialog, toast } from './modals.js';

const RING_SPACING_LABELS = { legacy: '现有', balanced: '均衡', spacious: '舒展' };

const hasCustomTemplates = (region) => region.allowedTemplateIds !== undefined || region.allowedTemplateFamilyIds !== undefined;

export class WorldView {
  constructor({
    root,
    store,
    getEngine = null,
    setEngine = null,
    previewViaUnity = null,
    publishWorld = null,
    isUnityUnavailableError = null,
    onRegionRecipesChanged = null,
  }) {
    this.root = root;
    this.store = store;
    this.getEngine = getEngine;
    this.setEngine = setEngine;
    this.previewViaUnity = previewViaUnity;
    this.publishWorld = publishWorld;
    this.isUnityUnavailableError = isUnityUnavailableError;
    this.onRegionRecipesChanged = onRegionRecipesChanged;

    this.collapsedTiers = new Set();
    this.selectedTierIndex = 0;
    this.selectedEntryId = null;
    this.editorOpen = true;
    this.zoomTierIndex = null;

    // 右侧 3 个级地图预览框的独立状态：选中的下拉配置 ID（"" 表示全部随机）与已生成结果
    this.slotEntryFilter = Array(WORLD_TIER_COUNT).fill('');
    this.slotResults = Array(WORLD_TIER_COUNT).fill(null);
    this.slotCanvases = Array(WORLD_TIER_COUNT).fill(null);
    this.zoomCanvas = null;
    this.patternCatalog = [];
    this.patternLibraryCache = new Map();

    this.poolAutoSync = true;
    this.lastPublishedRevision = null;
    this.hasManualEdits = false;
    this.pendingPublishedUpdate = false;
    try {
      this.poolAutoSync = localStorage.getItem('plotweave:world-autosync:v1') !== 'false';
      this.lastPublishedRevision = localStorage.getItem('plotweave:world-last-rev:v1') || null;
    } catch { /* ignore */ }

    this.buildShell();

    store.on('change', () => {
      this.syncSelection();
      this.renderAll();
    });
    store.on('ui', () => {
      this.renderToolbar();
      this.renderAllCanvases();
    });

    this.syncSelection();
    this.renderAll();
    this.initPublishedAutoSync();
  }

  getPools() {
    return normalizeWorldPools(this.store.worldPools);
  }

  syncSelection() {
    const wp = this.getPools();
    // 校验每框下拉选中项是否仍存在
    for (let i = 0; i < WORLD_TIER_COUNT; i += 1) {
      const wanted = this.slotEntryFilter[i];
      if (wanted && !wp.pools[i]?.entries?.some((e) => e.id === wanted)) {
        this.slotEntryFilter[i] = '';
      }
    }
    // 校验当前选中的编辑条目
    const currentPool = wp.pools[this.selectedTierIndex];
    if (this.selectedEntryId && currentPool?.entries?.some((e) => e.id === this.selectedEntryId)) {
      return;
    }
    if (currentPool?.entries?.length) {
      this.selectedEntryId = currentPool.entries[0].id;
      return;
    }
    for (let i = 0; i < WORLD_TIER_COUNT; i += 1) {
      if (wp.pools[i]?.entries?.length) {
        this.selectedTierIndex = i;
        this.selectedEntryId = wp.pools[i].entries[0].id;
        return;
      }
    }
    this.selectedEntryId = null;
  }

  selectedContext(wp = this.getPools()) {
    const pool = wp.pools[this.selectedTierIndex] || wp.pools[0];
    const entry = pool?.entries?.find((e) => e.id === this.selectedEntryId) || null;
    return { pool, entry, tierIndex: this.selectedTierIndex };
  }

  buildShell() {
    this.listEl = h('aside', { class: 'panel world-tier-sidebar', 'aria-label': '三级地图池列表' });
    this.editorEl = h('aside', { class: 'panel world-entry-editor', 'aria-label': '地图项配置编辑' });
    this.toolbarEl = h('div', { class: 'stage-toolbar world-toolbar' });
    this.gridEl = h('div', { class: 'world-preview-grid' });
    this.statusbarEl = h('footer', { class: 'statusbar' });
    this.stageEl = h(
      'section',
      { class: 'stage world-stage' },
      this.toolbarEl,
      this.gridEl,
      this.statusbarEl,
    );
    this.zoomOverlayEl = h('div', { class: 'world-zoom-overlay', hidden: true });

    // 构建 4 个固定预览框 DOM 与对应 FloorCanvas
    this.slotEls = [];
    for (let i = 0; i < WORLD_TIER_COUNT; i += 1) {
      const headEl = h('div', { class: 'world-box-head' });
      const canvasEl = h('canvas', { id: `world-tier-canvas-${i + 1}` });
      const emptyEl = h('div', { class: 'world-box-empty' });
      const hoverEl = h('div', { class: 'hover-card', hidden: true });
      const canvasHostEl = h('div', { class: 'world-box-canvas canvas-host' }, canvasEl, emptyEl, hoverEl);
      const footEl = h('div', { class: 'world-box-foot' });
      const boxEl = h('div', { class: 'world-box', 'data-tier': String(i + 1) }, headEl, canvasHostEl, footEl);
      this.gridEl.append(boxEl);

      const canvas = new FloorCanvas({
        canvas: canvasEl,
        host: canvasHostEl,
        hoverCard: hoverEl,
        getMap: () => this.slotResults[i]?.map || null,
        getSelectedStripId: () => null,
        onSelectStrip: () => {},
        getUi: () => this.store.ui,
        getCellTypes: () => this.store.dungeon.cellTypes,
      });
      this.slotCanvases[i] = canvas;
      this.slotEls.push({ boxEl, headEl, canvasHostEl, emptyEl, footEl });
    }

    mount(this.root, this.listEl, this.editorEl, this.stageEl, this.zoomOverlayEl);
    this.syncEditorVisibility();
  }

  syncEditorVisibility() {
    this.editorEl.hidden = !this.editorOpen;
    this.root.classList.toggle('world-editor-collapsed', !this.editorOpen);
  }

  setTheme(theme) {
    for (const c of this.slotCanvases) c?.setTheme(theme);
    this.zoomCanvas?.setTheme(theme);
  }

  resize() {
    for (let i = 0; i < WORLD_TIER_COUNT; i += 1) {
      const c = this.slotCanvases[i];
      if (!c) continue;
      c.resize();
      if (this.slotResults[i]?.map && !c.lastMapId) c.fit();
    }
    this.zoomCanvas?.resize();
  }

  fitAll() {
    for (let i = 0; i < WORLD_TIER_COUNT; i += 1) {
      if (this.slotResults[i]?.map) this.slotCanvases[i]?.fit();
    }
    if (this.zoomTierIndex !== null) this.zoomCanvas?.fit();
  }

  renderAllCanvases() {
    for (const c of this.slotCanvases) c?.render();
    this.zoomCanvas?.render();
  }

  /* ---------------- 生成逻辑（单张 & 一键三张） ---------------- */

  async generateSlot(tierIndex, { silent = false } = {}) {
    const wp = this.getPools();
    const pool = wp.pools[tierIndex];
    const entryId = this.slotEntryFilter[tierIndex] || '';
    const seed = randomSeed();
    const wantUnity = (this.getEngine ? this.getEngine() : 'offline') === 'unity' && typeof this.previewViaUnity === 'function';

    const { entry: chosenEntry, pickedRandomly } = selectWorldEntry(pool, { entryId, seed });
    const browserOnly = chosenEntry?.regions.some(hasSlotAssembly);
    if (wantUnity && chosenEntry) {
      try {
        const unityRes = await this.previewViaUnity({ worldPools: wp, tierIndex, entry: chosenEntry, seed });
        const result = {
          poolId: pool.id,
          poolName: pool.name,
          entryId: chosenEntry.id,
          entryName: chosenEntry.name,
          pickedRandomly,
          seed: unityRes.seed,
          engine: 'unity',
          map: unityRes.map,
        };
        this.slotResults[tierIndex] = result;
        this.renderSlot(tierIndex);
        this.renderStatusbar();
        window.requestAnimationFrame(() => {
          this.slotCanvases[tierIndex]?.resize();
          this.slotCanvases[tierIndex]?.fit();
        });
        if (!silent) {
          const spawnRegion = result.map.regions[result.map.spawnRegionSlot ?? 0];
          toast(
            `已通过 Unity 生成 ${result.poolName}：${result.entryName}${pickedRandomly ? '（随机抽取）' : ''}`,
            {
              type: 'success',
              detail: `Unity 实时 · 出生 ${slotLetter(result.map.spawnRegionSlot ?? 0)}·${spawnRegion?.shortName || ''} · ${result.map.strips.length} 条带 · 商${result.map.stats.shopCount ?? 0} 休${result.map.stats.restCount ?? 0}`,
            },
          );
        }
        return { ok: true, result };
      } catch (error) {
        const unavailable = this.isUnityUnavailableError ? this.isUnityUnavailableError(error) : false;
        if (!unavailable) {
          console.error(error);
          if (!silent) toast(`${WORLD_TIER_NAMES[tierIndex]} Unity 生成失败：${error.message}`, { type: 'error' });
          return { ok: false, error };
        }
        // Unity 未启动时平滑回退到浏览器离线生成
      }
    }

    try {
      const regions = chosenEntry?.regions || [];
      const libId = chosenEntry?.patternLibraryId;
      const regionLibraries = new Map();
      const libraries = new Map();
      const needsMain = !browserOnly || Boolean(chosenEntry.regionLinks?.length) || regions.some(r => !r.patternLibraryId);
      const ids = [...new Set([needsMain && libId, ...regions.map(r => r.patternLibraryId)].filter(Boolean))];
      await Promise.all(ids.map(async id => {
        let data = this.patternLibraryCache.get(id);
        if (!data && window.location?.protocol !== 'file:' && typeof fetch === 'function') {
          try {
            const res = await fetch(`/api/map-pools/pattern?id=${encodeURIComponent(id)}`, { cache: 'no-store' });
            if (res.ok) {
              const candidate = (await res.json())?.data;
              if (Array.isArray(candidate?.stripTemplates) && candidate.stripTemplates.length) {
                data = candidate;
                this.patternLibraryCache.set(id, data);
              }
            }
          } catch { /* Unpinned legacy maps can still use the editor library. */ }
        }
        if (data) {
          libraries.set(id, data);
          regionLibraries.set(id, data.stripTemplates);
        } else {
          if (browserOnly && id === libId && needsMain) throw new Error(`跨区桥或未指定区域库的槽位需要整图主模板库 ${id}，无法读取，不会用当前工程库替代。`);
          const index = regions.findIndex(r => r.patternLibraryId === id || (!r.patternLibraryId && id === libId && hasCustomTemplates(r)));
          if (index >= 0) throw new Error(`区域 ${slotLetter(index)}：无法读取指定的模板库 ${id}，不会用其他库替代。`);
        }
      }));
      const main = libraries.get(needsMain ? libId : regions[0].patternLibraryId);
      const stripTemplates = main?.stripTemplates || this.store.dungeon.stripTemplates;
      const cellTypes = main?.cellTypes?.length ? main.cellTypes : this.store.dungeon.cellTypes;
      const result = generateWorldTierMap({
        worldPools: wp,
        tierIndex,
        entryId,
        seed,
        stripTemplates,
        regionLibraries,
        cellTypes,
      });
      result.engine = wantUnity ? 'offline-fallback' : 'offline';
      this.slotResults[tierIndex] = result;
      this.renderSlot(tierIndex);
      this.renderStatusbar();
      window.requestAnimationFrame(() => {
        this.slotCanvases[tierIndex]?.resize();
        this.slotCanvases[tierIndex]?.fit();
      });
      if (!silent) {
        const spawnRegion = result.map.regions[result.map.spawnRegionSlot ?? 0];
        const engineTag = result.engine === 'offline-fallback' ? 'Unity 未响应·离线回退' : '浏览器离线';
        toast(
          `已生成 ${result.poolName}：${result.entryName}${result.pickedRandomly ? '（随机抽取）' : ''}`,
          {
            type: result.map.errors.length === 0 ? (result.engine === 'offline-fallback' ? 'info' : 'success') : 'warning',
            detail: `${engineTag} · 出生 ${slotLetter(result.map.spawnRegionSlot ?? 0)}·${spawnRegion?.shortName || ''} · ${result.map.strips.length} 条带 · 商${result.map.stats.shopCount ?? 0} 休${result.map.stats.restCount ?? 0}`,
          },
        );
      }
      return { ok: true, result };
    } catch (error) {
      console.error(error);
      const diagnostic = new Error(`${error.message}（种子 ${seed}，条带模板 ${this.store.dungeon.stripTemplates.length} 条）`);
      if (!silent) toast(`${WORLD_TIER_NAMES[tierIndex]} 生成失败：${diagnostic.message}`, { type: 'error' });
      return { ok: false, error: diagnostic };
    }
  }

  async generateAllFour() {
    let okCount = 0;
    const errors = [];
    let unityCount = 0;
    for (let i = 0; i < WORLD_TIER_COUNT; i += 1) {
      const res = await this.generateSlot(i, { silent: true });
      if (res.ok) {
        okCount += 1;
        if (res.result?.engine === 'unity') unityCount += 1;
      } else {
        errors.push(`${WORLD_TIER_NAMES[i]}：${res.error.message}`);
      }
    }
    this.renderStatusbar();
    const suffix = unityCount === WORLD_TIER_COUNT
      ? '（Unity 实时）'
      : unityCount > 0
        ? `（${unityCount} 张 Unity / ${okCount - unityCount} 张离线）`
        : '（浏览器离线）';
    if (errors.length === 0) {
      toast(`已一键生成全部 ${WORLD_TIER_COUNT} 级地图${suffix}`, { type: 'success' });
    } else {
      toast(`完成 ${okCount}/${WORLD_TIER_COUNT} 张生成，有 ${errors.length} 项失败`, {
        type: 'warning',
        detail: errors[0],
      });
    }
  }

  /* ---------------- JSON 导出 / 导入 ---------------- */

  async publishConfig() {
    if (this.publishing || !this.publishWorld) return;
    this.publishing = true;
    this.renderToolbar();
    try {
      const world = this.getPools();
      const issues = validateWorldPools(world);
      if (issues.length) throw Error(issues[0]);
      const snapshot = serializeWorldPools(world), revision = this.lastPublishedRevision;
      if (!await confirmDialog({title:'发布完整地图配置', message:'将覆盖游戏的 SecondFloor.map-pools.json。每个候选条目都必须先在本页通过 Unity 实时预览；离线生成不算。', confirmText:'发布到游戏'})) return;
      if (snapshot !== serializeWorldPools(this.getPools())) throw Error('编辑期间配置已变更，请重新确认。');
      const result = await this.publishWorld(JSON.parse(snapshot), revision);
      this.lastPublishedRevision = result.revision;
      this.hasManualEdits = snapshot !== serializeWorldPools(this.getPools());
      this.pendingPublishedUpdate = false;
      toast('已发布到游戏地图池。', {type:'success', detail:result.path});
    } catch (error) {
      toast(error.message, {type:'error', detail:error.details?.join('；') || ''});
    } finally { this.publishing=false; this.renderToolbar(); }
  }

  exportJson() {
    const wp = this.getPools();
    const issues = validateWorldPools(wp);
    const assembly = hasWorldAssembly(wp);
    const filename = `${slugify(this.store.project.meta.name || 'materialmagic')}-${assembly ? 'world-assembly' : 'world-map-pools'}.json`;
    downloadText(filename, serializeWorldPools(wp));
    if (assembly) {
      toast('已导出整图组装 JSON；要写入游戏配置，请完成 Unity 预览后点击「发布到游戏」。', { type: issues.length ? 'warning' : 'success', detail: issues[0] || filename });
      return;
    }
    if (issues.length) {
      toast('已导出完整地图配置 JSON（含校验提醒）', { type: 'warning', detail: issues[0] });
    } else {
      toast('已导出完整地图配置 JSON', { type: 'success', detail: filename });
    }
  }

  slotRecipeControls(entry, tierIndex, idx) {
    const slot = entry.regions[idx];
    const recipes = (this.store.project.regionRecipes || []).filter(r => r?.id);
    const source = recipes.find(r => r.id === slot.recipeId);
    const select = h('select', { class: 'select', 'aria-label': `区域 ${slotLetter(idx)} 的可用配方` },
      h('option', { value: '' }, '选择区域配方…'),
      ...recipes.map(r => h('option', { value: r.id, selected: r.id === slot.recipeId }, `${r.name} · v${r.revision}`)));
    const button = (text, action, disabled = false) => h('button', { class: 'btn small', type: 'button', disabled,
      onclick: async () => { try { await action(); } catch (error) { toast(error.message, { type: 'error' }); } },
    }, text);
    const apply = async raw => {
      const recipe = normalizeRegionRecipe(raw);
      if (!await confirmDialog({ title: `应用到区域 ${slotLetter(idx)}？`, message: `${recipe.name} v${recipe.revision}（${recipe.patternLibraryId}）将覆盖此槽位的生成参数。其他区域、跨区桥、出生点和传送配置不变。`, confirmText: '应用到此槽' })) return;
      this.store.updateWorldPools(draft => {
        const target = draft.pools[tierIndex]?.entries.find(e => e.id === entry.id);
        if (JSON.stringify(target?.regions[idx]) !== JSON.stringify(slot)) throw new Error('目标区域已变更，请重新选择。');
        const next = recipeToSlot(recipe, slot);
        if (next.regionTypeId !== slot.regionTypeId) {
          for (const key of ['name', 'shortName', 'color', 'tier']) delete next[key];
        }
        target.regions[idx] = next;
        this.hasManualEdits = true;
        this.slotResults[tierIndex] = null;
      }, `区域 ${slotLetter(idx)} 应用配方`);
    };
    const extract = () => normalizeRegionRecipe({ ...slot,
      id: slot.recipeId || `region_${Date.now().toString(36)}_${idx}`, name: slot.recipeName || `${entry.name} · ${slotLetter(idx)}`, revision: slot.recipeRevision || 1,
      patternLibraryId: slot.patternLibraryId || entry.patternLibraryId, topology: { ...entry.topology, ...slot.topology },
      guarantees: slot.guarantees || { shopMin: entry.guarantees.perRegionShopMin, restMin: entry.guarantees.perRegionRestMin }, ringSpacing: slot.ringSpacing || entry.ringSpacing,
    });
    return h('div', { class: 'mini-field' },
      h('span', null, slot.recipeId ? `固定版本：${slot.recipeName || slot.recipeId} v${slot.recipeRevision || 1} · ${slot.patternLibraryId}` : '单区域配方'), select,
      h('div', { style: { display: 'flex', flexWrap: 'wrap', gap: '4px' } },
        button('应用所选', () => apply(recipes.find(r => r.id === select.value)), !recipes.length),
        button('从库更新此槽', () => apply(source), !source || source.revision <= slot.recipeRevision),
        button('导入单条到此槽', async () => {
          const file = await pickFile({ accept: '.json,application/json' });
          if (file) await apply(parseRegionRecipe((await readFileText(file)).replace(/^\uFEFF/, '')));
        }),
        button('提取为新配方', () => {
          const recipe = { ...extract(), id: `region_${Date.now().toString(36)}_${idx}`, revision: 1 };
          this.store.commitProject(project => {
            if (project.regionRecipes?.some(r => r.id === recipe.id)) throw new Error('新配方 ID 冲突，请重试。');
            project.regionRecipes = [...(project.regionRecipes || []), recipe];
          }, { label: '从地图区域提取新配方' });
          this.onRegionRecipesChanged?.();
          toast(`已加入区域配方库：${recipe.name}`, { type: 'success' });
        }),
        button('导出此槽副本', () => {
          const recipe = extract();
          downloadText(`${recipe.id}.region-recipe.json`, JSON.stringify(serializeRegionRecipe(recipe), null, 2));
        })),
    );
  }

  async importRecipe(tierIndex) {
    const file = await pickFile({ accept: '.json,application/json' });
    if (!file) return;
    try {
      const data = JSON.parse(await readFileText(file));
      if (data?.format !== 'plotweave-map-recipe' || data.version !== 1) throw new Error('请选择从地图生成池导出的单条配方（版本 1）。');
      const raw = data.entry;
      if (typeof raw?.id !== 'string' || !raw.id.trim() || !Array.isArray(raw.regions) || !raw.regions.length || raw.regions.length > MAX_REGION_SLOTS) throw new Error('缺少有效的配方 ID 或区域。');
      for (const [i, region] of raw.regions.entries()) {
        if (!region || typeof region !== 'object' || Array.isArray(region)) throw new Error(`区域 ${slotLetter(i)} 格式无效。`);
        if (hasCustomTemplates(region)) {
          if (typeof raw.patternLibraryId !== 'string' || !raw.patternLibraryId.trim()) throw new Error('自定义条带名单必须指定模板库。');
          try { regionTemplateFields(region); } catch (error) { throw new Error(`区域 ${slotLetter(i)}：${error.message}`); }
        }
      }
      const entry = normalizeWorldMapEntry(raw, tierIndex);
      const pool = this.getPools().pools[tierIndex];
      const previous = pool.entries.find((e) => e.id === entry.id);
      const confirmed = await confirmDialog({
        title: `${pool.name}：${previous ? '更新已有配方' : '追加配方'}`,
        message: `${entry.name}（${entry.id}），${entry.regions.length} 个区域，模板库 ${entry.patternLibraryId}，权重 ${entry.weight}。${previous ? '此级已有相同 ID，将原位更新，不叠加权重。' : '将作为新的候选地图追加。'}其他条目不变。`,
        confirmText: previous ? '更新已有条目' : '确认追加',
      });
      if (!confirmed) return;
      const current = this.getPools().pools[tierIndex].entries.find((e) => e.id === entry.id);
      if (JSON.stringify(previous) !== JSON.stringify(current)) throw new Error('确认期间同 ID 条目已变更，请重新导入。');
      this.hasManualEdits = true;
      this.store.updateWorldPools((draft) => {
        const entries = draft.pools[tierIndex].entries;
        const index = entries.findIndex((e) => e.id === entry.id);
        if (index < 0) entries.push(entry);
        else entries[index] = entry;
      }, `${pool.name}导入配方`);
      this.selectedTierIndex = tierIndex;
      this.selectedEntryId = this.slotEntryFilter[tierIndex] = entry.id;
      this.slotResults[tierIndex] = null;
      this.collapsedTiers.delete(tierIndex);
      this.editorOpen = true;
      this.syncEditorVisibility();
      this.renderAll();
      toast(`已${previous ? '更新' : '追加'}到${pool.name}：${entry.name}`, { type: 'success' });
    } catch (error) {
      toast(`配方导入失败：${error.message}`, { type: 'error' });
    }
  }

  async importJson() {
    const file = await pickFile({ accept: '.json,application/json' });
    if (!file) return;
    let text;
    try {
      text = await readFileText(file);
    } catch (error) {
      toast(`读取文件失败：${error.message}`, { type: 'error' });
      return;
    }
    const parsed = parseWorldPools(text);
    if (!parsed.ok) {
      toast(`导入失败：${parsed.errors[0]}`, { type: 'error' });
      return;
    }
    const total = parsed.worldPools.pools.reduce((sum, p) => sum + p.entries.length, 0);
    const ok = await confirmDialog({
      title: '导入完整地图配置 JSON',
      message: `将导入 ${WORLD_TIER_COUNT} 级共 ${total} 条地图配置，替换当前「完整地图」配置（可撤销）。继续？`,
      confirmText: '导入替换',
    });
    if (!ok) return;
    this.store.updateWorldPools((draft) => {
      draft.pools = parsed.worldPools.pools;
    }, '导入完整地图配置 JSON');
    this.slotEntryFilter = Array(WORLD_TIER_COUNT).fill('');
    this.slotResults = Array(WORLD_TIER_COUNT).fill(null);
    this.syncSelection();
    this.renderAll();
    toast(`已导入 ${total} 条三级地图配置`, {
      type: parsed.warnings?.length ? 'warning' : 'success',
      detail: parsed.warnings?.[0] || '',
    });
  }

  initPublishedAutoSync() {
    if (typeof window === 'undefined' || typeof fetch !== 'function') return;
    if (window.location?.protocol === 'file:') return;
    void this.pollPatternCatalog();
    void this.pollPublishedPools({ initial: true });
    this._poolPollTimer = window.setInterval(() => {
      if (document.visibilityState === 'visible') {
        void this.pollPatternCatalog();
        void this.pollPublishedPools();
      }
    }, 5000);
    window.addEventListener('focus', () => {
      void this.pollPublishedPools();
    });
    document.addEventListener('visibilitychange', () => {
      if (document.visibilityState === 'visible') {
        void this.pollPublishedPools();
      }
    });
  }

  invalidateLibrary(id) {
    if (!id) this.patternLibraryCache.clear();
    else this.patternLibraryCache.delete(id);
    void this.pollPatternCatalog();
  }

  async pollPatternCatalog() {
    try {
      const res = await fetch('/api/map-pools/patterns', { cache: 'no-store' });
      if (!res.ok) return;
      const data = await res.json();
      const list = Array.isArray(data?.patterns) ? data.patterns : (Array.isArray(data) ? data : []);
      if (!list.length) return;
      const prevKey = this.patternCatalog.map((p) => `${p.id}:${p.sha256}`).join('|');
      const nextKey = list.map((p) => `${p.id}:${p.sha256}`).join('|');
      if (prevKey !== nextKey) {
        this.patternCatalog = list;
        this.patternLibraryCache.clear();
        this.renderEntryEditor();
      }
    } catch { /* ignore */ }
  }

  async pollPublishedPools({ initial = false, force = false } = {}) {
    try {
      const res = await fetch('/api/map-pools/published', { cache: 'no-store' });
      if (!res.ok) return;
      const data = await res.json();
      if (!data?.config?.pools?.length || !data.revision) return;

      const changed = data.revision !== this.lastPublishedRevision;
      if (!changed && !force) return;

      if (this.poolAutoSync && (!this.hasManualEdits || initial || force)) {
        const nextPools = normalizeWorldPools(data.config);
        this.store.updateWorldPools((draft) => {
          draft.pools = nextPools.pools;
        }, '自动同步项目地图池配置');
        this.lastPublishedRevision = data.revision;
        this.hasManualEdits = false;
        this.pendingPublishedUpdate = false;
        try { localStorage.setItem('plotweave:world-last-rev:v1', data.revision); } catch { /* ignore */ }
        this.slotEntryFilter = Array(WORLD_TIER_COUNT).fill('');
        this.slotResults = Array(WORLD_TIER_COUNT).fill(null);
        this.syncSelection();
        this.renderAll();
        toast(initial ? '已自动同步项目地图池配置（SecondFloor.map-pools.json）' : '检测到地图池配置更新，已自动同步', { type: 'success' });
      } else if (changed) {
        this.pendingPublishedUpdate = true;
        this.renderToolbar();
        toast('检测到项目地图池配置有更新，可点击「有更新·同步」载入', { type: 'info' });
      }
    } catch { /* 非本地服务或离线时静默忽略 */ }
  }

  async loadProjectOrDefaultPools() {
    let nextPools = null;
    let nextRev = null;
    let sourceLabel = '默认三级配置';
    try {
      const res = await fetch('/api/map-pools/published', { cache: 'no-store' });
      if (res.ok) {
        const data = await res.json();
        if (data?.config?.pools?.length) {
          nextPools = normalizeWorldPools(data.config);
          nextRev = data.revision || null;
          sourceLabel = '项目 SecondFloor.map-pools.json';
        }
      }
    } catch { /* fallback to built-in default */ }
    if (!nextPools) nextPools = createDefaultWorldPools();
    const ok = await confirmDialog({
      title: `载入${sourceLabel}`,
      message: `将用「${sourceLabel}」（1级5区 / 2级1区 / 3级3区全太空）替换当前完整地图配置（可撤销）。继续？`,
      confirmText: '载入替换',
    });
    if (!ok) return;
    this.store.updateWorldPools((draft) => {
      draft.pools = nextPools.pools;
    }, `载入${sourceLabel}`);
    this.hasManualEdits = false;
    this.pendingPublishedUpdate = false;
    if (nextRev) {
      this.lastPublishedRevision = nextRev;
      try { localStorage.setItem('plotweave:world-last-rev:v1', nextRev); } catch { /* ignore */ }
    }
    this.slotEntryFilter = Array(WORLD_TIER_COUNT).fill('');
    this.slotResults = Array(WORLD_TIER_COUNT).fill(null);
    this.syncSelection();
    this.renderAll();
    toast(`已载入 ${sourceLabel}`, { type: 'success' });
  }

  /* ---------------- 放大查看 ---------------- */

  openZoom(tierIndex) {
    const result = this.slotResults[tierIndex];
    if (!result?.map) return;
    this.zoomTierIndex = tierIndex;
    this.zoomOverlayEl.hidden = false;

    const canvasEl = h('canvas', { id: 'world-zoom-canvas' });
    const hoverEl = h('div', { class: 'hover-card', hidden: true });
    const hostEl = h('div', { class: 'canvas-host world-zoom-host' }, canvasEl, hoverEl);
    const spawnSlot = result.map.spawnRegionSlot ?? 0;
    const spawnRegion = result.map.regions[spawnSlot];

    mount(
      this.zoomOverlayEl,
      h(
        'div',
        { class: 'world-zoom-modal' },
        h(
          'div',
          { class: 'stage-toolbar' },
          h('span', { class: 'pill spawn' }, result.poolName),
          h('strong', { style: { fontSize: '13.5px' } }, `${result.entryName}${result.pickedRandomly ? '（随机）' : ''}`),
          h('span', { class: 'seed-label' }, '出生 ', h('strong', null, `${slotLetter(spawnSlot)}·${spawnRegion?.shortName || ''}`)),
          h('span', { class: 'seed-label' }, 'SEED ', h('strong', null, result.seed)),
          h('span', { class: 'toolbar-spacer' }),
          h('button', { class: 'btn small', type: 'button', onclick: () => this.zoomCanvas?.fit() }, '适应画布'),
          h('button', { class: 'btn primary small', type: 'button', onclick: () => this.closeZoom() }, '关闭 (Esc)'),
        ),
        hostEl,
      ),
    );

    this.zoomCanvas = new FloorCanvas({
      canvas: canvasEl,
      host: hostEl,
      hoverCard: hoverEl,
      getMap: () => this.slotResults[this.zoomTierIndex]?.map || null,
      getSelectedStripId: () => null,
      onSelectStrip: () => {},
      getUi: () => this.store.ui,
      getCellTypes: () => this.store.dungeon.cellTypes,
    });
    window.requestAnimationFrame(() => {
      this.zoomCanvas?.resize();
      this.zoomCanvas?.fit();
    });
  }

  closeZoom() {
    if (this.zoomTierIndex === null) return;
    this.zoomCanvas?.resizeObserver?.disconnect();
    this.zoomCanvas = null;
    this.zoomTierIndex = null;
    this.zoomOverlayEl.hidden = true;
    this.zoomOverlayEl.replaceChildren();
  }

  /* ---------------- 渲染 ---------------- */

  renderAll() {
    this.renderTierList();
    this.renderEntryEditor();
    this.renderToolbar();
    for (let i = 0; i < WORLD_TIER_COUNT; i += 1) this.renderSlot(i);
    this.renderStatusbar();
  }

  renderTierList() {
    const prevScroll = this.listBodyEl?.scrollTop ?? 0;
    const wp = this.getPools();
    const totalEntries = wp.pools.reduce((sum, p) => sum + p.entries.length, 0);

    const tierSections = wp.pools.map((pool, tierIdx) => {
      const collapsed = this.collapsedTiers.has(tierIdx);
      const header = h(
        'div',
        { class: 'world-tier-head' },
        h(
          'button',
          {
            class: 'world-tier-toggle',
            type: 'button',
            onclick: () => {
              if (collapsed) this.collapsedTiers.delete(tierIdx);
              else this.collapsedTiers.add(tierIdx);
              this.renderTierList();
            },
          },
          h('span', { class: 'world-tier-caret' }, collapsed ? '▸' : '▾'),
          h('span', { class: 'world-tier-name' }, pool.name),
          h('span', { class: 'pill' }, String(pool.entries.length)),
        ),
        h(
          'button',
          {
            class: 'link-btn',
            type: 'button',
            title: `在${pool.name}中新增地图配置`,
            onclick: () => {
              let createdId = null;
              this.store.updateWorldPools((draft) => {
                const next = createWorldMapEntry(tierIdx, draft.pools[tierIdx].entries);
                draft.pools[tierIdx].entries.push(next);
                createdId = next.id;
              }, `在${pool.name}新增地图配置`);
              this.collapsedTiers.delete(tierIdx);
              this.selectedTierIndex = tierIdx;
              this.selectedEntryId = createdId;
              this.editorOpen = true;
              this.syncEditorVisibility();
              this.renderAll();
            },
          },
          '+ 新增',
        ),
        h('button', { class: 'link-btn', type: 'button', title: `向${pool.name}导入单条地图配方`, onclick: () => void this.importRecipe(tierIdx) }, '导入配方'),
      );

      const rows = collapsed
        ? []
        : pool.entries.length === 0
          ? [h('div', { class: 'field-hint world-tier-empty' }, '暂无配置，点击右上角「+ 新增」添加。')]
          : pool.entries.map((entry, eIdx) => {
              const active = tierIdx === this.selectedTierIndex && entry.id === this.selectedEntryId;
              const minStrips = Math.min(...entry.regions.map((r) => r.stripMin));
              const maxStrips = Math.max(...entry.regions.map((r) => r.stripMax));
              return h(
                'div',
                {
                  class: `row world-entry-row${active ? ' active' : ''}`,
                  role: 'button',
                  tabindex: '0',
                  onclick: () => {
                    this.selectedTierIndex = tierIdx;
                    this.selectedEntryId = entry.id;
                    this.editorOpen = true;
                    this.syncEditorVisibility();
                    this.renderTierList();
                    this.renderEntryEditor();
                  },
                },
                h(
                  'div',
                  { class: 'world-entry-dots' },
                  ...entry.regions.map((r) => h('span', { class: 'palette-dot', style: { background: r.color } })),
                ),
                h(
                  'span',
                  { class: 'row-main' },
                  h('span', { class: 'row-name' }, entry.name),
                  h(
                    'span',
                    { class: 'row-sub' },
                    `权 ${entry.weight} · ${minStrips}-${maxStrips}条 · 环≥${entry.topology.minCycleLength} · 出生:${formatSpawnRegionLabel(entry)}`,
                  ),
                ),
                h(
                  'div',
                  { class: 'world-entry-actions' },
                  h(
                    'button',
                    {
                      class: 'tree-action',
                      type: 'button',
                      title: '复制配置',
                      onclick: (ev) => {
                        ev.stopPropagation();
                        let copiedId = null;
                        this.store.updateWorldPools((draft) => {
                          const src = draft.pools[tierIdx].entries[eIdx];
                          const copy = createWorldMapEntry(tierIdx, draft.pools[tierIdx].entries, {
                            ...JSON.parse(JSON.stringify(src)),
                            id: undefined,
                            name: `${src.name} 副本`,
                          });
                          draft.pools[tierIdx].entries.splice(eIdx + 1, 0, copy);
                          copiedId = copy.id;
                        }, '复制地图配置');
                        this.selectedTierIndex = tierIdx;
                        this.selectedEntryId = copiedId;
                        this.renderAll();
                      },
                    },
                    icon('copy', 12),
                  ),
                  h(
                    'button',
                    {
                      class: 'tree-action',
                      type: 'button',
                      title: '删除配置',
                      onclick: async (ev) => {
                        ev.stopPropagation();
                        const ok = await confirmDialog({
                          title: '删除地图配置',
                          message: `确定从「${pool.name}」删除「${entry.name}」？`,
                          confirmText: '删除',
                          danger: true,
                        });
                        if (!ok) return;
                        this.store.updateWorldPools((draft) => {
                          draft.pools[tierIdx].entries.splice(eIdx, 1);
                        }, '删除地图配置');
                      },
                    },
                    icon('trash', 12),
                  ),
                ),
              );
            });

      return h('div', { class: 'world-tier-group' }, header, ...rows);
    });

    const headBar = h(
      'div',
      { class: 'section world-list-header' },
      h(
        'div',
        { class: 'section-title', style: { marginBottom: 0 } },
        h('span', null, `三级地图池 (${totalEntries})`),
        h(
          'button',
          {
            class: 'link-btn',
            type: 'button',
            onclick: () => {
              this.editorOpen = !this.editorOpen;
              this.syncEditorVisibility();
              window.requestAnimationFrame(() => this.resize());
              this.renderTierList();
            },
          },
          this.editorOpen ? '收起参数' : '展开参数',
        ),
      ),
    );

    this.listBodyEl = h('div', { class: 'panel-body' }, headBar, ...tierSections);
    mount(this.listEl, this.listBodyEl);
    this.listBodyEl.scrollTop = prevScroll;
  }

  renderEntryEditor() {
    const prevScroll = this.editorBodyEl?.scrollTop ?? 0;
    const wp = this.getPools();
    const { pool, entry, tierIndex } = this.selectedContext(wp);

    if (!pool || !entry) {
      this.editorBodyEl = h(
        'div',
        { class: 'panel-body' },
        h(
          'div',
          { class: 'section' },
          h('div', { class: 'section-title' }, h('span', null, '地图项配置')),
          h('p', { class: 'field-hint' }, '请在左侧任意等级下选择或新增一条地图配置。'),
        ),
      );
      mount(this.editorEl, this.editorBodyEl);
      return;
    }

    const mutateEntry = (fn, label) => {
      this.hasManualEdits = true;
      this.store.updateWorldPools((draft) => {
        const target = draft.pools[tierIndex]?.entries?.find((e) => e.id === entry.id);
        if (target) fn(target, draft);
      }, label);
    };

    const changeLibrary = async (event) => {
      const input = event.target;
      const next = input.value.trim() || 'Main';
      input.value = entry.patternLibraryId;
      if (next === entry.patternLibraryId) return;
      const count = entry.regions.filter(r => !r.patternLibraryId && hasCustomTemplates(r)).length;
      if (count && !await confirmDialog({ title: '切换模板库？', message: `配方有 ${count} 个区域使用自定义名单。切换到 ${next} 后，将优先保留新库中同 ID 的条带。`, confirmText: '切换模板库' })) return;
      let validIds = null;
      try {
        const res = await fetch(`/api/map-pools/pattern?id=${encodeURIComponent(next)}`, { cache: 'no-store' });
        if (res.ok) {
          const data = (await res.json())?.data;
          if (Array.isArray(data?.stripTemplates)) {
            validIds = new Set(data.stripTemplates.map((t) => t.id));
            this.patternLibraryCache.set(next, data);
          }
        }
      } catch { /* ignore */ }
      this.slotResults[tierIndex] = null;
      mutateEntry((t) => {
        t.patternLibraryId = next;
        for (const region of t.regions) {
          if (region.patternLibraryId) continue;
          if (validIds && Array.isArray(region.allowedTemplateIds)) {
            region.allowedTemplateIds = region.allowedTemplateIds.filter((id) => validIds.has(id));
          } else {
            delete region.allowedTemplateIds;
            delete region.allowedTemplateFamilyIds;
          }
        }
      }, '修改模板库');
    };

    const floorProfile = worldEntryToFloorProfile(entry);
    const est = estimateFloorBudget(floorProfile, this.store.dungeon.stripTemplates, this.store.dungeon.cellTypes);
    const spawnSlotVal = entry.spawnRegionSlot === 'random' ? 'random' : String(entry.spawnRegionSlot ?? 0);

    // 1. 基础属性
    const basicSection = h(
      'div',
      { class: 'section' },
      h(
        'div',
        { class: 'section-title' },
        h('span', null, `${pool.name} · 地图配置`),
        h(
          'button',
          {
            class: 'link-btn',
            type: 'button',
            onclick: () => {
              this.editorOpen = false;
              this.syncEditorVisibility();
              window.requestAnimationFrame(() => this.resize());
              this.renderTierList();
            },
          },
          '收起',
        ),
      ),
      h(
        'div',
        { class: 'form-row-2' },
        h(
          'label',
          { class: 'mini-field' },
          h('span', null, '配置名称'),
          h('input', {
            class: 'input',
            type: 'text',
            value: entry.name,
            onchange: (e) => mutateEntry((t) => { t.name = e.target.value.trim() || t.name; }, '修改地图配置名称'),
          }),
        ),
        h(
          'label',
          { class: 'mini-field' },
          h('span', null, '所属等级'),
          h(
            'select',
            {
              class: 'select',
              onchange: (e) => {
                const nextTier = clamp(Number(e.target.value), 0, WORLD_TIER_COUNT - 1);
                if (nextTier === tierIndex) return;
                this.store.updateWorldPools((draft) => {
                  const list = draft.pools[tierIndex].entries;
                  const idx = list.findIndex((item) => item.id === entry.id);
                  if (idx < 0) return;
                  const [moved] = list.splice(idx, 1);
                  draft.pools[nextTier].entries.push(moved);
                }, '调整地图配置等级');
                this.selectedTierIndex = nextTier;
                this.collapsedTiers.delete(nextTier);
                this.renderAll();
              },
            },
            ...WORLD_TIER_NAMES.map((label, idx) =>
              h('option', { value: String(idx), selected: idx === tierIndex }, label),
            ),
          ),
        ),
      ),
      h(
        'div',
        { class: 'form-row-3', style: { marginTop: '6px' } },
        h(
          'label',
          { class: 'mini-field' },
          h('span', null, '抽取权重'),
          h('input', {
            class: 'input mono-input',
            type: 'number',
            min: '0.1',
            step: '0.5',
            value: String(entry.weight),
            onchange: (e) => mutateEntry((t) => {
              const v = Number(e.target.value);
              t.weight = Number.isFinite(v) && v > 0 ? v : 1;
            }, '修改抽取权重'),
          }),
        ),
        h(
          'label',
          { class: 'mini-field', title: '选择 Patterns 目录下的条带模板库文件（如 Main）' },
          h('span', null, '模板库 ID'),
          this.patternCatalog.length > 0
            ? h(
                'select',
                {
                  class: 'select',
                  onchange: changeLibrary,
                },
                ...(() => {
                  const curId = entry.patternLibraryId || 'Main';
                  const hasCur = this.patternCatalog.some((p) => p.id === curId);
                  const opts = this.patternCatalog.map((p) =>
                    h(
                      'option',
                      { value: p.id, selected: p.id === curId },
                      p.templateCount ? `${p.id} (${p.templateCount}条)` : p.id,
                    ),
                  );
                  if (!hasCur) {
                    opts.unshift(h('option', { value: curId, selected: true }, curId));
                  }
                  return opts;
                })(),
              )
            : h('input', {
                class: 'input mono-input',
                type: 'text',
                value: entry.patternLibraryId || 'Main',
                onchange: changeLibrary,
              }),
        ),
        h(
          'label',
          { class: 'mini-field', title: '同步到 Unity 时的环路留白策略' },
          h('span', null, '环路留白'),
          h(
            'select',
            {
              class: 'select',
              onchange: (e) => mutateEntry((t) => { t.ringSpacing = e.target.value; }, '修改环路留白'),
            },
            ...RING_SPACING.map((mode) =>
              h('option', { value: mode, selected: (entry.ringSpacing || 'balanced') === mode }, RING_SPACING_LABELS[mode]),
            ),
          ),
        ),
      ),
    );

    // 2. 出生点区域 + 可变数量区域配置（支持 1 ~ 12 个区域，不同阶视为独立类型）
    const regionLinks = Array.isArray(entry.regionLinks)
      ? entry.regionLinks
      : defaultRegionLinksForCount(entry.regions.length);
    const linkSet = new Set(regionLinks.map(([a, b]) => `${Math.min(a, b)}:${Math.max(a, b)}`));
    const allRegionPairs = [];
    for (let i = 0; i < entry.regions.length; i += 1) {
      for (let j = i + 1; j < entry.regions.length; j += 1) {
        allRegionPairs.push([i, j]);
      }
    }

    const regionsSection = h(
      'div',
      { class: 'section' },
      h(
        'div',
        { class: 'section-title' },
        h('span', null, `区域配置 (${entry.regions.length} 区 · ${regionLinks.length} 桥)`),
        entry.regions.length < MAX_REGION_SLOTS
          ? h(
              'button',
              {
                class: 'link-btn',
                type: 'button',
                onclick: () => mutateEntry((t) => {
                  const preset = DUNGEON_REGION_PRESETS[t.regions.length % DUNGEON_REGION_PRESETS.length];
                  t.regions.push({
                    id: `${preset.id}_${t.regions.length + 1}`,
                    regionTypeId: preset.id,
                    tier: preset.tier ?? 1,
                    name: preset.name,
                    shortName: preset.shortName,
                    color: preset.color,
                    stripMin: 4,
                    stripMax: 6,
                    maxNoLoop: 1,
                  });
                  t.regionLinks = defaultRegionLinksForCount(t.regions.length);
                }, '新增区域'),
              },
              '+ 添加区域',
            )
          : null,
      ),
      h(
        'label',
        { class: 'mini-field', style: { marginBottom: '8px' } },
        h('span', null, '指定出生点区域（留空则优先在1阶区随机）'),
        h(
          'select',
          {
            class: 'select',
            onchange: (e) => mutateEntry((t) => {
              t.spawnRegionSlot = e.target.value === 'random' ? 'random' : Number(e.target.value);
            }, '修改出生点区域'),
          },
          h('option', { value: 'random', selected: spawnSlotVal === 'random' }, '留空（随机出生）'),
          ...entry.regions.map((r, i) =>
            h('option', { value: String(i), selected: spawnSlotVal === String(i) }, `${slotLetter(i)} · ${r.name}`),
          ),
        ),
      ),
      ...entry.regions.map((region, idx) =>
        h(
          'div',
          { class: 'floor-region-card' },
          this.slotRecipeControls(entry, tierIndex, idx),
          h(
            'div',
            { class: 'floor-region-head' },
            h('input', {
              type: 'color',
              class: 'color-swatch-input',
              value: region.color,
              onchange: (e) => mutateEntry((t) => { t.regions[idx].color = e.target.value; }, '修改区域颜色'),
            }),
            h(
              'select',
              {
                class: 'select',
                disabled: Boolean(region.recipeId),
                onchange: (e) => {
                  const preset = DUNGEON_REGION_PRESETS.find((p) => p.id === e.target.value);
                  if (!preset) return;
                  mutateEntry((t) => {
                    t.regions[idx].regionTypeId = preset.id;
                    t.regions[idx].id = preset.id;
                    t.regions[idx].tier = preset.tier ?? 1;
                    t.regions[idx].name = preset.name;
                    t.regions[idx].shortName = preset.shortName;
                    t.regions[idx].color = preset.color;
                  }, '切换区域类型');
                },
              },
              ...DUNGEON_REGION_PRESETS.map((pr) =>
                h('option', { value: pr.id, selected: pr.id === (region.regionTypeId || region.id) }, pr.name),
              ),
            ),
            entry.spawnRegionSlot === 'random'
              ? h('span', { class: 'pill' }, `${slotLetter(idx)}·随机`)
              : idx === entry.spawnRegionSlot
                ? h('span', { class: 'pill spawn' }, `${slotLetter(idx)}·出生`)
                : h('span', { class: 'pill' }, `${slotLetter(idx)}·翼区`),
            entry.regions.length > 1
              ? h(
                  'button',
                  {
                    class: 'tree-action',
                    type: 'button',
                    title: '移除此区域',
                    onclick: () => mutateEntry((t) => {
                      if (t.regions.length <= 1) return;
                      t.regions.splice(idx, 1);
                      t.regionLinks = defaultRegionLinksForCount(t.regions.length);
                      if (typeof t.spawnRegionSlot === 'number' && t.spawnRegionSlot >= t.regions.length) {
                        t.spawnRegionSlot = 0;
                      }
                    }, '移除区域'),
                  },
                  icon('trash', 12),
                )
              : null,
          ),
          h(
            'fieldset',
            { class: 'form-row-3', disabled: Boolean(region.recipeId), style: { margin: '7px 0 0', padding: '0', border: '0' } },
            h(
              'label',
              { class: 'mini-field' },
              h('span', null, '最少条带'),
              h('input', {
                class: 'input mono-input',
                type: 'number',
                min: '3',
                max: '24',
                value: String(region.stripMin),
                onchange: (e) => mutateEntry((t) => {
                  const v = clamp(Math.round(Number(e.target.value) || 3), 3, 24);
                  t.regions[idx].stripMin = v;
                  if (t.regions[idx].stripMax < v) t.regions[idx].stripMax = v;
                }, '修改最少条带'),
              }),
            ),
            h(
              'label',
              { class: 'mini-field' },
              h('span', null, '最多条带'),
              h('input', {
                class: 'input mono-input',
                type: 'number',
                min: String(region.stripMin),
                max: '24',
                value: String(region.stripMax),
                onchange: (e) => mutateEntry((t) => {
                  t.regions[idx].stripMax = clamp(Math.round(Number(e.target.value) || t.regions[idx].stripMin), t.regions[idx].stripMin, 24);
                }, '修改最多条带'),
              }),
            ),
            h(
              'label',
              { class: 'mini-field' },
              h('span', null, '最多非环'),
              h('input', {
                class: 'input mono-input',
                type: 'number',
                min: '0',
                max: '20',
                value: String(region.maxNoLoop ?? 1),
                onchange: (e) => mutateEntry((t) => {
                  t.regions[idx].maxNoLoop = clamp(Math.round(Number(e.target.value) || 0), 0, 20);
                }, '修改最多非环'),
              }),
            ),
          ),
        ),
      ),
      allRegionPairs.length > 0
        ? h(
            'div',
            { style: { marginTop: '8px' } },
            h(
              'div',
              { class: 'field-hint', style: { display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: '4px' } },
              h('span', null, '跨区桥接拓扑（点击切换）'),
              h(
                'button',
                {
                  class: 'link-btn',
                  type: 'button',
                  onclick: () => mutateEntry((t) => {
                    t.regionLinks = defaultRegionLinksForCount(t.regions.length);
                  }, '恢复默认桥接拓扑'),
                },
                '默认拓扑',
              ),
            ),
            h(
              'div',
              { style: { display: 'flex', flexWrap: 'wrap', gap: '4px' } },
              ...allRegionPairs.map(([u, v]) => {
                const key = `${u}:${v}`;
                const active = linkSet.has(key);
                const label = `${slotLetter(u)}↔${slotLetter(v)}`;
                return h(
                  'button',
                  {
                    type: 'button',
                    class: `pill${active ? ' spawn' : ''}`,
                    style: { cursor: 'pointer', opacity: active ? 1 : 0.45 },
                    title: `${entry.regions[u]?.shortName || slotLetter(u)} ↔ ${entry.regions[v]?.shortName || slotLetter(v)}`,
                    onclick: () => mutateEntry((t) => {
                      const list = Array.isArray(t.regionLinks) ? [...t.regionLinks] : defaultRegionLinksForCount(t.regions.length);
                      const existingIdx = list.findIndex(([a, b]) => Math.min(a, b) === u && Math.max(a, b) === v);
                      if (existingIdx >= 0) list.splice(existingIdx, 1);
                      else list.push([u, v]);
                      t.regionLinks = list;
                    }, '切换跨区桥接'),
                  },
                  label,
                );
              }),
            ),
          )
        : null,
    );

    // 3. 拓扑结构（最小环长度 / 绿线连接 / 红区堆积 / 松散度 / 交叉）
    const loosenessPct = Math.round((entry.topology.looseness ?? 0.55) * 100);
    const topologySection = h(
      'div',
      { class: 'section' },
      h('div', { class: 'section-title' }, h('span', null, '拓扑结构与环路规则')),
      h(
        'div',
        { class: 'form-row-3' },
        h(
          'label',
          { class: 'mini-field', title: '任何闭合环路至少包含的条带数量（按条带数计）' },
          h('span', null, '最小环长度'),
          h('input', {
            class: 'input mono-input',
            type: 'number',
            min: '3',
            max: '20',
            value: String(entry.topology.minCycleLength ?? 4),
            onchange: (e) => mutateEntry((t) => {
              t.topology.minCycleLength = clamp(Math.round(Number(e.target.value) || 3), 3, 20);
            }, '修改最小环长度'),
          }),
        ),
        h(
          'label',
          { class: 'mini-field' },
          h('span', null, '最少环数'),
          h('input', {
            class: 'input mono-input',
            type: 'number',
            min: '1',
            max: '4',
            value: String(entry.topology.minLoopsPerRegion ?? 1),
            onchange: (e) => mutateEntry((t) => {
              t.topology.minLoopsPerRegion = clamp(Math.round(Number(e.target.value) || 1), 1, 4);
            }, '修改最少环数'),
          }),
        ),
        h(
          'label',
          { class: 'mini-field', title: '绿线闭合连接概率' },
          h('span', null, '额外成环率'),
          h('input', {
            class: 'input mono-input',
            type: 'number',
            min: '0',
            max: '1',
            step: '0.05',
            value: String(entry.topology.extraLoopChance ?? 0.4),
            onchange: (e) => mutateEntry((t) => {
              t.topology.extraLoopChance = clamp(Number(e.target.value) || 0, 0, 1);
            }, '修改额外成环率'),
          }),
        ),
      ),
      h(
        'label',
        { class: 'checkbox-row', style: { marginTop: '8px' } },
        h('input', {
          type: 'checkbox',
          checked: Boolean(entry.topology.localClustering),
          onchange: (e) => mutateEntry((t) => { t.topology.localClustering = e.target.checked; }, '切换局部密集堆积'),
        }),
        h('span', null, '启用局部密集堆积（红区多条带聚拢）'),
      ),
      h(
        'div',
        { class: 'looseness-box', style: { marginTop: '8px' } },
        h(
          'div',
          { class: 'looseness-head' },
          h('span', null, '结构松散度'),
          h('strong', { class: 'mono-val' }, `${loosenessPct}%`),
        ),
        h('input', {
          type: 'range',
          class: 'looseness-slider',
          min: '0',
          max: '100',
          step: '5',
          value: String(loosenessPct),
          onchange: (e) => mutateEntry((t) => { t.topology.looseness = clamp(Number(e.target.value) / 100, 0, 1); }, '调整松散度'),
        }),
      ),
      h(
        'div',
        { class: 'form-row-2', style: { marginTop: '6px', alignItems: 'center' } },
        h(
          'label',
          { class: 'checkbox-row' },
          h('input', {
            type: 'checkbox',
            checked: entry.topology.allowCrossing !== false,
            onchange: (e) => mutateEntry((t) => { t.topology.allowCrossing = e.target.checked; }, '切换区内单格交叉'),
          }),
          h('span', null, '允许区内交叉'),
        ),
        h(
          'label',
          { class: 'mini-field' },
          h('span', null, '交叉倾向'),
          h('input', {
            class: 'input mono-input',
            type: 'number',
            min: '0',
            max: '1',
            step: '0.05',
            disabled: entry.topology.allowCrossing === false,
            value: String(entry.topology.crossChance ?? 0.25),
            onchange: (e) => mutateEntry((t) => { t.topology.crossChance = clamp(Number(e.target.value) || 0, 0, 1); }, '修改交叉倾向'),
          }),
        ),
      ),
    );

    // 4. 预算与等级曲线
    const budgetAndProgSection = h(
      'div',
      { class: 'section' },
      h('div', { class: 'section-title' }, h('span', null, '预算与敌人等级曲线')),
      h(
        'div',
        { class: 'field-hint', style: { marginBottom: '6px' } },
        `留空自动：资 ${est.autoResourceMin}–${est.autoResourceMax} · 难 ${est.autoDifficultyMin}–${est.autoDifficultyMax}`,
      ),
      h(
        'div',
        { class: 'form-row-2' },
        h(
          'label',
          { class: 'mini-field' },
          h('span', null, '资源下限'),
          h('input', {
            class: 'input mono-input',
            type: 'number',
            min: '0',
            placeholder: `自动 ${est.autoResourceMin}`,
            value: entry.budget.resourceMin ?? '',
            onchange: (e) => mutateEntry((t) => {
              const raw = e.target.value.trim();
              t.budget.resourceMin = raw === '' ? null : Math.max(0, Number(raw) || 0);
            }, '修改资源下限'),
          }),
        ),
        h(
          'label',
          { class: 'mini-field' },
          h('span', null, '资源上限'),
          h('input', {
            class: 'input mono-input',
            type: 'number',
            min: '0',
            placeholder: `自动 ${est.autoResourceMax}`,
            value: entry.budget.resourceMax ?? '',
            onchange: (e) => mutateEntry((t) => {
              const raw = e.target.value.trim();
              t.budget.resourceMax = raw === '' ? null : Math.max(0, Number(raw) || 0);
            }, '修改资源上限'),
          }),
        ),
      ),
      h(
        'div',
        { class: 'form-row-2', style: { marginTop: '6px' } },
        h(
          'label',
          { class: 'mini-field' },
          h('span', null, '难度下限'),
          h('input', {
            class: 'input mono-input',
            type: 'number',
            min: '0',
            placeholder: `自动 ${est.autoDifficultyMin}`,
            value: entry.budget.difficultyMin ?? '',
            onchange: (e) => mutateEntry((t) => {
              const raw = e.target.value.trim();
              t.budget.difficultyMin = raw === '' ? null : Math.max(0, Number(raw) || 0);
            }, '修改难度下限'),
          }),
        ),
        h(
          'label',
          { class: 'mini-field' },
          h('span', null, '难度上限'),
          h('input', {
            class: 'input mono-input',
            type: 'number',
            min: '0',
            placeholder: `自动 ${est.autoDifficultyMax}`,
            value: entry.budget.difficultyMax ?? '',
            onchange: (e) => mutateEntry((t) => {
              const raw = e.target.value.trim();
              t.budget.difficultyMax = raw === '' ? null : Math.max(0, Number(raw) || 0);
            }, '修改难度上限'),
          }),
        ),
      ),
      h(
        'div',
        { class: 'form-row-3', style: { marginTop: '8px' } },
        h(
          'label',
          { class: 'mini-field' },
          h('span', null, '起始等级'),
          h('input', {
            class: 'input mono-input',
            type: 'number',
            min: '1',
            max: '99',
            value: String(entry.progression.baseLevel),
            onchange: (e) => mutateEntry((t) => { t.progression.baseLevel = clamp(Math.round(Number(e.target.value) || 1), 1, 99); }, '修改起始等级'),
          }),
        ),
        h(
          'label',
          { class: 'mini-field' },
          h('span', null, '每跳增幅'),
          h('input', {
            class: 'input mono-input',
            type: 'number',
            min: '0',
            max: '5',
            step: '0.25',
            value: String(entry.progression.levelPerHop),
            onchange: (e) => mutateEntry((t) => { t.progression.levelPerHop = clamp(Number(e.target.value) || 0, 0, 5); }, '修改每跳增幅'),
          }),
        ),
        h(
          'label',
          { class: 'mini-field' },
          h('span', null, '等级上限'),
          h('input', {
            class: 'input mono-input',
            type: 'number',
            min: '1',
            max: '999',
            value: String(entry.progression.maxLevel),
            onchange: (e) => mutateEntry((t) => { t.progression.maxLevel = clamp(Math.round(Number(e.target.value) || 20), 1, 999); }, '修改等级上限'),
          }),
        ),
      ),
    );

    // 3.5 商店/休整保底与跨级单向传送配置
    const g = entry.guarantees || { shopMin: 1, restMin: 1, perRegionShopMin: 0, perRegionRestMin: 0 };
    const tps = Array.isArray(entry.teleportsOut) ? entry.teleportsOut : [];
    const eps = Array.isArray(entry.entryPoints) ? entry.entryPoints : [];

    const guaranteeAndTeleportSection = h(
      'div',
      { class: 'section' },
      h('div', { class: 'section-title' }, h('span', null, '功能格保底与单向传送')),
      h(
        'div',
        { class: 'form-row-2' },
        h(
          'label',
          { class: 'mini-field' },
          h('span', null, '整图商店保底'),
          h('input', {
            class: 'input mono-input',
            type: 'number',
            min: '0',
            max: '20',
            value: String(g.shopMin ?? 1),
            onchange: (e) => mutateEntry((t) => {
              t.guarantees = { ...g, ...(t.guarantees || {}), shopMin: clamp(Math.round(Number(e.target.value) || 0), 0, 20) };
            }, '修改商店保底'),
          }),
        ),
        h(
          'label',
          { class: 'mini-field' },
          h('span', null, '整图休整保底'),
          h('input', {
            class: 'input mono-input',
            type: 'number',
            min: '0',
            max: '20',
            value: String(g.restMin ?? 1),
            onchange: (e) => mutateEntry((t) => {
              t.guarantees = { ...g, ...(t.guarantees || {}), restMin: clamp(Math.round(Number(e.target.value) || 0), 0, 20) };
            }, '修改休整保底'),
          }),
        ),
      ),
      h(
        'div',
        { class: 'form-row-2', style: { marginTop: '6px' } },
        h(
          'label',
          { class: 'mini-field' },
          h('span', null, '单区商店保底'),
          h('input', {
            class: 'input mono-input',
            type: 'number',
            min: '0',
            max: '10',
            value: String(g.perRegionShopMin ?? 0),
            onchange: (e) => mutateEntry((t) => {
              t.guarantees = { ...g, ...(t.guarantees || {}), perRegionShopMin: clamp(Math.round(Number(e.target.value) || 0), 0, 10) };
            }, '修改单区商店保底'),
          }),
        ),
        h(
          'label',
          { class: 'mini-field' },
          h('span', null, '单区休整保底'),
          h('input', {
            class: 'input mono-input',
            type: 'number',
            min: '0',
            max: '10',
            value: String(g.perRegionRestMin ?? 0),
            onchange: (e) => mutateEntry((t) => {
              t.guarantees = { ...g, ...(t.guarantees || {}), perRegionRestMin: clamp(Math.round(Number(e.target.value) || 0), 0, 10) };
            }, '修改单区休整保底'),
          }),
        ),
      ),
      h(
        'div',
        { class: 'field-hint', style: { display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginTop: '8px' } },
        h('span', null, `单向跨级传送 (${tps.length}) · 对应入口 (${eps.length})`),
        h(
          'button',
          {
            class: 'link-btn',
            type: 'button',
            onclick: () => mutateEntry((t) => {
              const list = Array.isArray(t.teleportsOut) ? [...t.teleportsOut] : [];
              const nextTarget = Math.min(WORLD_TIER_COUNT, tierIndex + 2);
              list.push({
                id: `tp_out_${list.length + 1}`,
                fromSlot: 0,
                targetLevel: nextTarget,
                targetRegionTypeId: nextTarget === 2 ? 'city_2' : 'space_3',
                entryTag: `from_${t.regions[0]?.regionTypeId || 'region'}`,
                oneWay: true,
              });
              t.teleportsOut = list;
            }, '新增单向传送'),
          },
          '+ 添加传送',
        ),
      ),
      ...tps.map((tp, tpIdx) =>
        h(
          'div',
          { class: 'form-row-3', style: { marginTop: '5px', alignItems: 'center' } },
          h(
            'select',
            {
              class: 'select',
              onchange: (e) => mutateEntry((t) => {
                t.teleportsOut[tpIdx].fromSlot = Number(e.target.value);
              }, '修改传送源区域'),
            },
            ...entry.regions.map((r, ri) =>
              h('option', { value: String(ri), selected: ri === tp.fromSlot }, `${slotLetter(ri)}·${r.shortName}`),
            ),
          ),
          h(
            'select',
            {
              class: 'select',
              onchange: (e) => mutateEntry((t) => {
                t.teleportsOut[tpIdx].targetLevel = Number(e.target.value);
              }, '修改传送目标级'),
            },
            ...[1, 2, 3].map((lv) => h('option', { value: String(lv), selected: lv === tp.targetLevel }, `→ ${lv}级`)),
          ),
          h(
            'button',
            {
              class: 'tree-action',
              type: 'button',
              title: '删除此传送',
              onclick: () => mutateEntry((t) => {
                t.teleportsOut.splice(tpIdx, 1);
              }, '删除传送'),
            },
            icon('trash', 12),
          ),
        ),
      ),
    );

    this.editorBodyEl = h('div', { class: 'panel-body' }, basicSection, regionsSection, topologySection, guaranteeAndTeleportSection, budgetAndProgSection);
    mount(this.editorEl, this.editorBodyEl);
    this.editorBodyEl.scrollTop = prevScroll;
  }

  renderToolbar() {
    const ui = this.store.ui;
    const toggles = [
      { key: 'floorShowGrid', label: '网格', icon: 'grid' },
      { key: 'floorShowRegions', label: '区域框', icon: 'eye' },
      { key: 'floorShowCells', label: '格子', icon: 'contents' },
      { key: 'floorShowLevels', label: '等级', icon: 'labels' },
      { key: 'floorShowGraph', label: '节点图', icon: 'layers' },
      { key: 'floorShowHeatmap', label: '距离热力', icon: 'spawn' },
    ];

    const currentEngine = this.getEngine ? this.getEngine() : 'offline';
    const engineSelect = this.getEngine && this.setEngine
      ? h(
          'select',
          {
            class: 'select',
            style: { width: 'auto', minWidth: '122px', height: '28px', fontSize: '12px', padding: '0 8px' },
            title: '选择地图生成引擎：Unity 实时与游戏实机完全一致；浏览器离线用于未开 Unity 时的快速推演',
            value: currentEngine,
            onchange: (e) => {
              this.setEngine(e.target.value);
              this.renderToolbar();
            },
          },
          h('option', { value: 'unity', selected: currentEngine === 'unity' }, 'Unity 实时'),
          h('option', { value: 'offline', selected: currentEngine === 'offline' }, '浏览器离线'),
        )
      : null;

    mount(
      this.toolbarEl,
      engineSelect,
      this.publishWorld && h('button', {class:'btn', type:'button', disabled:this.publishing, onclick:()=>void this.publishConfig()}, this.publishing ? '发布中…' : '发布到游戏'),
      h(
        'button',
        {
          class: 'btn primary',
          type: 'button',
          id: 'btn-world-generate-all',
          onclick: () => void this.generateAllFour(),
        },
        icon('generate', 14),
        h('span', null, '一键生成三张'),
      ),
      h(
        'button',
        {
          class: 'tool-btn',
          type: 'button',
          title: '全部适应画布 (F)',
          onclick: () => this.fitAll(),
        },
        icon('fit', 13),
        h('span', null, '适应'),
      ),
      h('span', { class: 'top-divider' }),
      h(
        'div',
        { class: 'tool-group' },
        ...toggles.map((t) =>
          h(
            'button',
            {
              class: `tool-btn${ui[t.key] ? ' active' : ''}`,
              type: 'button',
              title: t.label,
              onclick: () => this.store.toggleUi(t.key),
            },
            icon(t.icon, 13),
            h('span', null, t.label),
          ),
        ),
      ),
      h('span', { class: 'toolbar-spacer' }),
      h(
        'div',
        { class: 'tool-group' },
        h(
          'button',
          {
            class: `tool-btn${this.pendingPublishedUpdate ? ' active' : ''}`,
            type: 'button',
            title: '从项目 SecondFloor.map-pools.json 或默认三级配置载入（1级5区 / 2级1区 / 3级3区全太空）',
            onclick: () => void this.loadProjectOrDefaultPools(),
          },
          icon('layers', 13),
          h('span', null, this.pendingPublishedUpdate ? '有更新·同步' : '同步项目配置'),
        ),
        h(
          'label',
          {
            class: 'checkbox-row',
            style: { fontSize: '12px', gap: '4px', margin: '0 6px', whiteSpace: 'nowrap' },
            title: '自动监听项目 SecondFloor.map-pools.json 变化并同步',
          },
          h('input', {
            type: 'checkbox',
            checked: this.poolAutoSync,
            onchange: (e) => {
              this.poolAutoSync = e.target.checked;
              try { localStorage.setItem('plotweave:world-autosync:v1', String(this.poolAutoSync)); } catch { /* ignore */ }
              if (this.poolAutoSync) void this.pollPublishedPools({ force: true });
            },
          }),
          h('span', null, '自动更新'),
        ),
        h(
          'button',
          {
            class: 'tool-btn',
            type: 'button',
            title: '导入完整地图配置 JSON',
            onclick: () => void this.importJson(),
          },
          icon('import', 13),
          h('span', null, '导入整图 JSON'),
        ),
        h(
          'button',
          {
            class: 'tool-btn',
            type: 'button',
            id: 'btn-world-export-json',
            title: '下载包含全部三级地图配置的 JSON 副本（不改项目文件；写入请用「发布到游戏」）',
            onclick: () => this.exportJson(),
          },
          icon('export', 13),
          h('span', null, '导出整图 JSON'),
        ),
      ),
    );
  }

  renderSlot(tierIndex) {
    const wp = this.getPools();
    const pool = wp.pools[tierIndex];
    const els = this.slotEls[tierIndex];
    const result = this.slotResults[tierIndex];
    const selectedFilter = this.slotEntryFilter[tierIndex] || '';

    const selectEl = h(
      'select',
      {
        class: 'select world-box-select',
        'aria-label': `${pool.name}地图配置选择`,
        onchange: (e) => {
          this.slotEntryFilter[tierIndex] = e.target.value;
        },
      },
      h('option', { value: '', selected: selectedFilter === '' }, '全部随机（留空）'),
      ...pool.entries.map((entry) =>
        h('option', { value: entry.id, selected: selectedFilter === entry.id }, `${entry.name} (权 ${entry.weight})`),
      ),
    );

    mount(
      els.headEl,
      h('span', { class: 'pill spawn world-box-tier' }, pool.name),
      selectEl,
      h(
        'button',
        {
          class: 'btn primary small',
          type: 'button',
          disabled: pool.entries.length === 0,
          onclick: () => this.generateSlot(tierIndex),
        },
        icon('generate', 12),
        h('span', null, '生成'),
      ),
      h(
        'button',
        {
          class: 'tree-action',
          type: 'button',
          title: '适应此框画布',
          disabled: !result?.map,
          onclick: () => this.slotCanvases[tierIndex]?.fit(),
        },
        icon('fit', 12),
      ),
      h(
        'button',
        {
          class: 'tree-action',
          type: 'button',
          title: '放大查看此张地图',
          disabled: !result?.map,
          onclick: () => this.openZoom(tierIndex),
        },
        icon('plus', 12),
      ),
    );

    els.emptyEl.hidden = Boolean(result?.map);
    if (!result?.map) {
      mount(
        els.emptyEl,
        h(
          'div',
          { class: 'world-box-empty-inner' },
          h('div', { class: 'field-hint' }, pool.entries.length ? '点击右上「生成」或顶部「一键生成三张」预览地图' : '该级暂无地图配置'),
        ),
      );
      mount(els.footEl, h('span', { class: 'field-hint', style: { margin: 0 } }, `${pool.entries.length} 条可选配置 · 未生成`));
    } else {
      const m = result.map;
      const st = m.stats;
      const spawnSlot = m.spawnRegionSlot ?? 0;
      const spawnReg = m.regions[spawnSlot];
      const totalCycles = st.regions.reduce((sum, r) => sum + (r.cycles || 0), 0);
      mount(
        els.footEl,
        h('span', { class: `status-dot ${m.errors.length === 0 ? 'ok' : 'err'}` }),
        h('span', { class: 'world-foot-name', title: result.entryName }, `${result.entryName}${result.pickedRandomly ? ' (随机)' : ''}`),
        h('span', { class: 'world-foot-meta' }, `出生 ${slotLetter(spawnSlot)}·${spawnReg?.shortName || ''}`),
        h('span', { class: 'world-foot-meta' }, `${st.strips}条 · ${totalCycles}环${st.minCycleLength ? `(≥${st.minCycleLength})` : ''}`),
        h('span', { class: 'world-foot-meta' }, `商${st.shopCount ?? 0} 休${st.restCount ?? 0}${st.teleportCount ? ` 传${st.teleportCount}` : ''}${st.entryPointCount ? ` 入${st.entryPointCount}` : ''}`),
        h('span', { class: 'world-foot-meta' }, `资${st.totalResource} / 难${st.totalDifficulty}`),
        h('span', { class: 'world-foot-seed' }, result.seed),
      );
    }

    this.slotCanvases[tierIndex]?.render();
  }

  renderStatusbar() {
    const wp = this.getPools();
    const issues = validateWorldPools(wp);
    const totalEntries = wp.pools.reduce((sum, p) => sum + p.entries.length, 0);
    const readyCount = this.slotResults.filter((r) => Boolean(r?.map)).length;
    mount(
      this.statusbarEl,
      h(
        'span',
        { class: 'status-item' },
        h('span', { class: `status-dot ${issues.length ? 'warn' : 'ok'}` }),
        issues.length ? issues[0] : `三级共 ${totalEntries} 条配置 · 格式有效`,
      ),
      h('span', { class: 'spacer' }),
      h('span', { class: 'status-item' }, `已生成预览 ${readyCount}/${WORLD_TIER_COUNT}`),
    );
  }
}

export const WorldPlaceholderView = WorldView;
