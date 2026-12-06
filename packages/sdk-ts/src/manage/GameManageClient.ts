import {
  CloudBaseHttpClient,
  MANAGE_CLAIM_CODE_PATH,
  MANAGE_CONFIG_PATH,
} from '../core/CloudBaseClient';
import type { PublishStorageAdapter, PublishTransportAdapter } from '../types';

export interface ReleaseControlState {
  minVersion: string;
  latestVersion: string;
  forceUpdate: boolean;
  maintenanceMode: boolean;
  notice: string;
  channel: string;
  trialApprovedVersion: string;
  grayPercent: number;
  inGrayBucket: boolean;
  featureFlags: Record<string, boolean | number | string>;
  updatedAt: number;
}

export interface VersionGateStatus {
  allowed: boolean;
  needsUpdate: boolean;
  forceUpdate: boolean;
  maintenanceMode: boolean;
  currentVersion: string;
  minVersion: string;
  latestVersion: string;
  notice: string;
}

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
  releaseControl: ReleaseControlState;
}

export function compareSemver(a: string, b: string): number {
  const pa = String(a || '')
    .trim()
    .replace(/^v/i, '')
    .split('.')
    .map((n) => Number.parseInt(n, 10) || 0);
  const pb = String(b || '')
    .trim()
    .replace(/^v/i, '')
    .split('.')
    .map((n) => Number.parseInt(n, 10) || 0);
  const len = Math.max(pa.length, pb.length, 3);
  for (let i = 0; i < len; i++) {
    const va = pa[i] ?? 0;
    const vb = pb[i] ?? 0;
    if (va !== vb) return va > vb ? 1 : -1;
  }
  return 0;
}

function defaultReleaseControl(): ReleaseControlState {
  return {
    minVersion: '',
    latestVersion: '',
    forceUpdate: false,
    maintenanceMode: false,
    notice: '',
    channel: 'release',
    trialApprovedVersion: '',
    grayPercent: 0,
    inGrayBucket: false,
    featureFlags: {},
    updatedAt: 0,
  };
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
    releaseControl: defaultReleaseControl(),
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
    return {
      ...this.state,
      releaseControl: {
        ...this.state.releaseControl,
        featureFlags: { ...this.state.releaseControl.featureFlags },
      },
    };
  }

  getReleaseControl(): ReleaseControlState {
    return {
      ...this.state.releaseControl,
      featureFlags: { ...this.state.releaseControl.featureFlags },
    };
  }

  evaluateVersionGate(currentVersion: string): VersionGateStatus {
    const rc = this.state.releaseControl;
    const cur = String(currentVersion || '').trim();
    const belowMin = Boolean(cur && rc.minVersion && compareSemver(cur, rc.minVersion) < 0);
    const belowLatest = Boolean(cur && rc.latestVersion && compareSemver(cur, rc.latestVersion) < 0);
    const forceUpdate = belowMin || (rc.forceUpdate && belowLatest);
    const gmBypass = this.isGmAllowed();
    const maintenanceBlocked = rc.maintenanceMode && !gmBypass;
    return {
      allowed: !maintenanceBlocked && !forceUpdate,
      needsUpdate: belowMin || belowLatest,
      forceUpdate,
      maintenanceMode: rc.maintenanceMode,
      currentVersion: cur,
      minVersion: rc.minVersion,
      latestVersion: rc.latestVersion,
      notice: rc.notice,
    };
  }

  isGmAllowed(): boolean {
    return Boolean(this.opts.isDevtools?.()) || this.state.remoteGmEnabled;
  }

  hasPermission(perm: string): boolean {
    if (this.opts.isDevtools?.()) return true;
    if (!this.state.remoteGmEnabled) return false;
    if (!perm) return true;
    const pLower = perm.toLowerCase();
    return this.state.permissions.some((p) => p === '*' || p.toLowerCase() === pLower);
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
      const rcObj = jo.release_control as Record<string, unknown> | undefined;
      const rawFeatures = (rcObj?.feature_flags || jo.features) as Record<string, unknown> | undefined;
      const featureFlags: Record<string, boolean | number | string> = {};
      if (rawFeatures && typeof rawFeatures === 'object') {
        for (const [k, v] of Object.entries(rawFeatures)) {
          if (typeof v === 'boolean' || typeof v === 'number' || typeof v === 'string') {
            featureFlags[k] = v;
          }
        }
      }
      const releaseControl: ReleaseControlState = rcObj
        ? {
            minVersion: String(rcObj.min_version || ''),
            latestVersion: String(rcObj.latest_version || ''),
            forceUpdate: rcObj.force_update === true,
            maintenanceMode: rcObj.maintenance_mode === true,
            notice: String(rcObj.notice || ''),
            channel: String(rcObj.channel || 'release'),
            trialApprovedVersion: String(rcObj.trial_approved_version || ''),
            grayPercent: Number(rcObj.gray_percent || 0),
            inGrayBucket: rcObj.in_gray_bucket === true,
            featureFlags,
            updatedAt: Number(rcObj.updated_at || 0),
          }
        : {
            ...defaultReleaseControl(),
            featureFlags,
          };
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
        releaseControl,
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
