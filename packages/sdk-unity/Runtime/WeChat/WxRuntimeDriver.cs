using System;
using UnityEngine;
using UnityEngine.Scripting;
#if (UNITY_MINIGAME || WEIXINMINIGAME || UNITY_WEIXINMINIGAME || TUANJIE_WEIXINMINIGAME || MINIGAME_SUBPLATFORM_WEIXIN) && WECHAT_WASM_SDK && !UNITY_EDITOR && !DOUYIN_MINIGAME && !KUAISHOU_MINIGAME && !TAPTAP_MINIGAME && !HUAWEI_QUICKGAME
using WeChatWASM;
#endif

namespace Gp.PublishSdk.WeChat
{
    /// <summary>
    /// com.gp.publish-sdk 内置微信小游戏底层驱动（Gp.PublishSdk.WeChat 程序集）。
    /// 仅当工程安装了 com.qq.weixin.minigame（定义 WECHAT_WASM_SDK）时由 Unity 自动编译，
    /// 并在首帧前通过 SubsystemRegistration 自动注册到 WxPlatformBridge。
    /// </summary>
    [Preserve]
    public sealed class WxRuntimeDriver : IWxPlatformDriver, IWxTelemetryDriver
    {
        private static bool _registered;

        [Preserve]
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void AutoRegister()
        {
            EnsureRegistered();
        }

        /// <summary>
        /// 幂等显式注册入口：业务工程（如 CloudBackend.Init）可直接调用本方法建立强引用，
        /// 彻底防止 UnityLinker 在 WeChat IL2CPP 构建中因无显式调用而静默裁剪整个 Gp.PublishSdk.WeChat 程序集！
        /// </summary>
        [Preserve]
        public static void EnsureRegistered()
        {
            if (_registered && WxPlatformBridge.Driver is WxRuntimeDriver) return;
            _registered = true;
            WxPlatformBridge.Register(new WxRuntimeDriver());
        }

        public bool IsWeChatRuntime
        {
            get
            {
#if (UNITY_MINIGAME || WEIXINMINIGAME || UNITY_WEIXINMINIGAME || TUANJIE_WEIXINMINIGAME || MINIGAME_SUBPLATFORM_WEIXIN) && WECHAT_WASM_SDK && !UNITY_EDITOR && !DOUYIN_MINIGAME && !KUAISHOU_MINIGAME && !TAPTAP_MINIGAME && !HUAWEI_QUICKGAME
                return true;
#else
                return false;
#endif
            }
        }

        public void Login(Action<string> onCode, Action<string> onFail)
        {
#if (UNITY_MINIGAME || WEIXINMINIGAME || UNITY_WEIXINMINIGAME || TUANJIE_WEIXINMINIGAME || MINIGAME_SUBPLATFORM_WEIXIN) && WECHAT_WASM_SDK && !UNITY_EDITOR && !DOUYIN_MINIGAME && !KUAISHOU_MINIGAME && !TAPTAP_MINIGAME && !HUAWEI_QUICKGAME
            try
            {
                WX.Login(new LoginOption
                {
                    success = r => onCode?.Invoke(r != null ? r.code : null),
                    fail = e => onFail?.Invoke(e != null && !string.IsNullOrEmpty(e.errMsg) ? e.errMsg : "wx.login fail"),
                });
            }
            catch (Exception ex)
            {
                onFail?.Invoke(ex.Message);
            }
#else
            onFail?.Invoke("not wechat minigame runtime");
#endif
        }

        public void GetPrivacySetting(Action<bool> onAgreed)
        {
#if (UNITY_MINIGAME || WEIXINMINIGAME || UNITY_WEIXINMINIGAME || TUANJIE_WEIXINMINIGAME || MINIGAME_SUBPLATFORM_WEIXIN) && WECHAT_WASM_SDK && !UNITY_EDITOR && !DOUYIN_MINIGAME && !KUAISHOU_MINIGAME && !TAPTAP_MINIGAME && !HUAWEI_QUICKGAME
            try
            {
                WX.GetPrivacySetting(new GetPrivacySettingOption
                {
                    success = res => onAgreed?.Invoke(res != null && !res.needAuthorization),
                    fail = _ => onAgreed?.Invoke(false),
                });
            }
            catch
            {
                onAgreed?.Invoke(false);
            }
#else
            onAgreed?.Invoke(true);
#endif
        }

        public void RequirePrivacyAuthorize(Action<bool> onAgreed, Action<string> onFail)
        {
#if (UNITY_MINIGAME || WEIXINMINIGAME || UNITY_WEIXINMINIGAME || TUANJIE_WEIXINMINIGAME || MINIGAME_SUBPLATFORM_WEIXIN) && WECHAT_WASM_SDK && !UNITY_EDITOR && !DOUYIN_MINIGAME && !KUAISHOU_MINIGAME && !TAPTAP_MINIGAME && !HUAWEI_QUICKGAME
            try
            {
                WX.RequirePrivacyAuthorize(new RequirePrivacyAuthorizeOption
                {
                    success = _ => onAgreed?.Invoke(true),
                    fail = err => onFail?.Invoke(err != null ? err.errMsg : "requirePrivacyAuthorize fail"),
                });
            }
            catch (Exception ex)
            {
                onFail?.Invoke(ex.Message);
            }
#else
            onAgreed?.Invoke(true);
#endif
        }

        public bool SetClipboardData(string text, Action onDone = null, Action onFail = null)
        {
            if (string.IsNullOrEmpty(text))
            {
                onFail?.Invoke();
                return false;
            }
#if (UNITY_MINIGAME || WEIXINMINIGAME || UNITY_WEIXINMINIGAME || TUANJIE_WEIXINMINIGAME || MINIGAME_SUBPLATFORM_WEIXIN) && WECHAT_WASM_SDK && !UNITY_EDITOR && !DOUYIN_MINIGAME && !KUAISHOU_MINIGAME && !TAPTAP_MINIGAME && !HUAWEI_QUICKGAME
            try
            {
                WX.SetClipboardData(new SetClipboardDataOption
                {
                    data = text,
                    success = _ => onDone?.Invoke(),
                    fail = r =>
                    {
                        Debug.LogWarning($"[PublishSdk.Wx] SetClipboardData fail: {r?.errMsg}");
                        onFail?.Invoke();
                    },
                });
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[PublishSdk.Wx] SetClipboardData failed: {ex.Message}");
                onFail?.Invoke();
                return false;
            }
#else
            GUIUtility.systemCopyBuffer = text;
            onDone?.Invoke();
            return true;
#endif
        }

        public void HideLoadingPage()
        {
#if (UNITY_MINIGAME || WEIXINMINIGAME || UNITY_WEIXINMINIGAME || TUANJIE_WEIXINMINIGAME || MINIGAME_SUBPLATFORM_WEIXIN) && WECHAT_WASM_SDK && !UNITY_EDITOR && !DOUYIN_MINIGAME && !KUAISHOU_MINIGAME && !TAPTAP_MINIGAME && !HUAWEI_QUICKGAME
            try
            {
                WX.HideLoadingPage();
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[PublishSdk.Wx] HideLoadingPage warn: {ex.Message}");
            }
#endif
        }

        public bool TryGetAccountInfo(out string envVersion, out string onlineVersion)
        {
            envVersion = "";
            onlineVersion = "";
#if (UNITY_MINIGAME || WEIXINMINIGAME || UNITY_WEIXINMINIGAME || TUANJIE_WEIXINMINIGAME || MINIGAME_SUBPLATFORM_WEIXIN) && WECHAT_WASM_SDK && !UNITY_EDITOR && !DOUYIN_MINIGAME && !KUAISHOU_MINIGAME && !TAPTAP_MINIGAME && !HUAWEI_QUICKGAME
            try
            {
                var info = WX.GetAccountInfoSync();
                if (info != null && info.miniProgram != null)
                {
                    envVersion = (info.miniProgram.envVersion ?? "").Trim();
                    onlineVersion = (info.miniProgram.version ?? "").Trim();
                    return !string.IsNullOrEmpty(envVersion) || !string.IsNullOrEmpty(onlineVersion);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[PublishSdk.Wx] GetAccountInfoSync warn: {ex.Message}");
            }
#endif
            return false;
        }

        public bool TryGetLaunchOptions(out PublishLaunchOptions launchOptions)
        {
            launchOptions = null;
#if (UNITY_MINIGAME || WEIXINMINIGAME || UNITY_WEIXINMINIGAME || TUANJIE_WEIXINMINIGAME || MINIGAME_SUBPLATFORM_WEIXIN) && WECHAT_WASM_SDK && !UNITY_EDITOR && !DOUYIN_MINIGAME && !KUAISHOU_MINIGAME && !TAPTAP_MINIGAME && !HUAWEI_QUICKGAME
            try
            {
                var raw = WX.GetLaunchOptionsSync();
                if (raw != null)
                {
                    var lo = new PublishLaunchOptions
                    {
                        Scene = raw.scene > 0 ? Convert.ToInt64(raw.scene).ToString() : "",
                        ReferrerAppId = raw.referrerInfo != null ? (raw.referrerInfo.appId ?? "") : "",
                    };
                    if (raw.query != null)
                    {
                        foreach (var kv in raw.query)
                        {
                            if (!string.IsNullOrEmpty(kv.Key) && kv.Value != null)
                                lo.Query[kv.Key] = kv.Value;
                        }
                    }
                    launchOptions = lo;
                    return true;
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[PublishSdk.Wx] GetLaunchOptionsSync warn: {ex.Message}");
            }
#endif
            return false;
        }

        public bool TryGetSystemDeviceInfo(out PublishDeviceInfo deviceInfo)
        {
            deviceInfo = null;
#if (UNITY_MINIGAME || WEIXINMINIGAME || UNITY_WEIXINMINIGAME || TUANJIE_WEIXINMINIGAME || MINIGAME_SUBPLATFORM_WEIXIN) && WECHAT_WASM_SDK && !UNITY_EDITOR && !DOUYIN_MINIGAME && !KUAISHOU_MINIGAME && !TAPTAP_MINIGAME && !HUAWEI_QUICKGAME
            try
            {
                var info = WX.GetSystemInfoSync();
                if (info != null)
                {
                    int bm = info.benchmarkLevel > 0 ? Convert.ToInt32(info.benchmarkLevel) : -1;
                    deviceInfo = new PublishDeviceInfo
                    {
                        Brand = info.brand ?? "",
                        Model = info.model ?? "",
                        System = info.system ?? "",
                        SdkVersion = info.SDKVersion ?? "",
                        ScreenWidth = Convert.ToInt32(info.screenWidth),
                        ScreenHeight = Convert.ToInt32(info.screenHeight),
                        Network = "unknown",
                        BenchmarkLevel = bm,
                        DeviceTier = PublishDeviceInfo.ResolveDeviceTier(bm),
                        IsDevtools = string.Equals(info.platform ?? "", "devtools", StringComparison.OrdinalIgnoreCase),
                    };
                    return true;
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[PublishSdk.Wx] GetSystemInfoSync warn: {ex.Message}");
            }
#endif
            return false;
        }

        public void GetNetworkType(Action<string> onNetworkType)
        {
#if (UNITY_MINIGAME || WEIXINMINIGAME || UNITY_WEIXINMINIGAME || TUANJIE_WEIXINMINIGAME || MINIGAME_SUBPLATFORM_WEIXIN) && WECHAT_WASM_SDK && !UNITY_EDITOR && !DOUYIN_MINIGAME && !KUAISHOU_MINIGAME && !TAPTAP_MINIGAME && !HUAWEI_QUICKGAME
            try
            {
                WX.GetNetworkType(new GetNetworkTypeOption
                {
                    success = res =>
                    {
                        string nt = res != null ? (res.networkType ?? "").Trim().ToLowerInvariant() : "";
                        if (!string.IsNullOrEmpty(nt)) onNetworkType?.Invoke(nt);
                    },
                });
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[PublishSdk.Wx] GetNetworkType warn: {ex.Message}");
            }
#endif
        }

        public INativeOverlayHandle CreateUserInfoButton(
            Rect screenRect,
            Action<string, string> onProfile,
            Action onDenied = null)
        {
#if (UNITY_MINIGAME || WEIXINMINIGAME || UNITY_WEIXINMINIGAME || TUANJIE_WEIXINMINIGAME || MINIGAME_SUBPLATFORM_WEIXIN) && WECHAT_WASM_SDK && !UNITY_EDITOR && !DOUYIN_MINIGAME && !KUAISHOU_MINIGAME && !TAPTAP_MINIGAME && !HUAWEI_QUICKGAME
            try
            {
                var info = WX.GetSystemInfoSync();
                float winW = info != null ? Convert.ToSingle(info.windowWidth) : Screen.width;
                float dpr = info != null && info.pixelRatio > 1 ? Convert.ToSingle(info.pixelRatio) : 1f;
                float scale = winW > 0f && Screen.width < winW * 1.5f ? dpr : 1f;
                int x = Mathf.RoundToInt(screenRect.x * scale);
                int y = Mathf.RoundToInt((Screen.height - (screenRect.y + screenRect.height)) * scale);
                int w = Mathf.Max(1, Mathf.RoundToInt(screenRect.width * scale));
                int h = Mathf.Max(1, Mathf.RoundToInt(screenRect.height * scale));
                if (w < 4 || h < 4) return null;

                var btn = WX.CreateUserInfoButton(x, y, w, h, "zh_CN", false);
                if (btn == null) return null;
                btn.OnTap(res =>
                {
                    string nick = res != null ? WxProfileNameFilter.Sanitize(res.userInfo.nickName) : "";
                    string avatar = res != null ? (res.userInfo.avatarUrl ?? "") : "";
                    if (!string.IsNullOrEmpty(nick) || !string.IsNullOrEmpty(avatar))
                    {
                        onProfile?.Invoke(nick, avatar);
                        return;
                    }
                    string err = res != null ? (res.errMsg ?? "") : "";
                    if (err.IndexOf("deny", StringComparison.OrdinalIgnoreCase) >= 0
                        || err.IndexOf("cancel", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        onDenied?.Invoke();
                        OfferOpenSettingRecovery(onProfile);
                    }
                });
                return new WxButtonHandle(btn);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[PublishSdk.Wx] CreateUserInfoButton failed: {ex.Message}");
                return null;
            }
#else
            return null;
#endif
        }

#if (UNITY_MINIGAME || WEIXINMINIGAME || UNITY_WEIXINMINIGAME || TUANJIE_WEIXINMINIGAME || MINIGAME_SUBPLATFORM_WEIXIN) && WECHAT_WASM_SDK && !UNITY_EDITOR && !DOUYIN_MINIGAME && !KUAISHOU_MINIGAME && !TAPTAP_MINIGAME && !HUAWEI_QUICKGAME
        private static void OfferOpenSettingRecovery(Action<string, string> onProfile)
        {
            try
            {
                WX.ShowModal(new ShowModalOption
                {
                    title = "授权提示",
                    content = "开启用户信息权限后即可展示头像与昵称，是否前往设置开启？",
                    confirmText = "去设置",
                    cancelText = "暂不",
                    success = modalRes =>
                    {
                        if (modalRes == null || !modalRes.confirm) return;
                        WX.OpenSetting(new OpenSettingOption
                        {
                            success = os =>
                            {
                                bool ok = os?.authSetting == null
                                    || os.authSetting.Count == 0
                                    || (os.authSetting.TryGetValue("scope.userInfo", out bool v) && v);
                                if (!ok) return;
                                WX.GetUserInfo(new GetUserInfoOption
                                {
                                    lang = "zh_CN",
                                    withCredentials = false,
                                    success = uRes =>
                                    {
                                        if (uRes == null || uRes.userInfo == null) return;
                                        string nick = WxProfileNameFilter.Sanitize(uRes.userInfo.nickName);
                                        string avatar = uRes.userInfo.avatarUrl ?? "";
                                        if (!string.IsNullOrEmpty(nick) || !string.IsNullOrEmpty(avatar))
                                        {
                                            onProfile?.Invoke(nick, avatar);
                                        }
                                    },
                                });
                            },
                        });
                    },
                });
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[PublishSdk.Wx] OfferOpenSettingRecovery warn: {ex.Message}");
            }
        }

        private sealed class WxButtonHandle : INativeOverlayHandle
        {
            private readonly WXUserInfoButton _btn;
            private bool _disposed;
            private bool _visible = true;

            public WxButtonHandle(WXUserInfoButton btn) { _btn = btn; }

            public void SetVisible(bool visible)
            {
                if (_disposed || _btn == null || _visible == visible) return;
                _visible = visible;
                try
                {
                    if (visible) _btn.Show();
                    else _btn.Hide();
                }
                catch { /* ignore */ }
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                try { _btn?.Destroy(); } catch { /* ignore */ }
            }
        }
#endif
    }
}
