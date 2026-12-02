import test from 'node:test';
import assert from 'node:assert/strict';
import { createNotesModule } from '../../../Services/notes-indexeddb.js';

const documentId = '11111111-1111-1111-1111-111111111111';
const failure = code => ({ ok: false, error: { code } });
const turn = () => new Promise(resolve => setImmediate(resolve));
function fixture() {
  const requests = [];
  const indexedDB = { open() {
    const r = { schema: [], aborts: 0, reads: 0, closes: 0 };
    r.transaction = { abort() { r.aborts++; } };
    r.result = {
      createObjectStore(name) {
        r.schema.push(name);
        if (r.fault === name) throw new DOMException('quota', 'QuotaExceededError');
        return { createIndex() { r.schema.push('index'); } };
      },
      close() { r.closes++; },
      transaction() {
        r.reads++;
        const tx = { objectStore() { return { get() {
          const req = {};
          queueMicrotask(() => { req.onsuccess({ target: { result: null } }); tx.oncomplete(); });
          return req;
        } }; } };
        return tx;
      }
    };
    requests.push(r);
    return r;
  } };
  const module = createNotesModule({ indexedDB });
  let id = 0;
  const load = () => module.invoke(String(++id), 'Load', JSON.stringify({ documentId })).then(JSON.parse);
  return { module, requests, load };
}
const abortEvent = r => { r.error = new DOMException('aborted', 'AbortError'); r.onerror(); };
const success = { ok: true, value: null, committed: false, cancelledAfterCommit: false };

test('normal first open creates all stores and admits a read only after success', async () => {
  const f = fixture(); const p = f.load(); const r = f.requests[0];
  r.onupgradeneeded();
  assert.deepEqual(r.schema, ['documents', 'history', 'index', 'trash']);
  assert.equal(r.reads, 0); r.onsuccess(); assert.deepEqual(await p, success);
});

test('blocked obsolete upgrade aborts without creating stores or evicting replacement', async () => {
  const f = fixture(); const p = f.load(); const old = f.requests[0];
  old.onblocked(); assert.deepEqual(await p, failure('StorageBlocked'));
  const retry = f.load(); const current = f.requests[1]; current.onsuccess();
  assert.deepEqual(await retry, success);
  old.onupgradeneeded(); abortEvent(old);
  assert.deepEqual(old.schema, []); assert.equal(old.aborts, 1);
  assert.deepEqual(await f.load(), success); assert.equal(f.requests.length, 2);
});

test('disposal during opening prevents new schema writes and joins terminal error', async () => {
  const f = fixture(); const p = f.load(); const r = f.requests[0];
  let done = false; const disposal = f.module.dispose().then(() => { done = true; });
  r.onupgradeneeded(); await turn(); assert.equal(done, false);
  abortEvent(r); assert.deepEqual(await p, failure('Cancelled')); await disposal;
  assert.deepEqual(r.schema, []); assert.equal(r.aborts, 1); assert.equal(r.reads, 0);
});

test('schema creation exception preserves original quota error until terminal event and permits retry', async () => {
  const f = fixture(); let done = false;
  const p = f.load().then(value => { done = true; return value; }); const r = f.requests[0];
  r.fault = 'history'; let escaped; try { r.onupgradeneeded(); } catch (error) { escaped = error; }
  await turn(); assert.equal(done, false); abortEvent(r);
  assert.deepEqual(await p, failure('QuotaExceeded')); assert.equal(escaped, undefined); assert.equal(r.aborts, 1);
  const retry = f.load(); f.requests[1].onsuccess(); assert.deepEqual(await retry, success);
});

test('unexpected success after failed upgrade cannot acknowledge a read', async () => {
  const f = fixture(); const p = f.load(); const r = f.requests[0]; r.fault = 'trash';
  try { r.onupgradeneeded(); } catch {} r.onsuccess();
  assert.deepEqual(await p, failure('QuotaExceeded')); assert.equal(r.reads, 0); assert.equal(r.closes, 1);
});
