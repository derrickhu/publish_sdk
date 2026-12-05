# 统一发行登录协议（Publish Auth Protocol v1）

## 1. 定位与边界

- **归属**：`publish_sdk` 独立仓库，独立部署为 CloudBase SCF 无状态云函数 `publish-auth`。
- **隔离**：零外部数据库依赖、零第三方 npm 依赖、与旁路经分系统 `game-analysis` 彻底物理隔离。
- **合规**：仅通过官方静默 `wx.login` / `tt.login` / `ks.login` 换取平台匿名标识（`open_id` / `union_id`），不弹隐私授权窗、不采集头像/昵称/手机号；`AppSecret` 仅驻留云函数环境变量；`session_key` 绝不下发客户端、绝不落库、绝不打日志。

## 2. 接口清单

默认网关前缀（统一复用工作室全线微信小游戏已加白名单的 `*.service.tcloudbase.com` 域名；`*.ap-shanghai.app.tcloudbase.com` 仅作为 `status == 0` 兜底，禁止作为首选域名以免真机关开发调试后被微信 `request 合法域名` 拦截）：

```text
https://rosa-env-d7grf78r5dbd37323.service.tcloudbase.com/publish-auth
```

### 2.1 健康检查

- `GET /health` 或 `POST /health`
- 返回当前服务状态、JWT 开关与已配置凭据的游戏列表（绝不返回任何密钥）。

### 2.2 统一登录换取身份

- `POST /v1/auth/login`（兼容别名 `/login`、`/session`）
- 请求体：

```json
{
  "game_key": "biehuang",
  "platform": "wechat",
  "code": "wx_login_js_code",
  "anonymous_code": "",
  "anon_id": ""
}
```

| 字段 | 说明 |
| --- | --- |
| `game_key` | 必填，游戏标准标识（与经分 `ALL_GAMES` 一致，如 `biehuang` / `huahua` / `mori`） |
| `platform` | 必填，支持 `wechat`(别名 `wx`)、`douyin`(别名 `dy`/`tt`)、`kuaishou`(别名 `ks`)、`anon` |
| `code` | 微信/抖音/快手静默登录临时凭证 |
| `anonymous_code` | 抖音未登录宿主时的可选匿名凭证 |
| `anon_id` | 仅 `platform = anon` 时必填（本地编辑器 / H5 预览） |

- 成功响应（HTTP 200）：

```json
{
  "ok": true,
  "schema_version": 1,
  "game_key": "biehuang",
  "platform": "wechat",
  "user_id": "wx:o6_xxxxx",
  "open_id": "o6_xxxxx",
  "union_id": "oU_xxxxx",
  "anonymous_open_id": "",
  "union_ready": true,
  "token": "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9...",
  "expires_at": 1796952000000,
  "ttl_sec": 604800,
  "server_time": 1796347200000
}
```

### 2.3 服务端 Token 校验

- `POST /v1/auth/verify`（供业务服或后续 `publish-pay` 校验客户端携带的统一登录 JWT）
- Header: `Authorization: Bearer <token>`，可选 Body: `{ "game_key": "biehuang" }`

## 3. UnionID 跨游戏生效前置条件

- **微信**：① 同企业主体小游戏全部绑定到同一微信开放平台；② 绑定一个同主体公众号，团队内部测试微信号关注一次该公众号 → 此后静默 `jscode2session` 自动返回同一 `union_id`。
- **抖音**：同主体小游戏绑定同一抖音开放平台，非匿名 `code` 登录自动返回同一 `union_id`。

## 4. CloudBase 网关配置要点

绑定 HTTP 访问服务（`tcb:CreateCloudBaseGWAPI`）时必须开启 **`PathTransmission: 1`**（路径透传）与 `AuthSwitch: 2`，将 `/publish-auth` 映射到云函数 `publish-auth`。
