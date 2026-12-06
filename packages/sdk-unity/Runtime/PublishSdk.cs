using System;
using System.Threading.Tasks;

namespace Gp.PublishSdk
{
    public sealed class PublishSdkInitOptions
    {
        public string GameKey = "";
        public string AppVersion = "";
        public string PrimaryOrigin = PublishSdkConfig.DefaultCloudBaseOrigin;
        public string FallbackOrigin = PublishSdkConfig.FallbackCloudBaseOrigin;
        public string ManageIdentityCacheKey = "";
        public IPublishStorage Storage;
        public IPublishHttpTransport Transport;
        public Func<bool> IsDevtoolsProvider;
        public Func<bool> IsWeChatProvider;
        public Func<string> PlatformNameProvider;
        public Func<string> UserIdProvider;
        public Func<string> OpenIdProvider;
        public Func<string> UnionIdProvider;
        public Func<PublishDeviceInfo> DeviceInfoProvider;
        public Func<bool, Task> EnsureIdentityAsync;
    }

    /// <summary>
    /// 工作室小游戏通用基础能力底座统一入口（com.gp.publish-sdk）：
    /// 一次初始化即可串联高可靠登录（PublishAuthClient）、CloudBase 双域容灾 HTTP（Http）、
    /// 经分埋点（Analytics）、旁路 GM/短码/认领码（Manage）、本地双槽防坏档（LocalDualSlotStore）与微信隐私/剪贴板工具。
    /// </summary>
    public static class PublishSdk
    {
        public static CloudBaseHttpClient Http { get; } = new CloudBaseHttpClient();
        public static PublishAnalyticsClient Analytics { get; } = new PublishAnalyticsClient();
        public static GameManageClient Manage { get; } = new GameManageClient();

        public static string GameKey { get; private set; } = "";
        public static string AppVersion => AppVersionInfo.RawVersion;
        public static bool Initialized { get; private set; }

        public static void Init(PublishSdkInitOptions options)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            GameKey = (options.GameKey ?? "").Trim();

            var storage = options.Storage ?? PlayerPrefsPublishStorage.Default;
            Http.Configure(options.PrimaryOrigin, options.FallbackOrigin, options.Transport);

            PublishAuthClient.ConfigureStorage(storage);
            PublishAuthClient.Init(
                GameKey,
                Http.PrimaryOrigin + PublishSdkConfig.PublishAuthBasePath,
                PublishAuthDefaults.DefaultTimeoutSec,
                storage);

            Analytics.Init(new PublishAnalyticsOptions
            {
                GameKey = GameKey,
                AppVersion = string.IsNullOrEmpty(options.AppVersion) ? AppVersionInfo.RawVersion : options.AppVersion,
                HttpClient = Http,
                Storage = storage,
                PlatformNameProvider = options.PlatformNameProvider,
                DeviceInfoProvider = options.DeviceInfoProvider,
            });

            Manage.Configure(new GameManageOptions
            {
                GameKey = GameKey,
                IdentityCacheKey = options.ManageIdentityCacheKey,
                HttpClient = Http,
                Storage = storage,
                IsDevtoolsProvider = options.IsDevtoolsProvider,
                IsWeChatProvider = options.IsWeChatProvider,
                PlatformNameProvider = options.PlatformNameProvider,
                UserIdProvider = options.UserIdProvider ?? (() => PublishAuthClient.UserId),
                OpenIdProvider = options.OpenIdProvider ?? (() => PublishAuthClient.OpenId),
                UnionIdProvider = options.UnionIdProvider ?? (() => PublishAuthClient.UnionId),
                DeviceInfoProvider = options.DeviceInfoProvider,
                EnsureIdentityAsync = options.EnsureIdentityAsync,
            });

            PublishAuthClient.SessionChanged -= OnAuthSessionChanged;
            PublishAuthClient.SessionChanged += OnAuthSessionChanged;
            Initialized = true;
        }

        private static void OnAuthSessionChanged(PublishSession session)
        {
            if (session == null || string.IsNullOrEmpty(session.userId)) return;
            // 若后台静默刷新或重登补齐了 UnionID，立刻重新触发旁路 GM 白名单同步，确保真机第一时间亮起 GM 入口
            if (!string.IsNullOrEmpty(session.unionId) && !Manage.RemoteGmEnabled)
            {
                _ = Manage.RefreshAsync(true);
            }
        }

        public static void ResetForTest()
        {
            Initialized = false;
            PublishAuthClient.SessionChanged -= OnAuthSessionChanged;
            Http.ResetActiveOrigin();
            PublishAuthClient.ResetForTest();
            Analytics.ResetForTest();
            Manage.ResetForTest();
            WxPrivacyGate.ResetForTest();
            AppVersionInfo.ResetForTest();
        }
    }
}
