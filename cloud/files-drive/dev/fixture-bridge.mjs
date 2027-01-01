// A browser with a system proxy can send the production hostname to that
// proxy before applying Chrome's host resolver rules. Terminate its CONNECT
// here instead. The only possible destination is the candidate's TLS server.
import { createServer } from 'node:http';
import { once } from 'node:events';

export async function startFixtureBridge(tls) {
  const sockets = new Set();
  const bridge = createServer((_request, response) => {
    response.writeHead(403, { connection: 'close' }).end();
  });
  bridge.on('connection', socket => {
    sockets.add(socket);
    socket.once('close', () => sockets.delete(socket));
    socket.on('error', () => socket.destroy());
  });
  bridge.on('connect', (request, socket, head) => {
    if (request.url !== '9to1.uk:443' || request.headers.host !== '9to1.uk:443') {
      socket.end('HTTP/1.1 403 Forbidden\r\nConnection: close\r\n\r\n');
      return;
    }
    socket.write('HTTP/1.1 200 Connection Established\r\n\r\n');
    if (head.length) socket.unshift(head);
    tls.emit('connection', socket);
  });
  bridge.listen(0, '127.0.0.1');
  await once(bridge, 'listening');
  return {
    chromeMapping: '--proxy-server=http://127.0.0.1:' + bridge.address().port,
    close() {
      bridge.close();
      for (const socket of sockets) socket.destroy();
    },
  };
}
