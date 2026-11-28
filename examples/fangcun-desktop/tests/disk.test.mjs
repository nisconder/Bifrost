import { test } from 'node:test';
import assert from 'node:assert/strict';
import { FileTree, initialFiles, ROOT } from '../public/data/tree.js';
import { runCommand, splitCommand } from '../public/apps/commands.js';

function fixture() {
  const tree = new FileTree(initialFiles());
  const operate = async fn => fn(tree);
  const disk = { read: operate, edit: operate };
  return { tree, execute: (line, cwd = ROOT) => runCommand(line, cwd, disk) };
}

test('GUI writes and terminal reads the same Unicode file after renaming and moving', async () => {
  const { tree, execute } = fixture();
  await execute('mkdir "我的 手稿"');
  let { cwd } = await execute('cd 我的\\ 手稿');
  await execute('touch "第一 篇.txt"', cwd);
  const note = tree.resolve('第一 篇.txt', cwd);
  tree.write(note.id, '山川与纸上的字。', note.revision);
  assert.equal((await execute('cat "第一 篇.txt"', cwd)).output, '山川与纸上的字。');
  await execute('mv "第一 篇.txt" 定稿.txt', cwd);
  await execute('mv 定稿.txt /', cwd);
  assert.equal(tree.resolve('/定稿.txt').id, note.id);
  assert.equal((await execute('cat /定稿.txt')).output, '山川与纸上的字。');
});

test('folder cycles, name collisions, root changes and stale content writes are rejected', async () => {
  const { tree, execute } = fixture();
  const child = tree.create('docs', '子目录', 'folder');
  assert.throws(() => tree.move('docs', child.id), /子文件夹/);
  assert.throws(() => tree.create(ROOT, '文稿', 'text'), /同名/);
  assert.throws(() => tree.move(ROOT, 'docs'), /工作磁盘/);
  await assert.rejects(execute('rm -r /'), /工作磁盘/);
  const old = tree.get('draft');
  tree.write(old.id, '修改一', old.revision);
  assert.throws(() => tree.write(old.id, '修改二', old.revision), /另一窗口/);
  assert.equal(tree.get(old.id).content, '修改一');
});

test('relative and quoted paths, empty arguments and invalid input', async () => {
  const { execute } = fixture();
  assert.deepEqual(splitCommand("mv 'a b.txt' \"水 彩.txt\""), ['mv', 'a b.txt', '水 彩.txt']);
  assert.deepEqual(splitCommand('cat ""'), ['cat', '']);
  assert.throws(() => splitCommand('cat "a'), /引号/);
  assert.equal((await execute('cd ..', 'docs')).cwd, ROOT);
  assert.equal((await execute('cd /文稿/')).cwd, 'docs');
  await assert.rejects(execute('cd 桌面指南.txt'), /文件夹/);
  await assert.rejects(execute('unknown'), /没有命令/);
});

test('folder removal is explicit and deleting a current working folder returns to root', async () => {
  const { tree, execute } = fixture();
  await assert.rejects(execute('rm 文稿'), /rm -r/);
  const result = await execute('rm -r /文稿', 'docs');
  assert.equal(result.cwd, ROOT);
  assert.ok(!tree.nodes.has('draft'));
  assert.ok(tree.nodes.has('guide'));
  assert.ok(tree.deleted.has('docs'));
});

test('imports choose a free filename without overwriting prior contents', () => {
  const { tree } = fixture();
  const name = tree.freeName(ROOT, '桌面指南.txt');
  assert.equal(name, '桌面指南 (2).txt');
  tree.create(ROOT, name, 'text', '第二份');
  assert.equal(tree.freeName(ROOT, '桌面指南.txt'), '桌面指南 (3).txt');
});
