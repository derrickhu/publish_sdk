using UnityEngine;

namespace Gp.PublishSdk
{
    /// <summary>
    /// 统一剪贴板工具：微信小游戏直调 WX.SetClipboardData，非微信端走 GUIUtility.systemCopyBuffer。
    /// </summary>
    public static class WxClipboard
    {
        public static bool Copy(string text, System.Action onDone = null, System.Action onFail = null)
        {
            if (string.IsNullOrEmpty(text))
            {
                onFail?.Invoke();
                return false;
            }
            var driver = WxPlatformBridge.Driver;
            if (driver != null && driver.IsWeChatRuntime)
            {
                return driver.SetClipboardData(text, onDone, onFail);
            }
            try
            {
                GUIUtility.systemCopyBuffer = text;
                onDone?.Invoke();
                return true;
            }
            catch
            {
                onFail?.Invoke();
                return false;
            }
        }
    }

    public static class WxLoadingPage
    {
        public static void Hide()
        {
            var driver = WxPlatformBridge.Driver;
            if (driver != null && driver.IsWeChatRuntime)
            {
                driver.HideLoadingPage();
            }
        }
    }

    /// <summary>微信昵称占位过滤（过滤「微信用户」默认占位名，避免覆盖玩家真名）。</summary>
    public static class WxProfileNameFilter
    {
        public static bool IsPlaceholder(string nickName)
        {
            if (string.IsNullOrWhiteSpace(nickName)) return true;
            string t = nickName.Trim();
            return t == "微信用户" || t == "WeChat User";
        }

        public static string Sanitize(string nickName)
        {
            return IsPlaceholder(nickName) ? "" : nickName.Trim();
        }
    }

    /// <summary>合规启动 Loading 页与适龄提示标准常量。</summary>
    public static class ComplianceConstants
    {
        public const string HealthGameNotice =
            "抵制不良游戏，拒绝盗版游戏。注意自我保护，谨防受骗上当。\n适度游戏益脑，沉迷游戏伤身。合理安排时间，享受健康生活。";

        public const string CadpaAge8 = "8+";
        public const string CadpaAge12 = "12+";
        public const string CadpaAge16 = "16+";
    }

    /// <summary>设置页底部版本号 3 秒 5 连点状态机（唤起中性「账号诊断信息」弹窗）。</summary>
    public sealed class FiveTapTrigger
    {
        private readonly int _requiredTaps;
        private readonly float _windowSec;
        private int _count;
        private float _lastTapAt = -999f;

        public FiveTapTrigger(int requiredTaps = 5, float windowSec = 3f)
        {
            _requiredTaps = requiredTaps > 0 ? requiredTaps : 5;
            _windowSec = windowSec > 0.2f ? windowSec : 3f;
        }

        public bool RecordTap(float nowSec)
        {
            if (nowSec - _lastTapAt > _windowSec) _count = 0;
            _lastTapAt = nowSec;
            _count++;
            if (_count >= _requiredTaps)
            {
                _count = 0;
                return true;
            }
            return false;
        }

        public bool RecordTap() => RecordTap(Time.realtimeSinceStartup);

        public void Reset()
        {
            _count = 0;
            _lastTapAt = -999f;
        }
    }
}
