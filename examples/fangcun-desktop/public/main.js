import { createDesktop } from './desktop/desktop.js';
import { openDisk } from './data/disk.js';
import { ROOT } from './data/tree.js';
import { readWindowLayout } from './data/layout.js';
import { mountFiles } from './apps/files.js';
import { mountNote } from './apps/notes.js';
import { mountTerminal } from './apps/terminal.js';
import { button, el, notice } from './apps/ui.js';

async function boot() {
  const disk = await openDisk();
  const [session, tree] = await Promise.all([disk.loadSession(), disk.read()]);
  const instances = new Map();
  const lastStates = { ...session?.apps };
  let ready = false, lastSaved = '';
  function saveSession() {
    if (!ready) return;
    for (const [id, instance] of instances) if (instance.state) lastStates[id] = instance.state();
    const value = { layout: shell.snapshot(), apps: { ...lastStates } };
    const serialized = JSON.stringify(value);
    if (serialized === lastSaved) return;
    lastSaved = serialized;
    disk.saveSession(value).catch(error => { lastSaved = ''; notice('桌面布局保存失败。' + error.message); });
  }
  async function openNote(fileId) {
    const node = await disk.read(t => t.get(fileId));
    if (node.kind !== 'text') throw new Error('请选择文本文件。');
    shell.open({ id: 'note:' + fileId, appId: 'notes', title: node.name + ' · 便笺' });
  }
  async function launch(appId) {
    if (appId === 'notes') {
      const dir = instances.get('files')?.state().cwd || lastStates.files?.cwd || ROOT;
      const note = await disk.edit(t => {
        const parent = t.nodes.get(dir)?.kind === 'folder' ? dir : ROOT;
        return t.create(parent, t.freeName(parent, '未命名便笺.txt'), 'text');
      });
      await openNote(note.id);
    } else if (appId === 'files' || appId === 'terminal') {
      shell.open({ id: appId, appId, title: appId === 'files' ? '文件管理器' : '命令终端' });
    }
  }
  const shell = createDesktop(document.getElementById('desktop'), {
    onLaunch: appId => launch(appId).catch(error => notice(error.message)),
    onMount({ id, appId, body }) {
      const props = { id, body, disk, openNote, state: lastStates[id], changed: saveSession, setTitle: title => shell.title(id, title) };
      const mount = { files: mountFiles, notes: mountNote, terminal: mountTerminal }[appId];
      if (mount) instances.set(id, mount(props));
    },
    onChange: saveSession,
    beforeClose: id => instances.get(id)?.beforeClose?.() ?? true,
    onClose(id) {
      const app = instances.get(id);
      if (app?.state) lastStates[id] = app.state();
      app?.dispose?.(); instances.delete(id); saveSession();
    }
  });
  const layout = readWindowLayout(session?.layout, tree);
  if (layout) shell.restore(layout);
  else await launch('files');
  ready = true; saveSession();
  window.addEventListener('pagehide', saveSession);
  document.addEventListener('visibilitychange', () => { if (document.hidden) saveSession(); });
}

boot().catch(error => {
  const box = el('main', 'fc-boot-error');
  box.append(el('h1', '', '方寸桌面未能启动'), el('p', '', error.message),
    el('p', '', '请允许浏览器为本地站点存储数据，然后重新打开桌面。'),
    button('重新打开', '重新打开桌面', () => location.reload(), 'fc-button fc-primary'));
  document.getElementById('desktop').replaceChildren(box);
});
