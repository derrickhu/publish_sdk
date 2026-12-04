# publish_sdk（游戏发行基础设施 SDK）

面向工作室全渠道小游戏（微信 / 抖音 / 快手 / 后续华为 & TapTap）的**高可靠发行主路径基础设施**。

- **当前模块（v0.1）**：统一静默登录（`publish-auth`），一次接入即可合规拿到 `user_id`、`open_id`、`union_id` 与签名 JWT。
- **规划模块（Phase 2）**：统一支付（`publish-pay`：微信米大师 / 抖音小游戏支付 / 订单校验）、渠道防沉迷与合规能力。

---

## 为什么必须独立建仓、绝不依赖 `game-analysis`？

```text
[高可靠主路径 — publish_sdk / 各游戏独立 *-api]
  - Serverless 无状态云函数（Node 18+，零外部 npm 依赖，零经分 MySQL 依赖）
  - 变更频率极低、独立扩缩容，确保任何经分发版/重启都不会影响玩家登录与支付

[旁路系统 — game-analysis]
  - 高频迭代的经分看板、GM 管控、8 位短码、6 位认领码
  - 客户端拿到主路径返回的 open_id / union_id 后，再异步非阻塞同步给 game-analysis（fail-closed）
```

---

## 仓库结构

```text
publish_sdk/
├── cloudfunctions/publish-auth/   # 高可靠无状态 Serverless 登录云函数（零依赖）
├── packages/sdk-ts/               # @gp/publish-sdk（PixiJS / Cocos / H5 / 小游戏 TS 客户端）
├── packages/sdk-unity/            # com.gp.publish-sdk（Unity / 团结引擎 C# 包）
├── docs/auth-protocol.md          # v1 登录接口协议、合规红线与多平台接入说明
└── cloudbaserc.json               # CloudBase 独立云函数配置
```

---

## 快速接入

### 1. PixiJS / TypeScript 小游戏

```ts
import {
  PublishAuth,
  DEFAULT_PUBLISH_AUTH_BASE_URL,
  createAutoMiniGameAdapters,
} from '@gp/publish-sdk';

const adapters = createAutoMiniGameAdapters(); // 自动探测平台（严格先 tt 再 wx）
PublishAuth.init({
  authBaseUrl: DEFAULT_PUBLISH_AUTH_BASE_URL,
  gameKey: 'your_game_key',
  ...adapters,
});

// 1) 主路径：可靠登录拿 OpenID + UnionID
const session = await PublishAuth.login();
// session => { userId: 'wx:xxx', openId, unionId, unionReady, token, expiresAt }

// 2) 旁路：异步同步给经分埋点与 GM 管控（不阻塞主流程）
Analytics.setUserId(session.userId);
void GameManageClient.fetchGameConfig({
  gameKey: 'your_game_key',
  platform: session.platform,
  userId: session.userId,
  openId: session.openId,
  unionId: session.unionId,
  transport: adapters.transport,
});
```

### 2. Unity / 团结引擎小游戏

引入 `packages/sdk-unity`（UPM 本地包或直接拷贝 `Runtime/*.cs`）：

```csharp
PublishAuthClient.Init("your_game_key");
PublishAuthClient.Login((session, err) =>
{
    if (err != null) return;
    Debug.Log($"openId={session.openId} unionId={session.unionId}");
    // 拿到主路径身份后，再通知经分旁路（Analytics / GameManage）
});
```

> **特例说明（已有独立 `*-api` 且托管了微信 `session_key` 的游戏，如 `code_2`）**：
> 微信每次调 `wx.login()` + `jscode2session` 会刷新并作废上一个 `session_key`。若游戏已有独立云函数（如 `biehuang-api` 需用 `session_key` 解密游戏圈数据），登录继续由该独立云函数唯一承担并透传 `unionId`，**不要**再重复调用 `publish-auth`。

---

## 测试与部署

```bash
# 运行云函数全链路单测（零外部依赖，Node 18+）
npm test

# 部署独立云函数到 CloudBase（与 game-analysis 云托管彻底物理隔离）
tcb fn deploy publish-auth --dir cloudfunctions/publish-auth --force
```

环境变量配置模板见 [cloudfunctions/publish-auth/.env.example](cloudfunctions/publish-auth/.env.example)，完整协议见 [docs/auth-protocol.md](docs/auth-protocol.md)。
