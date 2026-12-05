using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;

namespace Gp.PublishSdk
{
    public interface IPublishStorage
    {
        string GetString(string key);
        void SetString(string key, string value);
        void Remove(string key);
    }

    public sealed class PlayerPrefsPublishStorage : IPublishStorage
    {
        public static readonly PlayerPrefsPublishStorage Default = new PlayerPrefsPublishStorage();

        public string GetString(string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            return PlayerPrefs.HasKey(key) ? PlayerPrefs.GetString(key, "") : null;
        }

        public void SetString(string key, string value)
        {
            if (string.IsNullOrEmpty(key)) return;
            PlayerPrefs.SetString(key, value ?? "");
            PlayerPrefs.Save();
        }

        public void Remove(string key)
        {
            if (string.IsNullOrEmpty(key)) return;
            PlayerPrefs.DeleteKey(key);
            PlayerPrefs.Save();
        }
    }

    public sealed class PublishHttpResponse
    {
        public int StatusCode;
        public string RawText;
        public string Error;
    }

    public interface IPublishHttpTransport
    {
        Task<PublishHttpResponse> PostJsonAsync(
            string url,
            string jsonBody,
            Dictionary<string, string> headers = null,
            int timeoutMs = PublishSdkConfig.DefaultRequestTimeoutMs);
    }

    public sealed class UnityWebRequestPublishTransport : IPublishHttpTransport
    {
        public static readonly UnityWebRequestPublishTransport Default = new UnityWebRequestPublishTransport();

        public Task<PublishHttpResponse> PostJsonAsync(
            string url,
            string jsonBody,
            Dictionary<string, string> headers = null,
            int timeoutMs = PublishSdkConfig.DefaultRequestTimeoutMs)
        {
            var tcs = new TaskCompletionSource<PublishHttpResponse>();
            if (!Application.isPlaying)
            {
                tcs.TrySetResult(new PublishHttpResponse { StatusCode = 0, Error = "not_playing" });
                return tcs.Task;
            }
            PublishCoroutineRunner.Run(SendRoutine(url, jsonBody, headers, timeoutMs, tcs));
            return tcs.Task;
        }

        private static IEnumerator SendRoutine(
            string url,
            string jsonBody,
            Dictionary<string, string> headers,
            int timeoutMs,
            TaskCompletionSource<PublishHttpResponse> tcs)
        {
            using (var req = new UnityWebRequest(url, UnityWebRequest.kHttpVerbPOST))
            {
                byte[] bodyRaw = Encoding.UTF8.GetBytes(string.IsNullOrEmpty(jsonBody) ? "{}" : jsonBody);
                req.uploadHandler = new UploadHandlerRaw(bodyRaw);
                req.downloadHandler = new DownloadHandlerBuffer();
                req.SetRequestHeader("Content-Type", "application/json");
                if (headers != null)
                {
                    foreach (var kv in headers)
                    {
                        if (!string.IsNullOrEmpty(kv.Key) && kv.Value != null)
                            req.SetRequestHeader(kv.Key, kv.Value);
                    }
                }
                req.timeout = Math.Max(3, (timeoutMs + 999) / 1000);
                yield return req.SendWebRequest();
                tcs.TrySetResult(new PublishHttpResponse
                {
                    StatusCode = (int)req.responseCode,
                    RawText = req.downloadHandler != null ? req.downloadHandler.text : "",
                    Error = req.error ?? "",
                });
            }
        }
    }

    public sealed class PublishDeviceInfo
    {
        public string Brand = "";
        public string Model = "";
        public string System = "";
        public string SdkVersion = "";
        public int ScreenWidth;
        public int ScreenHeight;
        public string Network = "unknown";
        public int BenchmarkLevel = -1;
        public string DeviceTier = "unknown";
        public bool IsDevtools;

        public static string ResolveDeviceTier(int benchmarkLevel)
        {
            if (benchmarkLevel <= 0) return "unknown";
            if (benchmarkLevel < 15) return "low";
            if (benchmarkLevel < 30) return "mid";
            return "high";
        }

        public static PublishDeviceInfo CollectDefault()
        {
            return new PublishDeviceInfo
            {
                Brand = SystemInfo.deviceModel ?? "",
                Model = SystemInfo.deviceName ?? "",
                System = SystemInfo.operatingSystem ?? "",
                SdkVersion = Application.unityVersion ?? "",
                ScreenWidth = Screen.width,
                ScreenHeight = Screen.height,
                Network = Application.internetReachability == NetworkReachability.NotReachable
                    ? "none"
                    : (Application.internetReachability == NetworkReachability.ReachableViaCarrierDataNetwork ? "cellular" : "wifi"),
                BenchmarkLevel = -1,
                DeviceTier = "unknown",
                IsDevtools = Application.isEditor,
            };
        }
    }

    public sealed class PublishLaunchOptions
    {
        public string Scene = "";
        public string ReferrerAppId = "";
        public Dictionary<string, string> Query = new Dictionary<string, string>();
    }

    /// <summary>
    /// 可选微信遥测增强驱动（由 WxRuntimeDriver 一并实现，不破坏已有 IWxPlatformDriver Mock）。
    /// 提供启动归因参数、微信设备档位（benchmarkLevel/devtools）与真实网络类型。
    /// </summary>
    public interface IWxTelemetryDriver
    {
        bool TryGetLaunchOptions(out PublishLaunchOptions launchOptions);
        bool TryGetSystemDeviceInfo(out PublishDeviceInfo deviceInfo);
        void GetNetworkType(Action<string> onNetworkType);
    }

    public interface INativeOverlayHandle : IDisposable
    {
        void SetVisible(bool visible);
    }

    /// <summary>
    /// 微信小游戏底层原生 API 驱动接口。
    /// 由同包内的可选程序集 Gp.PublishSdk.WeChat（仅当安装 com.qq.weixin.minigame 时自动编译）自动注册，
    /// 保证 Gp.PublishSdk 主程序集对 Wx 零硬依赖且可单测 Mock。
    /// </summary>
    public interface IWxPlatformDriver
    {
        bool IsWeChatRuntime { get; }
        void Login(Action<string> onCode, Action<string> onFail);
        void GetPrivacySetting(Action<bool> onAgreed);
        void RequirePrivacyAuthorize(Action<bool> onAgreed, Action<string> onFail);
        bool SetClipboardData(string text, Action onDone = null, Action onFail = null);
        void HideLoadingPage();
        bool TryGetAccountInfo(out string envVersion, out string onlineVersion);
        INativeOverlayHandle CreateUserInfoButton(
            Rect screenRect,
            Action<string, string> onProfile,
            Action onDenied = null);
    }

    public static class WxPlatformBridge
    {
        private static IWxPlatformDriver _driver;

        public static IWxPlatformDriver Driver => _driver;
        public static bool IsWeChatRuntime => _driver != null && _driver.IsWeChatRuntime;

        public static void Register(IWxPlatformDriver driver)
        {
            _driver = driver;
        }

        public static void ResetForTest()
        {
            _driver = null;
        }
    }
}
