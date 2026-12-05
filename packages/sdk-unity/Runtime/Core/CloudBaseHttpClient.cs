using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace Gp.PublishSdk
{
    /// <summary>
    /// 统一 CloudBase 主备双域容灾 HTTP 客户端：
    /// 1. 默认永远优先访问已入微信/抖音合法域名的 *.service.tcloudbase.com；
    /// 2. 仅在底层不可达或域名拦截（StatusCode == 0）时回退至 *.ap-shanghai.app.tcloudbase.com，
    ///    并在本会话内记住可用域名，避免后续每次请求重复超时。
    /// </summary>
    public sealed class CloudBaseHttpClient
    {
        private string _primaryOrigin;
        private string _fallbackOrigin;
        private string _activeOrigin;
        private IPublishHttpTransport _transport;

        public string PrimaryOrigin => _primaryOrigin;
        public string FallbackOrigin => _fallbackOrigin;
        public string ActiveOrigin => _activeOrigin;

        public CloudBaseHttpClient(
            string primaryOrigin = PublishSdkConfig.DefaultCloudBaseOrigin,
            string fallbackOrigin = PublishSdkConfig.FallbackCloudBaseOrigin,
            IPublishHttpTransport transport = null)
        {
            Configure(primaryOrigin, fallbackOrigin, transport);
        }

        public void Configure(
            string primaryOrigin = PublishSdkConfig.DefaultCloudBaseOrigin,
            string fallbackOrigin = PublishSdkConfig.FallbackCloudBaseOrigin,
            IPublishHttpTransport transport = null)
        {
            _primaryOrigin = TrimSlash(string.IsNullOrEmpty(primaryOrigin)
                ? PublishSdkConfig.DefaultCloudBaseOrigin
                : primaryOrigin);
            _fallbackOrigin = TrimSlash(fallbackOrigin ?? PublishSdkConfig.FallbackCloudBaseOrigin);
            _activeOrigin = _primaryOrigin;
            if (transport != null) _transport = transport;
            else if (_transport == null) _transport = UnityWebRequestPublishTransport.Default;
        }

        public void SetTransport(IPublishHttpTransport transport)
        {
            _transport = transport ?? UnityWebRequestPublishTransport.Default;
        }

        public void ResetActiveOrigin()
        {
            _activeOrigin = _primaryOrigin;
        }

        public async Task<PublishHttpResponse> PostPathAsync(
            string path,
            string jsonBody,
            Dictionary<string, string> headers = null,
            int timeoutMs = PublishSdkConfig.DefaultRequestTimeoutMs)
        {
            string normPath = string.IsNullOrEmpty(path) ? "" : (path.StartsWith("/") ? path : "/" + path);
            string primary = string.IsNullOrEmpty(_activeOrigin) ? _primaryOrigin : _activeOrigin;
            var transport = _transport ?? UnityWebRequestPublishTransport.Default;

            var resp = await transport.PostJsonAsync(primary + normPath, jsonBody, headers, timeoutMs);
            if (resp != null && resp.StatusCode == 0)
            {
                string fallback = primary == _primaryOrigin ? _fallbackOrigin : _primaryOrigin;
                if (!string.IsNullOrEmpty(fallback) && fallback != primary)
                {
                    Debug.LogWarning($"[PublishSdk] {primary}{normPath} unreachable (status=0, err={resp.Error}), fallback to {fallback}");
                    var fbResp = await transport.PostJsonAsync(fallback + normPath, jsonBody, headers, timeoutMs);
                    if (fbResp != null && fbResp.StatusCode > 0)
                    {
                        _activeOrigin = fallback;
                        return fbResp;
                    }
                }
            }
            return resp ?? new PublishHttpResponse { StatusCode = 0, Error = "null_response" };
        }

        public Task<PublishHttpResponse> PostAbsoluteUrlAsync(
            string url,
            string jsonBody,
            Dictionary<string, string> headers = null,
            int timeoutMs = PublishSdkConfig.DefaultRequestTimeoutMs)
        {
            var transport = _transport ?? UnityWebRequestPublishTransport.Default;
            return transport.PostJsonAsync(url, jsonBody, headers, timeoutMs);
        }

        private static string TrimSlash(string s)
        {
            return string.IsNullOrEmpty(s) ? "" : s.TrimEnd('/');
        }
    }
}
