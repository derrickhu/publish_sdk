using System;

namespace Gp.PublishSdk
{
    public static class PublishAuthDefaults
    {
        /// <summary>独立高可靠 publish-auth 云函数地址（主域名采用工作室统一 request 合法域名 *.service.tcloudbase.com）。</summary>
        public const string DefaultAuthBaseUrl =
            PublishSdkConfig.DefaultCloudBaseOrigin + PublishSdkConfig.PublishAuthBasePath;

        /// <summary>CloudBase 默认 HTTP 域名兜底（仅在主域名被域名校验拦截或底层不可达 status == 0 时回退）。</summary>
        public const string FallbackAuthBaseUrl =
            PublishSdkConfig.FallbackCloudBaseOrigin + PublishSdkConfig.PublishAuthBasePath;

        public const int DefaultTimeoutSec = 10;
        public const long DefaultRefreshBufferMs = 60000L;
    }

    [Serializable]
    public sealed class PublishSession
    {
        public string gameKey = "";
        public string platform = "";
        public string userId = "";
        public string openId = "";
        public string unionId = "";
        public string anonymousOpenId = "";
        public bool unionReady;
        public string token = "";
        public long expiresAt;
        public int ttlSec;
        public long serverTime;

        public bool IsValid(long nowMs, long bufferMs = PublishAuthDefaults.DefaultRefreshBufferMs)
        {
            return !string.IsNullOrEmpty(openId)
                && !string.IsNullOrEmpty(userId)
                && (expiresAt <= 0L || expiresAt - nowMs > bufferMs);
        }
    }
}
