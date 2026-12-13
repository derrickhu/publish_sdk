using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace Gp.PublishSdk
{
    public sealed class PublishAnalyticsOptions
    {
        public string GameKey = "";
        public string AppVersion = "";
        public string Env = "";
        public string Endpoint = "";
        public CloudBaseHttpClient HttpClient;
        public IPublishStorage Storage;
        public Func<string> PlatformNameProvider;
        public Func<PublishDeviceInfo> DeviceInfoProvider;
        public bool AutoCaptureAttribution = true;
        public bool AutoRefreshNetwork = true;
        public bool AutoInstallErrorHook = false;
        public int RequestTimeoutMs = PublishSdkConfig.DefaultRequestTimeoutMs;
    }

    /// <summary>
    /// 工作室标准经分埋点客户端 v0.4（1:1 兼容 @gp/publish-sdk TS 与 analytics-ingest/track 线上协议）：
    /// - 自动采集启动归因触点（gdt_vid/click_id/scene/referrerInfo/inviter_id）与真实网络/机型档位；
    /// - 自动计算 session_end.duration_ms、强制使用 AppVersionInfo 真实版本号与 env 隔离标识；
    /// - 内置首屏启动漏斗、同会话新手步点防重、经济产销、IAP 支付、A/B 实验分组、异常钩子与防刷屏限流；
    /// - 内置本地待发/死信队列持久化、90KB 拆包保护与切后台冲刷。
    /// </summary>
    public sealed class PublishAnalyticsClient
    {
        public const string PendingKey = "__gp_analytics_pending__";
        public const string DeadLetterKey = "__gp_analytics_dead_letter__";
        public const string AnonIdStorageKey = "__gp_analytics_anonymous_id__";
        public const string LegacyUnityAnonIdKey = "__gp_analytics_anon_id__";
        public const string FirstTouchStorageKey = "__gp_analytics_first_touch_done__";

        private const int AutoFlushBatchSize = 10;
        private const int MaxBatchSize = 50;
        private const int MaxQueueSize = 500;
        private const int MaxBatchBytes = 90000;
        private const long MaxSessionDurationMs = 86_400_000L;
        private const int MaxErrorsPerSession = 10;
        private const long BurstWindowMs = 10_000L;
        private const int MaxSameEventPerWindow = 30;

        private static readonly HashSet<string> UnthrottledEvents = new HashSet<string>(StringComparer.Ordinal)
        {
            "session_start",
            "session_end",
            "login",
            "attribution_touchpoint",
            "redeem_attribution",
            "cross_promo_expose",
            "cross_promo_click",
            "ad_entry_show",
            "ad_request",
            "ad_show",
            "ad_close",
            "ad_error",
            "purchase_complete",
        };

        private static readonly HashSet<string> SystemQueryNoise = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "my_miniprogram",
            "recent",
            "sidebar",
            "homepage",
            "desktop",
            "miniprogram",
            "wx_miniprogram",
            "default",
            "unknown",
            "none",
            "organic",
            "null",
            "undefined",
        };

        private bool _inited;
        private bool _hasExplicitInit;
        private bool _coldLaunchAttributionCaptured;
        private bool _networkRefreshed;
        private bool _flushing;
        private string _gameKey = "";
        private string _appVersion = "";
        private string _env = "";
        private string _customEndpoint = "";
        private string _userId = "";
        private string _anonymousId = "";
        private string _sessionId = "";
        private int _sessionSeq;
        private long _sessionStartMs;
        private long _bootStartMs;
        private string _latestLaunchScene = "";
        private string _dynamicNetwork = "";
        private string _configVersion = "";
        private PublishDeviceInfo _cachedWxDevice;
        private int _sessionErrorCount;
        private bool _errorHookInstalled;
        private int _timeoutMs = PublishSdkConfig.DefaultRequestTimeoutMs;

        private CloudBaseHttpClient _http = new CloudBaseHttpClient();
        private IPublishStorage _storage = PlayerPrefsPublishStorage.Default;
        private Func<string> _platformProvider;
        private Func<PublishDeviceInfo> _deviceProvider;

        private readonly Dictionary<string, string> _abGroups = new Dictionary<string, string>();
        private readonly HashSet<string> _reportedTutorialSteps = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _reportedBootStages = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<string, (long windowStart, int count)> _burstCounts =
            new Dictionary<string, (long, int)>(StringComparer.Ordinal);
        private readonly List<AnalyticsEventEnvelope> _queue = new List<AnalyticsEventEnvelope>();

        public string GameKey => _gameKey;
        public string UserId => _userId;
        public string ResolvedVersion => string.IsNullOrEmpty(_appVersion) ? AppVersionInfo.RawVersion : _appVersion;
        public string ResolvedEnv => string.IsNullOrEmpty(_env) ? ResolveDefaultEnv() : _env;
        public string LatestLaunchScene => _latestLaunchScene;
        public int PendingCount => _queue.Count;

        public void ResetForTest()
        {
            if (_errorHookInstalled)
            {
                Application.logMessageReceived -= HandleUnityLogMessage;
                _errorHookInstalled = false;
            }
            _inited = false;
            _hasExplicitInit = false;
            _coldLaunchAttributionCaptured = false;
            _networkRefreshed = false;
            _flushing = false;
            _userId = "";
            _anonymousId = "";
            _sessionId = "";
            _sessionSeq = 0;
            _sessionStartMs = 0;
            _bootStartMs = 0;
            _appVersion = "";
            _env = "";
            _latestLaunchScene = "";
            _dynamicNetwork = "";
            _configVersion = "";
            _cachedWxDevice = null;
            _sessionErrorCount = 0;
            _customEndpoint = "";
            _abGroups.Clear();
            _reportedTutorialSteps.Clear();
            _reportedBootStages.Clear();
            _burstCounts.Clear();
            _queue.Clear();
        }

        public void Init(PublishAnalyticsOptions options)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            if (options.HttpClient != null) _http = options.HttpClient;
            if (options.Storage != null) _storage = options.Storage;
            if (options.PlatformNameProvider != null) _platformProvider = options.PlatformNameProvider;
            if (options.DeviceInfoProvider != null) _deviceProvider = options.DeviceInfoProvider;
            if (options.RequestTimeoutMs > 0) _timeoutMs = options.RequestTimeoutMs;
            if (!string.IsNullOrEmpty(options.GameKey)) _gameKey = options.GameKey.Trim();
            _appVersion = !string.IsNullOrEmpty(options.AppVersion)
                ? options.AppVersion.Trim().TrimStart('v', 'V')
                : AppVersionInfo.RawVersion;

            var telemetryDriver = WxPlatformBridge.Driver as IWxTelemetryDriver;
            if (telemetryDriver != null && telemetryDriver.TryGetSystemDeviceInfo(out var wxDev) && wxDev != null)
            {
                _cachedWxDevice = wxDev;
            }

            _env = !string.IsNullOrEmpty(options.Env) ? options.Env.Trim().ToLowerInvariant() : ResolveDefaultEnv();

            string defaultEndpoint = (_http != null ? _http.PrimaryOrigin : PublishSdkConfig.DefaultCloudBaseOrigin)
                + PublishSdkConfig.AnalyticsIngestPath;
            _customEndpoint = !string.IsNullOrEmpty(options.Endpoint) && options.Endpoint != defaultEndpoint
                ? options.Endpoint
                : "";

            bool wasPreInitedOnly = _inited && !_hasExplicitInit;
            if (!_inited)
            {
                long now = NowMs();
                _anonymousId = LoadOrCreateAnonymousId();
                _sessionId = NewId();
                _sessionSeq = 0;
                _sessionStartMs = now;
                _bootStartMs = now;
                _reportedTutorialSteps.Clear();
                _reportedBootStages.Clear();
                _sessionErrorCount = 0;
                _burstCounts.Clear();
                RestorePersistedQueue();
                _inited = true;
            }
            else if (wasPreInitedOnly)
            {
                // 兜底修复：若业务层在 PublishSdk.Init 前触发了 EnsureDefaultInit（如 LoadingOverlay 提前打 boot_milestone），
                // 必须将队列里空缺的 game_key / app_version / env 回填完整，并继续执行下方自动归因与网络刷新，严禁提前 return 吞掉首触 launch_scene！
                string resolvedVer = ResolvedVersion;
                string resolvedEnv = ResolvedEnv;
                string resolvedPlatform = _platformProvider != null
                    ? _platformProvider()
                    : (WxPlatformBridge.IsWeChatRuntime ? "wechat" : "dev");
                for (int i = 0; i < _queue.Count; i++)
                {
                    if (string.IsNullOrEmpty(_queue[i].GameKey) && !string.IsNullOrEmpty(_gameKey))
                        _queue[i].GameKey = _gameKey;
                    if (string.IsNullOrEmpty(_queue[i].AppVersion) && !string.IsNullOrEmpty(resolvedVer))
                        _queue[i].AppVersion = resolvedVer;
                    if (string.IsNullOrEmpty(_queue[i].Env) && !string.IsNullOrEmpty(resolvedEnv))
                        _queue[i].Env = resolvedEnv;
                    if ((string.IsNullOrEmpty(_queue[i].Platform) || _queue[i].Platform == "dev") && !string.IsNullOrEmpty(resolvedPlatform))
                        _queue[i].Platform = resolvedPlatform;
                }
            }
            else
            {
                // 已经显式 Init 过：若之前驱动未就绪导致首触未采集，此处允许补采一次
                if (options.AutoCaptureAttribution && !_coldLaunchAttributionCaptured && telemetryDriver != null &&
                    telemetryDriver.TryGetLaunchOptions(out var lateLaunchOpts) && lateLaunchOpts != null)
                {
                    CaptureLaunchAttribution(lateLaunchOpts, false);
                }
                return;
            }

            _hasExplicitInit = true;

            if (options.AutoRefreshNetwork && !_networkRefreshed && telemetryDriver != null)
            {
                _networkRefreshed = true;
                telemetryDriver.GetNetworkType(nt =>
                {
                    if (!string.IsNullOrEmpty(nt)) _dynamicNetwork = nt;
                });
            }

            if (options.AutoInstallErrorHook)
            {
                InstallUnityErrorHook();
            }

            if (options.AutoCaptureAttribution && !_coldLaunchAttributionCaptured && telemetryDriver != null &&
                telemetryDriver.TryGetLaunchOptions(out var launchOpts) && launchOpts != null)
            {
                CaptureLaunchAttribution(launchOpts, false);
            }
        }

        public void SetAbGroups(Dictionary<string, string> groups)
        {
            _abGroups.Clear();
            if (groups == null) return;
            foreach (var kv in groups)
            {
                if (!string.IsNullOrEmpty(kv.Key) && kv.Value != null)
                    _abGroups[kv.Key] = kv.Value;
            }
        }

        public void SetConfigVersion(string version)
        {
            _configVersion = Clip(version, 64);
        }

        public void InstallUnityErrorHook()
        {
            if (_errorHookInstalled) return;
            _errorHookInstalled = true;
            Application.logMessageReceived += HandleUnityLogMessage;
        }

        private void HandleUnityLogMessage(string condition, string stackTrace, LogType type)
        {
            if (type != LogType.Exception && type != LogType.Assert) return;
            TrackAppError(condition, "unity_exception", stackTrace);
        }

        public void SetUserId(string userId, bool trackLogin = true, bool flushImmediately = true)
        {
            EnsureDefaultInit();
            string prev = _userId;
            _userId = userId ?? "";
            if (!string.IsNullOrEmpty(_userId))
            {
                for (int i = 0; i < _queue.Count; i++)
                {
                    if (string.IsNullOrEmpty(_queue[i].UserId))
                        _queue[i].UserId = _userId;
                }
            }
            if (!string.IsNullOrEmpty(_userId) && string.IsNullOrEmpty(prev) && trackLogin)
            {
                Track("login", new Dictionary<string, object> { ["from_anonymous"] = true });
            }
            if (!string.IsNullOrEmpty(_userId) && flushImmediately && Application.isPlaying)
            {
                _ = FlushAsync("set-user-id");
            }
        }

        public void CaptureLaunchAttribution(PublishLaunchOptions launchOptions = null, bool isReengagement = false)
        {
            EnsureDefaultInit();
            if (launchOptions == null)
            {
                var drv = WxPlatformBridge.Driver as IWxTelemetryDriver;
                if (drv == null || !drv.TryGetLaunchOptions(out launchOptions) || launchOptions == null)
                    return;
            }

            var q = launchOptions.Query ?? new Dictionary<string, string>();
            string rawScene = Clip(launchOptions.Scene, 32);
            string scene = rawScene == "0" ? "" : rawScene;
            string refAppId = Clip(launchOptions.ReferrerAppId, 64);

            string gdtVid = FirstNonEmpty(q, "gdt_vid", "qz_gdt");
            string wxAdInfo = FirstNonEmpty(q, "weixinadinfo");
            string wxAid = "";
            string wxTraceId = "";
            if (!string.IsNullOrEmpty(wxAdInfo))
            {
                var parts = wxAdInfo.Split('.');
                if (parts.Length > 0) wxAid = Clip(parts[0], 64);
                if (parts.Length > 1) wxTraceId = Clip(parts[1], 128);
            }
            string clickId = FirstNonEmpty(q, "click_id", "clickid", "qz_gdt");
            if (string.IsNullOrEmpty(clickId)) clickId = wxTraceId;
            string campaignId = FirstNonEmpty(q, "campaign_id", "utm_campaign", "aid");
            if (string.IsNullOrEmpty(campaignId)) campaignId = wxAid;
            string adgroupId = FirstNonEmpty(q, "adgroup_id", "ad_group_id", "adset_id");
            string creativeId = FirstNonEmpty(q, "creative_id", "utm_content", "cid");
            string rawUtmSource = FirstNonEmpty(q, "utm_source", "channel", "source");
            string utmSource = IsSystemQueryNoise(rawUtmSource) ? "" : rawUtmSource;
            string utmMedium = FirstNonEmpty(q, "utm_medium");
            string fromGame = FirstNonEmpty(q, "from_game");
            string cpsId = FirstNonEmpty(q, "cps_id");
            string creatorId = FirstNonEmpty(q, "creator_id", "kol_id");
            string inviterId = FirstNonEmpty(q, "inviter_id", "from_uid", "share_uid", "inviter");
            string shareScene = FirstNonEmpty(q, "share_scene", "share_key");

            bool hasMappedScene = TryResolveWeChatScene(scene, out string mappedGroup, out string mappedChannel);
            string provider = "organic";
            string channelGroup = "organic_other";
            string channel = !string.IsNullOrEmpty(scene) ? $"scene_{scene}" : "organic";
            string matchSource = "organic";

            if (!string.IsNullOrEmpty(gdtVid) || !string.IsNullOrEmpty(wxAid))
            {
                provider = "tencent_ads";
                channelGroup = "paid_ua";
                channel = !string.IsNullOrEmpty(utmSource) ? utmSource : "tencent_ads";
                matchSource = !string.IsNullOrEmpty(gdtVid) ? "gdt_vid" : "campaign_params";
            }
            else if (!string.IsNullOrEmpty(clickId))
            {
                bool isDouyin = q.ContainsKey("clickid") ||
                    utmSource.IndexOf("douyin", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    utmSource.IndexOf("ocean", StringComparison.OrdinalIgnoreCase) >= 0;
                provider = isDouyin ? "oceanengine" : "tencent_ads";
                channelGroup = "paid_ua";
                channel = !string.IsNullOrEmpty(utmSource) ? utmSource : provider;
                matchSource = "click_id";
            }
            else if (!string.IsNullOrEmpty(fromGame) || string.Equals(utmSource, "studio_matrix", StringComparison.OrdinalIgnoreCase))
            {
                provider = "studio_matrix";
                channelGroup = "studio_matrix";
                channel = !string.IsNullOrEmpty(fromGame) ? fromGame : "studio_matrix";
                matchSource = "utm";
            }
            else if (!string.IsNullOrEmpty(cpsId) || string.Equals(utmSource, "cps", StringComparison.OrdinalIgnoreCase))
            {
                provider = "cps";
                channelGroup = "cps_partner";
                channel = !string.IsNullOrEmpty(cpsId) ? cpsId : (!string.IsNullOrEmpty(utmSource) ? utmSource : "cps");
                matchSource = "utm";
            }
            else if (!string.IsNullOrEmpty(campaignId) || !string.IsNullOrEmpty(adgroupId) || !string.IsNullOrEmpty(creativeId) || !string.IsNullOrEmpty(utmSource) || !string.IsNullOrEmpty(creatorId))
            {
                provider = !string.IsNullOrEmpty(utmSource) ? utmSource : (!string.IsNullOrEmpty(creatorId) ? "creator" : "campaign");
                channelGroup = ClassifyUtmChannelGroup(provider, creatorId);
                channel = !string.IsNullOrEmpty(utmSource) ? utmSource : (!string.IsNullOrEmpty(creatorId) ? creatorId : "campaign");
                matchSource = q.ContainsKey("utm_source") || q.ContainsKey("utm_campaign") || !string.IsNullOrEmpty(creatorId) ? "utm" : "campaign_params";
            }
            else if (!string.IsNullOrEmpty(inviterId) || !string.IsNullOrEmpty(shareScene))
            {
                provider = "share";
                channelGroup = "social_viral";
                channel = !string.IsNullOrEmpty(shareScene) ? shareScene : "share";
                matchSource = "share";
            }
            else if (hasMappedScene && mappedGroup == "official_pool")
            {
                // 微信搜一搜/官方推广池/PC游戏中心常附带宿主内部 referrerInfo.appId，必须优先识别为 official_pool
                channelGroup = mappedGroup;
                channel = mappedChannel;
                provider = mappedChannel;
                matchSource = "scene";
            }
            else if (!string.IsNullOrEmpty(refAppId))
            {
                provider = "referrer_app";
                channelGroup = "cps_partner";
                channel = refAppId;
                matchSource = "referrer_app";
            }
            else if (hasMappedScene)
            {
                channelGroup = mappedGroup;
                channel = mappedChannel;
                if (mappedGroup != "organic_other")
                {
                    provider = mappedChannel;
                    matchSource = "scene";
                }
            }

            if (!string.IsNullOrEmpty(scene)) _latestLaunchScene = scene;
            if (!isReengagement) _coldLaunchAttributionCaptured = true;
            bool alreadyFirst = !string.IsNullOrEmpty(Storage.GetString(FirstTouchStorageKey));
            bool isFirstTouch = !isReengagement && !alreadyFirst;
            if (isFirstTouch) Storage.SetString(FirstTouchStorageKey, NowMs().ToString());

            var p = new Dictionary<string, object>
            {
                ["provider"] = provider,
                ["channel_group"] = channelGroup,
                ["channel"] = channel,
                ["launch_scene"] = scene,
                ["match_source"] = matchSource,
                ["is_first_touch"] = isFirstTouch,
                ["touch_source"] = isReengagement ? "app_show" : "app_launch",
            };
            if (!string.IsNullOrEmpty(utmMedium)) p["utm_medium"] = utmMedium;
            if (!string.IsNullOrEmpty(campaignId)) p["campaign_id"] = campaignId;
            if (!string.IsNullOrEmpty(adgroupId)) p["adgroup_id"] = adgroupId;
            if (!string.IsNullOrEmpty(creativeId)) p["creative_id"] = creativeId;
            if (!string.IsNullOrEmpty(clickId)) p["click_id"] = clickId;
            if (!string.IsNullOrEmpty(gdtVid)) p["gdt_vid"] = gdtVid;
            if (!string.IsNullOrEmpty(fromGame)) p["from_game"] = fromGame;
            if (!string.IsNullOrEmpty(cpsId)) p["cps_id"] = cpsId;
            if (!string.IsNullOrEmpty(creatorId)) p["creator_id"] = creatorId;
            if (!string.IsNullOrEmpty(refAppId)) p["referrer_app_id"] = refAppId;
            if (!string.IsNullOrEmpty(inviterId)) p["inviter_id"] = inviterId;
            if (!string.IsNullOrEmpty(shareScene)) p["share_scene"] = shareScene;

            Track("attribution_touchpoint", p);
        }

        private static bool IsSystemQueryNoise(string val)
        {
            if (string.IsNullOrWhiteSpace(val)) return true;
            return SystemQueryNoise.Contains(val.Trim());
        }

        public static bool TryResolveWeChatScene(string scene, out string channelGroup, out string channel)
        {
            channelGroup = "organic_other";
            channel = "";
            if (string.IsNullOrWhiteSpace(scene)) return false;
            string s = scene.Trim();
            if (s.StartsWith("scene_", StringComparison.OrdinalIgnoreCase)) s = s.Substring(6);
            if (string.IsNullOrEmpty(s) || s == "0") return false;
            switch (s)
            {
                case "1005": case "1006": case "1027": case "1042": case "1053": case "1106":
                    channelGroup = "official_pool"; channel = "wx_search"; return true;
                case "1055": case "1079": case "1400":
                    channelGroup = "official_pool"; channel = "wx_game_center"; return true;
                case "1187": case "1230":
                    channelGroup = "official_pool"; channel = "wx_game_circle"; return true;
                case "1117": case "1145": case "1193": case "1228": case "1231": case "1232":
                case "1256": case "1257": case "1271": case "1273": case "1274": case "1278":
                case "1281": case "1295": case "1297": case "1428":
                    channelGroup = "official_pool"; channel = "wx_game_pool"; return true;
                case "1176": case "1177": case "1200":
                    channelGroup = "creator_content"; channel = "wx_channels_live"; return true;
                case "1175": case "1184": case "1194": case "1195": case "1201": case "1216":
                    channelGroup = "creator_content"; channel = "wx_channels_video"; return true;
                case "1020": case "1035": case "1058": case "1074": case "1082": case "1157": case "1158":
                    channelGroup = "creator_content"; channel = "wx_official_account"; return true;
                case "1007":
                    channelGroup = "social_viral"; channel = "wx_share_single"; return true;
                case "1008": case "1044":
                    channelGroup = "social_viral"; channel = "wx_share_group"; return true;
                case "1154": case "1155":
                    channelGroup = "social_viral"; channel = "wx_moments_share"; return true;
                case "1037": case "1038":
                    channelGroup = "cps_partner"; channel = "wx_miniprogram_jump"; return true;
                case "1069": case "1168":
                    channelGroup = "cps_partner"; channel = "wx_app_jump"; return true;
                case "1045": case "1046": case "1084":
                    channelGroup = "paid_ua"; channel = "wx_moments_ad"; return true;
                case "1067":
                    channelGroup = "paid_ua"; channel = "wx_oa_ad"; return true;
                case "1095":
                    channelGroup = "paid_ua"; channel = "wx_ad_component"; return true;
                case "1023":
                    channelGroup = "organic_other"; channel = "wx_desktop_revisit"; return true;
                case "1030":
                    channelGroup = "organic_other"; channel = "wx_test_entry"; return true;
                case "1089": case "1103": case "1104": case "1131":
                    channelGroup = "organic_other"; channel = "wx_revisit_bar"; return true;
                case "1011": case "1012": case "1013": case "1047": case "1048": case "1049":
                    channelGroup = "organic_other"; channel = "wx_wxacode"; return true;
                case "1001":
                    channelGroup = "organic_other"; channel = "wx_discover_recent"; return true;
                case "021043":
                    channelGroup = "official_pool"; channel = "dy_search"; return true;
                case "141043": case "261012": case "263042":
                    channelGroup = "official_pool"; channel = "dy_game_center"; return true;
                case "021020":
                    channelGroup = "organic_other"; channel = "dy_desktop_revisit"; return true;
                case "021036": case "022001":
                    channelGroup = "organic_other"; channel = "dy_sidebar_revisit"; return true;
                default:
                    return false;
            }
        }

        private static string ClassifyUtmChannelGroup(string utmSource, string creatorId)
        {
            string low = (utmSource ?? "").ToLowerInvariant();
            if (low == "studio_matrix" || low.Contains("matrix")) return "studio_matrix";
            if (low == "cps" || low.Contains("cps") || low.Contains("alliance") || low.Contains("swap")) return "cps_partner";
            if (low == "share" || low.Contains("viral")) return "social_viral";
            if (low.Contains("tencent_ads") || low.Contains("ocean") || low.Contains("gdt") || low.Contains("paid")) return "paid_ua";
            if (!string.IsNullOrEmpty(creatorId) || low.Contains("channel") || low.Contains("kol") || low.Contains("creator") ||
                low.Contains("douyin") || low.Contains("xhs") || low.Contains("xiaohongshu") || low.Contains("bili") ||
                low.Contains("kuaishou") || low.Contains("wx_oa"))
                return "creator_content";
            if (low.Contains("search") || low.Contains("pool") || low.Contains("circle") || low.Contains("taptap"))
                return "official_pool";
            return "creator_content";
        }

        /// <summary>轨 D：域外口令码/福利码兑换反向归因事件（供 game-analysis 对 7 天内自然/搜一搜用户反向染色）。</summary>
        public void TrackAttributionCodeRedeem(string code, string rewardSummary = "", Dictionary<string, object> extra = null)
        {
            string norm = Clip(code, 32).ToUpperInvariant();
            if (string.IsNullOrEmpty(norm)) return;
            var p = new Dictionary<string, object> { ["code"] = norm };
            if (!string.IsNullOrEmpty(rewardSummary)) p["reward_summary"] = Clip(rewardSummary, 128);
            if (extra != null) foreach (var kv in extra) p[kv.Key] = kv.Value;
            Track("redeem_attribution", p);
        }

        /// <summary>工作室跨游矩阵互推漏斗打点（action = expose | click）。</summary>
        public void TrackCrossPromoEvent(string action, string targetGame, string slotId, string creativeId = "", Dictionary<string, object> extra = null)
        {
            string target = Clip(targetGame, 64);
            if (string.IsNullOrEmpty(target)) return;
            string evName = string.Equals(action, "click", StringComparison.OrdinalIgnoreCase)
                ? "cross_promo_click"
                : "cross_promo_expose";
            var p = new Dictionary<string, object>
            {
                ["target_game"] = target,
                ["slot_id"] = Clip(string.IsNullOrEmpty(slotId) ? "default" : slotId, 64),
            };
            if (!string.IsNullOrEmpty(creativeId)) p["creative_id"] = Clip(creativeId, 64);
            if (extra != null) foreach (var kv in extra) p[kv.Key] = kv.Value;
            Track(evName, p);
        }

        public void Track(string eventName, Dictionary<string, object> eventParams = null)
        {
            EnsureDefaultInit();
            if (string.IsNullOrEmpty(eventName)) return;
            if (!AllowBurst(eventName)) return;

            var dev = _deviceProvider != null ? _deviceProvider() : (_cachedWxDevice ?? PublishDeviceInfo.CollectDefault());
            if (dev == null) dev = _cachedWxDevice ?? PublishDeviceInfo.CollectDefault();
            string platform = _platformProvider != null
                ? _platformProvider()
                : (WxPlatformBridge.IsWeChatRuntime ? "wechat" : "dev");
            string net = !string.IsNullOrEmpty(_dynamicNetwork) && _dynamicNetwork != "unknown"
                ? _dynamicNetwork
                : (string.IsNullOrEmpty(dev.Network) ? "unknown" : dev.Network);

            var merged = eventParams != null
                ? new Dictionary<string, object>(eventParams)
                : new Dictionary<string, object>();
            string resolvedEnv = ResolvedEnv;
            if (!string.IsNullOrEmpty(resolvedEnv) && !merged.ContainsKey("_env"))
                merged["_env"] = resolvedEnv;
            if (!string.IsNullOrEmpty(_configVersion) && !merged.ContainsKey("config_version"))
                merged["config_version"] = _configVersion;
            if (_abGroups.Count > 0 && !merged.ContainsKey("ab_groups"))
            {
                var pairs = new List<string>(_abGroups.Count);
                foreach (var kv in _abGroups) pairs.Add($"{kv.Key}:{kv.Value}");
                merged["ab_groups"] = string.Join(",", pairs);
            }

            var env = new AnalyticsEventEnvelope
            {
                EventId = NewId(),
                EventName = eventName,
                EventTs = NowMs(),
                GameKey = _gameKey,
                AppVersion = ResolvedVersion,
                SdkVersion = PublishSdkConfig.SdkVersion,
                Platform = platform ?? "dev",
                Env = resolvedEnv,
                UserId = _userId ?? "",
                AnonymousId = _anonymousId,
                SessionId = _sessionId,
                SessionSeq = ++_sessionSeq,
                Device = new AnalyticsDevicePayload
                {
                    Brand = dev.Brand,
                    Model = dev.Model,
                    System = dev.System,
                    SdkVersion = dev.SdkVersion,
                    ScreenW = dev.ScreenWidth,
                    ScreenH = dev.ScreenHeight,
                    Network = net,
                    BenchmarkLevel = dev.BenchmarkLevel,
                    DeviceTier = string.IsNullOrEmpty(dev.DeviceTier)
                        ? PublishDeviceInfo.ResolveDeviceTier(dev.BenchmarkLevel)
                        : dev.DeviceTier,
                },
                Params = merged,
            };

            if (_queue.Count >= MaxQueueSize) _queue.RemoveAt(0);
            _queue.Add(env);

            if (Application.isPlaying && _queue.Count >= AutoFlushBatchSize && !_flushing)
            {
                _ = FlushAsync("batch-threshold");
            }
        }

        public void TrackSessionStart(string entry = "main_boot", string cloudSyncStatus = "unknown")
        {
            _sessionStartMs = NowMs();
            if (string.IsNullOrEmpty(_latestLaunchScene))
            {
                var drv = WxPlatformBridge.Driver as IWxTelemetryDriver;
                if (drv != null && drv.TryGetLaunchOptions(out var lateOpts) && lateOpts != null)
                {
                    if (!_coldLaunchAttributionCaptured)
                    {
                        CaptureLaunchAttribution(lateOpts, false);
                    }
                    else if (!string.IsNullOrWhiteSpace(lateOpts.Scene) && lateOpts.Scene.Trim() != "0")
                    {
                        _latestLaunchScene = Clip(lateOpts.Scene, 32);
                    }
                }
            }
            var p = new Dictionary<string, object>
            {
                ["entry"] = entry ?? "main_boot",
                ["with_user_id"] = !string.IsNullOrEmpty(_userId),
                ["cloud_sync_status"] = cloudSyncStatus ?? "unknown",
            };
            if (!string.IsNullOrEmpty(_latestLaunchScene)) p["launch_scene"] = _latestLaunchScene;
            Track("session_start", p);
        }

        public void TrackSessionEnd(string reason = "app-hide", long durationMs = -1L)
        {
            long raw = durationMs >= 0L
                ? durationMs
                : (_sessionStartMs > 0L ? NowMs() - _sessionStartMs : 0L);
            long safe = Math.Max(0L, Math.Min(MaxSessionDurationMs, raw));
            Track("session_end", new Dictionary<string, object>
            {
                ["reason"] = reason ?? "app-hide",
                ["duration_ms"] = safe,
            });
            PersistQueue();
            if (Application.isPlaying) _ = FlushAsync("session-end");
        }

        public void TrackAppShow(long backgroundMs)
        {
            TrackAppShow(backgroundMs, null);
        }

        public void TrackAppShow(long backgroundMs, PublishLaunchOptions launchOptions)
        {
            _sessionStartMs = NowMs();
            Track("app_show", new Dictionary<string, object>
            {
                ["from_background"] = true,
                ["background_ms"] = Math.Max(0L, backgroundMs),
            });
            if (launchOptions != null)
            {
                CaptureLaunchAttribution(launchOptions, true);
            }
        }

        public void TrackBootMilestone(string stage, long elapsedMs = -1L, Dictionary<string, object> extra = null)
        {
            string key = Clip(stage, 48);
            if (string.IsNullOrEmpty(key) || !_reportedBootStages.Add(key)) return;
            long ms = elapsedMs >= 0L ? elapsedMs : Math.Max(0L, NowMs() - (_bootStartMs > 0L ? _bootStartMs : NowMs()));
            var p = new Dictionary<string, object>
            {
                ["stage"] = key,
                ["elapsed_ms"] = ms,
            };
            if (extra != null) foreach (var kv in extra) p[kv.Key] = kv.Value;
            Track("boot_milestone", p);
        }

        public void TrackAppError(string message, string source = "unity", string stack = "")
        {
            if (_sessionErrorCount >= MaxErrorsPerSession) return;
            _sessionErrorCount += 1;
            Track("app_error", new Dictionary<string, object>
            {
                ["err_msg"] = Clip(string.IsNullOrEmpty(message) ? "unknown" : message, 240),
                ["err_code"] = -1,
                ["source"] = Clip(source ?? "unity", 32),
                ["stack"] = Clip(stack, 480),
            });
        }

        public void TrackAdEntryShow(string scene, string adType = "rewarded", Dictionary<string, object> extra = null)
        {
            var p = new Dictionary<string, object>
            {
                ["scene"] = scene ?? "unknown",
                ["ad_type"] = string.IsNullOrEmpty(adType) ? "rewarded" : adType,
            };
            if (extra != null) foreach (var kv in extra) p[kv.Key] = kv.Value;
            Track("ad_entry_show", p);
        }

        public void TrackAdRequest(string scene, string adType = "rewarded", string adUnitId = "", Dictionary<string, object> extra = null)
        {
            var p = new Dictionary<string, object>
            {
                ["scene"] = scene ?? "unknown",
                ["ad_type"] = string.IsNullOrEmpty(adType) ? "rewarded" : adType,
            };
            if (!string.IsNullOrEmpty(adUnitId)) p["ad_unit_id"] = adUnitId;
            if (extra != null) foreach (var kv in extra) p[kv.Key] = kv.Value;
            Track("ad_request", p);
        }

        public void TrackAdShow(string scene, string adType = "rewarded", string adUnitId = "", Dictionary<string, object> extra = null)
        {
            var p = new Dictionary<string, object>
            {
                ["scene"] = scene ?? "unknown",
                ["ad_type"] = string.IsNullOrEmpty(adType) ? "rewarded" : adType,
            };
            if (!string.IsNullOrEmpty(adUnitId)) p["ad_unit_id"] = adUnitId;
            if (extra != null) foreach (var kv in extra) p[kv.Key] = kv.Value;
            Track("ad_show", p);
        }

        public void TrackAdClose(string scene, bool completed, string adType = "rewarded", string adUnitId = "", Dictionary<string, object> extra = null)
        {
            var p = new Dictionary<string, object>
            {
                ["scene"] = scene ?? "unknown",
                ["ad_type"] = string.IsNullOrEmpty(adType) ? "rewarded" : adType,
                ["completed"] = completed,
            };
            if (!string.IsNullOrEmpty(adUnitId)) p["ad_unit_id"] = adUnitId;
            if (extra != null) foreach (var kv in extra) p[kv.Key] = kv.Value;
            Track("ad_close", p);
        }

        public void TrackAdError(string scene, int errCode, string errMsg, string adType = "rewarded", string adUnitId = "", Dictionary<string, object> extra = null)
        {
            var p = new Dictionary<string, object>
            {
                ["scene"] = scene ?? "unknown",
                ["ad_type"] = string.IsNullOrEmpty(adType) ? "rewarded" : adType,
                ["err_code"] = errCode,
                ["err_msg"] = Clip(string.IsNullOrEmpty(errMsg) ? "unknown" : errMsg, 240),
            };
            if (!string.IsNullOrEmpty(adUnitId)) p["ad_unit_id"] = adUnitId;
            if (extra != null) foreach (var kv in extra) p[kv.Key] = kv.Value;
            Track("ad_error", p);
        }

        public void TrackTutorialStep(string stepId, Dictionary<string, object> extra = null, bool dedupeOnce = true)
        {
            string id = Clip(stepId, 64);
            if (string.IsNullOrEmpty(id)) return;
            if (dedupeOnce && !_reportedTutorialSteps.Add(id)) return;
            var p = new Dictionary<string, object> { ["step_id"] = id };
            if (extra != null) foreach (var kv in extra) p[kv.Key] = kv.Value;
            Track("tutorial_step", p);
        }

        public void TrackLevelStart(string levelId, Dictionary<string, object> extra = null)
        {
            var p = new Dictionary<string, object> { ["level_id"] = levelId ?? "" };
            if (extra != null) foreach (var kv in extra) p[kv.Key] = kv.Value;
            Track("level_start", p);
        }

        public void TrackLevelClear(string levelId, long durationMs = 0L, Dictionary<string, object> extra = null)
        {
            var p = new Dictionary<string, object>
            {
                ["level_id"] = levelId ?? "",
                ["duration_ms"] = Math.Max(0L, durationMs),
            };
            if (extra != null) foreach (var kv in extra) p[kv.Key] = kv.Value;
            Track("level_clear", p);
        }

        public void TrackLevelFail(string levelId, string reason = "fail", long durationMs = 0L, Dictionary<string, object> extra = null)
        {
            var p = new Dictionary<string, object>
            {
                ["level_id"] = levelId ?? "",
                ["reason"] = Clip(string.IsNullOrEmpty(reason) ? "fail" : reason, 64),
                ["duration_ms"] = Math.Max(0L, durationMs),
            };
            if (extra != null) foreach (var kv in extra) p[kv.Key] = kv.Value;
            Track("level_fail", p);
        }

        public void TrackCurrencyChange(string currency, long delta, long balanceAfter, string reason, Dictionary<string, object> extra = null)
        {
            if (string.IsNullOrEmpty(currency) || delta == 0L) return;
            var p = new Dictionary<string, object>
            {
                ["currency"] = Clip(currency, 32),
                ["delta"] = delta,
                ["direction"] = delta > 0L ? "source" : "sink",
                ["balance_after"] = balanceAfter,
                ["reason"] = Clip(string.IsNullOrEmpty(reason) ? "unknown" : reason, 64),
            };
            if (extra != null) foreach (var kv in extra) p[kv.Key] = kv.Value;
            Track("currency_change", p);
        }

        public void TrackPurchaseComplete(string orderId, string productId, double amountCny, string currency = "CNY", Dictionary<string, object> extra = null)
        {
            if (string.IsNullOrEmpty(orderId) || amountCny <= 0d) return;
            var p = new Dictionary<string, object>
            {
                ["order_id"] = Clip(orderId, 64),
                ["product_id"] = Clip(productId, 64),
                ["amount_cny"] = Math.Round(amountCny, 2),
                ["currency"] = Clip(string.IsNullOrEmpty(currency) ? "CNY" : currency, 16),
            };
            if (extra != null) foreach (var kv in extra) p[kv.Key] = kv.Value;
            Track("purchase_complete", p);
        }

        public void TrackShare(string scene = "default", Dictionary<string, object> extra = null)
        {
            var p = new Dictionary<string, object> { ["scene"] = Clip(string.IsNullOrEmpty(scene) ? "default" : scene, 64) };
            if (extra != null) foreach (var kv in extra) p[kv.Key] = kv.Value;
            Track("share_app_message", p);
        }

        public async Task<bool> FlushAsync(string reason = "manual")
        {
            var dead = LoadEnvelopeList(DeadLetterKey);
            if (dead.Count > 0)
            {
                Storage.Remove(DeadLetterKey);
                _queue.InsertRange(0, dead);
                while (_queue.Count > MaxQueueSize) _queue.RemoveAt(0);
            }
            if (_queue.Count == 0 || _flushing) return true;
            _flushing = true;

            int takeCount = Math.Min(MaxBatchSize, _queue.Count);
            var batch = _queue.GetRange(0, takeCount);
            string body = SerializeBatch(batch);
            while (body.Length > MaxBatchBytes && batch.Count > 1)
            {
                batch.RemoveAt(batch.Count - 1);
                body = SerializeBatch(batch);
            }
            _queue.RemoveRange(0, batch.Count);
            PersistQueue();

            try
            {
                PublishHttpResponse resp = string.IsNullOrEmpty(_customEndpoint)
                    ? await _http.PostPathAsync(PublishSdkConfig.AnalyticsIngestPath, body, null, _timeoutMs)
                    : await _http.PostAbsoluteUrlAsync(_customEndpoint, body, null, _timeoutMs);

                if (resp != null && resp.StatusCode >= 200 && resp.StatusCode < 300)
                {
                    return true;
                }
                if (resp != null && resp.StatusCode >= 400 && resp.StatusCode < 500)
                {
                    Debug.LogWarning($"[PublishSdk.Analytics] client error {resp.StatusCode}, drop batch={batch.Count}");
                    return false;
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[PublishSdk.Analytics] flush({reason}) failed: {ex.Message}");
            }
            finally
            {
                _flushing = false;
            }

            PushDeadLetter(batch);
            return false;
        }

        public void PersistQueue()
        {
            if (_queue.Count == 0)
            {
                Storage.Remove(PendingKey);
                return;
            }
            Storage.SetString(PendingKey, SerializeList(_queue));
        }

        private IPublishStorage Storage => _storage ?? PlayerPrefsPublishStorage.Default;

        private string ResolveDefaultEnv()
        {
            if (_cachedWxDevice != null && _cachedWxDevice.IsDevtools) return "devtools";
            return AppVersionInfo.EnvVersion;
        }

        private bool AllowBurst(string eventName)
        {
            if (UnthrottledEvents.Contains(eventName)) return true;
            long now = NowMs();
            if (!_burstCounts.TryGetValue(eventName, out var bucket) || now - bucket.windowStart >= BurstWindowMs)
            {
                _burstCounts[eventName] = (now, 1);
                return true;
            }
            if (bucket.count >= MaxSameEventPerWindow) return false;
            _burstCounts[eventName] = (bucket.windowStart, bucket.count + 1);
            return true;
        }

        private void EnsureDefaultInit()
        {
            if (_inited) return;
            long now = NowMs();
            _anonymousId = LoadOrCreateAnonymousId();
            _sessionId = NewId();
            _sessionSeq = 0;
            _sessionStartMs = now;
            _bootStartMs = now;
            RestorePersistedQueue();
            _inited = true;
        }

        private void PushDeadLetter(List<AnalyticsEventEnvelope> failed)
        {
            if (failed == null || failed.Count == 0) return;
            var existing = LoadEnvelopeList(DeadLetterKey);
            existing.AddRange(failed);
            while (existing.Count > MaxQueueSize) existing.RemoveAt(0);
            Storage.SetString(DeadLetterKey, SerializeList(existing));
        }

        private void RestorePersistedQueue()
        {
            var pending = LoadEnvelopeList(PendingKey);
            if (pending.Count > 0)
            {
                _queue.AddRange(pending);
                Storage.Remove(PendingKey);
            }
            var dead = LoadEnvelopeList(DeadLetterKey);
            if (dead.Count > 0)
            {
                _queue.AddRange(dead);
                Storage.Remove(DeadLetterKey);
            }
            while (_queue.Count > MaxQueueSize) _queue.RemoveAt(0);
        }

        private List<AnalyticsEventEnvelope> LoadEnvelopeList(string key)
        {
            string raw = Storage.GetString(key);
            var list = new List<AnalyticsEventEnvelope>();
            if (string.IsNullOrWhiteSpace(raw)) return list;
            try
            {
                var arr = PublishJson.DeserializeArray(raw);
                if (arr == null) return list;
                for (int i = 0; i < arr.Count; i++)
                {
                    var env = AnalyticsEventEnvelope.FromWireDict(arr[i] as Dictionary<string, object>);
                    if (env != null && !string.IsNullOrEmpty(env.EventName)) list.Add(env);
                }
            }
            catch { /* ignore malformed storage */ }
            return list;
        }

        private string LoadOrCreateAnonymousId()
        {
            string existing = Storage.GetString(AnonIdStorageKey);
            if (!string.IsNullOrEmpty(existing) && existing.Length >= 8) return existing;
            string legacy = Storage.GetString(LegacyUnityAnonIdKey);
            if (!string.IsNullOrEmpty(legacy) && legacy.Length >= 8)
            {
                Storage.SetString(AnonIdStorageKey, legacy);
                return legacy;
            }
            string created = $"anon_{NewId()}";
            Storage.SetString(AnonIdStorageKey, created);
            return created;
        }

        private static string FirstNonEmpty(Dictionary<string, string> dict, params string[] keys)
        {
            if (dict == null || keys == null) return "";
            for (int i = 0; i < keys.Length; i++)
            {
                if (dict.TryGetValue(keys[i], out string v) && !string.IsNullOrWhiteSpace(v))
                    return Clip(v, 128);
            }
            return "";
        }

        private static string Clip(string raw, int maxLen)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string s = raw.Trim();
            return s.Length > maxLen ? s.Substring(0, maxLen) : s;
        }

        private static string SerializeBatch(List<AnalyticsEventEnvelope> batch)
        {
            var arr = new List<object>(batch.Count);
            for (int i = 0; i < batch.Count; i++) arr.Add(batch[i].ToWireDict());
            return PublishJson.Serialize(new Dictionary<string, object> { ["batch"] = arr });
        }

        private static string SerializeList(List<AnalyticsEventEnvelope> list)
        {
            var arr = new List<object>(list.Count);
            for (int i = 0; i < list.Count; i++) arr.Add(list[i].ToWireDict());
            return PublishJson.Serialize(arr);
        }

        private static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        private static string NewId() => Guid.NewGuid().ToString("N");
    }
}
