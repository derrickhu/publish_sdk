using System;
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
