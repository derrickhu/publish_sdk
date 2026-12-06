using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace Gp.PublishSdk
{
    /// <summary>
    /// 经分「通用游戏管理」纯旁路统一客户端（com.gp.publish-sdk，Game Manage Standard v1）：
    /// - 物理隔离：登录主路径始终由 publish-auth / 游戏独立 *-api 承担，本类仅作旁路异步同步（fail-closed）；
    /// - 支持：
    ///   1. POST /game-analysis/api/client/v1/game-config — 同步远程 GM 白名单（UnionID 全局 / OpenID 单游戏）+ 8 位客服短码；
    ///   2. POST /game-analysis/api/client/v1/identity/claim-code — 版本号 5 连点生成 5 分钟一次性 6 位客服认领码（缺 UnionID 自动补刷）；
    ///   3. 双轨门控：GmAllowed = IsDevtools || RemoteGmEnabled，与开发工具广告跳过严格隔离。
    /// </summary>
    public sealed class GameManageClient
    {
        private const float UnauthRecheckSec = 30f;

        private bool _inited;
        private bool _cacheLoaded;
        private string _gameKey = "";
        private string _cacheKey = "";
        private string _cachedUserId = "";
        private string _cachedOpenId = "";
        private string _cachedUnionId = "";
        private string _cachedPlayerCode = "";
        private Task<bool> _inflight;
        private string _lastUserId = "";
        private float _lastFetchAt = -999f;
        private float _ttlSec = 300f;
        private string[] _remotePermissions = Array.Empty<string>();
        private int _configTimeoutMs = PublishSdkConfig.DefaultManageTimeoutMs;
        private int _claimTimeoutMs = PublishSdkConfig.DefaultRequestTimeoutMs;

        private CloudBaseHttpClient _http = new CloudBaseHttpClient();
        private IPublishStorage _storage = PlayerPrefsPublishStorage.Default;
        private Func<bool> _isDevtoolsProvider = () => false;
        private Func<bool> _isWeChatProvider = () => WxPlatformBridge.IsWeChatRuntime;
        private Func<string> _platformProvider = () => WxPlatformBridge.IsWeChatRuntime ? "wechat" : "dev";
        private Func<string> _userIdProvider = () => PublishAuthClient.UserId;
        private Func<string> _openIdProvider = () => PublishAuthClient.OpenId;
        private Func<string> _unionIdProvider = () => PublishAuthClient.UnionId;
        private Func<PublishDeviceInfo> _deviceProvider = PublishDeviceInfo.CollectDefault;
        private Func<bool, Task> _ensureIdentityAsync;

        public bool RemoteGmEnabled { get; private set; }
        public string RemoteScope { get; private set; } = "none";
        public string RemoteMatchedBy { get; private set; } = "none";
        public string RemoteRole { get; private set; } = "none";
        public string RemoteLabel { get; private set; } = "";
        public bool LastSyncOk { get; private set; }
        public ReleaseControlInfo ReleaseControl { get; private set; } = new ReleaseControlInfo();

        public event Action GmChanged;
        public event Action IdentityChanged;
        public event Action<ReleaseControlInfo> ReleaseControlChanged;

        public bool GmAllowed => (_isDevtoolsProvider != null && _isDevtoolsProvider()) || RemoteGmEnabled;

        public string GmSourceSummary
        {
            get
            {
                if (RemoteGmEnabled)
                {
                    string sc = RemoteScope == "global" ? "全局GM" : "本游戏GM";
                    string cred = RemoteMatchedBy == "unionid" ? "·UnionID" : "";
                    string role = RemoteRole == "tester" ? "测试员" : "超级GM";
                    string tag = string.IsNullOrEmpty(RemoteLabel) ? "" : " · " + RemoteLabel;
                    return $"经分远程授权（{sc}{cred}/{role}{tag}）";
                }
                return (_isDevtoolsProvider != null && _isDevtoolsProvider()) ? "开发工具环境" : "未授权";
            }
        }

        public string UserId
        {
            get
            {
                string uid = _userIdProvider != null ? _userIdProvider() : "";
                if (!string.IsNullOrEmpty(uid)) return uid;
                EnsureCache();
                return _cachedUserId ?? "";
            }
        }

        public string OpenId
        {
            get
            {
                string oid = _openIdProvider != null ? _openIdProvider() : "";
                if (string.IsNullOrEmpty(oid)) oid = StripPlatformPrefix(_userIdProvider != null ? _userIdProvider() : "");
                if (!string.IsNullOrEmpty(oid)) return oid;
                EnsureCache();
                return _cachedOpenId ?? "";
            }
        }

        public string UnionId
        {
            get
            {
                string unid = _unionIdProvider != null ? _unionIdProvider() : "";
                if (!string.IsNullOrEmpty(unid)) return unid;
                EnsureCache();
                string openId = StripPlatformPrefix(_userIdProvider != null ? _userIdProvider() : "");
                if (!string.IsNullOrEmpty(openId) && !string.IsNullOrEmpty(_cachedOpenId) && _cachedOpenId != openId)
                    return "";
                return _cachedUnionId ?? "";
            }
        }

        public string PlayerCode
        {
            get
            {
                EnsureCache();
                string openId = StripPlatformPrefix(_userIdProvider != null ? _userIdProvider() : "");
                if (!string.IsNullOrEmpty(openId) && !string.IsNullOrEmpty(_cachedOpenId) && _cachedOpenId != openId)
                    return "";
                return _cachedPlayerCode ?? "";
            }
        }

        public bool UnionReady => !string.IsNullOrEmpty(UnionId);

        public string ResolveNeutralPlayerId(string fallbackLabel = "本地旅人")
        {
            if (!string.IsNullOrEmpty(PlayerCode)) return PlayerCode;
            string uid = UserId;
            if (!string.IsNullOrEmpty(uid))
                return uid.Length > 14 ? uid.Substring(uid.Length - 12) : uid;
            return fallbackLabel;
        }

        public bool HasPermission(string perm)
        {
            if (_isDevtoolsProvider != null && _isDevtoolsProvider()) return true;
            if (!RemoteGmEnabled) return false;
            if (string.IsNullOrEmpty(perm)) return true;
            for (int i = 0; i < _remotePermissions.Length; i++)
            {
                if (_remotePermissions[i] == "*"
                    || string.Equals(_remotePermissions[i], perm, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        public void Configure(GameManageOptions options)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            if (!string.IsNullOrEmpty(options.GameKey)) _gameKey = options.GameKey.Trim();
            if (!string.IsNullOrEmpty(options.IdentityCacheKey)) _cacheKey = options.IdentityCacheKey;
            else if (string.IsNullOrEmpty(_cacheKey) && !string.IsNullOrEmpty(_gameKey)) _cacheKey = $"{_gameKey}_manage_identity";

            if (options.HttpClient != null) _http = options.HttpClient;
            if (options.Storage != null) _storage = options.Storage;
            if (options.IsDevtoolsProvider != null) _isDevtoolsProvider = options.IsDevtoolsProvider;
            if (options.IsWeChatProvider != null) _isWeChatProvider = options.IsWeChatProvider;
            if (options.PlatformNameProvider != null) _platformProvider = options.PlatformNameProvider;
            if (options.UserIdProvider != null) _userIdProvider = options.UserIdProvider;
            if (options.OpenIdProvider != null) _openIdProvider = options.OpenIdProvider;
            if (options.UnionIdProvider != null) _unionIdProvider = options.UnionIdProvider;
            if (options.DeviceInfoProvider != null) _deviceProvider = options.DeviceInfoProvider;
            if (options.EnsureIdentityAsync != null) _ensureIdentityAsync = options.EnsureIdentityAsync;
            if (options.ConfigTimeoutMs > 0) _configTimeoutMs = options.ConfigTimeoutMs;
            if (options.ClaimTimeoutMs > 0) _claimTimeoutMs = options.ClaimTimeoutMs;

            EnsureCache();
            _inited = true;
        }

        public void OnAccountResolved(string userId)
        {
            if (string.IsNullOrEmpty(userId))
            {
                ClearRemote();
                return;
            }
            _ = RefreshAsync(true);
        }

        public void ResetForTest()
        {
            _inited = false;
            _cacheLoaded = false;
            _cachedUserId = "";
            _cachedOpenId = "";
            _cachedUnionId = "";
            _cachedPlayerCode = "";
            _inflight = null;
            _lastUserId = "";
            _lastFetchAt = -999f;
            _ttlSec = 300f;
            _remotePermissions = Array.Empty<string>();
            RemoteGmEnabled = false;
            RemoteScope = "none";
            RemoteMatchedBy = "none";
            RemoteRole = "none";
            RemoteLabel = "";
            LastSyncOk = false;
            ReleaseControl = new ReleaseControlInfo();
            GmChanged = null;
            IdentityChanged = null;
            ReleaseControlChanged = null;
        }

        public static int CompareSemver(string a, string b)
        {
            int[] pa = ParseSemver(a);
            int[] pb = ParseSemver(b);
            int len = Math.Max(Math.Max(pa.Length, pb.Length), 3);
            for (int i = 0; i < len; i++)
            {
                int va = i < pa.Length ? pa[i] : 0;
                int vb = i < pb.Length ? pb[i] : 0;
                if (va != vb) return va > vb ? 1 : -1;
            }
            return 0;
        }

        private static int[] ParseSemver(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return new[] { 0, 0, 0 };
            string s = raw.Trim();
            if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase)) s = s.Substring(1);
            string[] parts = s.Split('.');
            int[] nums = new int[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                int.TryParse(parts[i], out nums[i]);
            }
            return nums;
        }

        public VersionGateResult EvaluateVersionGate(string currentVersion = null)
        {
            string cur = string.IsNullOrEmpty(currentVersion) ? AppVersionInfo.RawVersion : currentVersion.Trim();
            var rc = ReleaseControl ?? new ReleaseControlInfo();
            bool belowMin = !string.IsNullOrEmpty(cur) && !string.IsNullOrEmpty(rc.MinVersion) && CompareSemver(cur, rc.MinVersion) < 0;
            bool belowLatest = !string.IsNullOrEmpty(cur) && !string.IsNullOrEmpty(rc.LatestVersion) && CompareSemver(cur, rc.LatestVersion) < 0;
            bool forceUpdate = belowMin || (rc.ForceUpdate && belowLatest);
            bool maintenanceBlocked = rc.MaintenanceMode && !GmAllowed;
            return new VersionGateResult
            {
                Allowed = !maintenanceBlocked && !forceUpdate,
                NeedsUpdate = belowMin || belowLatest,
                ForceUpdate = forceUpdate,
                MaintenanceMode = rc.MaintenanceMode,
                CurrentVersion = cur ?? "",
                MinVersion = rc.MinVersion ?? "",
                LatestVersion = rc.LatestVersion ?? "",
                Notice = rc.Notice ?? "",
            };
        }

        public void OnForeground()
        {
            if (string.IsNullOrEmpty(UserId)) return;
            float elapsed = Time.realtimeSinceStartup - _lastFetchAt;
            float threshold = RemoteGmEnabled ? _ttlSec : UnauthRecheckSec;
            if (elapsed >= threshold)
            {
                _ = RefreshAsync(false);
            }
        }

        public Task<bool> RefreshAsync(bool force = false)
        {
            string uid = UserId;
            if (string.IsNullOrEmpty(uid)) return Task.FromResult(false);

            if (!force && uid == _lastUserId)
            {
                float elapsed = Time.realtimeSinceStartup - _lastFetchAt;
                float threshold = RemoteGmEnabled ? _ttlSec : UnauthRecheckSec;
                if (elapsed < threshold) return Task.FromResult(LastSyncOk);
            }

            if (_inflight != null && !_inflight.IsCompleted) return _inflight;
            _inflight = RefreshCoreAsync(uid);
            return _inflight;
        }

        private async Task<bool> RefreshCoreAsync(string userId)
        {
            try
            {
                var dev = _deviceProvider != null ? _deviceProvider() : PublishDeviceInfo.CollectDefault();
                if (dev == null) dev = PublishDeviceInfo.CollectDefault();
                var payload = new Dictionary<string, object>
                {
                    ["game_key"] = _gameKey,
                    ["user_id"] = userId,
                    ["open_id"] = StripPlatformPrefix(userId),
                    ["union_id"] = UnionId,
                    ["platform"] = _platformProvider != null ? _platformProvider() : "dev",
                    ["app_version"] = AppVersionInfo.RawVersion,
                    ["device_brand"] = Truncate(dev.Brand, 60),
                    ["device_model"] = Truncate(dev.Model, 120),
                    ["device_system"] = Truncate(dev.System, 60),
                };

                var headers = new Dictionary<string, string> { ["content-type"] = "application/json" };
                var resp = await _http.PostPathAsync(
                    PublishSdkConfig.ManageConfigPath,
                    PublishJson.Serialize(payload),
                    headers,
                    _configTimeoutMs);

                bool ok = ApplyConfigResponse(userId, resp);
                if (!ok && _lastUserId != userId)
                {
                    ClearRemote();
                }
                return ok;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[PublishSdk.GameManage] config sync failed: {ex.Message}");
                if (_lastUserId != userId) ClearRemote();
                return false;
            }
        }

        public async Task<ClaimCodeResult> RequestClaimCodeAsync()
        {
            if (_ensureIdentityAsync != null)
            {
                try
                {
                    string liveUid = _userIdProvider != null ? _userIdProvider() : "";
                    if (string.IsNullOrEmpty(liveUid))
                    {
                        await _ensureIdentityAsync(false);
                    }
                    else if ((_isWeChatProvider != null && _isWeChatProvider()) && string.IsNullOrEmpty(UnionId))
                    {
                        await _ensureIdentityAsync(true);
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[PublishSdk.GameManage] pre-claim auth refresh warn: {ex.Message}");
                }
            }

            string uid = UserId;
            string oid = OpenId;
            string unionId = UnionId;
            if (string.IsNullOrEmpty(oid) && string.IsNullOrEmpty(uid))
            {
                return new ClaimCodeResult { Ok = false, Error = "账号登录尚未完成，请稍后重试" };
            }

            var dev = _deviceProvider != null ? _deviceProvider() : PublishDeviceInfo.CollectDefault();
            if (dev == null) dev = PublishDeviceInfo.CollectDefault();
            var payload = new Dictionary<string, object>
            {
                ["game_key"] = _gameKey,
                ["platform"] = _platformProvider != null ? _platformProvider() : "dev",
                ["user_id"] = uid,
                ["open_id"] = oid,
                ["union_id"] = unionId,
                ["player_code"] = PlayerCode,
                ["app_version"] = AppVersionInfo.RawVersion,
                ["device_brand"] = Truncate(dev.Brand, 60),
                ["device_model"] = Truncate(dev.Model, 120),
                ["device_system"] = Truncate(dev.System, 60),
            };

            var headers = new Dictionary<string, string> { ["content-type"] = "application/json" };
            PublishHttpResponse resp;
            try
            {
                resp = await _http.PostPathAsync(
                    PublishSdkConfig.ManageClaimCodePath,
                    PublishJson.Serialize(payload),
                    headers,
                    _claimTimeoutMs);
            }
            catch (Exception ex)
            {
                return new ClaimCodeResult { Ok = false, Error = $"网络异常：{ex.Message}" };
            }

            var jo = PublishJson.DeserializeObject(resp?.RawText);
            if (resp != null && resp.StatusCode == 200 && jo != null && PublishJson.GetBool(jo, "ok"))
            {
                string code = PublishJson.GetString(jo, "claim_code");
                if (!string.IsNullOrEmpty(code))
                {
                    var idObj = PublishJson.GetObject(jo, "identity");
                    MergeIdentity(idObj);
                    int exp = PublishJson.GetInt(jo, "expires_in_sec", 300);
                    string resOid = PublishJson.GetString(idObj, "open_id");
                    string resUnion = PublishJson.GetString(idObj, "union_id");
                    string resPcode = PublishJson.GetString(idObj, "player_code");
                    return new ClaimCodeResult
                    {
                        Ok = true,
                        ClaimCode = code,
                        ExpiresInSec = exp > 0 ? exp : 300,
                        OpenId = !string.IsNullOrEmpty(resOid) ? resOid : OpenId,
                        UnionId = !string.IsNullOrEmpty(resUnion) ? resUnion : UnionId,
                        PlayerCode = !string.IsNullOrEmpty(resPcode) ? resPcode : PlayerCode,
                    };
                }
            }

            string err = PublishJson.GetString(jo, "error");
            if (string.IsNullOrEmpty(err))
            {
                err = resp == null || resp.StatusCode == 0 ? "网络连接失败" : $"请求失败 ({resp.StatusCode})";
            }
            return new ClaimCodeResult { Ok = false, Error = err };
        }

        private bool ApplyConfigResponse(string fallbackUserId, PublishHttpResponse resp)
        {
            if (resp == null || resp.StatusCode != 200 || string.IsNullOrEmpty(resp.RawText)) return false;
            var jo = PublishJson.DeserializeObject(resp.RawText);
            if (jo == null || !PublishJson.GetBool(jo, "ok")) return false;

            var gmObj = PublishJson.GetObject(jo, "gm");
            if (gmObj == null) return false;

            var idObj = PublishJson.GetObject(jo, "identity");
            MergeIdentity(idObj);

            string effUid = PublishJson.GetString(idObj, "user_id");
            _lastUserId = !string.IsNullOrEmpty(effUid) ? effUid : fallbackUserId;
            _lastFetchAt = Time.realtimeSinceStartup;

            int ttl = PublishJson.GetInt(jo, "ttl_sec", 300);
            if (ttl >= 30 && ttl <= 3600) _ttlSec = ttl;

            bool enabled = PublishJson.GetBool(gmObj, "enabled");
            string scope = PublishJson.GetString(gmObj, "scope", "none");
            string matchedBy = PublishJson.GetString(gmObj, "matched_by", "openid");
            string role = PublishJson.GetString(gmObj, "role", "none");
            string label = PublishJson.GetString(gmObj, "label", "");
            string[] perms = PublishJson.GetStringArray(gmObj, "permissions");

            ApplyRemote(enabled, scope, role, label, perms, matchedBy);
            ApplyReleaseControl(PublishJson.GetObject(jo, "release_control"), PublishJson.GetObject(jo, "features"));
            string unionText = string.IsNullOrEmpty(UnionId) ? "(none)" : UnionId;
            Debug.Log($"[GameManage] synced openId={OpenId} unionId={unionText} playerCode={PlayerCode} gm={enabled} scope={scope} by={matchedBy} minVer={ReleaseControl.MinVersion} latestVer={ReleaseControl.LatestVersion}");
            return true;
        }

        private void ApplyReleaseControl(Dictionary<string, object> rcObj, Dictionary<string, object> featuresObj)
        {
            var next = new ReleaseControlInfo();
            if (rcObj != null)
            {
                next.MinVersion = PublishJson.GetString(rcObj, "min_version", "");
                next.LatestVersion = PublishJson.GetString(rcObj, "latest_version", "");
                next.ForceUpdate = PublishJson.GetBool(rcObj, "force_update");
                next.MaintenanceMode = PublishJson.GetBool(rcObj, "maintenance_mode");
                next.Notice = PublishJson.GetString(rcObj, "notice", "");
                next.Channel = PublishJson.GetString(rcObj, "channel", "release");
                next.TrialApprovedVersion = PublishJson.GetString(rcObj, "trial_approved_version", "");
                next.GrayPercent = PublishJson.GetInt(rcObj, "gray_percent", 0);
                next.InGrayBucket = PublishJson.GetBool(rcObj, "in_gray_bucket");
                next.UpdatedAt = PublishJson.GetLong(rcObj, "updated_at", 0);
                var ff = PublishJson.GetObject(rcObj, "feature_flags");
                if (ff != null) next.FeatureFlags = new Dictionary<string, object>(ff);
            }
            if ((next.FeatureFlags == null || next.FeatureFlags.Count == 0) && featuresObj != null)
            {
                next.FeatureFlags = new Dictionary<string, object>(featuresObj);
            }
            ReleaseControl = next;
            ReleaseControlChanged?.Invoke(next);
        }

        public void ApplyRemote(bool enabled, string scope, string role, string label, string[] permissions, string matchedBy = "openid")
        {
            bool prev = GmAllowed;
            LastSyncOk = true;
            RemoteGmEnabled = enabled;
            RemoteScope = enabled && !string.IsNullOrEmpty(scope) ? scope : "none";
            RemoteMatchedBy = enabled && !string.IsNullOrEmpty(matchedBy) ? matchedBy : "none";
            RemoteRole = enabled && !string.IsNullOrEmpty(role) ? role : "none";
            RemoteLabel = enabled ? (label ?? "") : "";
            _remotePermissions = enabled && permissions != null && permissions.Length > 0
                ? permissions
                : (enabled ? new[] { "*" } : Array.Empty<string>());
            if (prev != GmAllowed) GmChanged?.Invoke();
        }

        public void ClearRemote()
        {
            bool prev = GmAllowed;
            LastSyncOk = false;
            RemoteGmEnabled = false;
            RemoteScope = "none";
            RemoteMatchedBy = "none";
            RemoteRole = "none";
            RemoteLabel = "";
            _remotePermissions = Array.Empty<string>();
            if (prev != GmAllowed) GmChanged?.Invoke();
        }

        private void MergeIdentity(Dictionary<string, object> incoming)
        {
            if (incoming == null) return;
            EnsureCache();
            bool changed = false;

            string oid = PublishJson.GetString(incoming, "open_id");
            string uid = PublishJson.GetString(incoming, "user_id");
            string unid = PublishJson.GetString(incoming, "union_id");
            string pcode = PublishJson.GetString(incoming, "player_code");

            if (!string.IsNullOrEmpty(oid) && _cachedOpenId != oid) { _cachedOpenId = oid; changed = true; }
            if (!string.IsNullOrEmpty(uid) && _cachedUserId != uid) { _cachedUserId = uid; changed = true; }
            if (!string.IsNullOrEmpty(unid) && _cachedUnionId != unid) { _cachedUnionId = unid; changed = true; }
            if (!string.IsNullOrEmpty(pcode) && _cachedPlayerCode != pcode) { _cachedPlayerCode = pcode; changed = true; }

            if (changed && !string.IsNullOrEmpty(_cacheKey))
            {
                try
                {
                    var obj = new Dictionary<string, object>
                    {
                        ["userId"] = _cachedUserId,
                        ["openId"] = _cachedOpenId,
                        ["unionId"] = _cachedUnionId,
                        ["playerCode"] = _cachedPlayerCode,
                    };
                    (_storage ?? PlayerPrefsPublishStorage.Default).SetString(_cacheKey, PublishJson.Serialize(obj));
                }
                catch { /* ignore */ }
                IdentityChanged?.Invoke();
            }
        }

        private void EnsureCache()
        {
            if (_cacheLoaded) return;
            _cacheLoaded = true;
            _cachedUserId = "";
            _cachedOpenId = "";
            _cachedUnionId = "";
            _cachedPlayerCode = "";
            if (string.IsNullOrEmpty(_cacheKey)) return;
            try
            {
                string raw = (_storage ?? PlayerPrefsPublishStorage.Default).GetString(_cacheKey);
                var obj = PublishJson.DeserializeObject(raw);
                if (obj != null)
                {
                    _cachedUserId = PublishJson.GetString(obj, "userId");
                    _cachedOpenId = PublishJson.GetString(obj, "openId");
                    _cachedUnionId = PublishJson.GetString(obj, "unionId");
                    _cachedPlayerCode = PublishJson.GetString(obj, "playerCode");
                }
            }
            catch { /* ignore */ }
        }

        private static string StripPlatformPrefix(string userId)
        {
            if (string.IsNullOrEmpty(userId)) return "";
            int idx = userId.IndexOf(':');
            return idx >= 0 && idx + 1 < userId.Length ? userId.Substring(idx + 1) : userId;
        }

        private static string Truncate(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            string t = s.Trim();
            return t.Length > max ? t.Substring(0, max) : t;
        }

        public const string StandardWipeConfirmTitle = "确认彻底清档";
        public const string StandardWipeConfirmBody = "将彻底清空本地双槽存档、云端存档与排行等远程档案，并重置为全新新手号。\n\n此操作不可恢复，确定继续？";

        /// <summary>
        /// 全工作室标准化 GM 一键清档闭环：
        /// 1. 校验 GmAllowed 与 wipe 权限（fail-closed）；
        /// 2. 彻底清除本地主槽 + 备份槽（LocalDualSlotStore.RemoveBoth）及全部附加本地键；
        /// 3. 重建内存与本地全新初始新手档；
        /// 4. 异步执行远端彻底清档（删除云端文档/强制覆写，不走防抖、不被 cacheOnly 悄悄跳过）；
        /// 5. 重载回第 1 关新手入口态并返回明确双端结果。
        /// </summary>
        public async Task<GmWipeResult> ExecuteStandardWipeAsync(GmWipeRequest req)
        {
            if (req == null) throw new ArgumentNullException(nameof(req));
            if (!GmAllowed)
            {
                return new GmWipeResult
                {
                    Ok = false,
                    PermissionDenied = true,
                    Error = "GM_NOT_ALLOWED",
                    Message = "当前账号无 GM 权限",
                };
            }
            if (!HasPermission("wipe"))
            {
                return new GmWipeResult
                {
                    Ok = false,
                    PermissionDenied = true,
                    Error = "MISSING_WIPE_PERMISSION",
                    Message = "当前 GM 角色缺少 wipe 清档权限",
                };
            }

            var storage = req.Storage ?? _storage ?? PlayerPrefsPublishStorage.Default;
            if (!string.IsNullOrEmpty(req.SavePrimaryKey) || !string.IsNullOrEmpty(req.SaveBackupKey))
            {
                LocalDualSlotStore.RemoveBoth(storage, req.SavePrimaryKey, req.SaveBackupKey);
            }
            if (req.ExtraLocalKeys != null)
            {
                for (int i = 0; i < req.ExtraLocalKeys.Length; i++)
                {
                    string k = req.ExtraLocalKeys[i];
                    if (!string.IsNullOrEmpty(k)) storage.Remove(k);
                }
            }

            req.ResetMemoryAndInitFresh?.Invoke();

            bool remoteAvailable = false;
            bool remoteWiped = false;
            string remoteErr = "";
            if (req.WipeRemoteAsync != null)
            {
                try
                {
                    var outcome = await req.WipeRemoteAsync();
                    remoteAvailable = outcome != null && outcome.Available;
                    remoteWiped = outcome != null && outcome.Success;
                    remoteErr = outcome?.Error ?? "";
                }
                catch (Exception ex)
                {
                    remoteAvailable = true;
                    remoteWiped = false;
                    remoteErr = ex.Message;
                }
            }

            req.ReloadToFreshEntry?.Invoke();

            string msg;
            if (!remoteAvailable)
            {
                msg = "已完成本地彻底清档（当前为纯本地环境），已重置为第 1 关新手号";
            }
            else if (remoteWiped)
            {
                msg = "已完成本地 + 云端彻底清档，已重置为第 1 关新手号！";
            }
            else
            {
                msg = string.IsNullOrEmpty(remoteErr)
                    ? "本地已彻底清档，但云端清除失败，请联网后重试清档"
                    : $"本地已彻底清档，但云端清除失败（{remoteErr}）";
            }

            return new GmWipeResult
            {
                Ok = !remoteAvailable || remoteWiped,
                LocalCleared = true,
                RemoteAvailable = remoteAvailable,
                RemoteWiped = remoteWiped,
                Error = remoteErr,
                Message = msg,
            };
        }

        public bool IsInitialized => _inited;
    }
}
