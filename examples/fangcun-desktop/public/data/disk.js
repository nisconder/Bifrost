import { FileTree, initialFiles } from './tree.js';

export async function openDisk() {
  const db = await new Promise((resolve, reject) => {
    const opening = indexedDB.open('fangcun-workdisk', 1);
    opening.onupgradeneeded = () => {
      const nodes = opening.result.createObjectStore('nodes', { keyPath: 'id' });
      for (const node of initialFiles()) nodes.add(node);
      opening.result.createObjectStore('session');
    };
    opening.onerror = () => reject(opening.error);
    opening.onblocked = () => reject(new Error('请关闭其他正在升级的方寸桌面标签页后重试。'));
    opening.onsuccess = () => resolve(opening.result);
  });
  db.onversionchange = () => db.close();
  const listeners = new EventTarget();
  const channel = typeof BroadcastChannel === 'function' ? new BroadcastChannel('fangcun-disk-events') : null;
  const notify = ids => listeners.dispatchEvent(new CustomEvent('change', { detail: ids }));
  if (channel) channel.onmessage = event => notify(event.data);

  function transact(writable, operation) {
    return new Promise((resolve, reject) => {
      const tx = db.transaction('nodes', writable ? 'readwrite' : 'readonly');
      const store = tx.objectStore('nodes');
      const all = store.getAll();
      let result, failure;
      let ids = [];
      all.onsuccess = () => {
        try {
          const tree = new FileTree(all.result);
          result = operation(tree);
          if (writable) {
            for (const id of tree.changed) store.put(tree.get(id));
            for (const id of tree.deleted) store.delete(id);
            ids = [...tree.changed, ...tree.deleted];
          }
        } catch (error) {
          failure = error;
          tx.abort();
        }
      };
      tx.onabort = () => reject(failure || tx.error || new Error('工作磁盘未能完成这次更改。'));
      tx.oncomplete = () => {
        if (ids.length) {
          notify(ids);
          channel?.postMessage(ids);
        }
        resolve(result);
      };
    });
  }
  function session(writable, value) {
    return new Promise((resolve, reject) => {
      const tx = db.transaction('session', writable ? 'readwrite' : 'readonly');
      const store = tx.objectStore('session');
      const request = writable ? store.put(value, 'desktop') : store.get('desktop');
      tx.oncomplete = () => resolve(request.result);
      tx.onabort = () => reject(tx.error || new Error('无法保存桌面会话。'));
    });
  }
  return {
    read: (operation = tree => tree) => transact(false, operation),
    edit: operation => transact(true, operation),
    onChange(callback) {
      const handler = event => callback(event.detail);
      listeners.addEventListener('change', handler);
      return () => listeners.removeEventListener('change', handler);
    },
    loadSession: () => session(false), saveSession: value => session(true, value),
  };
}
