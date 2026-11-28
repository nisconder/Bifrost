import { ROOT } from '../data/tree.js';
import { button, el, notice } from './ui.js';
import { runCommand } from './commands.js';

export function mountTerminal({ body, disk, state = {}, changed }) {
  let cwd = state.cwd || ROOT, path = '/', busy = false, closed = false, draft = '', position = -1;
  const history = Array.isArray(state.history) ? state.history.slice(-60) : [];
  const log = Array.isArray(state.log) ? state.log.slice(-60) : [];
  const root = el('section', 'fterm'), head = el('div', 'fterm-bar');
  const where = el('span', 'fterm-where', '/');
  head.append(el('span', 'fterm-label', '工作目录'), where, button('命令帮助', '显示终端命令帮助', () => execute('help'), 'fterm-help'));
  const scroll = el('div', 'fterm-scroll');
  const output = el('div', 'fterm-output');
  output.setAttribute('role', 'log'); output.setAttribute('aria-label', '命令输出');
  const form = el('form', 'fterm-form'), prompt = el('label', 'fterm-prompt', '$');
  const input = el('input', 'fterm-input');
  input.setAttribute('aria-label', '终端命令'); input.autocomplete = 'off'; input.spellcheck = false;
  input.autocapitalize = 'off'; input.enterKeyHint = 'send';
  prompt.append(input); form.append(prompt);
  scroll.append(output, form); root.append(head, scroll); body.append(root);
  function append(entry) {
    const row = el('div', 'fterm-entry'), command = el('div', 'fterm-command');
    command.append(el('span', 'fterm-prefix', entry.path + ' $'), document.createTextNode(entry.command));
    row.append(command);
    if (entry.output) row.append(el('pre', entry.error ? 'fterm-error' : 'fterm-result', entry.output));
    output.append(row);
  }
  function intro() {
    output.append(el('div', 'fterm-intro', '输入 help 查看命令。带空格的路径请用引号包住。'));
  }
  if (!log.length) intro(); else for (const entry of log) append(entry);
  async function updatePath() {
    const result = await disk.read(tree => {
      const id = tree.nodes.get(cwd)?.kind === 'folder' ? cwd : ROOT;
      return { id, path: tree.path(id) };
    });
    if (closed) return;
    cwd = result.id; path = result.path; where.textContent = path; where.title = path;
  }
  async function execute(raw) {
    if (busy || !raw.trim()) return;
    busy = true; input.readOnly = true; input.value = '';
    history.push(raw); if (history.length > 60) history.shift();
    position = -1; draft = '';
    const entry = { command: raw, path, output: '' };
    try {
      const result = await runCommand(raw, cwd, disk);
      cwd = result.cwd;
      if (result.clear) { log.length = 0; output.replaceChildren(); }
      else { entry.output = result.output; log.push(entry); append(entry); }
      await updatePath();
    } catch (error) { entry.error = true; entry.output = error.message; log.push(entry); append(entry); }
    finally {
      if (log.length > 60) { log.shift(); output.querySelector('.fterm-entry')?.remove(); }
      busy = false; input.readOnly = false; changed();
      if (!closed) { input.focus({ preventScroll: true }); scroll.scrollTop = scroll.scrollHeight; }
    }
  }
  form.addEventListener('submit', event => { event.preventDefault(); execute(input.value); });
  input.addEventListener('keydown', event => {
    if (event.isComposing || busy) return;
    if (event.ctrlKey && event.key.toLowerCase() === 'l') { event.preventDefault(); execute('clear'); }
    if (!['ArrowUp', 'ArrowDown'].includes(event.key) || !history.length) return;
    event.preventDefault();
    if (event.key === 'ArrowUp') {
      if (position < 0) { draft = input.value; position = history.length; }
      position = Math.max(0, position - 1);
    } else if (position >= 0) {
      position++;
      if (position >= history.length) position = -1;
    }
    input.value = position < 0 ? draft : history[position];
    input.setSelectionRange(input.value.length, input.value.length);
  });
  const unsub = disk.onChange(() => updatePath().catch(error => notice(error.message)));
  updatePath().catch(error => notice(error.message));
  scroll.scrollTop = scroll.scrollHeight;
  return {
    state: () => ({ cwd, history: history.slice(-60), log: log.slice(-60).map(entry => ({ ...entry, output: entry.output.slice(0, 8000) })) }),
    dispose() { closed = true; unsub(); }
  };
}
