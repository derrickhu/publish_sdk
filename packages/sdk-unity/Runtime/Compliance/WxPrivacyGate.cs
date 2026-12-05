using System;
using System.Collections;
using UnityEngine;

namespace Gp.PublishSdk
{
    /// <summary>
    /// 微信小游戏官方隐私保护指引统一网关（com.gp.publish-sdk）：
    /// 1. 全工程共享唯一真相 PrivacyAgreed（启动弹窗、头像昵称授权、剪贴板共用）；
    /// 2. 揭掉微信启动封面后 1 帧暂停 Time.timeScale 调用 WX.RequirePrivacyAuthorize，
    ///    已同意玩家静默秒回调零打扰，未同意玩家展示微信官方隐私保护指引；
    /// 3. 并发请求自动合并 + 25s 实时看门狗防基础库丢回调死锁；非微信运行时自动放行。
    /// </summary>
    public static class WxPrivacyGate
    {
        public static bool PrivacyAgreed { get; private set; }

        private static bool _busy;
        private static Action<bool> _waiters;
        private static int _seq;
        private static float _savedTimeScale = 1f;
        private static bool _pausedByGate;

        public static void ResetForTest()
        {
            PrivacyAgreed = false;
            _busy = false;
            _waiters = null;
            _seq++;
            if (_pausedByGate)
            {
                Time.timeScale = _savedTimeScale;
                _pausedByGate = false;
            }
        }

        public static void EnsurePrivacy(MonoBehaviour host, bool interactive, Action<bool> done = null)
        {
            if (PrivacyAgreed)
            {
                done?.Invoke(true);
                return;
            }

            var driver = WxPlatformBridge.Driver;
            if (driver == null || !driver.IsWeChatRuntime)
            {
                PrivacyAgreed = true;
                done?.Invoke(true);
                return;
            }

            if (!interactive)
            {
                try
                {
                    driver.GetPrivacySetting(ok =>
                    {
                        if (ok) PrivacyAgreed = true;
                        done?.Invoke(ok);
                    });
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[PublishSdk.Privacy] GetPrivacySetting err: {ex.Message}");
                    done?.Invoke(false);
                }
                return;
            }

            _waiters += done;
            if (_busy) return;
            _busy = true;
            int mySeq = ++_seq;

            if (Time.timeScale > 0f)
            {
                _savedTimeScale = Time.timeScale;
                Time.timeScale = 0f;
                _pausedByGate = true;
            }

            if (host != null && Application.isPlaying)
            {
                host.StartCoroutine(WatchdogRoutine(mySeq));
            }
            else if (Application.isPlaying)
            {
                PublishCoroutineRunner.Run(WatchdogRoutine(mySeq));
            }

            try
            {
                driver.RequirePrivacyAuthorize(
                    agreed => Finish(mySeq, agreed),
                    err =>
                    {
                        Debug.LogWarning($"[PublishSdk.Privacy] RequirePrivacyAuthorize fail: {err}");
                        Finish(mySeq, false);
                    });
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[PublishSdk.Privacy] RequirePrivacyAuthorize exc: {ex.Message}");
                Finish(mySeq, false);
            }
        }

        private static IEnumerator WatchdogRoutine(int seq)
        {
            yield return new WaitForSecondsRealtime(25f);
            if (_busy && _seq == seq)
            {
                Debug.LogWarning("[PublishSdk.Privacy] Watchdog timeout 25s, releasing gate");
                Finish(seq, false);
            }
        }

        private static void Finish(int seq, bool agreed)
        {
            if (!_busy || _seq != seq) return;
            _busy = false;
            if (agreed) PrivacyAgreed = true;
            if (_pausedByGate)
            {
                Time.timeScale = _savedTimeScale;
                _pausedByGate = false;
            }
            var cb = _waiters;
            _waiters = null;
            cb?.Invoke(agreed);
        }
    }
}
