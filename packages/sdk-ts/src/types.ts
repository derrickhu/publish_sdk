export type PublishPlatform = 'wechat' | 'douyin' | 'kuaishou' | 'anon';

export interface PublishTransportAdapter {
  request(opts: {
    url: string;
    method?: 'GET' | 'POST';
    data?: unknown;
    headers?: Record<string, string>;
    timeoutMs?: number;
  }): Promise<{ statusCode: number; data: unknown }>;
}

export interface PublishStorageAdapter {
  get(key: string): string | null;
  set(key: string, value: string): void;
  remove?(key: string): void;
}

export interface PublishLoginCodeResult {
  code?: string;
  anonymousCode?: string;
}

export interface PublishHostLoginAdapter {
  platform: PublishPlatform;
  getLoginCode(): Promise<PublishLoginCodeResult>;
}

export interface PublishSession {
  gameKey: string;
  platform: PublishPlatform;
  userId: string;
  openId: string;
  unionId: string;
  anonymousOpenId: string;
  unionReady: boolean;
  token: string;
  expiresAt: number;
  ttlSec: number;
  serverTime: number;
}

export interface PublishAuthInitOptions {
  /** 独立高可靠 publish-auth 云函数地址，统一使用工作室已加白名单的 https://xxx.service.tcloudbase.com/publish-auth */
  authBaseUrl: string;
  gameKey: string;
  host: PublishHostLoginAdapter;
  transport: PublishTransportAdapter;
  storage: PublishStorageAdapter;
  timeoutMs?: number;
  /** 距过期不足该毫秒数时自动重登，默认 60000ms */
  refreshBufferMs?: number;
  debug?: boolean;
}

/** Phase 2 发行支付统一契约占位（后续扩展微信米大师 / 抖音小游戏支付 / 渠道 IAP） */
export interface PublishPayOrderRequest {
  productId: string;
  quantity?: number;
  amountFen: number;
  currency?: string;
  ext?: Record<string, string | number | boolean>;
}

export interface PublishPayOrderResult {
  ok: boolean;
  orderId?: string;
  errCode?: number | string;
  errMsg?: string;
}
