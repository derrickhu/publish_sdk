import {
  CloudBaseHttpClient,
  MANAGE_CLAIM_CODE_PATH,
  MANAGE_CONFIG_PATH,
} from '../core/CloudBaseClient';
import type { PublishStorageAdapter, PublishTransportAdapter } from '../types';

export interface GameManageState {
  remoteGmEnabled: boolean;
  scope: string;
  matchedBy: string;
  role: string;
  label: string;
  permissions: string[];
  playerCode: string;
  openId: string;
  unionId: string;
  userId: string;
  ttlSec: number;
}

export interface ClaimCodeReply {
  ok: boolean;
  claimCode?: string;
  expiresInSec?: number;
  openId?: string;
  unionId?: string;
  playerCode?: string;
  error?: string;
}

export class FiveTapTrigger {
  private count = 0;
  private lastTapMs = 0;

  constructor(
    private readonly requiredTaps = 5,
    private readonly windowMs = 3000,
  ) {}

  recordTap(nowMs = Date.now()): boolean {
    if (nowMs - this.lastTapMs > this.windowMs) this.count = 0;
    this.lastTapMs = nowMs;
    this.count++;
    if (this.count >= this.requiredTaps) {
      this.count = 0;
      return true;
    }
    return false;
  }

  reset(): void {
    this.count = 0;
    this.lastTapMs = 0;
  }
}

function parseObj(raw: unknown): Record<string, unknown> | null {
  if (!raw) return null;
  if (typeof raw === 'string') {
    try {
      return JSON.parse(raw) as Record<string, unknown>;
    } catch {
      return null;
    }
  }
  return typeof raw === 'object' ? (raw as Record<string, unknown>) : null;
}

export class GameManageClient {
  private readonly http: CloudBaseHttpClient;
  private state: GameManageState = {
    remoteGmEnabled: false,
    scope: 'none',
    matchedBy: 'none',
    role: 'none',
    label: '',
    permissions: [],
    playerCode: '',
    openId: '',
    unionId: '',
    userId: '',
    ttlSec: 300,
  };

  constructor(
    private readonly opts: {
      gameKey: string;
      transport: PublishTransportAdapter;
      storage?: PublishStorageAdapter;
      isDevtools?: () => boolean;
      primaryOrigin?: string;
      fallbackOrigin?: string;
    },
  ) {
    this.http = new CloudBaseHttpClient(opts.transport, opts.primaryOrigin, opts.fallbackOrigin);
  }

  getState(): GameManageState {
    return { ...this.state };
  }

  isGmAllowed(): boolean {
    return Boolean(this.opts.isDevtools?.()) || this.state.remoteGmEnabled;
  }

  resolveNeutralPlayerId(fallback = '本地旅人'): string {
    if (this.state.playerCode) return this.state.playerCode;
    if (this.state.userId) {
      return this.state.userId.length > 14 ? this.state.userId.slice(-12) : this.state.userId;
    }
    return fallback;
  }

  async fetchGameConfig(identity: {
    platform: string;
    userId: string;
    openId: string;
    unionId?: string;
    appVersion?: string;
  }): Promise<boolean> {
    try {
      const res = await this.http.postPath(
        MANAGE_CONFIG_PATH,
        {
          game_key: this.opts.gameKey,
          platform: identity.platform,
          user_id: identity.userId,
          open_id: identity.openId,
          union_id: identity.unionId || '',
          app_version: identity.appVersion || '0.1.0',
        },
        { timeoutMs: 6000 },
      );
      const jo = parseObj(res.data);
      const gm = jo?.gm as Record<string, unknown> | undefined;
      if (res.statusCode !== 200 || !jo?.ok || !gm) {
        this.clearRemote();
        return false;
      }
      const idObj = jo.identity as Record<string, unknown> | undefined;
      const enabled = gm.enabled === true;
      this.state = {
        remoteGmEnabled: enabled,
        scope: enabled ? String(gm.scope || 'none') : 'none',
        matchedBy: enabled ? String(gm.matched_by || 'openid') : 'none',
        role: enabled ? String(gm.role || 'none') : 'none',
        label: enabled ? String(gm.label || '') : '',
        permissions: enabled && Array.isArray(gm.permissions) ? gm.permissions.map(String) : enabled ? ['*'] : [],
        playerCode: String(idObj?.player_code || this.state.playerCode || ''),
        openId: String(idObj?.open_id || identity.openId || ''),
        unionId: String(idObj?.union_id || identity.unionId || ''),
        userId: String(idObj?.user_id || identity.userId || ''),
        ttlSec: Number(jo.ttl_sec || 300),
      };
      return true;
    } catch {
      this.clearRemote();
      return false;
    }
  }

  async requestClaimCode(identity: {
    platform: string;
    userId: string;
    openId: string;
    unionId?: string;
    appVersion?: string;
  }): Promise<ClaimCodeReply> {
    try {
      const res = await this.http.postPath(
        MANAGE_CLAIM_CODE_PATH,
        {
          game_key: this.opts.gameKey,
          platform: identity.platform,
          user_id: identity.userId,
          open_id: identity.openId,
          union_id: identity.unionId || '',
          player_code: this.state.playerCode,
          app_version: identity.appVersion || '0.1.0',
        },
        { timeoutMs: 10_000 },
      );
      const jo = parseObj(res.data);
      if (res.statusCode === 200 && jo?.ok && jo.claim_code) {
        const idObj = jo.identity as Record<string, unknown> | undefined;
        return {
          ok: true,
          claimCode: String(jo.claim_code),
          expiresInSec: Number(jo.expires_in_sec || 300),
          openId: String(idObj?.open_id || identity.openId || ''),
          unionId: String(idObj?.union_id || identity.unionId || ''),
          playerCode: String(idObj?.player_code || this.state.playerCode || ''),
        };
      }
      return { ok: false, error: String(jo?.error || `HTTP ${res.statusCode}`) };
    } catch (err) {
      return { ok: false, error: err instanceof Error ? err.message : 'network error' };
    }
  }

  clearRemote(): void {
    this.state.remoteGmEnabled = false;
    this.state.scope = 'none';
    this.state.matchedBy = 'none';
    this.state.role = 'none';
    this.state.label = '';
    this.state.permissions = [];
  }
}
