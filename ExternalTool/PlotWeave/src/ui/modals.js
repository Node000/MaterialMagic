/**
 * 模态框与轻提示。所有对话框都挂到 #modal-root / #toast-root。
 */

import { h, mount, qs, icon } from './dom.js';

const modalRoot = () => qs('#modal-root');
const toastRoot = () => qs('#toast-root');

let openCount = 0;

export function openModal({ title, subtitle = '', body, footer = null, size = '', onClose = null }) {
  const root = modalRoot();
  const backdrop = h('div', { class: 'modal-backdrop' });
  const close = () => {
    if (!backdrop.isConnected) return;
    backdrop.remove();
    openCount = Math.max(0, openCount - 1);
    document.removeEventListener('keydown', onKey);
    if (openCount === 0) document.body.style.removeProperty('overflow');
    onClose?.();
  };
  const onKey = (event) => {
    if (event.key === 'Escape') {
      event.stopPropagation();
      close();
    }
  };

  const modal = h(
    'div',
    { class: `modal ${size}`.trim(), role: 'dialog', 'aria-modal': 'true' },
    h(
      'div',
      { class: 'modal-head' },
      h(
        'div',
        null,
        h('h2', { class: 'modal-title' }, title),
        subtitle ? h('p', { class: 'modal-sub' }, subtitle) : null,
      ),
      h(
        'button',
        { class: 'btn icon ghost modal-close', title: '关闭', 'aria-label': '关闭', onclick: close },
        icon('close'),
      ),
    ),
    h('div', { class: 'modal-body' }, body),
    footer
      ? h('div', { class: 'modal-foot' }, footer)
      : null,
  );

  backdrop.addEventListener('pointerdown', (event) => {
    if (event.target === backdrop) close();
  });
  backdrop.append(modal);
  root.append(backdrop);
  openCount += 1;
  document.body.style.overflow = 'hidden';
  document.addEventListener('keydown', onKey);

  const focusTarget =
    modal.querySelector('input:not([type="hidden"]), textarea, select, .modal-foot .btn.primary') ||
    modal.querySelector('.modal-foot .btn:last-child') ||
    modal.querySelector('button:not(.modal-close)');
  window.setTimeout(() => focusTarget?.focus(), 30);

  return { backdrop, modal, body: modal.querySelector('.modal-body'), footer, close };
}

export function confirmDialog({
  title = '确认操作',
  message = '',
  confirmText = '确认',
  cancelText = '取消',
  danger = false,
} = {}) {
  return new Promise((resolve) => {
    let settled = false;
    const finish = (value) => {
      if (settled) return;
      settled = true;
      resolve(value);
      dialog.close();
    };
    const dialog = openModal({
      title,
      size: 'narrow',
      body: h('p', { style: { margin: '0', color: 'var(--muted)', lineHeight: '1.7' } }, message),
      footer: [
        h('div', { class: 'spacer' }),
        h('button', { class: 'btn', onclick: () => finish(false) }, cancelText),
        h(
          'button',
          { class: `btn ${danger ? 'danger' : 'primary'}`, onclick: () => finish(true) },
          confirmText,
        ),
      ],
      onClose: () => finish(false),
    });
  });
}

export function toast(message, { type = 'info', detail = '', timeout = 3200 } = {}) {
  const root = toastRoot();
  if (!root) return;
  const node = h(
    'div',
    { class: `toast ${type}` },
    message,
    detail ? h('small', null, detail) : null,
  );
  root.append(node);
  window.setTimeout(() => {
    node.style.transition = 'opacity 160ms ease, transform 160ms ease';
    node.style.opacity = '0';
    node.style.transform = 'translateY(4px)';
    window.setTimeout(() => node.remove(), 180);
  }, timeout);
}

export function openTextViewer({ title, subtitle = '', text, filename = 'plotweave.json', actions = [] }) {
  const textarea = h('textarea', {
    class: 'textarea import-area',
    readonly: true,
    spellcheck: 'false',
  });
  textarea.value = text;
  const copy = async () => {
    try {
      await navigator.clipboard.writeText(text);
      toast('已复制到剪贴板', { type: 'success' });
    } catch {
      textarea.select();
      document.execCommand('copy');
      toast('已复制到剪贴板', { type: 'success' });
    }
  };
  const dialog = openModal({
    title,
    subtitle,
    size: 'wide',
    body: textarea,
    footer: [
      h('div', { class: 'spacer' }),
      h('button', { class: 'btn', onclick: copy }, '复制'),
      h(
        'button',
        {
          class: 'btn primary',
          onclick: () => {
            const blob = new Blob([text], { type: 'application/json;charset=utf-8' });
            const url = URL.createObjectURL(blob);
            const link = h('a', { href: url, download: filename, style: { display: 'none' } });
            document.body.append(link);
            link.click();
            link.remove();
            window.setTimeout(() => URL.revokeObjectURL(url), 1000);
            toast('已导出文件', { type: 'success', detail: filename });
          },
        },
        '下载',
      ),
      ...actions,
    ],
  });
  return dialog;
}

export function openFormModal({ title, subtitle = '', fields, onSubmit, submitText = '保存', size = '' }) {
  const form = h('form', { class: 'modal-form' }, fields);
  const dialog = openModal({
    title,
    subtitle,
    size,
    body: form,
    footer: [
      h('div', { class: 'spacer' }),
      h('button', { class: 'btn', type: 'button', onclick: () => dialog.close() }, '取消'),
      h('button', { class: 'btn primary', type: 'button', onclick: () => form.requestSubmit() }, submitText),
    ],
  });
  form.addEventListener('submit', (event) => {
    event.preventDefault();
    const data = Object.fromEntries(new FormData(form).entries());
    const result = onSubmit(data, dialog);
    if (result !== false) dialog.close();
  });
  return dialog;
}

export function openHelp() {
  const body = h(
    'div',
    { class: 'help-grid' },
    helpCard('模式一 · 条带模板', [
      h('p', null, '条带支持任意四连通多格形状与父子变体，任意格皆可作为门或单格交叉点，也支持单模板格数上下限与模糊格类型池。'),
      h('p', { style: { marginTop: '6px' } }, '「保存模板库」或 Ctrl+S 直接覆写项目 Assets/Resources/Data/Maps/Patterns/Main.patterns.json；开启「自动更新」可监听项目文件变更。'),
    ]),
    helpCard('模式二 · 区域配方', [
      h('p', null, '配置单个区域的条带数、环路、保底、格数范围与可用条带，支持浏览器预览普通区/出生区与外部桥接接口。'),
      h('p', { style: { marginTop: '6px' } }, '「保存配方」或 Ctrl+S 统一覆写项目 Assets/Resources/Data/Maps/SecondFloor.region-recipes.json；检测到未同步本地配方时会自动阻止覆盖并提示合并。'),
    ]),
    helpCard('模式三 · 完整地图与快捷键', [
      h('p', null, '把区域配方应用到 1/2/3 级区域槽并配置跨区桥与传送。必须先通过「Unity 实时」预览全部待发布候选，再点「发布到游戏」写入 SecondFloor.map-pools.json。'),
      h(
        'ul',
        { style: { marginTop: '6px' } },
        h('li', null, '1 / 2 / 3：切换「条带模板 / 区域配方 / 完整地图」。'),
        h('li', null, 'Ctrl+S：原地保存当前工作区到对应项目文件（完整地图需点「发布到游戏」）。'),
        h('li', null, 'F：适应画布；G：开关网格；Ctrl+Z / Ctrl+Shift+Z：撤销 / 重做。'),
      ),
    ]),
    helpCard('保存 / 导出 / 发布语义', [
      h('p', null, '• 保存：原地写入项目磁盘对应文件（Git 可直接跟踪）。'),
      h('p', { style: { marginTop: '6px' } }, '• 导出副本：仅浏览器下载外部 JSON/PNG 备份，不改项目文件；低频导入/导出备份入口在顶栏工程菜单（▾）。'),
      h('p', { style: { marginTop: '6px' } }, '• 发布到游戏：经 Unity 实时校验后覆写正式地图池 SecondFloor.map-pools.json。'),
    ]),
  );
  openModal({
    title: 'PlotWeave · 类银河城地牢编辑器说明',
    subtitle: '条带模板 · 区域配方 · 完整地图组装与发布',
    size: 'wide',
    body,
    footer: [
      h('div', { class: 'spacer' }),
      h('button', { class: 'btn primary', onclick: () => qs('.modal-close')?.click() }, '知道了'),
    ],
  });
}

function helpCard(title, children) {
  return h('div', { class: 'help-card' }, h('h3', null, title), ...children);
}

export { mount };
