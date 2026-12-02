import test from 'node:test';
import assert from 'node:assert/strict';
import { createNotesModule } from '../../../Services/notes-indexeddb.js';

const documentId = '11111111-1111-1111-1111-111111111111';
function fixture() {
  const connections = [];
  let failNextOpen = false;
  const indexedDB = { open() {
    const request = {};
    queueMicrotask(() => {
      if (failNextOpen) {
        failNextOpen = false;
        request.error = new Error('open failed');
        request.onerror();
        return;
      }
      const db = {
        closed: false,
        close() { this.closed = true; },
        disconnect() { this.closed = true; this.onclose?.(); },
        transaction(stores, mode) {
          if (this.closed) throw new DOMException('closed', 'InvalidStateError');
          assert.deepEqual(stores, ['documents']);
          assert.equal(mode, 'readonly');
          const tx = { objectStore() { return { get(id) {
            assert.equal(id, documentId);
            const read = {};
            queueMicrotask(() => {
              read.onsuccess({ target: { result: { id: documentId, version: '7' } } });
              tx.oncomplete();
            });
            return read;
          } }; } };
          return tx;
        }
      };
      connections.push(db);
      request.result = db;
      request.onsuccess();
    });
    return request;
  } };
  const module = createNotesModule({ indexedDB });
  let nextId = 0;
  return { module, connections, failOpen() { failNextOpen = true; },
    async load() { return JSON.parse(await module.invoke(String(++nextId), 'Load', JSON.stringify({ documentId }))); } };
}
async function expectLoad(f) {
  assert.deepEqual(await f.load(), { ok: true, value: { id: documentId, version: '7' }, committed: false, cancelledAfterCommit: false });
}

test('unexpected database closure permits the next explicit read to reopen', async () => {
  const f = fixture();
  await expectLoad(f);
  f.connections[0].disconnect();
  await expectLoad(f);
  assert.equal(f.connections.length, 2);
});

test('late version-change and close events cannot invalidate a replacement connection', async () => {
  const f = fixture();
  await expectLoad(f);
  const old = f.connections[0];
  old.onversionchange();
  await expectLoad(f);
  old.onversionchange();
  old.disconnect();
  await expectLoad(f);
  assert.equal(f.connections.length, 2);
  assert.equal(f.connections[1].closed, false);
});

test('an explicit close overlapping version-change cannot evict a newer opening', async () => {
  const f = fixture();
  await expectLoad(f);
  const closing = f.module.close();
  f.connections[0].onversionchange();
  const reopening = expectLoad(f);
  await closing;
  await reopening;
  await expectLoad(f);
  assert.equal(f.connections.length, 2);
});

test('a failed open reports unavailable, then explicit retry succeeds', async () => {
  const f = fixture();
  f.failOpen();
  assert.deepEqual(await f.load(), { ok: false, error: { code: 'StorageUnavailable' } });
  await expectLoad(f);
  assert.equal(f.connections.length, 1);
});

test('normal explicit close is reusable; disposal refuses further reads', async () => {
  const f = fixture();
  await expectLoad(f);
  await f.module.close();
  assert.equal(f.connections[0].closed, true);
  await expectLoad(f);
  await f.module.dispose();
  assert.equal(f.connections[1].closed, true);
  assert.deepEqual(await f.load(), { ok: false, error: { code: 'StorageUnavailable' } });
  assert.equal(f.connections.length, 2);
});
