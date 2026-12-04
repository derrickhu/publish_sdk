import type { PublishAuthInitOptions, PublishSession } from '../types';

export const DEFAULT_PUBLISH_AUTH_BASE_URL =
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

  async login(options?: { forceRefresh?: boolean }): Promise<PublishSession> {
    if (!this.opts) {
      throw new Error('[PublishAuth] please call init() before login()');
    }
    const force = options?.forceRefresh === true;
    const bufferMs = this.opts.refreshBufferMs ?? 60_000;
    if (!force && this.session && this.session.expiresAt - Date.now() > bufferMs) {
      return this.session;
    }
    if (this.inflight) {
      return this.inflight;
    }

    this.inflight = this.performLogin().finally(() => {
      this.inflight = null;
    });
    return this.inflight;
  }

  private async performLogin(): Promise<PublishSession> {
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
      if (!body.code && !body.anonymous_code) {
        throw new Error(`[PublishAuth] ${platform} login returned empty code`);
      }
    }

    const url = `${trimSlash(opts.authBaseUrl)}/v1/auth/login`;
    const res = await opts.transport.request({
      url,
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      data: body,
      timeoutMs: opts.timeoutMs ?? 8000,
    });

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
