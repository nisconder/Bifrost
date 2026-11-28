import { ROOT } from '../data/tree.js';
import { ask, button, downloadText, el, icon, notice } from './ui.js';

export function mountNote({ body, id, disk, setTitle, openNote }) {
  const fileId = id.slice('note:'.length);
  const root = el('section', 'fnote');
  const bar = el('div', 'fnote-bar'), path = el('span', 'fnote-path', '正在读取…');
  const saveNow = button('保存', '立即保存', () => flush());
  const exportBtn = button('导出 .txt', '导出便笺文本', () => {
    if (record) downloadText({ ...record, content: editor.value });
  });
  bar.append(icon('text', 22), path, saveNow, exportBtn);
  const paper = el('div', 'fnote-paper'), editor = el('textarea', 'fnote-editor');
  editor.setAttribute('aria-label', '便笺正文'); editor.placeholder = '开始写下你的想法…';
  editor.spellcheck = false; editor.disabled = true;
  paper.append(editor);
  const foot = el('div', 'fnote-foot'), status = el('span', 'fnote-status', '读取中');
  const count = el('span', 'fnote-count', '0 字');
  const copy = button('另存副本', '将当前编辑另存为副本', () => saveCopy().catch(error => notice(error.message)), 'fc-text-button');
  copy.hidden = true; status.setAttribute('role', 'status');
  foot.append(status, copy, count); root.append(bar, paper, foot); body.append(root);
  let record, savedText = '', pending = null, writingText = null, closed = false, generation = 0;
  let pathIds = new Set([fileId]);
  const journalKey = 'fangcun-draft:' + fileId;
  function setJournal(value) {
    try {
      if (value === null) sessionStorage.removeItem(journalKey);
      else sessionStorage.setItem(journalKey, JSON.stringify(value));
    } catch { /* The IndexedDB save remains active when browser journal space is full. */ }
  }
  function saved(text, error = false) {
    status.textContent = text; status.classList.toggle('has-error', error); copy.hidden = !error;
  }
  function updateCount() { count.textContent = Array.from(editor.value).length + ' 字'; }
  function rememberDraft() {
    setJournal({ content: editor.value, revision: record?.revision, writing: writingText });
  }
  async function saveLoop() {
    try {
      while (record && editor.value !== savedText) {
        const content = editor.value;
        writingText = content;
        rememberDraft();
        saved('正在保存…');
        record = await disk.edit(tree => tree.write(fileId, content, record.revision));
        savedText = content;
        writingText = null;
      }
      if (!record) return false;
      setJournal(null); saved('已保存'); return true;
    } catch (error) { writingText = null; saved(error.message, true); return false; }
  }
  function flush() {
    if (!record) return Promise.resolve(false);
    if (!pending) pending = saveLoop().finally(() => { pending = null; });
    return pending;
  }
  async function reload(first = false) {
    const seq = ++generation;
    const info = await disk.read(tree => {
      const node = tree.nodes.get(fileId);
      return node ? { node, path: tree.path(fileId), trail: tree.ancestors(fileId).map(part => part.id) } : null;
    });
    if (closed || seq !== generation) return;
    if (!info) {
      saved('原文件已删除，可将内容另存为副本。', true);
      return;
    }
    pathIds = new Set(info.trail);
    path.textContent = info.path; path.title = info.path;
    setTitle(info.node.name + ' · 便笺');
    if (first || (!pending && editor.value === savedText)) {
      record = info.node; savedText = record.content;
      if (editor.value !== savedText) editor.value = savedText;
      editor.disabled = false; updateCount(); saved('已保存');
      if (first) {
        let draft;
        try { draft = JSON.parse(sessionStorage.getItem(journalKey)); } catch { /* No usable interrupted edit. */ }
        if (typeof draft?.content === 'string' && draft.content !== savedText) {
          editor.value = draft.content; updateCount();
          const previousWriteCommitted = draft.revision + 1 === record.revision && draft.writing === record.content;
          if (draft.revision === record.revision || previousWriteCommitted) flush();
          else saved('检测到未写入的编辑，可另存副本。', true);
        }
      }
    }
  }
  async function saveCopy() {
    const newNote = await disk.edit(tree => {
      const parent = tree.nodes.get(record?.parentId)?.kind === 'folder' ? record.parentId : ROOT;
      const base = (record?.name || '便笺').replace(/\.txt$/iu, '');
      return tree.create(parent, tree.freeName(parent, base + ' 副本.txt'), 'text', editor.value);
    });
    setJournal(null);
    savedText = editor.value;
    await openNote(newNote.id);
    await reload();
    notice('已保存副本「' + newNote.name + '」。');
  }
  editor.addEventListener('input', () => {
    updateCount(); rememberDraft(); flush();
  });
  editor.addEventListener('keydown', event => {
    if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 's') {
      event.preventDefault(); flush();
    }
  });
  const unsub = disk.onChange(ids => { if (ids.some(id => pathIds.has(id))) reload().catch(e => notice(e.message)); });
  reload(true).catch(error => saved(error.message, true));
  return {
    async beforeClose() {
      if (!record || editor.value === savedText) return true;
      if (await flush()) return true;
      const discard = await ask({ title: '关闭这张便笺？', message: '这次编辑尚未写入。取消可返回并另存副本。', confirm: '放弃编辑并关闭', danger: true });
      if (discard) setJournal(null);
      return Boolean(discard);
    },
    dispose() { closed = true; unsub(); },
  };
}
