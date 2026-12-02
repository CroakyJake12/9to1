import test from 'node:test';
import assert from 'node:assert/strict';
import { createNotesModule } from '../../../Services/notes-indexeddb.js';

const documentId = '11111111-1111-1111-1111-111111111111';
const current = { id: documentId, version: '7' };
const turn = () => new Promise(resolve => setImmediate(resolve));
const failure = code => ({ ok: false, error: { code } });
const quota = () => Object.assign(new Error('quota'), { name: 'QuotaExceededError' });
function fixture({ fault, abortThrows = false } = {}) {
  const transactions = [];
  let closes = 0, mutations = 0;
  const db = {
    close() { closes++; },
    transaction(stores, mode) {
      const first = transactions.length === 0;
      const requests = [];
      const request = () => { const r = {}; requests.push(r); return r; };
      const mutate = name => { if (first && fault === name) throw quota(); mutations++; };
      const tx = { requests, aborts: 0,
        abort() { this.aborts++; if (first && abortThrows) throw new Error('abort failed'); },
        objectStore(name) { return {
          get: request, getAll: request, index() { return { getAll: request }; },
          put() { mutate('put'); }, add() { mutate(name + '.add'); }, delete() { mutate('delete'); }
        }; }
      };
      transactions.push(tx);
      return tx;
    }
  };
  const indexedDB = { open() { const r = { result: db }; queueMicrotask(() => r.onsuccess()); return r; } };
  const crypto = { randomUUID: () => '22222222-2222-2222-2222-222222222222',
    subtle: { digest: async () => new Uint8Array(32).buffer } };
  const module = createNotesModule({ indexedDB, crypto });
  const call = (id, action, args = { documentId }) => module.invoke(id, action, JSON.stringify(args)).then(JSON.parse);
  return { module, call, transactions, closes: () => closes, mutations: () => mutations };
}
const fire = (request, result) => request.onsuccess({ target: { result } });
const saveArgs = { documentId, expectedVersion: '0', version: '1', documentJson: JSON.stringify({ id: documentId }),
  versionInfoJson: '{}', receiptJson: '{}', versionId: 'v1-20261130-092801000', expectedRecord: null,
  expectedHistoryRecords: '[]', sha256: '00'.repeat(32) };

for (const fault of ['trash.add', 'delete']) {
  test('nested Delete ' + fault + ' fault keeps rollback custody and quota classification', async () => {
    const f = fixture({ fault, abortThrows: fault === 'delete' });
    const operation = f.call('delete', 'Delete'); await turn();
    const tx = f.transactions[0]; fire(tx.requests[0], current);
    let escaped; try { fire(tx.requests[1], []); } catch (error) { escaped = error; }
    const read = f.call('read', 'Load'); await turn();
    const before = f.transactions.length;
    tx.onabort(); const result = await operation; await turn();
    const next = f.transactions[1]; fire(next.requests[0], current); next.oncomplete();
    assert.equal((await read).ok, true); await f.module.dispose();
    assert.equal(escaped, undefined); assert.equal(tx.aborts, 1); assert.equal(before, 1);
    assert.deepEqual(result, failure('QuotaExceeded'));
  });
}

test('nested Save history scheduling fault cannot acknowledge a partial mutation', async () => {
  const f = fixture({ fault: 'history.add', abortThrows: true });
  const operation = f.call('save', 'Save', saveArgs); await turn();
  const tx = f.transactions[0]; fire(tx.requests[0], undefined);
  let escaped; try { fire(tx.requests[1], []); } catch (error) { escaped = error; }
  tx.oncomplete(); const result = await operation; await f.module.dispose();
  assert.equal(escaped, undefined); assert.equal(tx.aborts, 1);
  assert.deepEqual(result, failure('QuotaExceeded'));
});

test('read callback fault suppresses subsequent callbacks and false success', async () => {
  const f = fixture(); const operation = f.call('list', 'List'); await turn();
  const tx = f.transactions[0]; let escaped, lateReads = 0;
  try { tx.requests[0].onsuccess({ target: { get result() { throw quota(); } } }); } catch (error) { escaped = error; }
  tx.requests[1].onsuccess({ target: { get result() { lateReads++; return []; } } });
  tx.oncomplete(); const result = await operation; await f.module.dispose();
  assert.equal(escaped, undefined); assert.equal(tx.aborts, 1); assert.equal(lateReads, 0);
  assert.deepEqual(result, failure('QuotaExceeded'));
});

test('ordinary new Save waits for completion and retains exact receipt', async () => {
  const f = fixture(); let settled = false;
  const operation = f.call('save', 'Save', saveArgs); operation.then(() => { settled = true; }); await turn();
  const tx = f.transactions[0]; fire(tx.requests[0], undefined); fire(tx.requests[1], []); await turn();
  assert.equal(settled, false); tx.oncomplete();
  assert.deepEqual(await operation, { ok: true, value: '{}', committed: true, cancelledAfterCommit: false });
  assert.equal(f.mutations(), 2); await f.module.dispose();
});

test('ordinary Save conflict remains a conflict', async () => {
  const f = fixture(); const operation = f.call('save', 'Save', saveArgs); await turn();
  const tx = f.transactions[0]; fire(tx.requests[0], current); tx.onabort();
  assert.deepEqual(await operation, { ok: false, error: { code: 'RevisionConflict', documentId, expectedVersion: '0', actualVersion: '7' } });
  assert.equal(f.mutations(), 0); await f.module.dispose();
});
