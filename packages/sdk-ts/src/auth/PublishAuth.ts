import type { PublishAuthInitOptions, PublishSession } from '../types';

/** 工作室标准微信 request 合法域名（全游戏统一白名单，主路径优先） */
export const DEFAULT_PUBLISH_AUTH_BASE_URL =
  'https://rosa-env-d7grf78r5dbd37323.service.tcloudbase.com/publish-auth';

/** CloudBase 默认 HTTP 域名兜底：仅当主域名被域名校验拦截或底层不可达（statusCode === 0）时回退 */
export const FALLBACK_PUBLISH_AUTH_BASE_URL =
  'https://rosa-env-d7grf78r5dbd37323-1414200063.ap-shanghai.app.tcloudbase.com/publish-auth';

interface RawAuthReply {
  ok?: boolean;
  game_key?: string;
  platform?: PublishSession['platform'];
  user_id?: string;
  open_id?: string;
  union_id?: string;
  anonymous_open_id?: string;
  union_ready?: boolean;
  token?: string;
  expires_at?: number;
  ttl_sec?: number;
  server_time?: number;
  code?: string;
  error?: string;
}

type SessionListener = (session: PublishSession | null) => void;

function trimSlash(url: string): string {
  return url.replace(/\/+$/, '');
}

function randomAnonId(): string {
  const rand = Math.random().toString(36).slice(2, 10);
  return `anon_${Date.now().toString(36)}_${rand}`;
}

function parseJsonObject<T>(raw: unknown): T | null {
  if (!raw) return null;
  if (typeof raw === 'string') {
    try {
      return JSON.parse(raw) as T;
    } catch {
      return null;
    }
  }
  if (typeof raw === 'object') return raw as T;
  return null;
}

/**
 * 发行统一登录主路径客户端。
 *
 * - 只对接独立高可靠云函数 `publish-auth`（完全不依赖旁路经分系统 `game-analysis`）；
 * - 内置本地会话缓存（按 gameKey + platform 隔离）、并发防重入、以及强制刷新（`forceRefresh: true`）能力；
 * - 拿到 session 后，业务侧再将 `openId / unionId / userId` 异步喂给经分埋点与 `GameManageClient` 旁路。
 */
export class PublishAuthClient {
  private opts: PublishAuthInitOptions | null = null;
  private session: PublishSession | null = null;
  private inflight: Promise<PublishSession> | null = null;
  private lastUnionRefreshAttemptAt = 0;
  private readonly listeners = new Set<SessionListener>();

  init(opts: PublishAuthInitOptions): void {
    if (!opts.gameKey) throw new Error('[PublishAuth] gameKey is required');
    if (!opts.authBaseUrl) throw new Error('[PublishAuth] authBaseUrl is required');
    this.opts = opts;
    this.session = this.loadCachedSession();
  }

  onSessionChange(listener: SessionListener): () => void {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  }

  getSession(): PublishSession | null {
    return this.session;
  }

  getUserId(): string {
    return this.session?.userId || '';
  }

  getOpenId(): string {
    return this.session?.openId || '';
  }

  getUnionId(): string {
    return this.session?.unionId || '';
  }

  getToken(): string {
    return this.session?.token || '';
  }

  clearSession(): void {
    this.session = null;
    if (this.opts) {
      this.opts.storage.remove?.(this.sessionStorageKey());
    }
    this.emit(null);
  }

  /**
   * 同步由游戏独立后端（如托管微信 session_key 供游戏圈解密的 *-api/login）换取到的会话，
   * 保持 PublishAuth 为全工程单一身份源，同时避免重复 wx.login() 冲失效旧 session_key。
   */
  syncSession(
    session: PublishSession,
    opts?: { persist?: boolean; source?: 'login' | 'cache' | 'union_refresh' | 'external'; silent?: boolean },
  ): void {
    if (!session || !session.userId) return;
    this.session = { ...session };
    if (opts?.persist !== false && this.opts) {
      try {
        this.opts.storage.set(this.sessionStorageKey(), JSON.stringify(this.session));
      } catch {
        // ignore storage write failure
      }
    }
    if (!opts?.silent) {
      this.logIdentity(opts?.source || 'login', this.session);
    }
    this.emit(this.session);
  }

  logIdentity(source: 'login' | 'cache' | 'union_refresh' | 'external', s: PublishSession): void {
    const unionText = s.unionId || '(none)';
    // eslint-disable-next-line no-console
    console.info(
      `[Identity] source=${source} platform=${s.platform} openId=${s.openId} userId=${s.userId} unionId=${unionText}`,
    );
  }

  async login(options?: {
    forceRefresh?: boolean;
    encryptedData?: string;
    iv?: string;
  }): Promise<PublishSession> {
    if (!this.opts) {
      throw new Error('[PublishAuth] please call init() before login()');
    }
    const force = options?.forceRefresh === true || Boolean(options?.encryptedData && options?.iv);
    const bufferMs = this.opts.refreshBufferMs ?? 60_000;
    if (!force && this.session && this.session.expiresAt - Date.now() > bufferMs) {
      this.logIdentity('cache', this.session);
      // 开放平台绑定后，若历史缓存里 unionId 仍为空，后台静默补刷一次（绝不阻断 OpenID 主路径）
      if (this.session.platform === 'wechat' && !this.session.unionId) {
        this.scheduleSilentUnionRefresh();
      }
      return this.session;
    }
    if (this.inflight) {
      return this.inflight;
    }

    this.inflight = this.performLogin({
      encryptedData: options?.encryptedData,
      iv: options?.iv,
      source: 'login',
    }).finally(() => {
      this.inflight = null;
    });
    return this.inflight;
  }

  private scheduleSilentUnionRefresh(): void {
    const now = Date.now();
    if (this.inflight || now - this.lastUnionRefreshAttemptAt < 5 * 60_000) return;
    this.lastUnionRefreshAttemptAt = now;
    this.inflight = this.performLogin({ source: 'union_refresh' })
      .catch(() => this.session!)
      .finally(() => {
        this.inflight = null;
      });
  }

  private async performLogin(extra?: {
    encryptedData?: string;
    iv?: string;
    source?: 'login' | 'union_refresh';
  }): Promise<PublishSession> {
    const opts = this.opts!;
    const platform = opts.host.platform;
    const body: Record<string, string> = {
      game_key: opts.gameKey,
      platform,
    };

    if (platform === 'anon') {
      body.anon_id = this.loadOrCreateAnonId();
    } else {
      const codeRes = await opts.host.getLoginCode();
      if (codeRes.code) body.code = codeRes.code;
      if (codeRes.anonymousCode) body.anonymous_code = codeRes.anonymousCode;
      if (extra?.encryptedData) body.encrypted_data = extra.encryptedData;
      if (extra?.iv) body.iv = extra.iv;
      if (!body.code && !body.anonymous_code) {
        throw new Error(`[PublishAuth] ${platform} login returned empty code`);
      }
    }

    const primaryBase = trimSlash(opts.authBaseUrl);
    const reqInit = {
      method: 'POST' as const,
      headers: { 'Content-Type': 'application/json' },
      data: body,
      timeoutMs: opts.timeoutMs ?? 8000,
    };
    let res: { statusCode: number; data: unknown } | null = null;
    let primaryErr: unknown = null;
    try {
      res = await opts.transport.request({ ...reqInit, url: `${primaryBase}/v1/auth/login` });
    } catch (err) {
      primaryErr = err;
    }
    if (!res || res.statusCode === 0) {
      const fallbackBase =
        primaryBase === DEFAULT_PUBLISH_AUTH_BASE_URL
          ? FALLBACK_PUBLISH_AUTH_BASE_URL
          : primaryBase === FALLBACK_PUBLISH_AUTH_BASE_URL
            ? DEFAULT_PUBLISH_AUTH_BASE_URL
            : null;
      if (fallbackBase) {
        try {
          res = await opts.transport.request({ ...reqInit, url: `${fallbackBase}/v1/auth/login` });
          primaryErr = null;
        } catch {
          // keep primaryErr or statusCode 0
        }
      }
    }
    if (primaryErr && (!res || res.statusCode === 0)) {
      throw primaryErr;
    }
    res = res ?? { statusCode: 0, data: null };

    const reply = parseJsonObject<RawAuthReply>(res.data);
    if (res.statusCode !== 200 || !reply || !reply.ok || !reply.open_id || !reply.user_id) {
      const msg = reply?.error || reply?.code || `HTTP ${res.statusCode}`;
      throw new Error(`[PublishAuth] login failed: ${msg}`);
    }

    const next: PublishSession = {
      gameKey: reply.game_key || opts.gameKey,
      platform: reply.platform || platform,
      userId: reply.user_id,
      openId: reply.open_id,
      unionId: reply.union_id || '',
      anonymousOpenId: reply.anonymous_open_id || '',
      unionReady: Boolean(reply.union_ready || reply.union_id),
      token: reply.token || '',
      expiresAt: Number(reply.expires_at || Date.now() + 3600_000),
      ttlSec: Number(reply.ttl_sec || 3600),
      serverTime: Number(reply.server_time || Date.now()),
    };

    this.session = next;
    try {
      opts.storage.set(this.sessionStorageKey(), JSON.stringify(next));
    } catch {
      // ignore storage write failure
    }
    this.logIdentity(extra?.source || 'login', next);
    this.emit(next);
    return next;
  }

  private sessionStorageKey(): string {
    const opts = this.opts!;
    return `__gp_publish_auth_${opts.gameKey}_${opts.host.platform}__`;
  }

  private anonStorageKey(): string {
    const opts = this.opts!;
    return `__gp_publish_anon_${opts.gameKey}__`;
  }

  private loadOrCreateAnonId(): string {
    const opts = this.opts!;
    const key = this.anonStorageKey();
    const cached = opts.storage.get(key);
    if (cached && cached.length >= 8) return cached;
    const fresh = randomAnonId();
    opts.storage.set(key, fresh);
    return fresh;
  }

  private loadCachedSession(): PublishSession | null {
    const opts = this.opts!;
    const raw = opts.storage.get(this.sessionStorageKey());
    if (!raw) return null;
    try {
      const parsed = JSON.parse(raw) as PublishSession;
      if (
        !parsed ||
        parsed.gameKey !== opts.gameKey ||
        parsed.platform !== opts.host.platform ||
        !parsed.openId ||
        !parsed.userId
      ) {
        return null;
      }
      return parsed;
    } catch {
      return null;
    }
  }

  private emit(session: PublishSession | null): void {
    for (const listener of this.listeners) {
      try {
        listener(session);
      } catch {
        // isolate listener error
      }
    }
  }
}

export const PublishAuth = new PublishAuthClient();
