# 依赖说明

本插件未捆绑第三方通信库源码或 DLL，不需要额外安装 Unity Package。

- 原生 TCP / UDP：Unity 所附 .NET Socket API。
- 原生 WebSocket：Unity 所附 .NET WebSocket API。
- HTTP 客户端：UnityWebRequest。
- WebGL WebSocket：浏览器原生 WebSocket API 与插件自带 JavaScript 桥接。
- JSON 示例与便利接口：Unity JsonUtility。
- 编辑器工具：UnityEditor API，不参与 Player 构建。

宿主项目需要启用 Unity 的 UnityWebRequest、JSON Serialize 模块；
示例运行时面板使用 IMGUI 模块。标准 Unity 2022.3 项目默认已包含这些模块。
