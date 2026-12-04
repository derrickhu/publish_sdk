using System;

namespace Gp.PublishSdk
{
    public static class PublishAuthDefaults
    {
        /// <summary>独立高可靠 publish-auth 云函数地址（与 game-analysis 旁路彻底隔离）。</summary>
        public const string DefaultAuthBaseUrl =
            "https://rosa-env-d7grf78r5dbd37323-1414200063.ap-shanghai.app.tcloudbase.com/publish-auth";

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
