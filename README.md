# publish_sdk（工作室统一小游戏基础能力底座 SDK）

面向工作室全渠道小游戏（微信 / 抖音 / 快手 / 华为 / TapTap）的**唯一标准基础能力统一包**。

> **架构红线：所有新建或重构的游戏工程，基础底座能力一律只能接入本统一包，严禁在游戏仓库内拷贝或手写重复实现。**

| 引擎 | 统一包名 | 接入方式 |
|------|---------|---------|
| **Unity / 团结引擎** | `com.gp.publish-sdk` (`packages/sdk-unity`, v0.2.0) | `Packages/manifest.json` 依赖 `"com.gp.publish-sdk": "file:.../publish_sdk/packages/sdk-unity"` + `.asmdef` 引用 `"Gp.PublishSdk"` |
| **PixiJS / TS 小游戏** | `@gp/publish-sdk` (`packages/sdk-ts`, v0.2.0) | `package.json` 依赖 `"@gp/publish-sdk": "file:../publish_sdk/packages/sdk-ts"` |

---

## 内置八件套底座能力（主路径与旁路严格物理隔离）

```text
[高可靠主路径 — publish-auth / 游戏独立 *-api]
  - Serverless 无状态云函数（零外部 npm 依赖，零经分 MySQL 依赖）
  - 变更频率极低、独立扩缩容，确保任何经分发版/重启绝不影响玩家登录与存档

[统一客户端包 — com.gp.publish-sdk / @gp/publish-sdk]
  1. 统一登录主路径（PublishAuthClient + [Identity] 日志 + CloudBase 双域容灾）
  2. 本地主备双槽防坏档（LocalDualSlotStore / DualSlotStorage）
  3. 经分埋点（PublishAnalyticsClient：analytics-ingest/track + 离线待发/死信队列）
  4. 旁路通用游戏管理（GameManageClient：远程 GM 白名单 + 8 位短码 + 6 位认领码 + FiveTapTrigger，fail-closed）
  5. 微信合规与平台驱动（WxPrivacyGate 官方隐私门 + WxClipboard + WxLoadingPage + WxRuntimeDriver 原生按钮防穿透 + 48 字健康游戏忠告/CADPA 常量）
  6. 预留 Phase 2 统一支付（publish-pay）
```

### Unity 可选微信程序集说明

`com.gp.publish-sdk` 内含两个程序集，确保无论工程是否安装微信 SDK 均零报错：
- `Gp.PublishSdk.asmdef`：零第三方 NuGet 依赖（不强依赖 `Newtonsoft.Json` 与 `Wx`），全平台通用。
- `Gp.PublishSdk.WeChat.asmdef`：带 `versionDefines`（`com.qq.weixin.minigame -> WECHAT_WASM_SDK`）与 `defineConstraints: ["WECHAT_WASM_SDK"]`，安装微信小游戏 SDK 时自动编译并通过 `[RuntimeInitializeOnLoadMethod]` 自动注册 `WxRuntimeDriver`（附 `link.xml` 防 IL2CPP 裁剪）。

---

## 快速接入

### 1. Unity / 团结引擎

1. 在 `Packages/manifest.json` 添加：
```json
"com.gp.publish-sdk": "file:../../publish_sdk/packages/sdk-unity"
```
2. 在业务 `.asmdef` 的 `references` 中添加 `"Gp.PublishSdk"`。
3. 启动时一次初始化：
```csharp
PublishSdk.Init(new PublishSdkInitOptions
{
    GameKey = "your_game_key",
    AppVersion = Application.version,
    IsDevtoolsProvider = () => PlatformService.IsDevtools,
});
```

### 2. PixiJS / TypeScript

```ts
import {
  PublishAuth,
  DEFAULT_PUBLISH_AUTH_BASE_URL,
  createAutoMiniGameAdapters,
  PublishAnalyticsClient,
  GameManageClient,
  DualSlotStorage,
  defaultWxPrivacyGate,
} from '@gp/publish-sdk';
```

---

## 测试与部署

```bash
# 运行云函数 + TS SDK 全量测试
npm test

# 部署独立登录云函数到 CloudBase
tcb fn deploy publish-auth --dir cloudfunctions/publish-auth --force
```
