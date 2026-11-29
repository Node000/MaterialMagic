// Missing and fully blank constraints have no serialized representation (legacy recipes).
export const REGION_CELL_LABELS = Object.freeze({ battle:'战斗总数（含精英）', elite:'精英', reward:'奖励', event:'事件' });
export function normalizeCellRanges(raw) {
  if (raw == null) return undefined;
  const obj = v => typeof v === 'object' && v !== null && !Array.isArray(v);
  if (!obj(raw)) throw new Error('区域功能格范围必须是对象。');
  const result = {};
  for (const [key, row] of Object.entries(raw)) {
    if (!Object.hasOwn(REGION_CELL_LABELS,key)) throw new Error(`未知区域功能格：${key}`);
    if (row == null) continue;
    if (!obj(row) || Object.keys(row).some(k => k !== 'min' && k !== 'max')) throw new Error(`${REGION_CELL_LABELS[key]}范围格式错误。`);
    const {min=null,max=null} = row;
    if ([min,max].some(n => n !== null && (!Number.isSafeInteger(n) || n < 0))) throw new Error(`${REGION_CELL_LABELS[key]}数量必须是非负整数。`);
    if (min !== null && max !== null && min > max) throw new Error(`${REGION_CELL_LABELS[key]}下限不能大于上限。`);
    if (min !== null || max !== null) result[key] = {min,max};
  }
  if (result.battle?.max != null && result.elite?.min > result.battle.max) throw new Error('精英下限不能大于战斗总数上限。');
  return Object.keys(result).length ? result : undefined;
}
