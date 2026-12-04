import type {
  PublishHostLoginAdapter,
  PublishPlatform,
  PublishStorageAdapter,
  PublishTransportAdapter,
} from '../types';

interface MiniGameGlobal {
  login?: (opts: {
    force?: boolean;
    success?: (res: { code?: string; anonymousCode?: string }) => void;
    fail?: (err: { errMsg?: string }) => void;
  }) => void;
  request?: (opts: {
    url: string;
    method?: string;
    data?: unknown;
    header?: Record<string, string>;
    timeout?: number;
    success?: (res: { statusCode: number; data: unknown }) => void;
    fail?: (err: { errMsg?: string }) => void;
  }) => void;
  getStorageSync?: (key: string) => unknown;
  setStorageSync?: (key: string, value: string) => void;
  removeStorageSync?: (key: string) => void;
}

function getGlobalRuntime(): Record<string, unknown> {
  return (typeof globalThis !== 'undefined' ? globalThis : {}) as Record<string, unknown>;
}

/**
 * 探测宿主小游戏平台。
 * 铁律：必须先检测 `tt` 再检测 `wx`（抖音运行环境会注入 wx 兼容对象）。
 */
export function detectPublishPlatform(): {
  platform: PublishPlatform;
  api: MiniGameGlobal | null;
} {
  const g = getGlobalRuntime();
  const tt = g.tt as MiniGameGlobal | undefined;
  if (tt && typeof tt.login === 'function') {
    return { platform: 'douyin', api: tt };
  }
  const ks = g.ks as MiniGameGlobal | undefined;
  if (ks && typeof ks.login === 'function') {
    return { platform: 'kuaishou', api: ks };
  }
  const wx = g.wx as MiniGameGlobal | undefined;
  if (wx && typeof wx.login === 'function') {
    return { platform: 'wechat', api: wx };
  }
  return { platform: 'anon', api: null };
}

/**
 * 为小游戏（微信 / 抖音 / 快手）或本地 H5 创建开箱即用的 Adapter 组合。
 */
export function createAutoMiniGameAdapters(): {
  host: PublishHostLoginAdapter;
  transport: PublishTransportAdapter;
  storage: PublishStorageAdapter;
} {
  const { platform, api } = detectPublishPlatform();

  const host: PublishHostLoginAdapter = {
    platform,
    getLoginCode(): Promise<{ code?: string; anonymousCode?: string }> {
      if (!api || typeof api.login !== 'function') {
        return Promise.resolve({});
      }
      return new Promise((resolve, reject) => {
        api.login!({
          ...(platform === 'douyin' ? { force: false } : {}),
          success: (res) => {
            resolve({
              code: res?.code || '',
              anonymousCode: res?.anonymousCode || '',
            });
          },
          fail: (err) => {
            reject(new Error(err?.errMsg || `${platform}.login failed`));
          },
        });
      });
    },
  };

  const transport: PublishTransportAdapter = {
    request(opts) {
      if (api && typeof api.request === 'function') {
        return new Promise((resolve, reject) => {
          api.request!({
            url: opts.url,
            method: opts.method || 'POST',
            data: opts.data,
            header: opts.headers,
            timeout: opts.timeoutMs ?? 8000,
            success: (res) => resolve({ statusCode: res.statusCode, data: res.data }),
            fail: (err) => reject(new Error(err?.errMsg || 'minigame request failed')),
          });
        });
      }
      return fetch(opts.url, {
        method: opts.method || 'POST',
        headers: opts.headers,
        body: opts.data !== undefined ? JSON.stringify(opts.data) : undefined,
      }).then(async (res) => {
        const text = await res.text();
        let data: unknown = text;
        try {
          data = JSON.parse(text);
        } catch {
          // keep text
        }
        return { statusCode: res.status, data };
      });
    },
  };

  const storage: PublishStorageAdapter = {
    get(key: string): string | null {
      try {
        if (api && typeof api.getStorageSync === 'function') {
          const val = api.getStorageSync(key);
          return typeof val === 'string' && val ? val : null;
        }
        if (typeof localStorage !== 'undefined') {
          return localStorage.getItem(key);
        }
      } catch {
        // ignore
      }
      return null;
    },
    set(key: string, value: string): void {
      try {
        if (api && typeof api.setStorageSync === 'function') {
          api.setStorageSync(key, value);
          return;
        }
        if (typeof localStorage !== 'undefined') {
          localStorage.setItem(key, value);
        }
      } catch {
        // ignore
      }
    },
    remove(key: string): void {
      try {
        if (api && typeof api.removeStorageSync === 'function') {
          api.removeStorageSync(key);
          return;
        }
        if (typeof localStorage !== 'undefined') {
          localStorage.removeItem(key);
        }
      } catch {
        // ignore
      }
    },
  };

  return { host, transport, storage };
}
