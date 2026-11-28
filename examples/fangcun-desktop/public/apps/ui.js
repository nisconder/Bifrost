export function el(tag, className, text) {
  const node = document.createElement(tag);
  if (className) node.className = className;
  if (text !== undefined) node.textContent = text;
  return node;
}

export function button(text, label, action, className = 'fc-button') {
  const node = el('button', className, text);
  node.type = 'button';
  node.title = label;
  node.setAttribute('aria-label', label);
  node.addEventListener('click', action);
  return node;
}

const folderColors = {
  docs: ['#e3ad5c', '#ffe4a0', '#c28a42'], ideas: ['#d99798', '#f8c3b6', '#b67a80'],
  archive: ['#88b2a1', '#c4dfbf', '#70938a'], default: ['#dbb565', '#f5dea2', '#b48c4b']
};

// Small bitmap drawings stay aligned to physical pixels at every display size.
export function icon(kind, size = 32, variant) {
  const canvas = el('canvas', 'fc-icon');
  canvas.width = 32;
  canvas.height = 28;
  canvas.style.width = size + 'px';
  canvas.style.height = Math.round(size * 28 / 32) + 'px';
  canvas.setAttribute('aria-hidden', 'true');
  const ctx = canvas.getContext('2d');
  const ink = '#353d42';
  function rect(x, y, w, h, fill) { ctx.fillStyle = fill; ctx.fillRect(x, y, w, h); }
  if (kind === 'folder') {
    const [mid, light, shade] = folderColors[variant] || folderColors.default;
    rect(3, 5, 10, 2, ink); rect(2, 7, 13, 18, ink); rect(14, 8, 14, 17, ink);
    rect(4, 7, 8, 4, light); rect(4, 10, 22, 11, shade); rect(7, 9, 7, 2, mid);
    rect(5, 12, 24, 2, ink); rect(4, 14, 26, 9, ink); rect(3, 22, 25, 3, ink);
    rect(6, 14, 22, 2, light); rect(6, 16, 22, 5, mid); rect(5, 21, 22, 2, mid);
    rect(25, 16, 2, 5, shade); rect(6, 23, 20, 1, shade);
  } else if (kind === 'text') {
    rect(7, 2, 15, 2, ink); rect(6, 4, 2, 21, ink); rect(8, 4, 13, 20, '#fffcf0');
    rect(21, 4, 2, 2, ink); rect(23, 6, 2, 2, ink); rect(21, 6, 2, 2, '#afbdce');
    rect(20, 4, 1, 5, ink); rect(20, 8, 7, 2, ink); rect(25, 10, 2, 15, ink);
    rect(8, 10, 17, 14, '#f5f0dd'); rect(8, 24, 17, 2, ink); rect(23, 11, 2, 13, '#d4ceb7');
    rect(10, 12, 11, 2, '#657a9a'); rect(10, 16, 10, 1, '#84919a'); rect(10, 19, 7, 1, '#84919a');
  } else {
    rect(6, 5, 20, 2, ink); rect(4, 7, 24, 3, ink); rect(3, 10, 26, 13, ink);
    rect(5, 10, 22, 4, '#d7d9c6'); rect(6, 8, 19, 2, '#ebecd9');
    rect(5, 15, 22, 6, '#a5aaa1'); rect(7, 16, 14, 2, ink);
    rect(23, 17, 2, 2, '#385dab'); rect(7, 20, 16, 1, '#ced0bb');
  }
  return canvas;
}

export function fileSize(text) {
  const length = new Blob([text || '']).size;
  return length < 1024 ? length + ' B' : (length / 1024).toFixed(1) + ' KB';
}

export function downloadText(node) {
  const url = URL.createObjectURL(new Blob([node.content], { type: 'text/plain;charset=utf-8' }));
  const link = el('a');
  link.href = url;
  link.download = /\.txt$/iu.test(node.name) ? node.name : node.name + '.txt';
  document.body.append(link);
  link.click();
  link.remove();
  setTimeout(() => URL.revokeObjectURL(url), 1500);
}

export function notice(message) {
  document.querySelector('.fc-notice')?.remove();
  const box = el('div', 'fc-notice', message);
  box.setAttribute('role', 'status');
  const dismiss = button('×', '关闭消息', () => box.remove(), 'fc-notice-close');
  box.append(dismiss);
  document.body.append(box);
  setTimeout(() => box.remove(), 5500);
}

export function ask({ title, label, value, choices, message, confirm = '确定', danger = false }) {
  return new Promise(resolve => {
    const dialog = el('dialog', 'fc-dialog');
    dialog.setAttribute('aria-label', title);
    const form = el('form', 'fc-dialog-form');
    const heading = el('h2', 'fc-dialog-title', title);
    form.append(heading);
    if (message) form.append(el('p', 'fc-dialog-message', message));
    let input;
    if (label) {
      const field = el('label', 'fc-field', label);
      input = el(choices ? 'select' : 'input');
      if (choices) for (const [id, name] of choices) {
        const option = el('option', '', name);
        option.value = id; input.append(option);
      }
      input.value = value || '';
      input.required = true;
      field.append(input); form.append(field);
    }
    const actions = el('div', 'fc-dialog-actions');
    const cancel = button('取消', '取消', () => dialog.close('cancel'));
    const ok = el('button', danger ? 'fc-button fc-danger' : 'fc-button fc-primary', confirm);
    ok.type = 'submit';
    actions.append(cancel, ok); form.append(actions); dialog.append(form);
    form.addEventListener('submit', e => { e.preventDefault(); dialog.close('ok'); });
    dialog.addEventListener('close', () => {
      const answer = dialog.returnValue === 'ok' ? (input ? input.value : true) : null;
      dialog.remove();
      resolve(answer);
    }, { once: true });
    document.body.append(dialog); dialog.showModal();
    (input || (danger ? cancel : ok)).focus();
    if (input?.tagName === 'INPUT') {
      const dot = input.value.lastIndexOf('.');
      input.setSelectionRange(0, dot > 0 ? dot : input.value.length);
    }
  });
}

let closeMenu;
export function menu(anchor, entries) {
  closeMenu?.();
  const popup = el('div', 'fc-menu');
  popup.setAttribute('role', 'menu');
  const items = [];
  const close = () => {
    popup.remove();
    document.removeEventListener('pointerdown', outside, true);
    document.removeEventListener('keydown', onKey, true);
    if (closeMenu === close) closeMenu = null;
  };
  const outside = e => { if (!popup.contains(e.target)) close(); };
  const onKey = e => {
    if (e.key === 'Escape') { e.preventDefault(); close(); anchor.focus(); }
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
      e.preventDefault();
      const step = e.key === 'ArrowDown' ? 1 : -1;
      items[(items.indexOf(document.activeElement) + step + items.length) % items.length]?.focus();
    }
  };
  for (const [label, action, disabled = false] of entries) {
    const item = button(label, label, () => { close(); anchor.focus(); action(); }, 'fc-menu-item');
    item.setAttribute('role', 'menuitem'); item.disabled = disabled;
    if (!disabled) items.push(item);
    popup.append(item);
  }
  document.body.append(popup);
  const rect = anchor.getBoundingClientRect();
  popup.style.left = Math.max(4, Math.min(rect.left, innerWidth - popup.offsetWidth - 6)) + 'px';
  popup.style.top = (rect.bottom + popup.offsetHeight > innerHeight - 4
    ? Math.max(4, rect.top - popup.offsetHeight - 3) : rect.bottom + 3) + 'px';
  document.addEventListener('pointerdown', outside, true);
  document.addEventListener('keydown', onKey, true);
  closeMenu = close; items[0]?.focus();
}
