mergeInto(LibraryManager.library, {
  $TriWireSockets: { nextId: 1, items: {} },
  TW_WS_Create__deps: ['$TriWireSockets'],
  TW_WS_Create: function(urlPointer, protocolPointer, maximumBytes, maximumBufferedBytes, maximumMessages) {
    try {
      var protocol = UTF8ToString(protocolPointer);
      var socket = protocol ? new WebSocket(UTF8ToString(urlPointer), protocol) : new WebSocket(UTF8ToString(urlPointer));
      socket.binaryType = 'arraybuffer';
      var id = TriWireSockets.nextId++;
      var item = { socket: socket, queue: [], queuedBytes: 0, error: '', maximumBytes: maximumBytes, maximumBufferedBytes: maximumBufferedBytes };
      TriWireSockets.items[id] = item;
      socket.onmessage = function(event) {
        var text = typeof event.data === 'string';
        var data = text ? new TextEncoder().encode(event.data) : new Uint8Array(event.data);
        if (data.length > maximumBytes || item.queue.length >= maximumMessages || item.queuedBytes + data.length > maximumBufferedBytes) {
          item.error = 'WebSocket receive queue or message limit exceeded';
          socket.close(1009, 'Receive limit exceeded');
          return;
        }
        item.queue.push({ kind: text ? 1 : 0, data: data }); item.queuedBytes += data.length;
      };
      socket.onerror = function() { item.error = 'WebSocket connection error; check browser console, TLS and Origin'; };
      socket.onclose = function(event) { if (!event.wasClean && !item.error) item.error = 'WebSocket closed: ' + event.code; };
      return id;
    } catch (error) { return -1; }
  },
  TW_WS_State__deps: ['$TriWireSockets'],
  TW_WS_State: function(id) { var item = TriWireSockets.items[id]; return item ? item.socket.readyState : -1; },
  TW_WS_Error__deps: ['$TriWireSockets'],
  TW_WS_Error: function(id, pointer, capacity) {
    var item = TriWireSockets.items[id]; if (!item || capacity < 1) return 0;
    stringToUTF8(item.error, pointer, capacity); return lengthBytesUTF8(UTF8ToString(pointer));
  },
  TW_WS_Peek__deps: ['$TriWireSockets'],
  TW_WS_Peek: function(id) { var item = TriWireSockets.items[id]; return item && item.queue.length ? item.queue[0].data.length : -1; },
  TW_WS_Kind__deps: ['$TriWireSockets'],
  TW_WS_Kind: function(id) { var item = TriWireSockets.items[id]; return item && item.queue.length ? item.queue[0].kind : 0; },
  TW_WS_Pop__deps: ['$TriWireSockets'],
  TW_WS_Pop: function(id, pointer, capacity) {
    var item = TriWireSockets.items[id]; if (!item || !item.queue.length || capacity < item.queue[0].data.length) return -1;
    var entry = item.queue.shift(); HEAPU8.set(entry.data, pointer); item.queuedBytes -= entry.data.length; return entry.data.length;
  },
  TW_WS_Send__deps: ['$TriWireSockets'],
  TW_WS_Send: function(id, pointer, count, kind) {
    var item = TriWireSockets.items[id];
    if (!item || item.socket.readyState !== 1 || count > item.maximumBytes || item.socket.bufferedAmount + count > item.maximumBufferedBytes) return 0;
    try {
      var bytes = HEAPU8.slice(pointer, pointer + count);
      item.socket.send(kind === 1 ? new TextDecoder('utf-8', { fatal: true }).decode(bytes) : bytes); return 1;
    } catch (error) { item.error = String(error); return 0; }
  },
  TW_WS_Destroy__deps: ['$TriWireSockets'],
  TW_WS_Destroy: function(id) {
    var item = TriWireSockets.items[id]; if (!item) return;
    item.socket.onmessage = null; item.socket.onerror = null; item.socket.onclose = null;
    try { item.socket.close(1000, 'Closed'); } catch (error) {}
    delete TriWireSockets.items[id];
  }
});
