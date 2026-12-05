using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Gp.PublishSdk
{
    public sealed class ClaimCodeResult
    {
        public bool Ok;
        public string ClaimCode = "";
        public int ExpiresInSec;
        public string OpenId = "";
        public string UnionId = "";
        public string PlayerCode = "";
        public string Error = "";
    }

    public sealed class ReleaseControlInfo
    {
        public string MinVersion = "";
        public string LatestVersion = "";
        public bool ForceUpdate;
        public bool MaintenanceMode;
        public string Notice = "";
        public string Channel = "release";
        public string TrialApprovedVersion = "";
        public int GrayPercent;
        public bool InGrayBucket;
        public long UpdatedAt;
        public Dictionary<string, object> FeatureFlags = new Dictionary<string, object>();
    }

    public sealed class VersionGateResult
    {
        public bool Allowed = true;
        public bool NeedsUpdate;
        public bool ForceUpdate;
        public bool MaintenanceMode;
        public string CurrentVersion = "";
        public string MinVersion = "";
        public string LatestVersion = "";
        public string Notice = "";
    }

    public sealed class GameManageOptions
    {
        public string GameKey = "";
        public string IdentityCacheKey = "";
        public CloudBaseHttpClient HttpClient;
        public IPublishStorage Storage;
        public Func<bool> IsDevtoolsProvider;
        public Func<bool> IsWeChatProvider;
        public Func<string> PlatformNameProvider;
        public Func<string> UserIdProvider;
        public Func<string> OpenIdProvider;
        public Func<string> UnionIdProvider;
        public Func<PublishDeviceInfo> DeviceInfoProvider;
        public Func<bool, Task> EnsureIdentityAsync;
        public int ConfigTimeoutMs = PublishSdkConfig.DefaultManageTimeoutMs;
        public int ClaimTimeoutMs = PublishSdkConfig.DefaultRequestTimeoutMs;
    }
}
