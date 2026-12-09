using System;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UI;

namespace Gp.PublishSdk
{
    /// <summary>
    /// 工作室统一「账号诊断信息 + 6 位一次性认领码」弹窗配置。
    /// 配合 FiveTapTrigger 挂在设置/个人中心底部版本号行，3 秒 5 连点唤起，对普通玩家完全隐身。
    /// </summary>
    public sealed class PublishDiagnosticOptions
    {
        public string GameName = "";
        public string PlayerId = "";
        public string CloudSyncStatus = "";
        public string ExtraInfo = "";
        public Font Font;
        public RectTransform ParentRoot;
        public int FallbackCanvasSortingOrder = 9995;
        public Action<string> OnToast;
        public Func<Task<ClaimCodeResult>> RequestClaimCodeAsync;
        public Action OnClosed;
    }

    /// <summary>
    /// 工作室统一中性「账号诊断信息」弹窗组件（内置于 com.gp.publish-sdk）：
    /// - 展示游戏名 + AppVersionInfo.DiagnosticSummary、中性玩家 ID（一键 WxClipboard.Copy）、云存档状态；
    /// - 内置「生成 6 位一次性认领码」与一键复制，默认直连 PublishSdk.Manage.RequestClaimCodeAsync；
    /// - 全自包含零业务依赖，任何 Unity 小游戏 3 行代码即可接齐客服/QA 排障与 GM 认领闭环。
    /// </summary>
    public sealed class PublishDiagnosticDialog : MonoBehaviour
    {
        private PublishDiagnosticOptions _opt;
        private GameObject _ownedCanvasGo;
        private RectTransform _root;
        private Text _claimCodeText;
        private Text _claimHintText;
        private Button _claimBtn;
        private Button _copyClaimBtn;
        private string _latestClaimCode = "";
        private bool _requesting;

        public static PublishDiagnosticDialog Show(PublishDiagnosticOptions options = null, Transform owner = null)
        {
            var go = new GameObject("PublishDiagnosticDialog");
            if (owner != null) go.transform.SetParent(owner, false);
            var dlg = go.AddComponent<PublishDiagnosticDialog>();
            dlg.Build(options ?? new PublishDiagnosticOptions());
            return dlg;
        }

        private void Build(PublishDiagnosticOptions opt)
        {
            _opt = opt ?? new PublishDiagnosticOptions();
            Font font = ResolveFont(_opt.Font);
            RectTransform mount = ResolveMountParent(_opt);

            _root = MakeStretch(mount, "DiagnosticOverlay");
            _root.SetAsLastSibling();

            // 半透明暗色遮罩（点击背景关闭）
            var scrimImg = _root.gameObject.AddComponent<Image>();
            scrimImg.color = new Color(0f, 0f, 0f, 0.72f);
            scrimImg.raycastTarget = true;
            var scrimBtn = _root.gameObject.AddComponent<Button>();
            scrimBtn.transition = Selectable.Transition.None;
            scrimBtn.onClick.AddListener(Close);

            // 主卡片（高对比深靛墨底，安全宽 840px 适配 9:16 ~ 21:9）
            var card = MakeCentered(_root, "Card", new Vector2(840f, 760f));
            var cardImg = card.gameObject.AddComponent<Image>();
            cardImg.color = new Color(0.10f, 0.12f, 0.16f, 0.98f);
            cardImg.raycastTarget = true;
            var outline = card.gameObject.AddComponent<Outline>();
            outline.effectColor = new Color(0.86f, 0.72f, 0.42f, 0.75f);
            outline.effectDistance = new Vector2(2f, -2f);

            MakeText(card, "Title", "账号诊断信息", font, 38, new Color(0.96f, 0.87f, 0.64f, 1f),
                new Vector2(0f, 315f), new Vector2(760f, 56f), TextAnchor.MiddleCenter);

            string titleLine = string.IsNullOrWhiteSpace(_opt.GameName)
                ? $"版本：{AppVersionInfo.DiagnosticSummary}"
                : $"{_opt.GameName.Trim()}  ·  {AppVersionInfo.DiagnosticSummary}";
            MakeText(card, "VersionLine", titleLine, font, 26, new Color(0.85f, 0.89f, 0.95f, 1f),
                new Vector2(0f, 250f), new Vector2(760f, 44f), TextAnchor.MiddleCenter);

            // 玩家 ID 区
            string playerId = ResolvePlayerId();
            var idRow = MakeCentered(card, "IdRow", new Vector2(760f, 108f));
            idRow.anchoredPosition = new Vector2(0f, 148f);
            var idBg = idRow.gameObject.AddComponent<Image>();
            idBg.color = new Color(0.15f, 0.18f, 0.24f, 1f);
            MakeText(idRow, "IdLabel", "玩家 ID", font, 24, new Color(0.68f, 0.75f, 0.85f, 1f),
                new Vector2(-240f, 22f), new Vector2(240f, 34f), TextAnchor.MiddleLeft);
            MakeText(idRow, "IdValue", string.IsNullOrEmpty(playerId) ? "初始化中" : playerId, font, 26, Color.white,
                new Vector2(-110f, -20f), new Vector2(500f, 40f), TextAnchor.MiddleLeft);
            MakeButton(idRow, "CopyIdBtn", "复制 ID", font, 24, new Color(0.24f, 0.50f, 0.86f, 1f),
                new Vector2(268f, 0f), new Vector2(180f, 68f), () =>
                {
                    string id = ResolvePlayerId();
                    if (string.IsNullOrEmpty(id))
                    {
                        Notify("账号尚未就绪，请稍后再试");
                        return;
                    }
                    WxClipboard.Copy(id, () => Notify("已复制玩家 ID：" + id), () => Notify("复制失败，请重试"));
                });

            // 同步与扩展诊断信息
            string info = BuildInfoSummary();
            MakeText(card, "InfoSummary", info, font, 24, new Color(0.78f, 0.84f, 0.92f, 1f),
                new Vector2(0f, 36f), new Vector2(760f, 92f), TextAnchor.MiddleLeft);

            // 6 位一次性认领码区
            var claimBox = MakeCentered(card, "ClaimBox", new Vector2(760f, 210f));
            claimBox.anchoredPosition = new Vector2(0f, -138f);
            var claimBg = claimBox.gameObject.AddComponent<Image>();
            claimBg.color = new Color(0.15f, 0.18f, 0.24f, 1f);
            MakeText(claimBox, "ClaimTitle", "6 位一次性认领码（仅用于客服/后台账号核验）", font, 23,
                new Color(0.72f, 0.80f, 0.90f, 1f), new Vector2(0f, 70f), new Vector2(720f, 36f), TextAnchor.MiddleCenter);
            _claimCodeText = MakeText(claimBox, "ClaimCode", "------", font, 46, new Color(0.98f, 0.86f, 0.48f, 1f),
                new Vector2(0f, 12f), new Vector2(720f, 60f), TextAnchor.MiddleCenter);
            _claimHintText = MakeText(claimBox, "ClaimHint", "点击下方按钮生成一次性认领码", font, 21,
                new Color(0.66f, 0.72f, 0.82f, 1f), new Vector2(0f, -34f), new Vector2(720f, 32f), TextAnchor.MiddleCenter);

            _claimBtn = MakeButton(claimBox, "GenClaimBtn", "生成认领码", font, 25, new Color(0.84f, 0.56f, 0.18f, 1f),
                new Vector2(-130f, -76f), new Vector2(230f, 64f), OnTapGenerateClaimCode);
            _copyClaimBtn = MakeButton(claimBox, "CopyClaimBtn", "复制认领码", font, 25, new Color(0.24f, 0.58f, 0.42f, 1f),
                new Vector2(130f, -76f), new Vector2(230f, 64f), OnTapCopyClaimCode);
            _copyClaimBtn.interactable = false;

            // 关闭按钮
            MakeButton(card, "CloseBtn", "关  闭", font, 28, new Color(0.30f, 0.34f, 0.42f, 1f),
                new Vector2(0f, -310f), new Vector2(280f, 74f), Close);
        }

        private string ResolvePlayerId()
        {
            if (!string.IsNullOrWhiteSpace(_opt.PlayerId)) return _opt.PlayerId.Trim();
            string managed = PublishSdk.Manage != null ? PublishSdk.Manage.ResolveNeutralPlayerId("") : "";
            return managed ?? "";
        }

        private string BuildInfoSummary()
        {
            string sync = string.IsNullOrWhiteSpace(_opt.CloudSyncStatus) ? "云存档后台自动同步中" : _opt.CloudSyncStatus.Trim();
            string env = $"运行环境：{AppVersionInfo.EnvVersion}   |   状态：{sync}";
            if (!string.IsNullOrWhiteSpace(_opt.ExtraInfo))
            {
                return env + "\n" + _opt.ExtraInfo.Trim();
            }
            return env;
        }

        private async void OnTapGenerateClaimCode()
        {
            if (_requesting) return;
            _requesting = true;
            if (_claimBtn != null) _claimBtn.interactable = false;
            if (_claimHintText != null) _claimHintText.text = "正在向后台申请一次性认领码...";

            try
            {
                Func<Task<ClaimCodeResult>> fn = _opt.RequestClaimCodeAsync;
                if (fn == null && PublishSdk.Manage != null)
                {
                    fn = () => PublishSdk.Manage.RequestClaimCodeAsync();
                }
                if (fn == null)
                {
                    if (_claimHintText != null) _claimHintText.text = "后台管理服务尚未初始化";
                    return;
                }

                ClaimCodeResult res = await fn();
                if (this == null || _root == null) return;

                if (res != null && res.Ok && !string.IsNullOrEmpty(res.ClaimCode))
                {
                    _latestClaimCode = res.ClaimCode.Trim();
                    if (_claimCodeText != null) _claimCodeText.text = _latestClaimCode;
                    int mins = Mathf.Max(1, Mathf.RoundToInt(res.ExpiresInSec / 60f));
                    if (_claimHintText != null) _claimHintText.text = $"有效期约 {mins} 分钟，使用后立即失效";
                    if (_copyClaimBtn != null) _copyClaimBtn.interactable = true;
                }
                else
                {
                    string err = res != null && !string.IsNullOrEmpty(res.Error) ? res.Error : "网络异常，请稍后重试";
                    if (_claimHintText != null) _claimHintText.text = "申请失败：" + err;
                }
            }
            catch (Exception e)
            {
                if (this != null && _claimHintText != null)
                {
                    _claimHintText.text = "申请失败：" + e.Message;
                }
            }
            finally
            {
                _requesting = false;
                if (this != null && _claimBtn != null) _claimBtn.interactable = true;
            }
        }

        private void OnTapCopyClaimCode()
        {
            if (string.IsNullOrEmpty(_latestClaimCode))
            {
                Notify("请先生成认领码");
                return;
            }
            WxClipboard.Copy(_latestClaimCode,
                () => Notify("已复制认领码：" + _latestClaimCode),
                () => Notify("复制失败，请手动记录"));
        }

        private void Notify(string msg)
        {
            if (_opt.OnToast != null) _opt.OnToast(msg);
            else if (_claimHintText != null) _claimHintText.text = msg;
        }

        public void Close()
        {
            var cb = _opt?.OnClosed;
            Destroy(gameObject);
            cb?.Invoke();
        }

        private void OnDestroy()
        {
            if (_root != null) Destroy(_root.gameObject);
            if (_ownedCanvasGo != null) Destroy(_ownedCanvasGo);
        }

        private RectTransform ResolveMountParent(PublishDiagnosticOptions opt)
        {
            if (opt.ParentRoot != null)
            {
                var canvas = opt.ParentRoot.GetComponentInParent<Canvas>();
                if (canvas != null && canvas.rootCanvas != null && canvas.rootCanvas.transform is RectTransform crt)
                {
                    return crt;
                }
                return opt.ParentRoot;
            }
            _ownedCanvasGo = new GameObject("PublishDiagnosticCanvas",
                typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            var c = _ownedCanvasGo.GetComponent<Canvas>();
            c.renderMode = RenderMode.ScreenSpaceOverlay;
            c.sortingOrder = opt.FallbackCanvasSortingOrder;
            var scaler = _ownedCanvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1080f, 1920f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;
            return (RectTransform)_ownedCanvasGo.transform;
        }

        private static Font ResolveFont(Font preferred)
        {
            if (preferred != null) return preferred;
            var f = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (f != null) return f;
            return Resources.GetBuiltinResource<Font>("Arial.ttf");
        }

        private static RectTransform MakeStretch(Transform parent, string name)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            return rt;
        }

        private static RectTransform MakeCentered(Transform parent, string name, Vector2 size)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = Vector2.zero;
            rt.sizeDelta = size;
            return rt;
        }

        private static Text MakeText(Transform parent, string name, string content, Font font, int size, Color color,
            Vector2 pos, Vector2 dim, TextAnchor anchor)
        {
            var rt = MakeCentered(parent, name, dim);
            rt.anchoredPosition = pos;
            var txt = rt.gameObject.AddComponent<Text>();
            txt.font = font;
            txt.fontSize = size;
            txt.color = color;
            txt.alignment = anchor;
            txt.text = content;
            txt.raycastTarget = false;
            txt.resizeTextForBestFit = true;
            txt.resizeTextMinSize = Mathf.Max(16, size - 8);
            txt.resizeTextMaxSize = size;
            return txt;
        }

        private static Button MakeButton(Transform parent, string name, string label, Font font, int fontSize, Color bg,
            Vector2 pos, Vector2 size, Action onClick)
        {
            var rt = MakeCentered(parent, name, size);
            rt.anchoredPosition = pos;
            var img = rt.gameObject.AddComponent<Image>();
            img.color = bg;
            img.raycastTarget = true;
            var btn = rt.gameObject.AddComponent<Button>();
            btn.targetGraphic = img;
            btn.onClick.AddListener(() => onClick?.Invoke());
            MakeText(rt, "Label", label, font, fontSize, Color.white, Vector2.zero, size - new Vector2(16f, 8f), TextAnchor.MiddleCenter);
            return btn;
        }
    }
}
