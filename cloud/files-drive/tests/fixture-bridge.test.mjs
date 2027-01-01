import test from 'node:test';
import assert from 'node:assert/strict';
import { EventEmitter } from 'node:events';
import { connect } from 'node:net';
import { startFixtureBridge } from '../dev/fixture-bridge.mjs';

test('the Files browser fixture accepts only the exact HTTPS origin and has no external forwarding path', async t => {
  const local = new EventEmitter();
  let connections = 0;
  local.on('connection', socket => {
    connections++;
    socket.once('data', data => socket.end(data));
  });
  const bridge = await startFixtureBridge(local);
  t.after(() => bridge.close());
  assert.match(bridge.chromeMapping, /^--proxy-server=http:\/\/127\.0\.0\.1:\d+$/);
  const endpoint = new URL(bridge.chromeMapping.split('=')[1]);
  const exchange = (target, host = target, method = 'CONNECT') => new Promise((resolve, reject) => {
    const socket = connect({ host: endpoint.hostname, port: Number(endpoint.port) });
    let reply = '';
    socket.setTimeout(4000, () => socket.destroy(new Error('Fixture handshake timed out')));
    socket.once('error', reject);
    socket.on('data', data => { reply += data.toString(); });
    socket.once('end', () => resolve(reply));
    socket.write(method + ' ' + target + ' HTTP/1.1\r\nHost: ' + host + '\r\n\r\nhello');
  });
  assert.match(await exchange('9to1.uk:443'), /^HTTP\/1\.1 200 .*\r\n\r\nhello$/);
  for (const authority of ['example.invalid:443', '9to1.uk:80', '9to1.uk.example.invalid:443', '127.0.0.1:443'])
    assert.match(await exchange(authority), /^HTTP\/1\.1 403/);
  assert.match(await exchange('9to1.uk:443', 'example.invalid:443'), /^HTTP\/1\.1 403/);
  assert.match(await exchange('/', '9to1.uk', 'GET'), /^HTTP\/1\.1 403/);
  assert.equal(connections, 1);
});
