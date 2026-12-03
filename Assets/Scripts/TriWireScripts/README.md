# TriWire 网络通信插件

面向 Unity 2022.3 LTS 的独立通信组件，当前开发基准为 **2022.3.50f1c1**。
无需安装额外 Unity Package 或第三方 DLL。命名空间为 `TriWire`。

## 平台范围

| 功能 | Windows | Android | WebGL |
| --- | --- | --- | --- |
| UDP 单播、多目标、广播、组播 | 支持 | 支持，受设备网络策略影响 | 不支持 |
| TCP 客户端、服务端、多连接 | 支持 | 支持 | 不支持 |
| WebSocket 客户端，ws / wss | 支持 | 支持 | 支持，使用浏览器 WebSocket |
| WebSocket 服务端，ws / wss | 支持 | 支持 | 不支持 |
| HTTP / HTTPS 客户端 | 支持 | 支持 | 支持，使用 UnityWebRequest |
| HTTP / HTTPS 服务端 | 支持 | 支持 | 不支持 |

**实现范围不等于已完成各设备实测。** 已完成的测试及尚未完成的验证见 [验证记录](Documentation/VALIDATION.md)。

## 快速开始

1. 在空物体上通过“添加组件 → TriWire”选择 UDP、TCP、WebSocket 或 HTTP 通信。
2. 在中文 Inspector 中配置端口、远程地址与功能开关。
3. 业务脚本订阅事件，再调用 `Open()`；也可启用“启用时自动打开”。默认不会自动连接或自动发包。
4. 使用 `SendText`、`SendJson`、`Send` 或对应协议的专用接口发送。
5. 不再通信时调用 `Close()`。禁用、销毁组件时会自动关闭连接。

只需要 UDP 就只挂 `UdpCommunication`。各组件互不依赖运行实例，不需要全局管理物体。
`Runtime/Core` 中的共享源码需要保留，它不会自动启动任何通信。

菜单“工具 → TriWire → 创建示例对象”可创建带运行时收发面板的示例物体。
“工具 → TriWire → 网络调试窗口”显示场景中的通信组件、连接、收发字节数和错误日志。
运行模式下，组件 Inspector 提供打开、关闭与发送文本按钮。

## 公共接口

| 接口 | 含义 |
| --- | --- |
| `Open()` / `Close()` | 打开 / 关闭当前组件的通信 |
| `IsRunning` | 通信实例是否已打开；不代表客户端已连接成功 |
| `Send(byte[], peerId, kind)` | 提交二进制或指定类型的数据 |
| `SendText(string, peerId)` | UTF-8 字符串 |
| `SendJson<T>(value, peerId)` | 使用 Unity `JsonUtility` 序列化并发送 |
| `MessageReceived` | 收到完整消息，参数为 `NetworkMessage` |
| `PeerConnected` / `PeerDisconnected` | TCP / WebSocket 连接事件 |
| `Error` | 参数错误、超时、队列拥塞等错误通知 |
| `SentBytes` / `ReceivedBytes` | 累计提交发送 / 交付业务的有效负载字节数 |

`NetworkMessage` 提供 `PeerId`、`Data`、`Kind`、`Text` 和 `ReceivedUtc`。
`TriWireComponent.ParseJson<T>(message)` 可反序列化 Unity 支持的 JSON 类型。
需要字典、多态等 JSON 能力时，可自行用其他序列化库转换为字符串或字节数组后发送。

**组件接口在 Unity 主线程调用。** 所有组件的业务事件均通过主线程派发，可以操作 Unity 对象。
`Runtime/Transport` 的低层 API 在工作线程触发事件，供高级使用者与独立测试使用，不适用上述主线程约定。

`Send` 返回 `true` 表示本地已接受发送任务，不表示对方业务已经处理。
返回 `false` 通常表示未连接、目标不明确、通道失败或发送队列已满。调用方应决定稍后重试或丢弃。
禁用、关闭和重新打开会取消旧实例的回调，避免旧连接向新业务发送事件。

## UDP

```csharp
using System.Text;
using TriWire;
using UnityEngine;

public sealed class UdpUsage : MonoBehaviour
{
    public UdpCommunication udp;

    private void Start()
    {
        udp.localPort = 19000;
        udp.MessageReceived += message =>
            Debug.Log($"收到 {message.PeerId}: {message.Text}");
        udp.DeliveryCompleted += result =>
            Debug.Log($"消息 {result.MessageId}: {result.Success}, {result.Reason}");
        udp.Open();
    }

    public void SendOnce()
    {
        udp.SendTextTo("你好", "192.168.1.20", 19000);
        udp.SendTo(Encoding.UTF8.GetBytes("重要消息"), "192.168.1.20", 19000,
            out uint messageId, reliable: true, kind: MessageKind.Text);
    }
}
```

- `SendTextTo(text, address, port, reliable)`：明确指定一个 IPv4 目标。
- `SendTo(data, address, port, reliable, kind)`：二进制发送。
- `SendTo(..., out uint messageId, reliable, kind)`：获取可靠发送报告对应的消息编号。
- `SendToAll(data, kind)`：向 Inspector 配置的全部目标发送，返回成功提交的目标数量。
- `SendText` / `SendJson`：只有一个配置目标时发送到该目标；多个目标时必须明确选择。
- `Send(data, message.PeerId, kind)`：回复来源地址，默认普通发送。
- `SendBroadcast(data, port, broadcastAddress)`：需先开启广播并重新 `Open()`。
- `JoinMulticast(group)` / `LeaveMulticast(group)`：加入 / 离开组播。
- `SendMulticast(data, group, port)`：需开启组播；发送方不必加入目标组。
- `ResetPeer(peerId)`：可靠通道超时失败后重置，再发送新的可靠消息。
- `BoundPort`：实际绑定端口，`localPort = 0` 时用于获取系统分配端口。

广播、组播使用**普通发送**。组播通常要绑定 `0.0.0.0` 与目标端口，按需开启端口共享；
多网卡时指定组播网卡 IPv4 地址。UDP 当前不解析域名，不支持 IPv6。

### UDP 可靠性

普通与可靠消息都支持自动分片、乱序重组、长度限制与 CRC32 校验。
普通消息不重传，缺失分片的消息在缓存超时后被丢弃。

可靠模式按每个目标维持独立会话，同一会话内逐条发送，确保可靠消息有序交付。
丢片或确认丢失会触发整条消息重传；接收端对已完成的可靠消息去重。
重传间隔根据 RTT 估计与退避调整，每秒发送数据报数和每次调度的发包数量可配置。
广播、组播没有接收确认，也不承诺可靠性。

`DeliveryCompleted.Success` 表示对方已完整重组消息，并成功交给对方组件的主线程队列。
不代表对方业务处理完毕、数据库已落盘或对方进程不会随后退出。
需要业务级确认时，请在消息中加入业务 ID，并由对方业务回复确认。

超过重试次数后，此目标的可靠通道进入失败状态，并使已经排队的消息失败。
这能避免跳过丢失消息后继续交付导致顺序错乱。收到失败后，决定是否重试业务，再调用 `ResetPeer`。
重置、对端重启或会话空闲回收后的业务去重，需要应用层业务 ID 实现。

逐条可靠发送偏向清晰的交付语义，吞吐量受 RTT 影响。高频实时状态可选普通模式，
重要指令选可靠模式。超大数据、大量文件或持续流更适合 TCP / WebSocket / HTTP，
也可在应用层按业务块拆分。此实现不是 KCP、QUIC 或拥塞控制替代品。

## TCP

```csharp
// 服务端：接收后向来源连接回复。
tcp.listen = true;
tcp.listenPort = 19001;
tcp.connectOnOpen = false;
tcp.MessageReceived += m => tcp.SendText("已收到：" + m.Text, m.PeerId);
tcp.Open();
```

```csharp
// 客户端：等待连接成功再发送。
tcp.listen = false;
tcp.connectOnOpen = true;
tcp.remoteHost = "192.168.1.20";
tcp.remotePort = 19001;
tcp.PeerConnected += peer => tcp.SendText("你好", peer);
tcp.Open();
```

`PeerIds` 返回当前连接快照。多个客户端连接时，发送必须指定 `peerId`；
`Broadcast(data, kind)` 向全部已连接对端发送。`Disconnect(peerId)` 关闭某个连接。
可以同时开启监听与主动连接。`ListeningPort` 可获取动态监听端口。

协议采用 4 字节大端长度 + 1 字节类型 + 有效负载，接收器持续读取完整帧，
处理半包、粘包、连续消息、空消息与中途断线。双方必须遵循 [报文格式](Documentation/WIRE_PROTOCOL.md)。
不能直接与任意“裸字符串 TCP 服务”互通。

每个连接单独串行写入，防止并发写交错；启用 `NoDelay` 减少小包聚合等待。
提供连接、发送和可选的空闲接收超时，启用系统 TCP KeepAlive。
`autoReconnect` 仅重连主动发起的连接，不会重放历史消息。
请结合业务心跳设置 `receiveTimeoutMs`；默认 0，不主动断开长期空闲连接。

## WebSocket

```csharp
webSocket.listen = false;
webSocket.connectOnOpen = true;
webSocket.url = "wss://example.com/wire";
webSocket.MessageReceived += m => Debug.Log(m.Text);
webSocket.PeerConnected += peer => webSocket.SendText("你好", peer);
webSocket.Open();
```

Windows / Android 服务端设置 `listen = true`、监听端口与 `path`，
不需同时作为客户端时关闭 `connectOnOpen`。服务端可以通过 `Send`、`SendText`、
`Broadcast` 给任意已连接客户端主动发消息。

WebSocket 使用标准文本 / 二进制消息边界，不添加 TriWire 的 TCP 或 UDP 消息头，
支持标准客户端与浏览器互通。原生实现使用 .NET 的 WebSocket 引擎，
WebGL 使用随包附带的 `Plugins/WebGL/TriWireWebSocket.jslib`。

原生客户端可配置自定义请求头。浏览器不允许任意设置 WebSocket 请求头，
可使用子协议、浏览器 Cookie 或应用层鉴权。浏览器自身管理 Origin、代理及 TLS。
服务端可以配置允许的 Origin 列表与子协议。
`autoReconnect` 可选；重连后业务自行决定重新订阅或重发哪些消息。

## HTTP

HTTP 是“请求 → 响应”：Unity 发请求时，可以收到远程服务的响应；
其他设备向 Unity 发请求时，Unity 的服务端事件会收到请求，并可以响应。
要让双方都能主动发起请求，需要双方各自提供可访问的 HTTP 服务端。
**HTTP 服务端不能凭空给没有发请求的客户端推送消息**；持续主动推送请使用 WebSocket，或由客户端轮询。
WebGL 不能监听 HTTP 端口，只能作为请求方。

### HTTP 客户端

```csharp
http.Get("https://example.com/api/state", response =>
{
    if (response.IsSuccess) Debug.Log(response.Text);
    else Debug.LogWarning(response.Error ?? $"HTTP {response.StatusCode}");
});

http.PostJsonString("https://example.com/api/message", "{\"message\":\"你好\"}");
http.PostBytes("https://example.com/api/data", new byte[] { 1, 2, 3 });

// 在 Unity 主线程的 async 方法中：
HttpResponse result = await http.GetAsync("https://example.com/api/state");
```

`Request(method, url, body, contentType, completed, requestHeaders)` 支持 GET、POST、PUT、PATCH、DELETE、HEAD 等方法。
`PostJson<T>` / `PostJsonAsync<T>` 使用 Unity JSON 序列化。
客户端未打开时，首次请求会自动 `Open()`；组件必须已启用。
`Send` / `SendText` 向 `defaultUrl` 发 POST，也可把目标 URL 作为 `peerId` 传入。

每次请求返回 `HttpOperation`：`Id`、`IsDone`、`Response`、`Task`、`Cancel()`。
显式取消或关闭组件时，`Task` 会以带取消错误信息的 `HttpResponse` 完成，
被取消请求不再触发完成回调与 `ResponseReceived`。
正常请求的回调与 `ResponseReceived` 在主线程事件队列派发；`Task` 可能先于事件完成。
HTTP 4xx / 5xx 同样保留状态码与响应体，应用应检查 `IsSuccess`。

不会自动重试 HTTP 请求，以免 POST 等操作重复产生业务效果。
需要重试时，根据方法幂等性和业务 ID 自行决定。

### HTTP 服务端

```csharp
http.listen = true;
http.listenPort = 19003;
http.RequestReceived += request =>
{
    if (request.Method == "POST" && request.Path == "/message")
    {
        Debug.Log(request.Text);
        request.RespondJson("{\"ok\":true}");
    }
    else request.RespondText("Not Found", 404);
};
http.Open();
```

`HttpServerRequest` 提供方法、原始路径（含查询串）、来源、请求头、字节与文本。
`Respond(new HttpReply(status, bytes, contentType, headers))` 可返回任意二进制内容。
只能响应一次，后续调用返回 `false`。无处理器返回 404，队列拥塞返回 503，处理超时返回 504。
业务处理回调不要阻塞 Unity 主线程；异步操作后先检查 `IsCompleted`。

服务端支持 HTTP/1.0、HTTP/1.1、Content-Length、chunked 请求体、HEAD、OPTIONS 与基础 CORS。
每个 HTTP 连接处理一个请求后关闭，不提供 HTTP/2、持久连接、SSE、WebDAV、自动路由或流式文件接口。
可以通过 `allowedOrigin` 配置单一 Origin 或 `*`；内置预检允许 Content-Type、Authorization 请求头，
其他跨域策略可在反向代理配置。默认 `*` 不支持凭据跨域。

## 配置与资源边界

默认单条消息 4 MiB，通信缓存 32 MiB，对端或并发数 32，发送队列每对端 128 条，
主线程事件队列 1024 条，每帧最多派发 128 个事件。均可以在 Inspector 调整后重新打开通信。

消息上限允许设置到 256 MiB，但不是无限消息或无限连接承诺。
UDP 单条消息最多 65535 个分片，实际可发送大小还取决于数据报大小。
发送频率由你的调用决定：调用一次提交一次，不调用就不会产生业务消息；
UDP 可靠传输会额外产生握手、确认和重传，WebSocket / TCP 也会有协议控制流量。
UDP 另有数据报发送速率限制；TCP / WebSocket / HTTP 不自动定时发送业务数据。

- TCP / WebSocket：`maxBufferedMiB` 限制每个连接的待发送负载，`maxMessageBytes` 限制单条接收消息。
- UDP：发送缓存与重组缓存各受 `maxBufferedMiB` 限制；对端数、队列和空闲回收另有限制。
- HTTP：客户端与服务端分别按每个并发请求预留一份 `maxMessageBytes` 接收预算，
  并发还受 `maxPeers` 限制。例如默认 32 MiB / 4 MiB 最多同时预留 8 份接收预算。
- 主线程队列同时限制事件数量与有效负载字节数。积压时会报错并丢弃新事件；
  UDP 可靠接收会延后确认以触发重试，其他协议需要业务层决定如何处理拥塞。

这些是通信负载预算，不是整个进程的堆内存上限。编码、解码、TLS、分片元数据、
数组复制和业务代码还会产生额外内存。大消息和大量连接应按目标设备进行压力测试。

网络延迟和断网无法被消除。插件通过超时、重传、退避、队列限制与连接恢复处理故障，
应用仍应设计业务超时、幂等和断线恢复。实时系统应避免在可靠有序通道里排队大量过期状态。

## 平台部署

### Windows / Android

使用 .NET Standard 2.1 或 Unity 对应的 .NET Framework API 配置。
双机通信时填写实际局域网 IP，`127.0.0.1` 只指向当前设备。
监听地址可用 `0.0.0.0`，但不能把它作为远程发送目标。外部设备主动连接还受防火墙、路由、NAT 和端口映射影响。

Android Player Settings 将 Internet Access 设为 Require，确保构建包含 INTERNET 权限。
调试明文 HTTP 时检查 Unity 的 Allow downloads over HTTP 与 Android 明文网络策略；
正式部署优先使用受信任证书的 HTTPS / WSS。插件不绕过证书校验。

Android 的 Wi-Fi 组播受权限、系统和厂商策略影响。随包 Android 库声明 INTERNET、
ACCESS_WIFI_STATE、CHANGE_WIFI_MULTICAST_STATE 权限。开启组播时，组件默认获取
`WifiManager.MulticastLock`，关闭通信时释放；可通过“持有 Android Wi-Fi 组播锁”关闭此行为。
该锁不保证跨越设备省电、后台限制或路由器策略，实际行为需真机验证。
广播、组播在蜂窝网络、访客 Wi-Fi 或启用客户端隔离的网络中可能不可达，需要在目标网络验证。
暂停、休眠和后台运行也会影响 Socket 生命周期，应用应根据需求关闭并恢复连接。

### WebGL

保留 `.jslib` 文件并让其只对 WebGL 平台启用；附带的 Unity 导入设置已经这样配置。
HTTP 跨域需要远程服务器正确配置 CORS。HTTPS 页面应连接 HTTPS / WSS，
浏览器的混合内容、证书与网络访问策略无法由插件绕过。
浏览器 WebSocket 接收队列或消息超过上限时会关闭连接并报错，避免内存无限积压。
浏览器版 `IsRunning` 包含正在连接阶段，成功连接仍以 `PeerConnected` 为准。

原生服务端可配置 PFX 证书路径和密码提供 HTTPS / WSS，证书路径由宿主应用部署。
客户端使用系统 / 浏览器信任链；插件没有“忽略证书错误”选项。
TCP / UDP 报文没有加密和身份认证。业务鉴权、访问控制以及消息完整性的安全保证需要宿主应用提供。

## 导出与目录

“工具 → TriWire → 导出 unitypackage”会导出当前插件根目录，
导入其他 Unity 2022.3 项目时无需改命名空间或场景路径。
`Editor` 与 `Samples` 有独立程序集；不需要示例可删除 `Samples`，运行时不依赖它。
目录改名、移动后导出菜单仍通过运行时程序集文件定位插件。

```text
Runtime/Core          消息模型、TCP 帧编码、UDP 协议核心
Runtime/Transport     原生 Socket 与 HTTP / WebSocket 实现
Runtime/Components    四个独立 Unity 组件与公共基类
Plugins/WebGL         浏览器 WebSocket 桥接
Plugins/Android       网络与 Wi-Fi 组播权限声明
Editor                中文 Inspector、调试窗口、导出与示例菜单
Samples               可直接挂载的收发面板
Documentation         报文说明与验证记录
Tests~                .NET / Unity Mono 测试与 Unity 验证工具
Distribution~         导出的包；波浪号目录不会被 Unity 当成资源导入
```

独立测试在具备 .NET 8 SDK 的机器上执行：

```powershell
dotnet run --project "Tests~/TriWire.Tests.csproj" --configuration Release
```

Unity Mono 测试、完整 Unity 编译与导出流程见 [验证记录](Documentation/VALIDATION.md)。
