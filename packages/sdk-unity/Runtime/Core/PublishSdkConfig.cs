namespace Gp.PublishSdk
{
    /// <summary>
    /// 工作室统一云开发域名与标准端点常量（所有 Unity/团结 小游戏唯一真相源）。
    /// - 主域名固定采用已入微信/抖音 request 合法白名单的 *.service.tcloudbase.com；
    /// - 备域名 *.ap-shanghai.app.tcloudbase.com 仅在主域名 status == 0（网络不可达/域名拦截）时自动兜底回退。
    /// </summary>
    public static class PublishSdkConfig
    {
        public const string SdkVersion = "0.4.0";

        public const string DefaultCloudBaseOrigin =
            "https://rosa-env-d7grf78r5dbd37323.service.tcloudbase.com";

        public const string FallbackCloudBaseOrigin =
            "https://rosa-env-d7grf78r5dbd37323-1414200063.ap-shanghai.app.tcloudbase.com";

        public const string PublishAuthBasePath = "/publish-auth";
        public const string PublishAuthLoginPath = "/publish-auth/v1/auth/login";
        public const string AnalyticsIngestPath = "/analytics-ingest/track";
        public const string ManageConfigPath = "/game-analysis/api/client/v1/game-config";
        public const string ManageClaimCodePath = "/game-analysis/api/client/v1/identity/claim-code";

        public const int DefaultRequestTimeoutMs = 10000;
        public const int DefaultManageTimeoutMs = 6000;
    }
}
