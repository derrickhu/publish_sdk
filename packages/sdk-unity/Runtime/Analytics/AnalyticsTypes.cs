using System.Collections.Generic;

namespace Gp.PublishSdk
{
    public sealed class AnalyticsDevicePayload
    {
        public string Brand = "";
        public string Model = "";
        public string System = "";
        public string SdkVersion = "";
        public int ScreenW;
        public int ScreenH;
        public string Network = "unknown";
        public int BenchmarkLevel = -1;
        public string DeviceTier = "unknown";

        public Dictionary<string, object> ToWireDict()
        {
            return new Dictionary<string, object>
            {
                ["brand"] = Brand ?? "",
                ["model"] = Model ?? "",
                ["system"] = System ?? "",
                ["sdk_version"] = SdkVersion ?? "",
                ["screen_w"] = ScreenW,
                ["screen_h"] = ScreenH,
                ["network"] = string.IsNullOrEmpty(Network) ? "unknown" : Network,
                ["benchmark_level"] = BenchmarkLevel,
                ["device_tier"] = string.IsNullOrEmpty(DeviceTier) ? "unknown" : DeviceTier,
            };
        }

        public static AnalyticsDevicePayload FromWireDict(Dictionary<string, object> d)
        {
            if (d == null) return new AnalyticsDevicePayload();
            return new AnalyticsDevicePayload
            {
                Brand = PublishJson.GetString(d, "brand"),
                Model = PublishJson.GetString(d, "model"),
                System = PublishJson.GetString(d, "system"),
                SdkVersion = PublishJson.GetString(d, "sdk_version"),
                ScreenW = PublishJson.GetInt(d, "screen_w"),
                ScreenH = PublishJson.GetInt(d, "screen_h"),
                Network = PublishJson.GetString(d, "network", "unknown"),
                BenchmarkLevel = PublishJson.GetInt(d, "benchmark_level", -1),
                DeviceTier = PublishJson.GetString(d, "device_tier", "unknown"),
            };
        }
    }

    public sealed class AnalyticsEventEnvelope
    {
        public string EventId = "";
        public string EventName = "";
        public long EventTs;
        public string GameKey = "";
        public string AppVersion = "";
        public string SdkVersion = PublishSdkConfig.SdkVersion;
        public string Platform = "";
        public string Env = "";
        public string UserId = "";
        public string AnonymousId = "";
        public string SessionId = "";
        public int SessionSeq;
        public AnalyticsDevicePayload Device = new AnalyticsDevicePayload();
        public Dictionary<string, object> Params = new Dictionary<string, object>();

        public Dictionary<string, object> ToWireDict()
        {
            var dict = new Dictionary<string, object>
            {
                ["event_id"] = EventId ?? "",
                ["event_name"] = EventName ?? "",
                ["event_ts"] = EventTs,
                ["game_key"] = GameKey ?? "",
                ["app_version"] = AppVersion ?? "",
                ["sdk_version"] = SdkVersion ?? PublishSdkConfig.SdkVersion,
                ["platform"] = Platform ?? "",
                ["user_id"] = UserId ?? "",
                ["anonymous_id"] = AnonymousId ?? "",
                ["session_id"] = SessionId ?? "",
                ["session_seq"] = SessionSeq,
                ["device"] = (Device ?? new AnalyticsDevicePayload()).ToWireDict(),
                ["params"] = Params ?? new Dictionary<string, object>(),
            };
            if (!string.IsNullOrEmpty(Env)) dict["env"] = Env;
            return dict;
        }

        public static AnalyticsEventEnvelope FromWireDict(Dictionary<string, object> d)
        {
            if (d == null) return null;
            return new AnalyticsEventEnvelope
            {
                EventId = PublishJson.GetString(d, "event_id"),
                EventName = PublishJson.GetString(d, "event_name"),
                EventTs = PublishJson.GetLong(d, "event_ts"),
                GameKey = PublishJson.GetString(d, "game_key"),
                AppVersion = PublishJson.GetString(d, "app_version"),
                SdkVersion = PublishJson.GetString(d, "sdk_version", PublishSdkConfig.SdkVersion),
                Platform = PublishJson.GetString(d, "platform"),
                Env = PublishJson.GetString(d, "env"),
                UserId = PublishJson.GetString(d, "user_id"),
                AnonymousId = PublishJson.GetString(d, "anonymous_id"),
                SessionId = PublishJson.GetString(d, "session_id"),
                SessionSeq = PublishJson.GetInt(d, "session_seq"),
                Device = AnalyticsDevicePayload.FromWireDict(PublishJson.GetObject(d, "device")),
                Params = PublishJson.GetObject(d, "params") ?? new Dictionary<string, object>(),
            };
        }
    }
}
