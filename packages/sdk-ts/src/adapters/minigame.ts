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
  getSystemInfoSync?: () => {
    brand?: string;
    model?: string;
    system?: string;
    platform?: string;
    SDKVersion?: string;
    screenWidth?: number;
    screenHeight?: number;
    benchmarkLevel?: number;
  };
  getNetworkType?: (opts: {
    success?: (res: { networkType?: string }) => void;
    fail?: () => void;
  }) => void;
  getLaunchOptionsSync?: () => {
    scene?: number | string;
    query?: Record<string, string>;
    referrerInfo?: { appId?: string; extraData?: Record<string, unknown> };
  };
  getEnterOptionsSync?: () => {
    scene?: number | string;
    query?: Record<string, string>;
    referrerInfo?: { appId?: string; extraData?: Record<string, unknown> };
  };
  onError?: (cb: (err: unknown) => void) => void;
}

export interface MiniGameDeviceSnapshot {
  brand: string;
  model: string;
  system: string;
  sdk_version: string;
  screen_w: number;
  screen_h: number;
  network: string;
  benchmark_level: number;
  device_tier: 'low' | 'mid' | 'high' | 'unknown';
  is_devtools: boolean;
}

export interface MiniGameLaunchOptionsSnapshot {
  scene?: number | string;
  query?: Record<string, string>;
  referrerInfo?: { appId?: string; extraData?: Record<string, unknown> };
}

export function resolveDeviceTier(benchmarkLevel?: number): 'low' | 'mid' | 'high' | 'unknown' {
  if (typeof benchmarkLevel !== 'number' || !Number.isFinite(benchmarkLevel) || benchmarkLevel <= 0) {
    return 'unknown';
  }
  if (benchmarkLevel < 15) return 'low';
  if (benchmarkLevel < 30) return 'mid';
  return 'high';
}

export function collectMiniGameDeviceInfo(): MiniGameDeviceSnapshot {
  const { api } = detectPublishPlatform();
  const base: MiniGameDeviceSnapshot = {
    brand: '',
    model: '',
    system: '',
    sdk_version: '',
    screen_w: 0,
    screen_h: 0,
    network: 'unknown',
    benchmark_level: -1,
    device_tier: 'unknown',
    is_devtools: false,
  };
  try {
    if (api && typeof api.getSystemInfoSync === 'function') {
      const info = api.getSystemInfoSync();
      if (info) {
        const bm = typeof info.benchmarkLevel === 'number' && Number.isFinite(info.benchmarkLevel) ? info.benchmarkLevel : -1;
        base.brand = String(info.brand || '');
        base.model = String(info.model || '');
        base.system = String(info.system || '');
        base.sdk_version = String(info.SDKVersion || '');
        base.screen_w = Number(info.screenWidth) || 0;
        base.screen_h = Number(info.screenHeight) || 0;
        base.benchmark_level = bm;
        base.device_tier = resolveDeviceTier(bm);
        base.is_devtools = String(info.platform || '').toLowerCase() === 'devtools';
      }
    }
  } catch {
    // ignore host errors
  }
  return base;
}

export function refreshMiniGameNetworkType(onNetwork: (networkType: string) => void): void {
  const { api } = detectPublishPlatform();
  try {
    if (api && typeof api.getNetworkType === 'function') {
      api.getNetworkType({
        success: (res) => {
          const nt = String(res?.networkType || '').trim().toLowerCase();
          if (nt) onNetwork(nt);
        },
        fail: () => {
          // ignore
        },
      });
    }
  } catch {
    // ignore
  }
}

export function readMiniGameLaunchOptions(): MiniGameLaunchOptionsSnapshot | null {
  const { api } = detectPublishPlatform();
  if (!api) return null;
  let primary: MiniGameLaunchOptionsSnapshot | null = null;
  let enter: MiniGameLaunchOptionsSnapshot | null = null;
  try {
    if (typeof api.getLaunchOptionsSync === 'function') {
      const raw = api.getLaunchOptionsSync();
      if (raw && typeof raw === 'object') {
        primary = {
          scene: raw.scene,
          query: raw.query && typeof raw.query === 'object' ? raw.query : {},
          referrerInfo: raw.referrerInfo,
        };
      }
    }
  } catch {
    // ignore
  }
  try {
    if (typeof api.getEnterOptionsSync === 'function') {
      const rawEnter = api.getEnterOptionsSync();
      if (rawEnter && typeof rawEnter === 'object') {
        enter = {
          scene: rawEnter.scene,
          query: rawEnter.query && typeof rawEnter.query === 'object' ? rawEnter.query : {},
          referrerInfo: rawEnter.referrerInfo,
        };
      }
    }
  } catch {
    // ignore
  }
  if (!primary && !enter) return null;
  const primaryScene = primary?.scene !== undefined && primary?.scene !== null && String(primary.scene).trim() !== '' && String(primary.scene).trim() !== '0'
    ? primary.scene
    : undefined;
  const enterScene = enter?.scene !== undefined && enter?.scene !== null && String(enter.scene).trim() !== '' && String(enter.scene).trim() !== '0'
    ? enter.scene
    : undefined;
  return {
    scene: primaryScene ?? enterScene ?? primary?.scene ?? enter?.scene,
    query: {
      ...(enter?.query || {}),
      ...(primary?.query || {}),
    },
    referrerInfo: primary?.referrerInfo?.appId ? primary.referrerInfo : (enter?.referrerInfo ?? primary?.referrerInfo),
  };
}

export function installMiniGameErrorListener(onError: (message: string, source: string, stack: string) => void): boolean {
  const { api } = detectPublishPlatform();
  try {
    if (api && typeof api.onError === 'function') {
      api.onError((err) => {
        if (typeof err === 'string') {
          onError(err, 'minigame', '');
        } else if (err && typeof err === 'object') {
          const e = err as { message?: string; stack?: string };
          onError(String(e.message || 'unknown_error'), 'minigame', String(e.stack || ''));
        }
      });
      return true;
    }
  } catch {
    // ignore
  }
  return false;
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
