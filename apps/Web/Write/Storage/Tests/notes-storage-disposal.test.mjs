import test from 'node:test';
import assert from 'node:assert/strict';
import { createNotesModule } from '../../../Services/notes-indexeddb.js';

const documentId = '11111111-1111-1111-1111-111111111111';
const cancelled = { ok: false, error: { code: 'Cancelled' } };
const unavailable = { ok: false, error: { code: 'StorageUnavailable' } };
const turn = () => new Promise(resolve => setImmediate(resolve));
function fixture({ crypto, closeError } = {}) {
  const transactions = [];
  let opens = 0, closes = 0;
  const db = {
    close() { closes++; if (closeError) throw closeError; },
    transaction(stores, mode) {
      assert.equal(mode, 'readwrite');
      assert.deepEqual(stores, ['documents', 'history', 'trash']);
      const tx = { aborts: 0, committed: false, abort() {
        this.aborts++;
        if (this.committed) throw new DOMException('already committed', 'InvalidStateError');
      }, objectStore(name) {
        if (name === 'documents') return { get() {
          const request = {};
          tx.readCurrent = () => request.onsuccess({ target: { result: undefined } });
          return request;
        } };
        if (name === 'history') return { index() { return { getAll() {
          const request = {};
          tx.readHistory = () => request.onsuccess({ target: { result: [] } });
          return request;
        } }; } };
        throw new Error('unexpected store');
      } };
      transactions.push(tx);
      return tx;
    }
  };
  const module = createNotesModule({ crypto, indexedDB: { open() {
    opens++;
    const request = {};
    queueMicrotask(() => { request.result = db; request.onsuccess(); });
    return request;
  } } });
  return { module, transactions, get opens() { return opens; }, get closes() { return closes; },
    invoke(id, action = 'Delete', args = { documentId }) {
      return module.invoke(id, action, JSON.stringify(args)).then(JSON.parse);
    } };
}

test('disposal joins the admitted transaction abort event before closing', async () => {
  const f = fixture();
  const operation = f.invoke('delete');
  await turn();
  const tx = f.transactions[0];
  assert.ok(tx);
  const disposing = f.module.dispose();
  let closed = false;
  disposing.then(() => { closed = true; });
  await turn();
  const before = { closed, closes: f.closes, aborts: tx.aborts };
  tx.onabort();
  assert.deepEqual(await operation, cancelled);
  await disposing;
  assert.deepEqual(before, { closed: false, closes: 0, aborts: 1 });
  assert.equal(f.closes, 1);
  assert.deepEqual(await f.invoke('later'), unavailable);
});

test('concurrent disposal shares the same drain and never aborts twice', async () => {
  const f = fixture();
  const operation = f.invoke('delete');
  await turn();
  const tx = f.transactions[0];
  const first = f.module.dispose();
  const second = f.module.dispose();
  tx.onabort();
  await Promise.all([first, second, operation]);
  assert.equal(first, second);
  assert.equal(tx.aborts, 1);
  assert.equal(f.closes, 1);
});

test('disposal retains a genuine commit receipt when cancellation loses the race', async () => {
  const f = fixture();
  const operation = f.invoke('delete');
  await turn();
  const tx = f.transactions[0];
  tx.readCurrent(); tx.readHistory();
  tx.committed = true; // Durable completion happened; its event is still queued.
  const disposing = f.module.dispose();
  await turn();
  const closesBeforeReceipt = f.closes;
  tx.oncomplete();
  assert.deepEqual(await operation, { ok: true, value: null, committed: true, cancelledAfterCommit: true });
  await disposing;
  assert.equal(closesBeforeReceipt, 0);
  assert.equal(f.closes, 1);
});

test('disposal drains a save already hashing without admitting a transaction', async () => {
  let completeHash;
  const f = fixture({ crypto: { subtle: { digest: () => new Promise(resolve => { completeHash = resolve; }) } } });
  const operation = f.invoke('save', 'Save', { documentId, expectedVersion: '0', version: '1',
    documentJson: JSON.stringify({ id: documentId }), versionInfoJson: '{}', receiptJson: '{}',
    versionId: 'v1-20261130-052929000', expectedRecord: null, expectedHistoryRecords: '[]', sha256: '00'.repeat(32) });
  assert.equal(typeof completeHash, 'function');
  const disposing = f.module.dispose();
  let settled = false;
  disposing.then(() => { settled = true; });
  await turn();
  const premature = settled;
  completeHash(new Uint8Array(32).buffer);
  assert.deepEqual(await operation, cancelled);
  await disposing;
  assert.equal(premature, false);
  assert.equal(f.opens, 0);
  assert.equal(f.transactions.length, 0);
});

test('a database close failure is reported to all disposal callers', async () => {
  const error = new Error('close failed');
  const f = fixture({ closeError: error });
  const operation = f.invoke('delete');
  await turn();
  f.transactions[0].onabort();
  await operation;
  const first = f.module.dispose(), second = f.module.dispose();
  await Promise.all([assert.rejects(first, /close failed/), assert.rejects(second, /close failed/)]);
  assert.equal(first, second);
  assert.equal(f.closes, 1);
});
