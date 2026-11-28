import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readWindowLayout } from '../public/data/layout.js';

const tree = { nodes: new Map([['handwritten', { kind: 'text' }]]) };

test('restore first-release desktop bounds, maximized restore bounds, stacking and note identity', () => {
  const files = { id:'files', appId:'files', title:'文件管理器', x:93, y:37, w:630, h:340, minimized:true, maximized:false };
  const note = { ...files, id:'note:handwritten', appId:'notes', title:'手稿', minimized:false, maximized:true };
  const result = readWindowLayout({ active:note.id, windows:[files,note] }, tree);
  assert.equal(result.activeId, note.id);
  assert.deepEqual(result.windows.map(w => w.id), [files.id,note.id]);
  assert.equal(result.windows[0].width,630);
  assert.equal(result.windows[0].minimized,true);
  assert.ok(result.windows[0].z < result.windows[1].z);
  assert.deepEqual(result.windows[1].restoreRect, { x:93, y:37, width:630, height:340 });
});

test('current desktop snapshots keep their geometry and drop deleted or invalid notes', () => {
  const note = { id:'note:handwritten', appId:'notes', x:45, y:60, width:430, height:280, z:30 };
  const layout = { version:1, activeId:note.id, windows:[note,null,{id:'note:deleted',appId:'notes'}] };
  assert.deepEqual(readWindowLayout(layout,tree), { ...layout,windows:[note] });
});

test('a clean first launch differs from a session where the user closed all windows', () => {
  assert.equal(readWindowLayout(undefined, tree), null);
  assert.deepEqual(readWindowLayout({ active:null, windows:[] }, tree), { version:1, activeId:null, windows:[] });
});
