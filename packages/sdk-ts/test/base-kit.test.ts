import { describe, it, expect } from 'vitest';
import {
  CloudBaseHttpClient,
  DEFAULT_CLOUDBASE_ORIGIN,
  FALLBACK_CLOUDBASE_ORIGIN,
  DualSlotStorage,
  FiveTapTrigger,
  GameManageClient,
  executeStandardGmWipe,
  HEALTH_GAME_NOTICE,
  PublishAnalyticsClient,
  PublishAuthClient,
  WxPrivacyGate,
  isPlaceholderWxNickname,
  resolveAppVersion,
  formatVersionFooter,
  resolveAttributionFromLaunch,
  type AnalyticsEnvelope,
} from '../src/index';

function createMemStorage() {
  const map = new Map<string, string>();
  return {
    get: (k: string) => map.get(k) ?? null,
    set: (k: string, v: string) => {
      map.set(k, v);
    },
    remove: (k: string) => {
      map.delete(k);
    },
    map,
  };
}

describe('@gp/publish-sdk v0.2 unified base kit', () => {
  it('CloudBaseHttpClient falls back ONLY on statusCode===0 and remembers active origin', async () => {
    const urls: string[] = [];
    const client = new CloudBaseHttpClient({
      async request(opts) {
        urls.push(opts.url);
        if (opts.url.startsWith(DEFAULT_CLOUDBASE_ORIGIN)) {
          return { statusCode: 0, data: null };
        }
        return { statusCode: 200, data: { ok: true } };
      },
    });
    const r1 = await client.postPath('/ping', {});
    expect(r1.statusCode).toBe(200);
    expect(client.getActiveOrigin()).toBe(FALLBACK_CLOUDBASE_ORIGIN);
    await client.postPath('/ping2', {});
    expect(urls).toEqual([
      `${DEFAULT_CLOUDBASE_ORIGIN}/ping`,
      `${FALLBACK_CLOUDBASE_ORIGIN}/ping`,
      `${FALLBACK_CLOUDBASE_ORIGIN}/ping2`,
    ]);
  });

  it('DualSlotStorage rotates primary to backup and recovers from corrupt primary', () => {
    const storage = createMemStorage();
    DualSlotStorage.writeWithBackupRotation(storage, 'save', 'save_bak', '{"lv":1}');
    DualSlotStorage.writeWithBackupRotation(storage, 'save', 'save_bak', '{"lv":2}');
    expect(storage.get('save_bak')).toBe('{"lv":1}');
    storage.set('save', '{corrupt');
    expect(DualSlotStorage.readWithBackupFallback(storage, 'save', 'save_bak')).toBe('{"lv":1}');
  });

  it('PublishAnalyticsClient persists dead-letter on 5xx and retries on next flush', async () => {
    const storage = createMemStorage();
    let fail = true;
    const sent: unknown[] = [];
    const analytics = new PublishAnalyticsClient();
    analytics.init({
      gameKey: 'testGame',
      platform: 'wechat',
      storage,
      transport: {
        async request(opts) {
          if (fail) return { statusCode: 503, data: null };
          sent.push(opts.data);
          return { statusCode: 200, data: { ok: true } };
        },
      },
    });
    analytics.setUserId('wx:u1');
    analytics.trackSessionStart();
    expect(await analytics.flush()).toBe(false);
    expect(storage.get('__gp_analytics_dead_letter__')).toBeTruthy();

    fail = false;
    expect(await analytics.flush()).toBe(true);
    expect(sent.length).toBe(1);
    expect(storage.get('__gp_analytics_dead_letter__')).toBeNull();
  });

  it('GameManageClient enforces fail-closed dual-gate and 5-tap trigger + claim-code', async () => {
    let dev = false;
    const gm = new GameManageClient({
      gameKey: 'testGame',
      isDevtools: () => dev,
      transport: {
        async request(opts) {
          if (opts.url.endsWith('/game-config')) {
            return {
              statusCode: 200,
              data: {
                ok: true,
                ttl_sec: 120,
                identity: { player_code: 'ABCD-2345', open_id: 'o1', union_id: 'u1', user_id: 'wx:o1' },
                gm: { enabled: true, scope: 'global', matched_by: 'unionid', role: 'super', permissions: ['*'] },
              },
            };
          }
          return {
            statusCode: 200,
            data: { ok: true, claim_code: '654321', expires_in_sec: 300 },
          };
        },
      },
    });
    expect(gm.isGmAllowed()).toBe(false);
    expect(await gm.fetchGameConfig({ platform: 'wechat', userId: 'wx:o1', openId: 'o1', unionId: 'u1' })).toBe(true);
    expect(gm.isGmAllowed()).toBe(true);
    expect(gm.resolveNeutralPlayerId()).toBe('ABCD-2345');
    const claim = await gm.requestClaimCode({ platform: 'wechat', userId: 'wx:o1', openId: 'o1', unionId: 'u1' });
    expect(claim.ok).toBe(true);
    expect(claim.claimCode).toBe('654321');

    gm.clearRemote();
    expect(gm.isGmAllowed()).toBe(false);
    dev = true;
    expect(gm.isGmAllowed()).toBe(true);

    const trigger = new FiveTapTrigger(5, 3000);
    for (let i = 0; i < 4; i++) expect(trigger.recordTap(1000 + i * 200)).toBe(false);
    expect(trigger.recordTap(1800)).toBe(true);
  });

  it('Compliance helpers filter placeholder nickname, expose 48-char notice, and auto-pass privacy off wx', async () => {
    expect(isPlaceholderWxNickname('微信用户')).toBe(true);
    expect(isPlaceholderWxNickname('灵宠旅人')).toBe(false);
    expect(HEALTH_GAME_NOTICE.replace(/[\n，。]/g, '').length).toBe(48);
    const gate = new WxPrivacyGate();
    expect(await gate.ensurePrivacy(true)).toBe(true);
    expect(gate.isAgreed()).toBe(true);
    expect(new PublishAuthClient()).toBeTruthy();
  });

  it('resolveAppVersion & formatVersionFooter unify build version with wx envVersion', () => {
    const g = globalThis as unknown as { wx?: unknown };
    const prevWx = g.wx;
    try {
      g.wx = undefined;
      expect(resolveAppVersion('v1.0.3')).toMatchObject({
        rawVersion: '1.0.3',
        envVersion: 'local',
        shortDisplay: 'v1.0.3',
        display: 'v1.0.3',
      });

      g.wx = { getAccountInfoSync: () => ({ miniProgram: { envVersion: 'trial', version: '' } }) };
      expect(formatVersionFooter('宋江别慌张', '1.0.3', 'ABCD1234')).toBe('宋江别慌张 v1.0.3 (体验版) · 短码 ABCD1234');

      g.wx = { getAccountInfoSync: () => ({ miniProgram: { envVersion: 'release', version: '1.2.0' } }) };
      expect(formatVersionFooter('宋江别慌张', '1.0.3')).toBe('宋江别慌张 v1.2.0');
    } finally {
      g.wx = prevWx;
    }
  });

  it('PublishAnalyticsClient v0.4 captures attribution, real duration_ms, deduped tutorial_step, boot/economy/IAP/AB/env', async () => {
    const storage = createMemStorage();
    const batches: Array<{ batch: AnalyticsEnvelope[] }> = [];
    const analytics = new PublishAnalyticsClient();
    analytics.init({
      gameKey: 'testGame',
      platform: 'wechat',
      appVersion: '2.3.1',
      env: 'release',
      autoCaptureAttribution: false,
      autoRefreshNetwork: false,
      storage,
      transport: {
        async request(opts) {
          batches.push(opts.data as { batch: AnalyticsEnvelope[] });
          return { statusCode: 200, data: { ok: true } };
        },
      },
      device: { network: 'wifi', benchmark_level: 32 },
    });

    analytics.setAbGroups({ diff: 'hard_b' });
    analytics.setConfigVersion('cfg_20261205');

    const attr = analytics.captureLaunchAttribution({
      scene: 1036,
      query: { gdt_vid: 'vid_9988', campaign_id: 'cmp_1', creative_id: 'cr_7' },
    });
    expect(attr).toMatchObject({
      provider: 'tencent_ads',
      match_source: 'gdt_vid',
      gdt_vid: 'vid_9988',
      campaign_id: 'cmp_1',
      creative_id: 'cr_7',
      launch_scene: '1036',
      is_first_touch: true,
    });

    const attr2 = analytics.captureLaunchAttribution({ scene: 1001, query: {} }, true);
    expect(attr2?.is_first_touch).toBe(false);

    analytics.setUserId('wx:u99');
    analytics.trackBootMilestone('boot_start', 10);
    analytics.trackBootMilestone('boot_start', 99); // deduped!
    analytics.trackBootMilestone('home_ready', 1240);
    analytics.trackSessionStart('main_boot', 'ok');
    // Simulate repeated spam like jiancai tutorial_step('completed')
    for (let i = 0; i < 20; i++) {
      analytics.trackTutorialStep('completed');
    }
    analytics.trackCurrencyChange('gold', -500, 1200, 'upgrade_sword');
    analytics.trackPurchaseComplete('ord_1', 'vip_monthly', 30);
    analytics.trackSessionEnd('app-hide', 45_200);

    expect(await analytics.flush()).toBe(true);
    const events = batches[0].batch;
    const byName = (n: string) => events.filter((e) => e.event_name === n);

    expect(byName('attribution_touchpoint').length).toBe(2);
    expect(byName('boot_milestone').length).toBe(2);
    expect(byName('tutorial_step').length).toBe(1); // spam killed at SDK!
    expect(byName('currency_change')[0].params).toMatchObject({
      currency: 'gold',
      delta: -500,
      direction: 'sink',
      balance_after: 1200,
      reason: 'upgrade_sword',
      ab_groups: 'diff:hard_b',
      config_version: 'cfg_20261205',
      _env: 'release',
    });
    expect(byName('purchase_complete')[0].params).toMatchObject({
      order_id: 'ord_1',
      product_id: 'vip_monthly',
      amount_cny: 30,
    });
    expect(byName('session_end')[0].params).toMatchObject({
      reason: 'app-hide',
      duration_ms: 45200,
    });
    expect(events[0].app_version).toBe('2.3.1');
    expect(events[0].env).toBe('release');
    expect(events[0].device).toMatchObject({ network: 'wifi', benchmark_level: 32, device_tier: 'high' });

    const dyAttr = resolveAttributionFromLaunch({ scene: 990001, query: { clickid: 'tt_clk_1', utm_source: 'oceanengine' } }, true);
    expect(dyAttr).toMatchObject({ provider: 'oceanengine', channel_group: 'paid_ua', match_source: 'click_id', click_id: 'tt_clk_1' });
    const shareAttr = resolveAttributionFromLaunch({ scene: 1007, query: { inviter_id: 'wx:friend1', share_scene: 'revive' } }, true);
    expect(shareAttr).toMatchObject({ provider: 'share', channel_group: 'social_viral', match_source: 'share', inviter_id: 'wx:friend1' });

    // Four-track attribution tests: Studio Matrix, CPS, WeChat scene semantic mapping, Gift-code backfill & Cross-promo
    const matrixAttr = resolveAttributionFromLaunch({
      scene: 1037,
      query: { utm_source: 'studio_matrix', utm_medium: 'lobby_float', from_game: 'songjiang', utm_content: 'biehuang_matrix_songjiang_v1' },
    }, true);
    expect(matrixAttr).toMatchObject({
      provider: 'studio_matrix',
      channel_group: 'studio_matrix',
      channel: 'songjiang',
      from_game: 'songjiang',
      creative_id: 'biehuang_matrix_songjiang_v1',
      match_source: 'utm',
    });

    const cpsAttr = resolveAttributionFromLaunch({
      scene: 1037,
      query: { utm_source: 'cps', cps_id: 'partner_alpha', utm_content: 'biehuang_cps_a' },
    }, true);
    expect(cpsAttr).toMatchObject({
      provider: 'cps',
      channel_group: 'cps_partner',
      channel: 'partner_alpha',
      cps_id: 'partner_alpha',
    });

    const searchAttr = resolveAttributionFromLaunch({ scene: 1053, query: {} }, true);
    expect(searchAttr).toMatchObject({
      provider: 'wx_search',
      channel_group: 'official_pool',
      channel: 'wx_search',
      match_source: 'scene',
    });

    const wxcAttr = resolveAttributionFromLaunch({ scene: 1184, query: {} }, true);
    expect(wxcAttr).toMatchObject({
      provider: 'wx_channels_video',
      channel_group: 'creator_content',
      channel: 'wx_channels_video',
      match_source: 'scene',
    });

    analytics.trackAttributionCodeRedeem('xhs01p1', '元宝x200');
    analytics.trackCrossPromoEvent('click', 'biehuang', 'lobby_float', 'cr_matrix_1');
    expect(await analytics.flush()).toBe(true);
    const extraEvents = batches[1].batch;
    expect(extraEvents.find((e) => e.event_name === 'redeem_attribution')?.params).toMatchObject({
      code: 'XHS01P1',
      reward_summary: '元宝x200',
    });
    expect(extraEvents.find((e) => e.event_name === 'cross_promo_click')?.params).toMatchObject({
      target_game: 'biehuang',
      slot_id: 'lobby_float',
      creative_id: 'cr_matrix_1',
    });
  });

  it('GameManageClient parses release_control and evaluates version gate cleanly', async () => {
    const gm = new GameManageClient({
      gameKey: 'biehuang',
      isDevtools: () => false,
      transport: {
        async request() {
          return {
            statusCode: 200,
            data: {
              ok: true,
              ttl_sec: 300,
              identity: { open_id: 'o1', union_id: 'oU_core', user_id: 'wx:o1', player_code: 'ABCD-2345' },
              gm: { enabled: true, scope: 'global', matched_by: 'unionid', role: 'admin', permissions: ['*'], label: 'Core' },
              release_control: {
                min_version: '1.2.0',
                latest_version: '1.3.0',
                force_update: true,
                maintenance_mode: false,
                notice: '新版本已发布，请重启更新',
                channel: 'release',
                trial_approved_version: '1.3.1',
                gray_percent: 25,
                in_gray_bucket: true,
                feature_flags: { new_boss: true },
                updated_at: 1796460000000,
              },
            },
          };
        },
      },
    });
    const ok = await gm.fetchGameConfig({ platform: 'wechat', userId: 'wx:o1', openId: 'o1', unionId: 'oU_core' });
    expect(ok).toBe(true);
    expect(gm.getState().matchedBy).toBe('unionid');
    expect(gm.getReleaseControl().trialApprovedVersion).toBe('1.3.1');
    expect(gm.getReleaseControl().inGrayBucket).toBe(true);
    expect(gm.evaluateVersionGate('1.1.9').allowed).toBe(false);
    expect(gm.evaluateVersionGate('1.1.9').forceUpdate).toBe(true);
    expect(gm.evaluateVersionGate('1.3.0').allowed).toBe(true);
    expect(gm.evaluateVersionGate('1.3.0').needsUpdate).toBe(false);
  });

  it('executeStandardGmWipe enforces permissions, wipes local dual slots + extra keys, and awaits remote wipe', async () => {
    const storage = createMemStorage();
    DualSlotStorage.writeWithBackupRotation(storage, 'save_v2', 'save_v2_bak', '{"lv":1}');
    DualSlotStorage.writeWithBackupRotation(storage, 'save_v2', 'save_v2_bak', '{"lv":5}');
    storage.set('cloud_meta', '{"remoteUpdatedAt":999}');

    const deniedGm = new GameManageClient({ gameKey: 'petTower', isDevtools: () => false });
    const deniedRes = await executeStandardGmWipe({
      manage: deniedGm,
      storage,
      savePrimaryKey: 'save_v2',
      saveBackupKey: 'save_v2_bak',
      extraLocalKeys: ['cloud_meta'],
      resetMemoryAndInitFresh: () => {},
    });
    expect(deniedRes.ok).toBe(false);
    expect(deniedRes.permissionDenied).toBe(true);
    expect(storage.get('save_v2')).toBe('{"lv":5}');

    const allowedGm = new GameManageClient({ gameKey: 'petTower', isDevtools: () => true });
    let freshWritten = false;
    let reloaded = false;
    let remoteCalled = false;
    const okRes = await executeStandardGmWipe({
      manage: allowedGm,
      storage,
      savePrimaryKey: 'save_v2',
      saveBackupKey: 'save_v2_bak',
      extraLocalKeys: ['cloud_meta'],
      resetMemoryAndInitFresh: () => {
        freshWritten = true;
        storage.set('save_v2', '{"lv":1,"fresh":true}');
      },
      wipeRemote: async () => {
        remoteCalled = true;
        return { available: true, success: true };
      },
      reloadToFreshEntry: () => {
        reloaded = true;
      },
    });
    expect(okRes.ok).toBe(true);
    expect(okRes.localCleared).toBe(true);
    expect(okRes.remoteWiped).toBe(true);
    expect(freshWritten).toBe(true);
    expect(remoteCalled).toBe(true);
    expect(reloaded).toBe(true);
    expect(storage.get('save_v2_bak')).toBeNull();
    expect(storage.get('cloud_meta')).toBeNull();
    expect(storage.get('save_v2')).toBe('{"lv":1,"fresh":true}');
  });

  it('PublishAuthClient.syncSession keeps single identity truth and persists external *-api session', () => {
    const storage = createMemStorage();
    const auth = new PublishAuthClient();
    auth.init({
      gameKey: 'hotpot',
      authBaseUrl: 'https://rosa-env-d7grf78r5dbd37323.service.tcloudbase.com/publish-auth',
      host: { platform: 'wechat', getLoginCode: async () => ({ code: '' }) },
      transport: { request: async () => ({ statusCode: 200, data: {} }) },
      storage,
    });
    let observedUserId = '';
    auth.onSessionChange((s) => {
      observedUserId = s?.userId || '';
    });
    auth.syncSession(
      {
        gameKey: 'hotpot',
        platform: 'wechat',
        userId: 'wx:o_ext_1',
        openId: 'o_ext_1',
        unionId: 'u_ext_1',
        anonymousOpenId: '',
        unionReady: true,
        token: 'jwt_ext',
        expiresAt: Date.now() + 3600_000,
        ttlSec: 3600,
        serverTime: Date.now(),
      },
      { source: 'login' },
    );
    expect(auth.getUserId()).toBe('wx:o_ext_1');
    expect(auth.getOpenId()).toBe('o_ext_1');
    expect(auth.getUnionId()).toBe('u_ext_1');
    expect(observedUserId).toBe('wx:o_ext_1');
    expect(storage.get('__gp_publish_auth_hotpot_wechat__')).toContain('u_ext_1');
  });

  it('PublishAnalyticsClient filters my_miniprogram noise, prioritizes official_pool over system referrer, backfills user_id, and supports samplingRules', async () => {
    const myMini = resolveAttributionFromLaunch(
      { scene: 1089, query: { source: 'my_miniprogram' } },
      false,
    );
    expect(myMini).toMatchObject({
      channel_group: 'organic_other',
      channel: 'wx_revisit_bar',
      provider: 'organic',
      launch_scene: '1089',
    });

    const pcGameCenter = resolveAttributionFromLaunch(
      { scene: 1400, query: {}, referrerInfo: { appId: 'wx62d9035fd4fd2059' } },
      true,
    );
    expect(pcGameCenter).toMatchObject({
      channel_group: 'official_pool',
      channel: 'wx_game_center',
      provider: 'wx_game_center',
      match_source: 'scene',
      launch_scene: '1400',
    });

    const topSearch = resolveAttributionFromLaunch(
      { scene: 1106, query: {}, referrerInfo: { appId: 'wx_internal_search' } },
      true,
    );
    expect(topSearch).toMatchObject({
      channel_group: 'official_pool',
      channel: 'wx_search',
      provider: 'wx_search',
      launch_scene: '1106',
    });

    expect(resolveAttributionFromLaunch({ scene: '021036', query: {} }, false)).toMatchObject({
      channel_group: 'organic_other',
      channel: 'dy_sidebar_revisit',
    });
    expect(resolveAttributionFromLaunch({ scene: '021020', query: {} }, false)).toMatchObject({
      channel_group: 'organic_other',
      channel: 'dy_desktop_revisit',
    });
    expect(resolveAttributionFromLaunch({ scene: '263042', query: {} }, true)).toMatchObject({
      channel_group: 'official_pool',
      channel: 'dy_game_center',
    });

    const storage = createMemStorage();
    const batches: Array<{ batch: AnalyticsEnvelope[] }> = [];
    const analytics = new PublishAnalyticsClient();
    analytics.init({
      gameKey: 'testGame',
      platform: 'wechat',
      autoCaptureAttribution: false,
      autoRefreshNetwork: false,
      samplingRules: { noisy_event: 0, session_start: 0 },
      storage,
      transport: {
        async request(opts) {
          batches.push(opts.data as { batch: AnalyticsEnvelope[] });
          return { statusCode: 200, data: { ok: true } };
        },
      },
    });
    analytics.captureLaunchAttribution({ scene: 1106, query: {} }, false);
    analytics.track('noisy_event', { x: 1 }); // dropped by samplingRules=0
    analytics.setUserId('wx:openid_backfill');
    analytics.trackSessionStart('main_boot', 'ok'); // unthrottled, ignores samplingRules=0
    expect(await analytics.flush()).toBe(true);

    const events = batches[0].batch;
    expect(events.some((e) => e.event_name === 'noisy_event')).toBe(false);
    const tp = events.find((e) => e.event_name === 'attribution_touchpoint');
    expect(tp?.user_id).toBe('wx:openid_backfill');
    expect(tp?.params.launch_scene).toBe('1106');
    const ss = events.find((e) => e.event_name === 'session_start');
    expect(ss?.params.launch_scene).toBe('1106');
  });
});
