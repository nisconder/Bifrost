export const ROOT = 'root';
const byName = new Intl.Collator('zh-Hans', { numeric: true });

function cleanName(value) {
  const name = String(value).trim().normalize('NFC');
  if (!name || name === '.' || name === '..' || /[\\/\u0000-\u001f]/u.test(name)) {
    throw new Error('请输入有效名称，名称中不能包含斜杠或控制字符。');
  }
  return name;
}

export class FileTree {
  constructor(records) {
    this.nodes = new Map(records.map(node => [node.id, node]));
    this.changed = new Set();
    this.deleted = new Set();
  }

  get(id) {
    const node = this.nodes.get(id);
    if (!node) throw new Error('文件或文件夹已不存在。');
    return node;
  }

  folder(id) {
    const node = this.get(id);
    if (node.kind !== 'folder') throw new Error('请选择文件夹。');
    return node;
  }

  list(parentId) {
    this.folder(parentId);
    return [...this.nodes.values()].filter(node => node.parentId === parentId)
      .sort((a, b) => a.kind === b.kind ? byName.compare(a.name, b.name) : a.kind === 'folder' ? -1 : 1);
  }

  child(parentId, name) {
    return [...this.nodes.values()].find(node => node.parentId === parentId && node.name === name);
  }

  ancestors(id) {
    const trail = [];
    let node = this.get(id);
    while (node.id !== ROOT) {
      trail.unshift(node);
      node = this.get(node.parentId);
    }
    return trail;
  }

  path(id) {
    return '/' + this.ancestors(id).map(node => node.name).join('/');
  }

  resolve(path, cwd = ROOT) {
    let node = this.get(path.startsWith('/') ? ROOT : cwd);
    for (const part of path.split('/').filter(Boolean)) {
      this.folder(node.id);
      if (part === '.') continue;
      if (part === '..') node = this.get(node.parentId || ROOT);
      else {
        node = this.child(node.id, part.normalize('NFC'));
        if (!node) throw new Error('找不到路径「' + path + '」。');
      }
    }
    if (path.endsWith('/')) this.folder(node.id);
    return node;
  }

  destination(path, cwd) {
    const trimmed = path.replace(/\/+$/u, '');
    const slash = trimmed.lastIndexOf('/');
    const name = cleanName(trimmed.slice(slash + 1));
    const parent = slash < 0 ? this.folder(cwd) : this.folder(this.resolve(trimmed.slice(0, slash) || '/', cwd).id);
    return { parentId: parent.id, name };
  }

  freeName(parentId, suggested) {
    const name = cleanName(suggested);
    const dot = name.lastIndexOf('.');
    const base = dot > 0 ? name.slice(0, dot) : name;
    const ext = dot > 0 ? name.slice(dot) : '';
    let candidate = name;
    for (let n = 2; this.child(parentId, candidate); n++) candidate = base + ' (' + n + ')' + ext;
    return candidate;
  }

  checkName(parentId, name, ownId) {
    this.folder(parentId);
    const previous = this.child(parentId, name);
    if (previous && previous.id !== ownId) throw new Error('这个文件夹里已有同名项目。');
  }

  put(node) {
    this.nodes.set(node.id, node);
    this.changed.add(node.id);
    return node;
  }

  create(parentId, inputName, kind = 'text', content = '') {
    const name = cleanName(inputName);
    this.checkName(parentId, name);
    const node = { id: crypto.randomUUID(), parentId, name, kind, mtime: Date.now() };
    if (kind === 'text') Object.assign(node, { content, revision: 1 });
    else if (kind !== 'folder') throw new Error('未知的文件类型。');
    return this.put(node);
  }

  move(id, parentId, inputName) {
    const node = this.get(id);
    if (id === ROOT) throw new Error('工作磁盘的位置固定。');
    const name = cleanName(inputName ?? node.name);
    this.checkName(parentId, name, id);
    if (id === parentId || this.ancestors(parentId).some(parent => parent.id === id)) {
      throw new Error('文件夹不能移动到自身或它的子文件夹。');
    }
    return this.put({ ...node, parentId, name, mtime: Date.now() });
  }

  write(id, content, expectedRevision) {
    const node = this.get(id);
    if (node.kind !== 'text') throw new Error('请选择文本文件。');
    if (node.content === content) return node;
    if (expectedRevision !== undefined && expectedRevision !== node.revision) {
      throw new Error('文件已在另一窗口修改。可将这份编辑另存为副本。');
    }
    return this.put({ ...node, content, revision: node.revision + 1, mtime: Date.now() });
  }

  remove(id, recursive = false) {
    const node = this.get(id);
    if (id === ROOT) throw new Error('工作磁盘不能删除。');
    if (node.kind === 'folder') {
      const children = this.list(id);
      if (children.length && !recursive) throw new Error('文件夹中还有内容。递归删除请使用 rm -r。');
      for (const child of children) this.remove(child.id, true);
    }
    this.nodes.delete(id);
    this.changed.delete(id);
    this.deleted.add(id);
  }
}

export function initialFiles() {
  const now = Date.now();
  const folder = (id, parentId, name) => ({ id, parentId, name, kind: 'folder', mtime: now });
  const note = (id, parentId, name, content) => ({ id, parentId, name, kind: 'text', content, revision: 1, mtime: now });
  return [
    folder(ROOT, null, '工作磁盘'), folder('docs', ROOT, '文稿'), folder('ideas', ROOT, '灵感'), folder('archive', ROOT, '归档'),
    note('guide', ROOT, '桌面指南.txt', '欢迎来到方寸桌面。\n\n双击文件夹浏览内容，双击文本文件开始编辑。使用「新建」写一张便笺，写入的文字会自动保存。\n\n通过左侧桌面图标或启动菜单打开应用。在任务栏上点选窗口可以来回切换。\n\n文件保存在当前浏览器的工作磁盘里。选择文本文件后，可通过「更多操作」导出一份 .txt 副本。'),
    note('commands', ROOT, '终端速查.txt', '常用命令\n\npwd              显示工作目录\nls               列出目录内容\ncd 文稿          进入文稿文件夹\nmkdir "我的 手稿"  新建带空格的文件夹\ntouch 草稿.txt   创建文本\ncat 草稿.txt     读取内容\n\n在终端输入 help 查看全部命令。'),
    note('draft', 'docs', '随手记.txt', '随手记\n\n'),
  ];
}
