import {
  ANALYTICS_INGEST_PATH,
  CloudBaseHttpClient,
  PUBLISH_SDK_VERSION,
} from '../core/CloudBaseClient';
import { resolveAppVersion } from '../compliance/WxCompliance';
import {
  collectMiniGameDeviceInfo,
  installMiniGameErrorListener,
  readMiniGameLaunchOptions,
  refreshMiniGameNetworkType,
  resolveDeviceTier,
  type MiniGameLaunchOptionsSnapshot,
} from '../adapters/minigame';
import type { PublishStorageAdapter, PublishTransportAdapter } from '../types';

export type AnalyticsEnv = 'release' | 'trial' | 'develop' | 'devtools' | 'local';

export interface PublishAnalyticsOptions {
  gameKey: string;
  platform: string;
  appVersion?: string;
  /** 可选覆盖环境标识；未传时自动探测 devtools / release / trial / develop / local */
  env?: AnalyticsEnv;
  storage: PublishStorageAdapter;
  transport: PublishTransportAdapter;
  primaryOrigin?: string;
  fallbackOrigin?: string;
  /** 是否在 init 时自动捕获启动归因触点（默认 true，向后兼容且零入侵开启全游归因） */
  autoCaptureAttribution?: boolean;
  /** 是否自动刷新网络类型（默认 true） */
  autoRefreshNetwork?: boolean;
  /** 可选事件采样率配置（key=event_name，value 为 0..1，如 { merge_success: 0.1 }） */
  samplingRules?: Record<string, number>;
  device?: {
    brand?: string;
    model?: string;
    system?: string;
    sdk_version?: string;
    screen_w?: number;
    screen_h?: number;
    network?: string;
    benchmark_level?: number;
    device_tier?: 'low' | 'mid' | 'high' | 'unknown';
  };
}

export interface AnalyticsEnvelope {
  event_id: string;
  event_name: string;
  event_ts: number;
  game_key: string;
  app_version: string;
  sdk_version: string;
  platform: string;
  env: AnalyticsEnv;
  user_id: string;
  anonymous_id: string;
  session_id: string;
  session_seq: number;
  device: Record<string, unknown>;
  params: Record<string, unknown>;
}

export interface AttributionTouchpointInfo {
  provider: string;
  channel_group: string;
  channel: string;
  utm_medium: string;
  campaign_id: string;
  adgroup_id: string;
  creative_id: string;
  click_id: string;
  gdt_vid: string;
  from_game: string;
  cps_id: string;
  creator_id: string;
  launch_scene: string;
  referrer_app_id: string;
  inviter_id: string;
  share_scene: string;
  match_source: string;
  is_first_touch: boolean;
}

const PENDING_KEY = '__gp_analytics_pending__';
const DEAD_LETTER_KEY = '__gp_analytics_dead_letter__';
const ANON_ID_KEY = '__gp_analytics_anonymous_id__';
const FIRST_TOUCH_KEY = '__gp_analytics_first_touch_done__';
const MAX_QUEUE = 500;
const MAX_BATCH = 50;
const MAX_SESSION_DURATION_MS = 86_400_000;
const MAX_ERRORS_PER_SESSION = 10;
const BURST_WINDOW_MS = 10_000;
const MAX_SAME_EVENT_PER_WINDOW = 30;
const UNTHROTTLED_EVENTS = new Set([
  'session_start',
  'session_end',
  'login',
  'attribution_touchpoint',
  'attribution_resolved',
  'redeem_attribution',
  'cross_promo_expose',
  'cross_promo_click',
  'level_start',
  'level_clear',
  'level_fail',
  'ad_entry_show',
  'ad_request',
  'ad_show',
  'ad_close',
  'ad_error',
  'purchase_complete',
]);

function randomId(): string {
  return `${Date.now().toString(36)}_${Math.random().toString(36).slice(2, 10)}`;
}

function cleanStr(val: unknown, maxLen = 128): string {
  if (val === undefined || val === null) return '';
  const s = String(val).trim();
  return s.length > maxLen ? s.slice(0, maxLen) : s;
}

function parseWeixinAdInfo(raw: string): { aid: string; traceId: string } {
  if (!raw) return { aid: '', traceId: '' };
  const parts = raw.split('.');
  return {
    aid: cleanStr(parts[0] || '', 64),
    traceId: cleanStr(parts[1] || '', 128),
  };
}

const SYSTEM_QUERY_NOISE = new Set([
  'my_miniprogram',
  'recent',
  'sidebar',
  'homepage',
  'desktop',
  'miniprogram',
  'wx_miniprogram',
  'default',
  'unknown',
  'none',
  'organic',
  'null',
  'undefined',
]);

function isSystemQueryNoise(val: string): boolean {
  if (!val) return true;
  return SYSTEM_QUERY_NOISE.has(val.trim().toLowerCase());
}

export function resolveWeChatScene(scene: string): { channelGroup: string; channel: string } | null {
  const s = cleanStr(scene, 32).replace(/^scene_/i, '');
  if (!s || s === '0') return null;
  switch (s) {
    case '1005':
    case '1006':
    case '1027':
    case '1042':
    case '1053':
    case '1106':
      return { channelGroup: 'official_pool', channel: 'wx_search' };
    case '1055':
    case '1079':
    case '1400':
      return { channelGroup: 'official_pool', channel: 'wx_game_center' };
    case '1187':
    case '1230':
      return { channelGroup: 'official_pool', channel: 'wx_game_circle' };
    case '1117':
    case '1145':
    case '1193':
    case '1228':
    case '1231':
    case '1232':
    case '1256':
    case '1257':
    case '1271':
    case '1273':
    case '1274':
    case '1278':
    case '1281':
    case '1295':
    case '1297':
    case '1428':
      return { channelGroup: 'official_pool', channel: 'wx_game_pool' };
    case '1176':
    case '1177':
    case '1200':
      return { channelGroup: 'creator_content', channel: 'wx_channels_live' };
    case '1175':
    case '1184':
    case '1194':
    case '1195':
    case '1201':
    case '1216':
      return { channelGroup: 'creator_content', channel: 'wx_channels_video' };
    case '1020':
    case '1035':
    case '1058':
    case '1074':
    case '1082':
    case '1157':
    case '1158':
      return { channelGroup: 'creator_content', channel: 'wx_official_account' };
    case '1007':
      return { channelGroup: 'social_viral', channel: 'wx_share_single' };
    case '1008':
    case '1044':
      return { channelGroup: 'social_viral', channel: 'wx_share_group' };
    case '1154':
    case '1155':
      return { channelGroup: 'social_viral', channel: 'wx_moments_share' };
    case '1037':
    case '1038':
      return { channelGroup: 'cps_partner', channel: 'wx_miniprogram_jump' };
    case '1069':
    case '1168':
      return { channelGroup: 'cps_partner', channel: 'wx_app_jump' };
    case '1045':
    case '1046':
    case '1084':
      return { channelGroup: 'paid_ua', channel: 'wx_moments_ad' };
    case '1067':
      return { channelGroup: 'paid_ua', channel: 'wx_oa_ad' };
    case '1095':
      return { channelGroup: 'paid_ua', channel: 'wx_ad_component' };
    case '1023':
      return { channelGroup: 'organic_other', channel: 'wx_desktop_revisit' };
    case '1030':
      return { channelGroup: 'organic_other', channel: 'wx_test_entry' };
    case '1089':
    case '1103':
    case '1104':
    case '1131':
      return { channelGroup: 'organic_other', channel: 'wx_revisit_bar' };
    case '1011':
    case '1012':
    case '1013':
    case '1047':
    case '1048':
    case '1049':
      return { channelGroup: 'organic_other', channel: 'wx_wxacode' };
    case '1001':
      return { channelGroup: 'organic_other', channel: 'wx_discover_recent' };
    case '021043':
      return { channelGroup: 'official_pool', channel: 'dy_search' };
    case '141043':
    case '261012':
    case '263042':
      return { channelGroup: 'official_pool', channel: 'dy_game_center' };
    case '021020':
      return { channelGroup: 'organic_other', channel: 'dy_desktop_revisit' };
    case '021036':
    case '022001':
      return { channelGroup: 'organic_other', channel: 'dy_sidebar_revisit' };
    default:
      return null;
  }
}

function classifyUtmChannelGroup(utmSource: string, creatorId: string): string {
  const low = utmSource.toLowerCase();
  if (low === 'studio_matrix' || low.includes('matrix')) return 'studio_matrix';
  if (low === 'cps' || low.includes('cps') || low.includes('alliance') || low.includes('swap')) return 'cps_partner';
  if (low === 'share' || low.includes('viral')) return 'social_viral';
  if (low.includes('tencent_ads') || low.includes('ocean') || low.includes('gdt') || low.includes('paid')) return 'paid_ua';
  if (
    creatorId ||
    low.includes('channel') ||
    low.includes('kol') ||
    low.includes('creator') ||
    low.includes('douyin') ||
    low.includes('xhs') ||
    low.includes('xiaohongshu') ||
    low.includes('bili') ||
    low.includes('kuaishou') ||
    low.includes('wx_oa')
  ) {
    return 'creator_content';
  }
  if (low.includes('search') || low.includes('pool') || low.includes('circle') || low.includes('taptap')) return 'official_pool';
  return 'creator_content';
}

export function resolveAttributionFromLaunch(
  launch: MiniGameLaunchOptionsSnapshot | null | undefined,
  isFirstTouch: boolean,
): AttributionTouchpointInfo {
  const query = (launch && launch.query) || {};
  const rawLaunchScene = cleanStr(launch?.scene, 32);
  const launchScene = rawLaunchScene === '0' ? '' : rawLaunchScene;
  const referrerAppId = cleanStr(launch?.referrerInfo?.appId, 64);

  const gdtVid = cleanStr(query.gdt_vid || query.qz_gdt, 128);
  const wxAdInfo = parseWeixinAdInfo(cleanStr(query.weixinadinfo, 256));
  const clickId = cleanStr(query.click_id || query.clickid || query.qz_gdt || wxAdInfo.traceId, 128);
  const campaignId = cleanStr(query.campaign_id || query.utm_campaign || query.aid || wxAdInfo.aid, 64);
  const adgroupId = cleanStr(query.adgroup_id || query.ad_group_id || query.adset_id, 64);
  const creativeId = cleanStr(query.creative_id || query.utm_content || query.cid, 64);
  const rawUtmSource = cleanStr(query.utm_source || query.channel || query.source, 64);
  const utmSource = isSystemQueryNoise(rawUtmSource) ? '' : rawUtmSource;
  const utmMedium = cleanStr(query.utm_medium, 64);
  const fromGame = cleanStr(query.from_game, 64);
  const cpsId = cleanStr(query.cps_id, 64);
  const creatorId = cleanStr(query.creator_id || query.kol_id, 64);
  const inviterId = cleanStr(query.inviter_id || query.from_uid || query.share_uid || query.inviter, 128);
  const shareScene = cleanStr(query.share_scene || query.share_key, 64);

  const mappedScene = launchScene ? resolveWeChatScene(launchScene) : null;
  let provider = 'organic';
  let channelGroup = 'organic_other';
  let channel = launchScene ? `scene_${launchScene}` : 'organic';
  let matchSource = 'organic';

  if (gdtVid || wxAdInfo.aid) {
    provider = 'tencent_ads';
    channelGroup = 'paid_ua';
    channel = utmSource || 'tencent_ads';
    matchSource = gdtVid ? 'gdt_vid' : 'campaign_params';
  } else if (clickId) {
    provider = /douyin|tt|ocean|bytedance/i.test(utmSource) || Boolean(query.clickid) ? 'oceanengine' : 'tencent_ads';
    channelGroup = 'paid_ua';
    channel = utmSource || provider;
    matchSource = 'click_id';
  } else if (fromGame || utmSource.toLowerCase() === 'studio_matrix') {
    provider = 'studio_matrix';
    channelGroup = 'studio_matrix';
    channel = fromGame || 'studio_matrix';
    matchSource = 'utm';
  } else if (cpsId || utmSource.toLowerCase() === 'cps') {
    provider = 'cps';
    channelGroup = 'cps_partner';
    channel = cpsId || utmSource || 'cps';
    matchSource = 'utm';
  } else if (campaignId || adgroupId || creativeId || utmSource || creatorId) {
    provider = utmSource || (creatorId ? 'creator' : 'campaign');
    channelGroup = classifyUtmChannelGroup(provider, creatorId);
    channel = utmSource || creatorId || 'campaign';
    matchSource = query.utm_source || query.utm_campaign || creatorId ? 'utm' : 'campaign_params';
  } else if (inviterId || shareScene) {
    provider = 'share';
    channelGroup = 'social_viral';
    channel = shareScene || 'share';
    matchSource = 'share';
  } else if (mappedScene && mappedScene.channelGroup === 'official_pool') {
    // 微信搜一搜/官方推广池/PC游戏中心常附带宿主内部 referrerInfo.appId，必须优先识别为 official_pool 而非 cps_partner
    channelGroup = mappedScene.channelGroup;
    channel = mappedScene.channel;
    provider = mappedScene.channel;
    matchSource = 'scene';
  } else if (referrerAppId) {
    provider = 'referrer_app';
    channelGroup = 'cps_partner';
    channel = referrerAppId;
    matchSource = 'referrer_app';
  } else if (mappedScene) {
    channelGroup = mappedScene.channelGroup;
    channel = mappedScene.channel;
    if (mappedScene.channelGroup !== 'organic_other') {
      provider = mappedScene.channel;
      matchSource = 'scene';
    }
  }

  return {
    provider,
    channel_group: channelGroup,
    channel,
    utm_medium: utmMedium,
    campaign_id: campaignId,
    adgroup_id: adgroupId,
    creative_id: creativeId,
    click_id: clickId,
    gdt_vid: gdtVid,
    from_game: fromGame,
    cps_id: cpsId,
    creator_id: creatorId,
    launch_scene: launchScene,
    referrer_app_id: referrerAppId,
    inviter_id: inviterId,
    share_scene: shareScene,
    match_source: matchSource,
    is_first_touch: isFirstTouch,
  };
}

export class PublishAnalyticsClient {
  private opts: PublishAnalyticsOptions | null = null;
  private http: CloudBaseHttpClient | null = null;
  private userId = '';
  private anonymousId = '';
  private sessionId = '';
  private sessionSeq = 0;
  private sessionStartTs = 0;
  private bootStartTs = 0;
  private resolvedVersion = '1.0.0';
  private resolvedEnv: AnalyticsEnv = 'local';
  private latestLaunchScene = '';
  private coldLaunchCaptured = false;
  private samplingRules: Record<string, number> = {};
  private dynamicNetwork = '';
  private cachedAutoDevice = collectMiniGameDeviceInfo();
  private abGroups: Record<string, string> = {};
  private commonParams: Record<string, unknown> = {};
  private configVersion = '';
  private reportedTutorialSteps = new Set<string>();
  private reportedBootStages = new Set<string>();
  private sessionErrorCount = 0;
  private errorHookInstalled = false;
  private burstCounts = new Map<string, { windowStart: number; count: number }>();
  private queue: AnalyticsEnvelope[] = [];
  private flushing = false;

  init(opts: PublishAnalyticsOptions): void {
    this.opts = opts;
    this.http = new CloudBaseHttpClient(opts.transport, opts.primaryOrigin, opts.fallbackOrigin);
    this.cachedAutoDevice = collectMiniGameDeviceInfo();

    const verSnap = resolveAppVersion(opts.appVersion);
    this.resolvedVersion = verSnap.rawVersion;
    if (opts.env) {
      this.resolvedEnv = opts.env;
    } else if (this.cachedAutoDevice.is_devtools || opts.platform === 'devtools') {
      this.resolvedEnv = 'devtools';
    } else {
      this.resolvedEnv = verSnap.envVersion;
    }

    const cachedAnon = opts.storage.get(ANON_ID_KEY);
    if (cachedAnon && cachedAnon.length >= 8) {
      this.anonymousId = cachedAnon;
    } else {
      this.anonymousId = `anon_${randomId()}`;
      opts.storage.set(ANON_ID_KEY, this.anonymousId);
    }

    const now = Date.now();
    this.sessionId = randomId();
    this.sessionSeq = 0;
    this.sessionStartTs = now;
    this.bootStartTs = now;
    this.reportedTutorialSteps.clear();
    this.reportedBootStages.clear();
    this.sessionErrorCount = 0;
    this.burstCounts.clear();
    this.latestLaunchScene = '';
    this.coldLaunchCaptured = false;
    this.commonParams = {};
    this.samplingRules = { ...(opts.samplingRules || {}) };
    this.dynamicNetwork = opts.device?.network && opts.device.network !== 'unknown' ? opts.device.network : '';

    this.restoreQueues();

    if (opts.autoRefreshNetwork !== false) {
      refreshMiniGameNetworkType((nt) => {
        if (nt) this.dynamicNetwork = nt;
      });
    }

    if (opts.autoCaptureAttribution !== false) {
      const launch = readMiniGameLaunchOptions();
      if (launch) {
        this.captureLaunchAttribution(launch, false);
      }
    }
  }

  getPendingCount(): number {
    return this.queue.length;
  }

  getResolvedEnv(): AnalyticsEnv {
    return this.resolvedEnv;
  }

  getResolvedVersion(): string {
    return this.resolvedVersion;
  }

  setAbGroups(groups: Record<string, string>): void {
    this.abGroups = { ...(groups || {}) };
  }

  setCommonParams(params: Record<string, unknown>): void {
    this.commonParams = { ...this.commonParams, ...(params || {}) };
  }

  destroy(): void {
    this.opts = null;
    this.http = null;
    this.userId = '';
    this.sessionSeq = 0;
    this.commonParams = {};
    this.samplingRules = {};
    this.abGroups = {};
    this.latestLaunchScene = '';
    this.coldLaunchCaptured = false;
    this.reportedTutorialSteps.clear();
    this.reportedBootStages.clear();
    this.burstCounts.clear();
    this.queue = [];
    this.flushing = false;
  }

  setConfigVersion(version: string): void {
    this.configVersion = cleanStr(version, 64);
  }

  setUserId(userId: string, opts?: { trackLogin?: boolean }): void {
    const prev = this.userId;
    this.userId = userId || '';
    if (this.userId) {
      for (let i = 0; i < this.queue.length; i += 1) {
        if (!this.queue[i].user_id) {
          this.queue[i].user_id = this.userId;
        }
      }
    }
    if (this.userId && !prev && opts?.trackLogin !== false) {
      this.track('login', { from_anonymous: true });
    }
  }

  /**
   * 捕获并上报启动/回流归因触点（1:1 兼容 game-analysis attribution.ts）。
   * 买量上线前先在底座铺齐，确保全游戏自动识别腾讯广告、巨量引擎、分享裂变与小程序场景值。
   */
  captureLaunchAttribution(
    launchOptions?: MiniGameLaunchOptionsSnapshot | null,
    isReengagement = false,
  ): AttributionTouchpointInfo | null {
    if (!this.opts) return null;
    const launch = launchOptions ?? readMiniGameLaunchOptions();
    if (!launch) return null;

    const alreadyHasFirstTouch = Boolean(this.opts.storage.get(FIRST_TOUCH_KEY));
    const isFirstTouch = !isReengagement && !alreadyHasFirstTouch;
    const info = resolveAttributionFromLaunch(launch, isFirstTouch);
    if (info.launch_scene) {
      this.latestLaunchScene = info.launch_scene;
    }
    if (!isReengagement) {
      this.coldLaunchCaptured = true;
    }
    if (isFirstTouch) {
      this.opts.storage.set(FIRST_TOUCH_KEY, String(Date.now()));
    }

    const params: Record<string, unknown> = {
      provider: info.provider,
      channel_group: info.channel_group,
      channel: info.channel,
      launch_scene: info.launch_scene,
      match_source: info.match_source,
      is_first_touch: info.is_first_touch,
      touch_source: isReengagement ? 'app_show' : 'app_launch',
    };
    if (info.utm_medium) params.utm_medium = info.utm_medium;
    if (info.campaign_id) params.campaign_id = info.campaign_id;
    if (info.adgroup_id) params.adgroup_id = info.adgroup_id;
    if (info.creative_id) params.creative_id = info.creative_id;
    if (info.click_id) params.click_id = info.click_id;
    if (info.gdt_vid) params.gdt_vid = info.gdt_vid;
    if (info.from_game) params.from_game = info.from_game;
    if (info.cps_id) params.cps_id = info.cps_id;
    if (info.creator_id) params.creator_id = info.creator_id;
    if (info.referrer_app_id) params.referrer_app_id = info.referrer_app_id;
    if (info.inviter_id) params.inviter_id = info.inviter_id;
    if (info.share_scene) params.share_scene = info.share_scene;

    this.track('attribution_touchpoint', params);
    return info;
  }

  track(eventName: string, params: Record<string, unknown> = {}): void {
    if (!this.opts || !eventName) return;
    if (!this.allowSample(eventName)) return;
    if (!this.allowBurst(eventName)) return;

    const mergedParams: Record<string, unknown> = { ...this.commonParams, ...params };
    if (this.resolvedEnv && mergedParams._env === undefined) {
      mergedParams._env = this.resolvedEnv;
    }
    if (this.configVersion && mergedParams.config_version === undefined) {
      mergedParams.config_version = this.configVersion;
    }
    if (Object.keys(this.abGroups).length > 0 && mergedParams.ab_groups === undefined) {
      mergedParams.ab_groups = Object.entries(this.abGroups)
        .map(([k, v]) => `${k}:${v}`)
        .join(',');
    }

    const optDev = this.opts.device;
    const bm = optDev?.benchmark_level ?? this.cachedAutoDevice.benchmark_level;
    const tier = optDev?.device_tier ?? resolveDeviceTier(bm);
    const network =
      (this.dynamicNetwork && this.dynamicNetwork !== 'unknown' ? this.dynamicNetwork : '') ||
      (optDev?.network && optDev.network !== 'unknown' ? optDev.network : '') ||
      this.cachedAutoDevice.network ||
      'unknown';

    const env: AnalyticsEnvelope = {
      event_id: randomId(),
      event_name: eventName,
      event_ts: Date.now(),
      game_key: this.opts.gameKey,
      app_version: this.resolvedVersion,
      sdk_version: PUBLISH_SDK_VERSION,
      platform: this.opts.platform,
      env: this.resolvedEnv,
      user_id: this.userId,
      anonymous_id: this.anonymousId,
      session_id: this.sessionId,
      session_seq: ++this.sessionSeq,
      device: {
        brand: optDev?.brand || this.cachedAutoDevice.brand || '',
        model: optDev?.model || this.cachedAutoDevice.model || '',
        system: optDev?.system || this.cachedAutoDevice.system || '',
        sdk_version: optDev?.sdk_version || this.cachedAutoDevice.sdk_version || '',
        screen_w: optDev?.screen_w || this.cachedAutoDevice.screen_w || 0,
        screen_h: optDev?.screen_h || this.cachedAutoDevice.screen_h || 0,
        network,
        benchmark_level: bm,
        device_tier: tier,
      },
      params: mergedParams,
    };
    if (this.queue.length >= MAX_QUEUE) this.queue.shift();
    this.queue.push(env);
  }

  trackSessionStart(
    entry = 'main_boot',
    cloudSyncStatus = 'unknown',
    extra: Record<string, unknown> = {},
  ): void {
    this.sessionStartTs = Date.now();
    if (!this.latestLaunchScene && this.opts?.autoCaptureAttribution !== false) {
      const launch = readMiniGameLaunchOptions();
      if (launch) {
        if (!this.coldLaunchCaptured) {
          this.captureLaunchAttribution(launch, false);
        } else {
          const resolved = resolveAttributionFromLaunch(launch, false);
          if (resolved.launch_scene) this.latestLaunchScene = resolved.launch_scene;
        }
      }
    }
    const params: Record<string, unknown> = {
      ...extra,
      entry,
      with_user_id: Boolean(this.userId),
      cloud_sync_status: cloudSyncStatus,
    };
    if (this.latestLaunchScene && !params.launch_scene) {
      params.launch_scene = this.latestLaunchScene;
    }
    this.track('session_start', params);
  }

  trackSessionEnd(reason = 'app-hide', durationMs?: number): void {
    const rawDuration =
      typeof durationMs === 'number' && Number.isFinite(durationMs)
        ? durationMs
        : this.sessionStartTs > 0
          ? Date.now() - this.sessionStartTs
          : 0;
    const safeDuration = Math.max(0, Math.min(MAX_SESSION_DURATION_MS, Math.round(rawDuration)));
    this.track('session_end', {
      reason,
      duration_ms: safeDuration,
    });
    this.persistQueue();
  }

  trackAppShow(backgroundMs: number, launchOptions?: MiniGameLaunchOptionsSnapshot | null): void {
    this.sessionStartTs = Date.now();
    this.track('app_show', {
      from_background: true,
      background_ms: Math.max(0, Math.round(backgroundMs || 0)),
    });
    if (launchOptions) {
      const info = resolveAttributionFromLaunch(launchOptions, false);
      if (info.provider !== 'organic' || info.launch_scene) {
        this.captureLaunchAttribution(launchOptions, true);
      }
    }
  }

  /** 首屏启动加载 6 步漏斗：boot_start / pkg_loaded / cdn_ready / first_frame / login_ok / home_ready */
  trackBootMilestone(stage: string, elapsedMs?: number, extra: Record<string, unknown> = {}): void {
    const key = cleanStr(stage, 48);
    if (!key || this.reportedBootStages.has(key)) return;
    this.reportedBootStages.add(key);
    const ms =
      typeof elapsedMs === 'number' && Number.isFinite(elapsedMs)
        ? Math.max(0, Math.round(elapsedMs))
        : Math.max(0, Date.now() - (this.bootStartTs || Date.now()));
    this.track('boot_milestone', {
      stage: key,
      elapsed_ms: ms,
      ...extra,
    });
  }

  /** 标准新手引导步点，默认同会话按 step_id 去重（防止类似 jiancai 重复刷屏 2.6 万次） */
  trackTutorialStep(stepId: string, extra: Record<string, unknown> = {}, dedupeOnce = true): void {
    const id = cleanStr(stepId, 64);
    if (!id) return;
    if (dedupeOnce && this.reportedTutorialSteps.has(id)) return;
    if (dedupeOnce) this.reportedTutorialSteps.add(id);
    this.track('tutorial_step', { step_id: id, ...extra });
  }

  trackAdEntryShow(scene: string, adType = 'rewarded', extra: Record<string, unknown> = {}): void {
    this.track('ad_entry_show', { scene: scene || 'unknown', ad_type: adType || 'rewarded', ...extra });
  }

  trackAdRequest(scene: string, adType = 'rewarded', adUnitId = '', extra: Record<string, unknown> = {}): void {
    this.track('ad_request', {
      scene: scene || 'unknown',
      ad_type: adType || 'rewarded',
      ...(adUnitId ? { ad_unit_id: adUnitId } : {}),
      ...extra,
    });
  }

  trackAdShow(scene: string, adType = 'rewarded', adUnitId = '', extra: Record<string, unknown> = {}): void {
    this.track('ad_show', {
      scene: scene || 'unknown',
      ad_type: adType || 'rewarded',
      ...(adUnitId ? { ad_unit_id: adUnitId } : {}),
      ...extra,
    });
  }

  trackAdClose(
    scene: string,
    completed: boolean,
    adType = 'rewarded',
    adUnitId = '',
    extra: Record<string, unknown> = {},
  ): void {
    this.track('ad_close', {
      scene: scene || 'unknown',
      ad_type: adType || 'rewarded',
      completed: Boolean(completed),
      ...(adUnitId ? { ad_unit_id: adUnitId } : {}),
      ...extra,
    });
  }

  trackAdError(
    scene: string,
    errCode: number,
    errMsg: string,
    adType = 'rewarded',
    adUnitId = '',
    extra: Record<string, unknown> = {},
  ): void {
    this.track('ad_error', {
      scene: scene || 'unknown',
      ad_type: adType || 'rewarded',
      err_code: Number.isFinite(errCode) ? errCode : -1,
      err_msg: cleanStr(errMsg || 'unknown', 240),
      ...(adUnitId ? { ad_unit_id: adUnitId } : {}),
      ...extra,
    });
  }

  trackLevelStart(levelId: string | number, extra: Record<string, unknown> = {}): void {
    this.track('level_start', { level_id: String(levelId), ...extra });
  }

  trackLevelClear(levelId: string | number, durationMs = 0, extra: Record<string, unknown> = {}): void {
    this.track('level_clear', {
      level_id: String(levelId),
      duration_ms: Math.max(0, Math.round(durationMs || 0)),
      ...extra,
    });
  }

  trackLevelFail(levelId: string | number, reason = 'fail', durationMs = 0, extra: Record<string, unknown> = {}): void {
    this.track('level_fail', {
      level_id: String(levelId),
      reason: cleanStr(reason || 'fail', 64),
      duration_ms: Math.max(0, Math.round(durationMs || 0)),
      ...extra,
    });
  }

  /** 核心经济产销账本事件（delta > 0 为产出 source，delta < 0 为消耗 sink） */
  trackCurrencyChange(
    currency: string,
    delta: number,
    balanceAfter: number,
    reason: string,
    extra: Record<string, unknown> = {},
  ): void {
    if (!currency || !Number.isFinite(delta) || delta === 0) return;
    this.track('currency_change', {
      currency: cleanStr(currency, 32),
      delta,
      direction: delta > 0 ? 'source' : 'sink',
      balance_after: Number.isFinite(balanceAfter) ? balanceAfter : 0,
      reason: cleanStr(reason || 'unknown', 64),
      ...extra,
    });
  }

  /** 混变/IAP 支付完成事件（预埋打通 cohort_ltv.iap_revenue_cny） */
  trackPurchaseComplete(
    orderId: string,
    productId: string,
    amountCny: number,
    currency = 'CNY',
    extra: Record<string, unknown> = {},
  ): void {
    if (!orderId || !Number.isFinite(amountCny) || amountCny <= 0) return;
    this.track('purchase_complete', {
      order_id: cleanStr(orderId, 64),
      product_id: cleanStr(productId, 64),
      amount_cny: Math.round(amountCny * 100) / 100,
      currency: cleanStr(currency || 'CNY', 16),
      ...extra,
    });
  }

  /** 轨 D：域外口令码/福利码兑换反向归因事件（供 game-analysis 对 7 天内自然/搜一搜用户反向染色） */
  trackAttributionCodeRedeem(
    code: string,
    rewardSummary = '',
    extra: Record<string, unknown> = {},
  ): void {
    const normalized = cleanStr(code, 32).toUpperCase();
    if (!normalized) return;
    this.track('redeem_attribution', {
      code: normalized,
      ...(rewardSummary ? { reward_summary: cleanStr(rewardSummary, 128) } : {}),
      ...extra,
    });
  }

  /** 工作室跨游矩阵互推漏斗打点（action = expose | click） */
  trackCrossPromoEvent(
    action: 'expose' | 'click',
    targetGame: string,
    slotId: string,
    creativeId = '',
    extra: Record<string, unknown> = {},
  ): void {
    const target = cleanStr(targetGame, 64);
    if (!target) return;
    this.track(action === 'click' ? 'cross_promo_click' : 'cross_promo_expose', {
      target_game: target,
      slot_id: cleanStr(slotId || 'default', 64),
      ...(creativeId ? { creative_id: cleanStr(creativeId, 64) } : {}),
      ...extra,
    });
  }

  trackShare(scene: string, extra: Record<string, unknown> = {}): void {
    this.track('share_app_message', { scene: cleanStr(scene || 'default', 64), ...extra });
  }

  trackAppError(message: string, source = 'js', stack = ''): void {
    if (this.sessionErrorCount >= MAX_ERRORS_PER_SESSION) return;
    this.sessionErrorCount += 1;
    this.track('app_error', {
      err_msg: cleanStr(message || 'unknown', 240),
      err_code: -1,
      source: cleanStr(source || 'js', 32),
      stack: cleanStr(stack || '', 480),
    });
  }

  installGlobalErrorHook(): boolean {
    if (this.errorHookInstalled) return true;
    const hooked = installMiniGameErrorListener((msg, src, stack) => {
      this.trackAppError(msg, src, stack);
    });
    if (hooked) this.errorHookInstalled = true;
    return hooked;
  }

  async flush(): Promise<boolean> {
    if (!this.opts || !this.http) return false;
    const dead = this.loadList(DEAD_LETTER_KEY);
    if (dead.length > 0) {
      this.opts.storage.remove?.(DEAD_LETTER_KEY);
      this.queue = [...dead, ...this.queue].slice(-MAX_QUEUE);
    }
    if (this.queue.length === 0 || this.flushing) return true;
    this.flushing = true;
    const batch = this.queue.splice(0, MAX_BATCH);
    this.persistQueue();
    try {
      const res = await this.http.postPath(ANALYTICS_INGEST_PATH, { batch });
      if (res.statusCode >= 200 && res.statusCode < 300) return true;
      if (res.statusCode >= 400 && res.statusCode < 500) return false;
    } catch {
      // push to dead letter below
    } finally {
      this.flushing = false;
    }
    const existing = this.loadList(DEAD_LETTER_KEY);
    const merged = [...existing, ...batch].slice(-MAX_QUEUE);
    this.opts.storage.set(DEAD_LETTER_KEY, JSON.stringify(merged));
    return false;
  }

  persistQueue(): void {
    if (!this.opts) return;
    if (this.queue.length === 0) {
      this.opts.storage.remove?.(PENDING_KEY);
      return;
    }
    this.opts.storage.set(PENDING_KEY, JSON.stringify(this.queue));
  }

  private allowSample(eventName: string): boolean {
    if (UNTHROTTLED_EVENTS.has(eventName)) return true;
    const rate = this.samplingRules[eventName];
    if (typeof rate !== 'number' || !Number.isFinite(rate) || rate >= 1) return true;
    if (rate <= 0) return false;
    return Math.random() < rate;
  }

  private allowBurst(eventName: string): boolean {
    if (UNTHROTTLED_EVENTS.has(eventName)) return true;
    const now = Date.now();
    const bucket = this.burstCounts.get(eventName);
    if (!bucket || now - bucket.windowStart >= BURST_WINDOW_MS) {
      this.burstCounts.set(eventName, { windowStart: now, count: 1 });
      return true;
    }
    if (bucket.count >= MAX_SAME_EVENT_PER_WINDOW) return false;
    bucket.count += 1;
    return true;
  }

  private restoreQueues(): void {
    if (!this.opts) return;
    const pending = this.loadList(PENDING_KEY);
    const dead = this.loadList(DEAD_LETTER_KEY);
    if (pending.length) this.opts.storage.remove?.(PENDING_KEY);
    if (dead.length) this.opts.storage.remove?.(DEAD_LETTER_KEY);
    this.queue = [...pending, ...dead].slice(-MAX_QUEUE);
  }

  private loadList(key: string): AnalyticsEnvelope[] {
    if (!this.opts) return [];
    const raw = this.opts.storage.get(key);
    if (!raw) return [];
    try {
      const arr = JSON.parse(raw);
      return Array.isArray(arr) ? arr : [];
    } catch {
      return [];
    }
  }
}
