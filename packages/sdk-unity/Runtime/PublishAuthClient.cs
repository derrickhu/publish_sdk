using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

namespace Gp.PublishSdk
{
    /// <summary>
    /// Unity / 团结引擎发行统一登录主路径客户端（com.gp.publish-sdk）。
    ///
    /// 架构红线：
    /// 1. 仅对接独立无状态高可靠云函数 `publish-auth`，绝不依赖旁路经分系统 `game-analysis`；
    /// 2. 客户端不含 AppSecret，服务端不下发 session_key；
    /// 3. 主域名优先 *.service.tcloudbase.com，仅在 status == 0 时兜底回退并记住会话可用域；
    /// 4. 登录或命中本地缓存时必输出标准 `[Identity]` 诊断日志。
    /// </summary>
    public sealed class PublishAuthClient : MonoBehaviour
    {
        [Serializable]
        private sealed class LoginRequest
        {
            public string game_key;
            public string platform;
            public string code;
            public string anon_id;
            public string encrypted_data;
            public string iv;
        }

#pragma warning disable 0649
        [Serializable]
        private sealed class LoginResponse
        {
            public bool ok;
            public int schema_version;
            public string game_key;
            public string platform;
            public string user_id;
            public string open_id;
            public string union_id;
            public string anonymous_open_id;
            public bool union_ready;
            public string token;
            public long expires_at;
            public int ttl_sec;
            public long server_time;
            public string code;
            public string error;
        }
#pragma warning restore 0649

        private static PublishAuthClient _it;
        private static string _gameKey = "";
        private static string _authBaseUrl = PublishAuthDefaults.DefaultAuthBaseUrl;
        private static int _timeoutSec = PublishAuthDefaults.DefaultTimeoutSec;
        private static IPublishStorage _storage = PlayerPrefsPublishStorage.Default;
        private static PublishSession _session;
        private static bool _loggingIn;
        private static bool _unionSilentRefreshed;
        private static string _lastError = "";

        public static event Action<PublishSession> SessionChanged;

        public static PublishSession Session => _session;
        public static string GameKey => _gameKey;
        public static string UserId => _session != null ? _session.userId : "";
        public static string OpenId => _session != null ? _session.openId : "";
        public static string UnionId => _session != null ? _session.unionId : "";
        public static string Token => _session != null ? _session.token : "";
        public static bool UnionReady => _session != null && !string.IsNullOrEmpty(_session.unionId);
        public static bool LoggingIn => _loggingIn;
        public static string LastError => _lastError;

        private static PublishAuthClient It
        {
            get
            {
                if (_it != null) return _it;
                var go = new GameObject("GpPublishAuth");
                DontDestroyOnLoad(go);
                _it = go.AddComponent<PublishAuthClient>();
                return _it;
            }
        }

        public static void ConfigureStorage(IPublishStorage storage)
        {
            _storage = storage ?? PlayerPrefsPublishStorage.Default;
        }

        public static void Init(
            string gameKey,
            string authBaseUrl = PublishAuthDefaults.DefaultAuthBaseUrl,
            int timeoutSec = PublishAuthDefaults.DefaultTimeoutSec,
            IPublishStorage storage = null)
        {
            if (storage != null) _storage = storage;
            _gameKey = (gameKey ?? "").Trim();
            _authBaseUrl = string.IsNullOrEmpty(authBaseUrl)
                ? PublishAuthDefaults.DefaultAuthBaseUrl
                : authBaseUrl.TrimEnd('/');
            _timeoutSec = Math.Max(3, timeoutSec);
            if (Application.isPlaying)
            {
                _ = It;
            }
            _session = LoadCachedSession();
            if (_session != null)
            {
                LogIdentity("cache", _session);
            }
        }

        public static void Login(Action<PublishSession, string> done = null, bool forceRefresh = false)
        {
            if (string.IsNullOrEmpty(_gameKey))
            {
                done?.Invoke(null, "PublishAuthClient.Init(gameKey) must be called first");
                return;
            }
            It.StartCoroutine(It.LoginRoutine(forceRefresh, done));
        }

        /// <summary>同步由多平台宿主层换取到的会话（保持 PublishAuthClient 为全工程单一身份源）。</summary>
        public static void SyncSession(PublishSession session, bool persist = true)
        {
            _session = session;
            if (persist && session != null && !string.IsNullOrEmpty(_gameKey))
            {
                try
                {
                    Storage.SetString(SessionPrefKey(), JsonUtility.ToJson(session));
                }
                catch (Exception) { }
            }
            SessionChanged?.Invoke(_session);
        }

        public static void ClearSession()
        {
            _session = null;
            if (!string.IsNullOrEmpty(_gameKey))
            {
                try
                {
                    Storage.Remove(SessionPrefKey());
                }
                catch (Exception) { }
            }
            SessionChanged?.Invoke(null);
        }

        public static void ResetForTest()
        {
            _session = null;
            _loggingIn = false;
            _unionSilentRefreshed = false;
            _lastError = "";
            SessionChanged = null;
            _storage = PlayerPrefsPublishStorage.Default;
        }

        public static void LogIdentity(string source, string platform, string openId, string userId, string unionId)
        {
            string unionText = string.IsNullOrEmpty(unionId) ? "(none)" : unionId;
            Debug.Log($"[Identity] source={source} platform={platform} openId={openId} userId={userId} unionId={unionText}");
        }

        public static void LogIdentity(string source, PublishSession session)
        {
            if (session == null) return;
            LogIdentity(source, session.platform, session.openId, session.userId, session.unionId);
        }

        private static IPublishStorage Storage => _storage ?? PlayerPrefsPublishStorage.Default;

        private IEnumerator LoginRoutine(bool forceRefresh, Action<PublishSession, string> done)
        {
            long now = NowMs();
            if (!forceRefresh && _session != null && _session.IsValid(now))
            {
                LogIdentity("cache", _session);
                done?.Invoke(_session, null);
                // 开放平台绑定后，若旧缓存缺少 unionId，后台静默补刷一次（绝不阻断 OpenID 主路径）
                if (_session.platform == "wechat" && string.IsNullOrEmpty(_session.unionId) && !_unionSilentRefreshed)
                {
                    _unionSilentRefreshed = true;
                    StartCoroutine(SilentUnionRefreshRoutine());
                }
                yield break;
            }

            if (_loggingIn)
            {
                while (_loggingIn) yield return null;
                done?.Invoke(_session, string.IsNullOrEmpty(_lastError) ? null : _lastError);
                yield break;
            }

            _loggingIn = true;
            _lastError = "";

            string err = null;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (attempt > 0) yield return new WaitForSecondsRealtime(1f);
                err = null;
                yield return LoginOnce(e => err = e);
                if (err == null && _session != null)
                {
                    _loggingIn = false;
                    done?.Invoke(_session, null);
                    yield break;
                }
            }

            _lastError = err ?? "login failed";
            _loggingIn = false;
            done?.Invoke(null, _lastError);
        }

        private IEnumerator SilentUnionRefreshRoutine()
        {
            if (_loggingIn) yield break;
            _loggingIn = true;
            string ignored = null;
            yield return LoginOnce(e => ignored = e, "union_refresh");
            _loggingIn = false;
        }

        private IEnumerator LoginOnce(Action<string> done, string logSource = "login")
        {
            string platform = DetectPlatform();
            var reqObj = new LoginRequest
            {
                game_key = _gameKey,
                platform = platform,
            };

            if (platform == "wechat")
            {
                string code = null, fail = null;
                bool back = false;
                WxLogin(c => { code = c; back = true; }, e => { fail = e; back = true; });
                float until = Time.realtimeSinceStartup + _timeoutSec;
                while (!back && Time.realtimeSinceStartup < until) yield return null;
                if (string.IsNullOrEmpty(code))
                {
                    done("wx.login failed: " + (fail ?? "timeout"));
                    yield break;
                }
                reqObj.code = code;
            }
            else
            {
                reqObj.anon_id = LoadOrCreateAnonId();
            }

            long status = 0;
            string text = null;
            string netErr = null;
            string payload = JsonUtility.ToJson(reqObj);
            yield return PostAuthOnce(_authBaseUrl + "/v1/auth/login", payload, (s, t, e) => { status = s; text = t; netErr = e; });
            if (status == 0)
            {
                string fallbackBase = _authBaseUrl == PublishAuthDefaults.DefaultAuthBaseUrl
                    ? PublishAuthDefaults.FallbackAuthBaseUrl
                    : (_authBaseUrl == PublishAuthDefaults.FallbackAuthBaseUrl ? PublishAuthDefaults.DefaultAuthBaseUrl : null);
                if (!string.IsNullOrEmpty(fallbackBase))
                {
                    long fbStatus = 0;
                    string fbText = null;
                    string fbErr = null;
                    yield return PostAuthOnce(fallbackBase + "/v1/auth/login", payload, (s, t, e) => { fbStatus = s; fbText = t; fbErr = e; });
                    if (fbStatus > 0)
                    {
                        _authBaseUrl = fallbackBase;
                        status = fbStatus;
                        text = fbText;
                        netErr = fbErr;
                    }
                }
            }

            LoginResponse reply = null;
            if (!string.IsNullOrEmpty(text))
            {
                try { reply = JsonUtility.FromJson<LoginResponse>(text); }
                catch (Exception) { reply = null; }
            }

            if (status != 200 || reply == null || !reply.ok || string.IsNullOrEmpty(reply.open_id) || string.IsNullOrEmpty(reply.user_id))
            {
                string msg = reply != null && !string.IsNullOrEmpty(reply.error)
                    ? reply.error
                    : (status == 0 && !string.IsNullOrEmpty(netErr) ? netErr : "HTTP " + status);
                done(msg);
                yield break;
            }

            _session = new PublishSession
            {
                gameKey = string.IsNullOrEmpty(reply.game_key) ? _gameKey : reply.game_key,
                platform = string.IsNullOrEmpty(reply.platform) ? platform : reply.platform,
                userId = reply.user_id,
                openId = reply.open_id,
                unionId = reply.union_id ?? "",
                anonymousOpenId = reply.anonymous_open_id ?? "",
                unionReady = reply.union_ready || !string.IsNullOrEmpty(reply.union_id),
                token = reply.token ?? "",
                expiresAt = reply.expires_at,
                ttlSec = reply.ttl_sec,
                serverTime = reply.server_time,
            };

            try
            {
                Storage.SetString(SessionPrefKey(), JsonUtility.ToJson(_session));
            }
            catch (Exception) { }

            LogIdentity(logSource, _session);
            SessionChanged?.Invoke(_session);
            done(null);
        }

        private static IEnumerator PostAuthOnce(string url, string json, Action<long, string, string> done)
        {
            using (var req = new UnityWebRequest(url, "POST"))
            {
                req.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(json ?? "{}"));
                req.downloadHandler = new DownloadHandlerBuffer();
                req.SetRequestHeader("Content-Type", "application/json");
                req.timeout = _timeoutSec;
                yield return req.SendWebRequest();
                done(req.responseCode, req.downloadHandler != null ? req.downloadHandler.text : null, req.error);
            }
        }

        private static PublishSession LoadCachedSession()
        {
            if (string.IsNullOrEmpty(_gameKey)) return null;
            try
            {
                string raw = Storage.GetString(SessionPrefKey());
                if (string.IsNullOrEmpty(raw)) return null;
                var s = JsonUtility.FromJson<PublishSession>(raw);
                if (s == null || !string.Equals(s.gameKey, _gameKey, StringComparison.OrdinalIgnoreCase)) return null;
                return s.IsValid(NowMs()) ? s : null;
            }
            catch (Exception) { return null; }
        }

        private static string SessionPrefKey() => $"gp_publish_auth_{_gameKey}_{DetectPlatform()}";
        private static string AnonPrefKey() => $"gp_publish_anon_{_gameKey}";

        private static string LoadOrCreateAnonId()
        {
            string legacyKey = $"{_gameKey}_anon_id";
            string existingLegacy = Storage.GetString(legacyKey);
            if (!string.IsNullOrEmpty(existingLegacy)) return existingLegacy;
            string id = Storage.GetString(AnonPrefKey());
            if (!string.IsNullOrEmpty(id)) return id;
            id = "anon_" + NowMs().ToString("x") + "_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            Storage.SetString(AnonPrefKey(), id);
            return id;
        }

        private static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        private static string DetectPlatform()
        {
            if (WxPlatformBridge.IsWeChatRuntime) return "wechat";
#if DOUYIN_MINIGAME && !UNITY_EDITOR
            return "douyin";
#elif KUAISHOU_MINIGAME && !UNITY_EDITOR
            return "kuaishou";
#else
            return "anon";
#endif
        }

        private static void WxLogin(Action<string> ok, Action<string> fail)
        {
            var driver = WxPlatformBridge.Driver;
            if (driver != null && driver.IsWeChatRuntime)
            {
                driver.Login(ok, fail);
                return;
            }
            fail("not wechat minigame runtime");
        }
    }
}
