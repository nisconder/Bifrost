import { ROOT } from '../data/tree.js';
import { ask, button, downloadText, el, fileSize, icon, menu, notice } from './ui.js';

export function mountFiles({ body, disk, openNote, state = {}, changed }) {
  const root = el('section', 'fm');
  root.setAttribute('aria-label', '文件管理器内容');
  root.tabIndex = -1;
  body.append(root);
  let cwd = state.cwd || ROOT, selected = state.selected || null;
  let view = state.view === 'list' ? 'list' : 'grid';
  let tree, generation = 0, closed = false;
  const history = [];

  const perform = operation => async (...args) => {
    try { await operation(...args); } catch (error) { notice(error.message); }
  };
  function navigate(id, record = true) {
    if (id === cwd) return;
    if (record) history.push(cwd);
    cwd = id; selected = null;
    render(); changed();
  }
  function select(id) {
    selected = id;
    for (const item of root.querySelectorAll('.fm-item')) {
      const active = item.dataset.fileId === id;
      item.classList.toggle('is-selected', active);
      item.setAttribute('aria-pressed', String(active));
    }
    const current = tree.nodes.get(id);
    root.querySelector('.fm-selection').textContent = current ? '已选中　' + current.name : '未选择项目';
    changed();
  }
  const open = perform(async node => {
    if (!node) return;
    if (node.kind === 'folder') navigate(node.id);
    else await openNote(node.id);
  });

  async function create(kind) {
    const parent = cwd;
    const folder = kind === 'folder';
    const suggested = tree.freeName(parent, folder ? '新建文件夹' : '未命名便笺.txt');
    const name = await ask({ title: folder ? '新建文件夹' : '新建便笺', label: '名称', value: suggested, confirm: '创建' });
    if (name === null) return;
    const node = await disk.edit(t => t.create(parent, name, kind));
    selected = node.id; await refresh(); changed();
    if (!folder) await openNote(node.id);
  }
  async function rename(node) {
    if (!node) return;
    const name = await ask({ title: '重命名', label: '新名称', value: node.name, confirm: '保存' });
    if (name !== null) await disk.edit(t => t.move(node.id, t.get(node.id).parentId, name));
  }
  async function move(node) {
    if (!node) return;
    const folders = [...tree.nodes.values()].filter(dest => dest.kind === 'folder' && dest.id !== node.parentId
      && dest.id !== node.id && !tree.ancestors(dest.id).some(parent => parent.id === node.id))
      .map(dest => [dest.id, dest.id === ROOT ? '/  工作磁盘' : tree.path(dest.id)])
      .sort((a, b) => a[1].localeCompare(b[1], 'zh-Hans'));
    if (!folders.length) { notice('新建一个目标文件夹后即可移动。'); return; }
    const dest = await ask({ title: '移动「' + node.name + '」', label: '目标文件夹', choices: folders, value: folders[0][0], confirm: '移动' });
    if (dest !== null) await disk.edit(t => t.move(node.id, dest));
  }
  async function remove(node) {
    if (!node) return;
    const message = node.kind === 'folder' ? '同时删除其中的文件和子文件夹。' : '将从工作磁盘中删除这个文本文件。';
    const yes = await ask({ title: '删除「' + node.name + '」？', message, danger: true, confirm: '删除' });
    if (yes) await disk.edit(t => t.remove(node.id, true));
  }
  const importInput = el('input');
  importInput.type = 'file'; importInput.accept = '.txt,text/plain'; importInput.multiple = true; importInput.hidden = true;
  importInput.setAttribute('aria-label', '选择要导入的文本文件');
  importInput.addEventListener('change', perform(async () => {
    const parent = cwd;
    const imports = await Promise.all([...importInput.files].map(async file => {
      if (!/\.txt$/iu.test(file.name) && file.type !== 'text/plain') throw new Error('请选择 .txt 文本文件。');
      return { name: file.name, content: await file.text() };
    }));
    if (!imports.length) return;
    const last = await disk.edit(t => imports.map(file => t.create(parent, t.freeName(parent, file.name), 'text', file.content)).at(-1));
    selected = last.id; await refresh(); changed();
    notice('已导入 ' + imports.length + ' 个文本文件。');
  }));
  function chooseImport() { importInput.value = ''; importInput.click(); }
  function actions(anchor, node) {
    menu(anchor, [
      ['打开', () => open(node), !node],
      ['重命名', perform(() => rename(node)), !node],
      ['移动到…', perform(() => move(node)), !node],
      ['导出 .txt', perform(async () => downloadText(await disk.read(t => t.get(node.id)))), node?.kind !== 'text'],
      ['导入 .txt…', chooseImport],
      ['删除', perform(() => remove(node)), !node],
    ]);
  }
  function goBack() {
    while (history.length) {
      const id = history.pop();
      if (tree.nodes.has(id)) { navigate(id, false); return; }
    }
  }
  function render() {
    if (!tree || closed) return;
    const focusedItem = root.contains(document.activeElement) ? document.activeElement.dataset.fileId : null;
    if (tree.nodes.get(cwd)?.kind !== 'folder') cwd = ROOT;
    if (tree.nodes.get(selected)?.parentId !== cwd) selected = null;
    const current = tree.folder(cwd), nodes = tree.list(cwd);
    const toolbar = el('div', 'fm-toolbar');
    const back = button('←', '返回上一位置', goBack, 'fc-button fc-square');
    back.disabled = !history.some(id => tree.nodes.has(id));
    const up = button('↑', '上一级文件夹', () => navigate(current.parentId), 'fc-button fc-square');
    up.disabled = cwd === ROOT;
    const address = el('nav', 'fm-address');
    address.setAttribute('aria-label', '文件路径');
    address.append(icon('drive', 22), button('A:', '工作磁盘根目录', () => navigate(ROOT), 'fm-crumb'));
    for (const parent of tree.ancestors(cwd)) {
      address.append(el('span', 'fm-separator', '/'), button(parent.name, '前往' + parent.name, () => navigate(parent.id), 'fm-crumb'));
    }
    const views = el('div', 'fm-views');
    for (const [key, glyph, name] of [['grid', '⊞', '图标视图'], ['list', '☰', '列表视图']]) {
      const ctrl = button(glyph, name, () => { view = key; render(); changed(); }, 'fc-button fc-square');
      ctrl.setAttribute('aria-pressed', String(view === key)); views.append(ctrl);
    }
    toolbar.append(back, up, address, views);

    const layout = el('div', 'fm-layout'), sidebar = el('nav', 'fm-sidebar');
    sidebar.setAttribute('aria-label', '文件位置');
    sidebar.append(el('div', 'fm-side-label', '位置'));
    function shortcut(node) {
      const shortcut = button('', '前往' + node.name, () => navigate(node.id), 'fm-shortcut');
      if (cwd === node.id) shortcut.setAttribute('aria-current', 'location');
      shortcut.append(icon(node.id === ROOT ? 'drive' : 'folder', 23, node.id), el('span', '', node.name));
      return shortcut;
    }
    sidebar.append(shortcut(tree.get(ROOT)), el('div', 'fm-side-label fm-folders-label', '文件夹'));
    const topFolders = tree.list(ROOT).filter(n => n.kind === 'folder');
    for (const node of topFolders) sidebar.append(shortcut(node));
    const pane = el('div', 'fm-pane'), heading = el('div', 'fm-heading');
    heading.append(el('h2', 'fm-title', current.name));
    const operations = el('div', 'fm-operations');
    const add = button('＋ 新建', '新建', () => menu(add, [
      ['新建便笺', perform(() => create('text'))], ['新建文件夹', perform(() => create('folder'))]
    ]), 'fc-button fc-primary');
    const more = button('···', '更多操作', () => actions(more, tree.nodes.get(selected)), 'fc-button fc-square fm-more');
    operations.append(add, more); heading.append(operations); pane.append(heading);

    const contents = el('div', 'fm-contents ' + (view === 'list' ? 'fm-list' : 'fm-grid'));
    if (!nodes.length) {
      const empty = el('div', 'fm-empty');
      empty.append(icon('folder', 52), el('strong', '', '文件夹是空的'), button('新建便笺', '在此新建便笺', perform(() => create('text')), 'fc-text-button'));
      contents.append(empty);
    }
    for (const node of nodes) {
      const item = el('button', 'fm-item' + (selected === node.id ? ' is-selected' : ''));
      item.type = 'button'; item.dataset.fileId = node.id;
      item.setAttribute('aria-label', node.name); item.setAttribute('aria-pressed', String(selected === node.id));
      item.title = '双击打开 ' + node.name;
      const meta = node.kind === 'folder' ? tree.list(node.id).length + ' 个项目' : fileSize(node.content);
      item.append(icon(node.kind, view === 'list' ? 28 : 49, node.id), el('span', 'fm-name', node.name), el('span', 'fm-meta', meta));
      item.addEventListener('click', () => select(node.id));
      item.addEventListener('dblclick', () => open(node));
      item.addEventListener('contextmenu', event => { event.preventDefault(); select(node.id); actions(item, node); });
      item.addEventListener('keydown', event => {
        if (event.key === 'Enter') { event.preventDefault(); select(node.id); open(node); }
        if (event.key === 'ContextMenu' || (event.shiftKey && event.key === 'F10')) { event.preventDefault(); select(node.id); actions(item, node); }
      });
      contents.append(item);
    }
    pane.append(contents); layout.append(sidebar, pane);
    const foot = el('div', 'fm-status');
    foot.append(el('span', 'fm-count', nodes.length + ' 个项目'), el('span', 'fm-selection', selected ? '已选中　' + tree.get(selected).name : '未选择项目'));
    root.replaceChildren(toolbar, layout, foot, importInput);
    if (focusedItem) [...contents.querySelectorAll('.fm-item')].find(n => n.dataset.fileId === focusedItem)?.focus({ preventScroll: true });
  }
  async function refresh() {
    const seq = ++generation;
    const latest = await disk.read();
    if (!closed && seq === generation) { tree = latest; render(); }
  }
  root.addEventListener('keydown', event => {
    if (!selected) return;
    if (event.key === 'F2' || event.key === 'Delete') {
      event.preventDefault();
      perform(event.key === 'F2' ? rename : remove)(tree.get(selected));
    }
  });
  const unsubscribe = disk.onChange(() => refresh().catch(error => notice(error.message)));
  refresh().catch(error => notice(error.message));
  return { state: () => ({ cwd, selected, view }), dispose: () => { closed = true; unsubscribe(); } };
}
