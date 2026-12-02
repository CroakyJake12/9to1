import test from 'node:test';
import assert from 'node:assert/strict';
import { createNotesModule } from '../../../Services/notes-indexeddb.js';

const documentId = '11111111-1111-1111-1111-111111111111';
const turn = () => new Promise(resolve => setImmediate(resolve));
const failure = code => ({ ok: false, error: { code } });

function fixture({ error = new Error('scheduling failed'), abortThrows = false } = {}) {
  const transactions = [];
  let closes = 0;
  const db = {
    close() { closes++; },
    transaction(stores, mode) {
      const first = transactions.length === 0;
      const tx = {
        mode, aborts: 0,
        abort() {
          this.aborts++;
          if (abortThrows) throw new Error('abort already pending');
        },
        objectStore(name) {
          if (first && mode === 'readwrite') throw error;
          assert.equal(name, 'documents');
          return { get(id) {
            assert.equal(id, documentId);
            const request = {};
            tx.read = () => request.onsuccess({ target: { result: { id, version: '7' } } });
            return request;
          } };
        }
      };
      transactions.push(tx);
      return tx;
    }
  };
  const module = createNotesModule({ indexedDB: { open() {
    const request = {};
    queueMicrotask(() => { request.result = db; request.onsuccess(); });
    return request;
  } } });
  return { module, transactions, get closes() { return closes; },
    invoke(id, action = 'Delete') {
      return module.invoke(id, action, JSON.stringify({ documentId })).then(JSON.parse);
    } };
}

test('a synchronous mutation scheduling exception retains custody until the abort event', async () => {
  const f = fixture();
  const operation = f.invoke('delete');
  let settled = false;
  operation.then(() => { settled = true; });
  await turn();
  const tx = f.transactions[0];
  const before = { settled, aborts: tx.aborts };
  tx.onabort();
  assert.deepEqual(await operation, failure('StorageUnavailable'));
  assert.deepEqual(before, { settled: false, aborts: 1 });
});

test('durable inspection cannot overtake a failed scheduling rollback', async () => {
  const f = fixture();
  const deletion = f.invoke('delete');
  await turn();
  const read = f.invoke('load', 'Load');
  await turn();
  const before = f.transactions.length;
  f.transactions[0].onabort();
  await deletion;
  await turn();
  const tx = f.transactions[1];
  tx.read(); tx.oncomplete();
  assert.deepEqual(await read, { ok: true, value: { id: documentId, version: '7' }, committed: false, cancelledAfterCommit: false });
  assert.equal(before, 1);
});

test('terminal disposal joins rollback even when abort throws', async () => {
  const f = fixture({ abortThrows: true });
  const operation = f.invoke('delete');
  await turn();
  const closing = f.module.dispose();
  let settled = false;
  closing.then(() => { settled = true; });
  await turn();
  const before = { settled, closes: f.closes };
  f.transactions[0].onabort();
  const result = await operation;
  await closing;
  assert.deepEqual(before, { settled: false, closes: 0 });
  assert.deepEqual(result, failure('Cancelled'));
  assert.equal(f.closes, 1);
  assert.deepEqual(await f.invoke('later'), failure('StorageUnavailable'));
});

test('an actual quota scheduling exception retains its classification after rollback', async () => {
  const error = new Error('quota'); error.name = 'QuotaExceededError';
  const f = fixture({ error });
  const deletion = f.invoke('delete');
  await turn();
  f.transactions[0].onabort();
  assert.deepEqual(await deletion, failure('QuotaExceeded'));
  const retry = f.invoke('retry', 'Load');
  await turn();
  const tx = f.transactions[1];
  tx.read(); tx.oncomplete();
  assert.equal((await retry).ok, true);
});

test('an anomalous completion after a scheduling failure is not a success receipt', async () => {
  const f = fixture({ abortThrows: true });
  const deletion = f.invoke('delete');
  let settled = false;
  deletion.then(() => { settled = true; });
  await turn();
  const before = settled;
  f.transactions[0].oncomplete();
  assert.deepEqual(await deletion, failure('StorageUnavailable'));
  assert.equal(before, false);
});
