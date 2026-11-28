import { ROOT } from '../data/tree.js';

export const commandGuide = [
  ['help', '显示这份命令表'], ['pwd', '显示当前路径'], ['ls [路径]', '列出文件和文件夹'],
  ['cd [路径]', '进入文件夹，无参数回到根目录'], ['mkdir 路径', '创建文件夹'],
  ['touch 路径', '创建空白文本文件'], ['cat 文件', '阅读文本'],
  ['mv 源 目标', '移动或重命名'], ['rm [-r] 路径', '删除项目，-r 包含子文件'],
  ['clear', '清空当前终端']
];

export function splitCommand(line) {
  const words = [];
  let value = '', quote = '', escape = false, started = false;
  for (const char of line) {
    if (escape) { value += char; escape = false; }
    else if (char === '\\' && quote !== "'") { escape = true; started = true; }
    else if (quote) {
      if (char === quote) quote = '';
      else value += char;
    } else if (char === '"' || char === "'") { quote = char; started = true; }
    else if (/\s/u.test(char)) {
      if (started) words.push(value);
      value = ''; started = false;
    } else { value += char; started = true; }
  }
  if (quote || escape) throw new Error('引号或转义未结束。带空格的路径请用一对引号包住。');
  if (started) words.push(value);
  return words;
}

const mutating = new Set(['mkdir', 'touch', 'mv', 'rm']);
export async function runCommand(line, cwd, disk) {
  const [command, ...args] = splitCommand(line);
  if (!command) return { cwd, output: '' };
  const spec = commandGuide.find(([syntax]) => syntax.split(' ')[0] === command);
  if (!spec) throw new Error('没有命令「' + command + '」。输入 help 查看可用命令。');
  const usage = () => { throw new Error('用法　' + spec[0]); };
  const run = tree => {
    if (tree.nodes.get(cwd)?.kind !== 'folder') cwd = ROOT;
    let output = '';
    if (command === 'help' || command === 'clear' || command === 'pwd') {
      if (args.length) usage();
      if (command === 'help') output = commandGuide.map(([name, about]) => name.padEnd(15) + '  ' + about).join('\n');
      if (command === 'pwd') output = tree.path(cwd);
      return { cwd, output, clear: command === 'clear' };
    }
    if (command === 'ls' || command === 'cd') {
      if (args.length > 1) usage();
      const node = args.length ? tree.resolve(args[0], cwd) : tree.get(command === 'cd' ? ROOT : cwd);
      if (command === 'cd') cwd = tree.folder(node.id).id;
      else if (node.kind === 'folder') output = tree.list(node.id).map(child => child.name + (child.kind === 'folder' ? '/' : '')).join('\n') || '（空文件夹）';
      else output = node.name;
    } else if (command === 'mkdir' || command === 'touch') {
      if (args.length !== 1) usage();
      const { parentId, name } = tree.destination(args[0], cwd);
      const existing = tree.child(parentId, name);
      if (command === 'mkdir' || existing?.kind !== 'text') tree.create(parentId, name, command === 'mkdir' ? 'folder' : 'text');
    } else if (command === 'cat') {
      if (args.length !== 1) usage();
      const node = tree.resolve(args[0], cwd);
      if (node.kind !== 'text') throw new Error('cat 需要一个文本文件。');
      output = node.content;
    } else if (command === 'mv') {
      if (args.length !== 2) usage();
      const source = tree.resolve(args[0], cwd);
      let target;
      try { target = tree.resolve(args[1], cwd); } catch { /* A new destination name is valid. */ }
      if (target?.kind === 'folder') tree.move(source.id, target.id);
      else {
        if (args[1].endsWith('/')) throw new Error('目标文件夹不存在。');
        const dest = tree.destination(args[1], cwd);
        tree.move(source.id, dest.parentId, dest.name);
      }
    } else if (command === 'rm') {
      const recursive = args.length === 2 && args[0] === '-r';
      if (!recursive && args.length !== 1) usage();
      tree.remove(tree.resolve(args.at(-1), cwd).id, recursive);
    }
    if (!tree.nodes.has(cwd)) cwd = ROOT;
    return { cwd, output };
  };
  return mutating.has(command) ? disk.edit(run) : disk.read(run);
}
