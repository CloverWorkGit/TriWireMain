# 验证记录

日期：2026-12-03。开发基准：Unity 2022.3.50f1c1，Windows。

## 独立网络测试

测试入口：`Tests~/Program.cs`。不依赖 NuGet 测试框架或外部网络服务。
同一套网络核心测试分别在 .NET 8 和 Unity 自带 Mono 运行时运行。
**8 组测试均已通过。** UDP 故障模拟产生 781 次到达，包含丢包、重复和乱序。

| 测试组 | 内容 |
| --- | --- |
| TCP 帧编码 | 每次仅返回 2 字节的读取、粘连帧、空负载、EOF、非法超长头 |
| TCP 本机收发 | 两个客户端、连续 30 条消息、100 KB 消息、回包、广播、目标歧义、断开 |
| UDP 故障模拟 | 固定随机种子，15% 丢包、20% 重复、随机延迟与乱序，80 KB 分片消息与连续可靠消息 |
| UDP 失败与压力 | 握手超时、失败通知、禁止跳过序号、通道重置、队列上限、接收端拒收时不提前确认 |
| UDP 数据完整性 | 全负载逐字节对比、CRC 损坏丢弃、空消息、乱序普通消息去重、丢失确认后不重复交付、分片超时回收 |
| UDP 本机收发 | 真实 IPv4 Socket，100 KB 可靠传输与送达报告 |
| HTTP 本机收发 | 二进制 POST、chunked 请求、OPTIONS/CORS、处理超时 504 |
| WebSocket 互通 | 标准 ClientWebSocket、中文与 NUL 文本、40 KB 多分片二进制 |

```powershell
dotnet run --project "Tests~/TriWire.Tests.csproj" --configuration Release

# 路径按本机 Unity 安装位置调整
& "Tests~/Verify-Mono.ps1" -UnityEditorData "C:/unity/UnityIN/2022.3.50f1c1/Editor/Data"
```

## 源码编译

`Tests~/UnityCompile.csproj` 引用本机 Unity 程序集，以 .NET Standard 2.1 编译。
覆盖 Editor、Android 与 WebGL 条件分支，确保 WebGL 不引用原生 Socket 实现。
该检查不是 Android IL2CPP 或 WebGL Player 构建的替代品。

```powershell
dotnet build "Tests~/UnityCompile.csproj" -c Release
dotnet build "Tests~/UnityCompile.csproj" -c Release -p:UnitySymbols=UNITY_ANDROID
dotnet build "Tests~/UnityCompile.csproj" -c Release -p:UnitySymbols=UNITY_WEBGL
```

## Unity 集成验证

独立验证项目位于 `Tests~/UnityValidationProject`，与当前开发项目分开。
`Tests~/Prepare-UnityValidation.ps1` 复制插件到验证项目的 `Assets/TriWire`，
批处理验证工具将生成示例场景、预制体并调用 Unity 的 `AssetDatabase.ExportPackage` 导出包。
Play Mode 验证主线程回调、四个组件实际收发、禁用和重新打开等行为。
实际运行输出以 `Tests~/UnityValidation.log` 和 `Tests~/UnityValidation.result` 为准。
**Unity 2022.3.50f1c1 Play Mode 验证已通过**，包含四协议收发、主线程回调、TCP 自动重连、
HTTP 取消、禁用与重新打开。使用 `AssetDatabase.ExportPackage` 导出的包已在另一个全新项目导入，
四种组件的预制体、编辑器程序集与示例场景验证通过，无丢失脚本。

Unity 验证工具不随安装包导入。复验时先运行准备脚本，再以 `-batchmode -nographics -projectPath`
打开对应项目，通过 `-executeMethod TriWireValidation.Run` 或 `TriWireImport.Run` 执行。
准备脚本分别为 `Tests~/Prepare-UnityValidation.ps1` 和 `Tests~/Prepare-UnityImport.ps1`。
成功后可用 `Tests~/Collect-UnityValidation.ps1` 把新生成的示例资源复制回源码目录。

## WebGL 桥接测试

`node "Tests~/Verify-WebGLBridge.cjs"` 已通过：使用模拟浏览器 API 检查 UTF-8（包括 NUL）、
文本 / 二进制、空消息、发送限流、接收队列超限与关闭清理。
这只是 JavaScript 桥接契约测试，不等同于真实浏览器 Player 验证。

## 尚需目标环境实测

- Android 真机：Mono / IL2CPP、暂停恢复、Wi-Fi、广播组播以及厂商省电策略。
- WebGL Player：浏览器运行、真实 CORS 与 HTTPS/WSS 服务、不同浏览器后台限流行为。
- 跨机器与公网：路由 / NAT、代理、防火墙、大规模连接、长时间压测。
- 正式部署证书链与 TLS 兼容性。

当前 Unity 安装仅包含 Windows 平台构建支持，没有 Android / WebGL 构建模块，
因此无法在本机完成这两个平台的最终构建或真机验证。
不将条件编译通过描述为真机通过，也不承诺真实网络中的零丢包、零延迟或无限容量。
