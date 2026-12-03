const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const path = require('node:path');

let lastSocket;
class FakeWebSocket {
  constructor(url, protocol) { this.url = url; this.protocol = protocol; this.readyState = 0; this.bufferedAmount = 0; this.sent = []; lastSocket = this; }
  send(value) { this.sent.push(value); }
  close(code) { this.closeCode = code; this.readyState = 3; }
}
const heap = new Uint8Array(65536);
const context = {
  LibraryManager: { library: {} },
  mergeInto: (target, values) => Object.assign(target, values),
  WebSocket: FakeWebSocket, TextEncoder, TextDecoder, Uint8Array,
  HEAPU8: heap,
  UTF8ToString(pointer) {
    let end = pointer; while (heap[end]) end++;
    return new TextDecoder().decode(heap.slice(pointer, end));
  },
  stringToUTF8(text, pointer, capacity) {
    const encoded = new TextEncoder().encode(text);
    const count = Math.min(capacity - 1, encoded.length);
    heap.set(encoded.slice(0, count), pointer); heap[pointer + count] = 0;
  },
  lengthBytesUTF8: text => new TextEncoder().encode(text).length
};
vm.createContext(context);
vm.runInContext(fs.readFileSync(path.join(__dirname, '../Plugins/WebGL/TriWireWebSocket.jslib'), 'utf8'), context);
const api = context.LibraryManager.library;
context.TriWireSockets = api.$TriWireSockets;
context.stringToUTF8('ws://localhost/wire', 16, 100);
context.stringToUTF8('', 128, 10);
const id = api.TW_WS_Create(16, 128, 1024, 2048, 2);
assert.ok(id > 0);
assert.equal(api.TW_WS_State(id), 0);
lastSocket.readyState = 1;
const text = 'hello\0世界';
lastSocket.onmessage({ data: text });
assert.equal(api.TW_WS_Kind(id), 1);
const length = api.TW_WS_Peek(id);
assert.equal(length, new TextEncoder().encode(text).length);
assert.equal(api.TW_WS_Pop(id, 512, length), length);
assert.equal(new TextDecoder().decode(heap.slice(512, 512 + length)), text);
assert.equal(api.TW_WS_Send(id, 512, length, 1), 1);
assert.equal(lastSocket.sent[0], text);
heap.set([0, 1, 255, 17], 512);
assert.equal(api.TW_WS_Send(id, 512, 4, 0), 1);
assert.deepEqual(Array.from(lastSocket.sent[1]), [0, 1, 255, 17]);
lastSocket.bufferedAmount = 2047;
assert.equal(api.TW_WS_Send(id, 512, 4, 0), 0);
lastSocket.onmessage({ data: new ArrayBuffer(0) });
assert.equal(api.TW_WS_Peek(id), 0);
assert.equal(api.TW_WS_Pop(id, 512, 0), 0);
lastSocket.onmessage({ data: 'one' });
lastSocket.onmessage({ data: 'two' });
lastSocket.onmessage({ data: 'three' });
assert.equal(lastSocket.closeCode, 1009);
assert.ok(api.TW_WS_Error(id, 1024, 512) > 0);
api.TW_WS_Destroy(id);
assert.equal(api.TW_WS_State(id), -1);
assert.equal(Object.keys(context.TriWireSockets.items).length, 0);
console.log('PASS WebGL JS bridge: UTF-8 including NUL, text/binary, empty, send/receive limits, cleanup (mock browser)');
