using System;
using UnityEngine;

namespace Gp.PublishSdk
{
    /// <summary>
    /// 工作室统一客户端版本号单一真相源（遵循大厂微信小游戏业界标准）：
    /// - 构建版本号唯一来源于 ProjectSettings.bundleVersion（即 Application.version），发版流水线构建前自动写入；
    /// - 微信运行时叠加 wx.getAccountInfoSync().miniProgram 的 envVersion（develop/trial/release）与线上版本号；
    /// - 正式版只展示干净语义版本号（如 v1.0.3），体验版/开发版自动附带环境标识（如 v1.0.3 (体验版)），方便内测与截图标定。
    /// </summary>
    public static class AppVersionInfo
    {
        private static bool _probed;
        private static string _wxEnv = "";
        private static string _wxOnlineVer = "";

        private static void EnsureProbed()
        {
            if (_probed) return;
            _probed = true;
            var driver = WxPlatformBridge.Driver;
            if (driver != null && driver.IsWeChatRuntime)
            {
                driver.TryGetAccountInfo(out _wxEnv, out _wxOnlineVer);
            }
        }

        private static string Normalize(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string s = raw.Trim();
            while (s.StartsWith("v", StringComparison.OrdinalIgnoreCase))
                s = s.Substring(1).Trim();
            return s;
        }

        /// <summary>构建期写入包内的语义版本号（来源于 ProjectSettings.bundleVersion）。</summary>
        public static string BuildVersion
        {
            get
            {
                string v = Normalize(Application.version);
                return string.IsNullOrEmpty(v) ? "1.0.0" : v;
            }
        }

        /// <summary>运行时环境标识：release / trial / develop / editor / local。</summary>
        public static string EnvVersion
        {
            get
            {
                EnsureProbed();
                if (!string.IsNullOrEmpty(_wxEnv)) return _wxEnv;
                if (Application.isEditor) return "editor";
                return "local";
            }
        }

        /// <summary>当前生效的纯数字语义版本号（正式版优先取微信线上版本号，体验版/开发版取构建版本号）。</summary>
        public static string RawVersion
        {
            get
            {
                EnsureProbed();
                if (string.Equals(_wxEnv, "release", StringComparison.OrdinalIgnoreCase))
                {
                    string online = Normalize(_wxOnlineVer);
                    if (!string.IsNullOrEmpty(online)) return online;
                }
                return BuildVersion;
            }
        }

        /// <summary>非正式环境的中文环境标签；正式版与静默截图模式为空字符串。</summary>
        public static string EnvTag
        {
            get
            {
                if (Application.isBatchMode) return "";
                switch (EnvVersion.ToLowerInvariant())
                {
                    case "release": return "";
                    case "trial": return "体验版";
                    case "develop": return "开发版";
                    case "editor": return "编辑器";
                    default: return "";
                }
            }
        }

        /// <summary>极简版本号（如 v1.0.3），用于启动 Loading 页角落水印与日志上报。</summary>
        public static string ShortDisplay => "v" + RawVersion;

        /// <summary>面向设置页/启动页的标准展示文案（正式版 v1.0.3，体验版 v1.0.3 (体验版)）。</summary>
        public static string Display
        {
            get
            {
                string tag = EnvTag;
                return string.IsNullOrEmpty(tag) ? ShortDisplay : $"{ShortDisplay} ({tag})";
            }
        }

        /// <summary>账号诊断信息弹窗专用详版（如 v1.0.3 [trial]）。</summary>
        public static string DiagnosticSummary => $"{ShortDisplay} [{EnvVersion}]";

        /// <summary>标准设置页底部版本行格式化：如「宋江别慌张 v1.0.3 (体验版) · 短码 ABCD1234」。</summary>
        public static string FormatFooter(string gameName, string playerCode = "")
        {
            string title = string.IsNullOrWhiteSpace(gameName) ? "" : gameName.Trim() + " ";
            string codePart = string.IsNullOrWhiteSpace(playerCode) ? "" : " · 短码 " + playerCode.Trim();
            return title + Display + codePart;
        }

        public static void ResetForTest()
        {
            _probed = false;
            _wxEnv = "";
            _wxOnlineVer = "";
        }
    }
}
