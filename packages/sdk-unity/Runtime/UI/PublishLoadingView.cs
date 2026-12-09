using System;
using System.Collections;
using UnityEngine;
using UnityEngine.UI;

namespace Gp.PublishSdk
{
    /// <summary>
    /// 工作室统一启动 Loading 界面配置项（严格对齐 loading-screen-standard v2.0 与 compose_loading_cover.py）。
    /// 所有新老 Unity/团结 小游戏只需填写少量元数据与贴图资源路径，即可一键复用统一标准启动页，无需逐项目复制 300+ 行 UI 代码。
    /// </summary>
    public sealed class PublishLoadingOptions
    {
        /// <summary>可选挂载父节点；默认启用 UseFullCanvas=true，自动上寻根 Canvas 实现全屏无黑边 noBorder 铺满。</summary>
        public RectTransform ParentRoot;

        /// <summary>是否自动上寻根 Canvas 铺满物理屏幕（防全面屏 19.5:9 / 21:9 顶部/底部黑带，默认 true）。</summary>
        public bool UseFullCanvas = true;

        /// <summary>是否自动创建独立 Canvas（当 ParentRoot 为空或场景无 Canvas 时生效，默认 sortingOrder=9990）。</summary>
        public int FallbackCanvasSortingOrder = 9990;

        /// <summary>boot=true 展示完整启动封面、合规底图与底部居中动态版本号；boot=false 展示极简深墨资源加载条。</summary>
        public bool Boot = true;

        /// <summary>微信运行时首帧落屏后是否自动调 WxLoadingPage.Hide() 接管（默认 true，确保 0 黑闪无缝衔接）。</summary>
        public bool AutoHideWeChatCover = true;

        /// <summary>统一合成底图 Resources 路径（由 compose_loading_cover.py 输出，默认 "Art/loading"）。</summary>
        public string CoverResourcePath = "Art/loading";

        /// <summary>团队套件进度填充贴图 Resources 路径（默认 "Art/loading_bar_fill"）。</summary>
        public string BarFillResourcePath = "Art/loading_bar_fill";

        /// <summary>团队套件前端流光星芒贴图 Resources 路径（默认 "Art/loading_bar_head"）。</summary>
        public string BarHeadResourcePath = "Art/loading_bar_head";

        /// <summary>可选直传贴图（优先级高于 Resources 路径）。</summary>
        public Sprite CoverSprite;
        public Sprite BarFillSprite;
        public Sprite BarHeadSprite;

        /// <summary>单一合规元数据真相源（著作权人 + CADPA 适龄标识，用于兜底显示与底座审计）。</summary>
        public string CopyrightOwner = "深圳幸运呱科技有限公司";
        public string AgeRatingLabel = ComplianceConstants.CadpaAge12;

        /// <summary>状态文案配置。</summary>
        public string CompleteText = "开始游戏";
        public string DefaultPhaseText = "正在加载资源";
        public string WeChatHandoffPhaseText = "正在同步云端存档...";

        /// <summary>可选自定义字体（留空时自动回退 Unity 内置字体，WebGL 零报错）。</summary>
        public Font StatusFont;
        public Font VersionFont;

        /// <summary>主题配色（默认对齐工作室 gold 墨金典藏主题）。</summary>
        public Color BackdropColor = new Color(0.063f, 0.039f, 0.027f, 1f);       // #100A07
        public Color StatusTextColor = new Color(0.922f, 0.867f, 0.745f, 1f);     // #EBDDBE
        public Color VersionTextColor = new Color(0.922f, 0.867f, 0.745f, 0.84f); // #EBDDBE @ 84%
        public Color BarFallbackFillColor = new Color(0.902f, 0.710f, 0.290f, 1f);// #E6B54A
        public Color HeadFallbackGlowColor = new Color(1f, 0.906f, 0.659f, 0.88f);// #FFE7A8

        /// <summary>720×1280 × 1.5 = 1080×1920 精确对齐坐标（严格对齐 loading-cover.json & game.js）。</summary>
        public float BarW = PublishLoadingView.DefaultBarW;
        public float BarH = PublishLoadingView.DefaultBarH;
        public float BarBottom = PublishLoadingView.DefaultBarBottom;
        public float TextBottom = PublishLoadingView.DefaultTextBottom;
        public float TextHeight = PublishLoadingView.DefaultTextHeight;
        public float VersionCenterBottom = PublishLoadingView.DefaultVersionCenterBottom;

        /// <summary>节奏参数：微信端从 86% 接管（0.36s），桌面/编辑器端从 8% 推进（1.1s）。</summary>
        public float MinSeconds = PublishLoadingView.DefaultMinSeconds;
        public float WeChatHandoffMinSeconds = PublishLoadingView.DefaultWeChatHandoffMinSeconds;
        public float WeChatStartFill = 0.86f;
        public float FadeDuration = PublishLoadingView.DefaultFadeDuration;
    }

    /// <summary>
    /// 工作室统一小游戏启动 Loading 组件（v2.0 标准唯一实现，内置于 com.gp.publish-sdk）：
    /// - 与微信小游戏封面共用同一张 1080×1920 合成底图（compose_loading_cover.py 生成）；
    /// - 舞台按 Mathf.Max(w/1080, h/1920) 与微信 scaleMode.noBorder 逐像素等比铺满对齐，9:16 / 19.5:9 / 21:9 零裁切、零黑边、零跳变；
    /// - 复用团队套件进度填充 + RectMask2D 裁切展开（圆角零拉伸）+ 呼吸脉冲前端流光星芒；
    /// - 底部正中安全区（y=40px）实时叠印统一包动态版本号 AppVersionInfo.Display（体验版自动带「(体验版)」标签）；
    /// - 微信端首帧渲染落屏后调用 WxLoadingPage.Hide() 从 86% 平滑推进至 100%，彻底消除“两次从头加载”割裂感；
    /// - 内置 SetProgressForInspect / HideImmediate 审计与软著截屏定帧契约。
    /// </summary>
    public sealed class PublishLoadingView : MonoBehaviour
    {
        // 720×1280 × 1.5 = 1080×1920 工作室统一基准常量
        public const float ArtW = 1080f;
        public const float ArtH = 1920f;
        public const float DefaultBarW = 600f;
        public const float DefaultBarH = 18f;
        public const float DefaultBarBottom = 369f;
        public const float DefaultTextBottom = 406f;
        public const float DefaultTextHeight = 36f;
        public const float DefaultVersionCenterBottom = 40f;
        public const float DefaultMinSeconds = 1.1f;
        public const float DefaultWeChatHandoffMinSeconds = 0.36f;
        public const float DefaultFadeDuration = 0.28f;

        public const string HealthAdviceText = ComplianceConstants.HealthGameNotice;

        private PublishLoadingOptions _opt;
        private GameObject _ownedCanvasGo;
        private RectTransform _root;
        private RectTransform _frame;
        private RectTransform _stage;
        private CanvasGroup _group;
        private RectTransform _fillClip;
        private RectTransform _head;
        private Text _status;
        private Text _versionTxt;

        private float _born;
        private float _startFill;
        private bool _hold;
        private bool _manualInspect;
        private bool _wxCoverHidden;
        private string _lastStatusText;
        private Func<float> _progressProvider;
        private string _providerPhaseLabel;

        public RectTransform RootRect => _root;
        public Text StatusText => _status;
        public Text VersionText => _versionTxt;
        public string CopyrightOwner => _opt?.CopyrightOwner ?? "深圳幸运呱科技有限公司";
        public string AgeRatingLabel => _opt?.AgeRatingLabel ?? ComplianceConstants.CadpaAge12;

        public string CopyrightNoticeText =>
            $"著作权人：{CopyrightOwner}   |   适龄提示：{AgeRatingLabel}   |   {AppVersionInfo.Display}";

        /// <summary>当前是否运行于微信小游戏真机/开发者工具环境。</summary>
        public static bool IsWeChatRuntime
        {
            get
            {
                var driver = WxPlatformBridge.Driver;
                if (driver != null && driver.IsWeChatRuntime) return true;
#if (UNITY_WEIXINMINIGAME || TUANJIE_WEIXINMINIGAME || UNITY_MINIGAME || WEIXINMINIGAME || MINIGAME_SUBPLATFORM_WEIXIN) && !UNITY_EDITOR
                return true;
#else
                return false;
#endif
            }
        }

        /// <summary>阻止微信插件自带 HideLoadingPage 过早揭幕，由统一启动屏首帧落屏后再无缝接管。</summary>
        public static void SuppressAutoHide()
        {
            var auto = GameObject.Find("HideLoadingPage");
            if (auto != null) Destroy(auto);
        }

        /// <summary>统一经由 com.gp.publish-sdk 揭掉微信原生启动封面。</summary>
        public static void HideWeChatCover()
        {
            WxLoadingPage.Hide();
        }

        /// <summary>创建并展示统一标准启动 Loading 界面。</summary>
        public static PublishLoadingView Open(PublishLoadingOptions options = null, Transform owner = null)
        {
            var go = new GameObject("PublishLoadingView");
            if (owner != null) go.transform.SetParent(owner, false);
            var view = go.AddComponent<PublishLoadingView>();
            view.Initialize(options ?? new PublishLoadingOptions());
            return view;
        }

        private void Initialize(PublishLoadingOptions options)
        {
            _opt = options ?? new PublishLoadingOptions();
            _born = Time.realtimeSinceStartup;

            RectTransform mountParent = ResolveMountParent(_opt);
            _root = CreateStretchRect(mountParent, "Loading");
            _group = _root.gameObject.AddComponent<CanvasGroup>();
            _group.alpha = 1f;
            _group.blocksRaycasts = true;
            _group.interactable = true;

            // 全屏深墨底色（与 plate_bottom_* 底部自然衔接，零露边）
            var night = CreateStretchRect(_root, "night");
            var nightImg = night.gameObject.AddComponent<Image>();
            nightImg.color = _opt.BackdropColor;
            nightImg.raycastTarget = true;

            // 1080×1920 统一舞台容器（与微信 scaleMode.noBorder 逐像素等比铺满对齐）
            _frame = CreateStretchRect(_root, "frame");
            _stage = CreateCenteredRect(_frame, "art", new Vector2(ArtW, ArtH));

            var coverImg = _stage.gameObject.AddComponent<Image>();
            coverImg.raycastTarget = false;
            Sprite coverSpr = _opt.Boot
                ? (_opt.CoverSprite != null ? _opt.CoverSprite : LoadSprite(_opt.CoverResourcePath, 128))
                : null;
            if (coverSpr != null)
            {
                coverImg.sprite = coverSpr;
                coverImg.color = Color.white;
            }
            else
            {
                coverImg.color = _opt.BackdropColor;
                if (_opt.Boot) BuildFallbackComplianceBlock();
            }

            BuildUnifiedBar();
            if (_opt.Boot) BuildVersionWatermark();

            Canvas.ForceUpdateCanvases();
            Fit();
            _root.SetAsLastSibling();

            bool wxBoot = _opt.Boot && IsWeChatRuntime;
            _startFill = wxBoot ? Mathf.Clamp(_opt.WeChatStartFill, 0.5f, 0.96f) : 0.08f;
            ApplyFill(_startFill, wxBoot ? _opt.WeChatHandoffPhaseText : _opt.DefaultPhaseText);

            if (wxBoot && _opt.AutoHideWeChatCover)
            {
                StartCoroutine(HideWeChatCoverAfterFirstFrame());
            }
        }

        private IEnumerator HideWeChatCoverAfterFirstFrame()
        {
            // 等待 Unity 至少完成 1 帧渲染落屏后再揭微信原生封面，彻底杜绝黑闪
            yield return null;
            if (!_wxCoverHidden)
            {
                _wxCoverHidden = true;
                WxLoadingPage.Hide();
            }
        }

        private RectTransform ResolveMountParent(PublishLoadingOptions opt)
        {
            if (opt.ParentRoot != null)
            {
                if (opt.UseFullCanvas)
                {
                    var parentCanvas = opt.ParentRoot.GetComponentInParent<Canvas>();
                    if (parentCanvas != null && parentCanvas.rootCanvas != null)
                    {
                        var rt = parentCanvas.rootCanvas.transform as RectTransform;
                        if (rt != null) return rt;
                    }
                }
                return opt.ParentRoot;
            }

            _ownedCanvasGo = new GameObject("PublishLoadingCanvas",
                typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            var canvas = _ownedCanvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = opt.FallbackCanvasSortingOrder;

            var scaler = _ownedCanvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(ArtW, ArtH);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            return (RectTransform)_ownedCanvasGo.transform;
        }

        private void BuildUnifiedBar()
        {
            float barW = _opt.BarW;
            float barH = _opt.BarH;

            var trackRt = CreateBottomDockedRect(_stage, "barWindow", barW, barH, _opt.BarBottom);
            if (!_opt.Boot)
            {
                var bg = trackRt.gameObject.AddComponent<Image>();
                bg.color = new Color(0f, 0f, 0f, 0.58f);
                bg.raycastTarget = false;
            }

            var clipGo = new GameObject("fillClip", typeof(RectTransform), typeof(RectMask2D));
            clipGo.transform.SetParent(trackRt, false);
            _fillClip = (RectTransform)clipGo.transform;
            _fillClip.anchorMin = _fillClip.anchorMax = new Vector2(0f, 0.5f);
            _fillClip.pivot = new Vector2(0f, 0.5f);
            _fillClip.anchoredPosition = Vector2.zero;
            _fillClip.sizeDelta = new Vector2(barH, barH);

            var fillGo = new GameObject("barFill", typeof(RectTransform), typeof(Image));
            fillGo.transform.SetParent(_fillClip, false);
            var fillRt = (RectTransform)fillGo.transform;
            fillRt.anchorMin = fillRt.anchorMax = new Vector2(0f, 0.5f);
            fillRt.pivot = new Vector2(0f, 0.5f);
            fillRt.anchoredPosition = Vector2.zero;
            fillRt.sizeDelta = new Vector2(barW, barH);
            var fillImg = fillGo.GetComponent<Image>();
            fillImg.raycastTarget = false;

            Sprite fillSpr = _opt.BarFillSprite != null ? _opt.BarFillSprite : LoadSprite(_opt.BarFillResourcePath, 16);
            if (fillSpr != null)
            {
                fillImg.sprite = fillSpr;
                fillImg.color = Color.white;
            }
            else
            {
                fillImg.color = _opt.BarFallbackFillColor;
            }

            // 前端流光星芒（挂在 trackRt 下，避免被 RectMask2D 裁切外发光）
            var headGo = new GameObject("barHead", typeof(RectTransform), typeof(Image));
            headGo.transform.SetParent(trackRt, false);
            _head = (RectTransform)headGo.transform;
            _head.anchorMin = _head.anchorMax = new Vector2(0f, 0.5f);
            _head.pivot = new Vector2(0.5f, 0.5f);
            _head.sizeDelta = new Vector2(56f, 56f);
            var headImg = headGo.GetComponent<Image>();
            headImg.raycastTarget = false;

            Sprite headSpr = _opt.BarHeadSprite != null ? _opt.BarHeadSprite : LoadSprite(_opt.BarHeadResourcePath, 16);
            if (headSpr != null)
            {
                headImg.sprite = headSpr;
                headImg.color = Color.white;
            }
            else
            {
                headImg.color = _opt.HeadFallbackGlowColor;
                _head.sizeDelta = new Vector2(barH * 1.4f, barH * 1.4f);
            }

            var statusRt = CreateBottomDockedRect(_stage, "status", barW + 160f, _opt.TextHeight, _opt.TextBottom);
            _status = statusRt.gameObject.AddComponent<Text>();
            _status.font = ResolveFont(_opt.StatusFont);
            _status.fontSize = 25;
            _status.alignment = TextAnchor.MiddleCenter;
            _status.color = _opt.StatusTextColor;
            _status.raycastTarget = false;
            _status.horizontalOverflow = HorizontalWrapMode.Overflow;
            _status.verticalOverflow = VerticalWrapMode.Overflow;
            var statusShadow = statusRt.gameObject.AddComponent<Shadow>();
            statusShadow.effectColor = new Color(0f, 0f, 0f, 0.65f);
            statusShadow.effectDistance = new Vector2(0f, -2f);
        }

        /// <summary>底部正中安全区实时叠印统一包动态版本号（y=40px，与微信封面版本号逐像素重合）。</summary>
        private void BuildVersionWatermark()
        {
            var go = new GameObject("versionWatermark", typeof(RectTransform), typeof(Text));
            go.transform.SetParent(_stage, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(560f, 34f);
            rt.anchoredPosition = new Vector2(0f, _opt.VersionCenterBottom);

            _versionTxt = go.GetComponent<Text>();
            _versionTxt.font = ResolveFont(_opt.VersionFont != null ? _opt.VersionFont : _opt.StatusFont);
            _versionTxt.fontSize = 22;
            _versionTxt.alignment = TextAnchor.MiddleCenter;
            _versionTxt.color = _opt.VersionTextColor;
            _versionTxt.raycastTarget = false;
            _versionTxt.horizontalOverflow = HorizontalWrapMode.Overflow;
            _versionTxt.verticalOverflow = VerticalWrapMode.Overflow;
            _versionTxt.text = AppVersionInfo.Display;

            var shadow = go.AddComponent<Shadow>();
            shadow.effectColor = new Color(0f, 0f, 0f, 0.6f);
            shadow.effectDistance = new Vector2(0f, -1.5f);
        }

        /// <summary>防御性合规文字兜底：仅当统一底图 Art/loading 缺失时实时绘制，正常运行时由统一底图承载。</summary>
        private void BuildFallbackComplianceBlock()
        {
            var rt = CreateBottomDockedRect(_stage, "fallbackCompliance", 760f, 220f, 76f);
            var lbl = rt.gameObject.AddComponent<Text>();
            lbl.font = ResolveFont(_opt.StatusFont);
            lbl.fontSize = 22;
            lbl.alignment = TextAnchor.MiddleCenter;
            lbl.color = new Color(0.929f, 0.898f, 0.831f, 1f);
            lbl.raycastTarget = false;
            lbl.text = $"CADPA 适龄提示：{AgeRatingLabel}\n《健康游戏忠告》\n{HealthAdviceText}\n{CopyrightNoticeText}";
        }

        public void SetFill(float progress, string phaseLabel = null)
        {
            _hold = true;
            _progressProvider = null;
            ApplyFill(progress, phaseLabel);
        }

        /// <summary>绑定实时进度回调（如进入战场按需下载 ArtPack 图包时驱动进度条）。</summary>
        public void SetProgressProvider(Func<float> provider, string phaseLabel = null)
        {
            _hold = true;
            _progressProvider = provider;
            _providerPhaseLabel = string.IsNullOrEmpty(phaseLabel) ? "正在加载战场资源" : phaseLabel;
            ApplyFill(0.06f, _providerPhaseLabel);
        }

        /// <summary>v2.0 自动化审美审计与软著截屏定帧检视接口。</summary>
        public void SetProgressForInspect(float progress, string phaseLabel = null, string fixedTip = null)
        {
            _manualInspect = true;
            _hold = true;
            _progressProvider = null;
            if (_root != null)
            {
                _root.gameObject.SetActive(true);
                _root.SetAsLastSibling();
            }
            if (_group != null)
            {
                _group.alpha = 1f;
                _group.blocksRaycasts = true;
                _group.interactable = true;
            }
            Fit();
            string label = !string.IsNullOrEmpty(phaseLabel)
                ? phaseLabel
                : (!string.IsNullOrEmpty(fixedTip) ? fixedTip : "正在连接云端存档...");
            ApplyFill(progress, label);
        }

        public void HideImmediate()
        {
            _manualInspect = false;
            if (_group != null)
            {
                _group.alpha = 0f;
                _group.blocksRaycasts = false;
                _group.interactable = false;
            }
            if (!_wxCoverHidden)
            {
                _wxCoverHidden = true;
                WxLoadingPage.Hide();
            }
            Destroy(gameObject);
        }

        public void BringToFront()
        {
            if (_root != null) _root.SetAsLastSibling();
        }

        public IEnumerator WaitMin()
        {
            float target = _opt.Boot && IsWeChatRuntime ? _opt.WeChatHandoffMinSeconds : _opt.MinSeconds;
            while (Time.realtimeSinceStartup - _born < target) yield return null;
        }

        public IEnumerator FadeOut()
        {
            if (_group != null)
            {
                // 开始淡出瞬间立刻放开穿透，避免吞掉玩家首击
                _group.blocksRaycasts = false;
                _group.interactable = false;
            }
            if (!_wxCoverHidden)
            {
                _wxCoverHidden = true;
                WxLoadingPage.Hide();
            }
            float t = 0f;
            float dur = Mathf.Max(0.05f, _opt.FadeDuration);
            while (t < dur)
            {
                t += Time.unscaledDeltaTime;
                if (_group != null) _group.alpha = 1f - Mathf.Clamp01(t / dur);
                yield return null;
            }
            Destroy(gameObject);
        }

        private void ApplyFill(float p, string phaseLabel = null)
        {
            if (_fillClip == null) return;
            p = Mathf.Clamp01(p);
            float barW = _opt.BarW;
            float barH = _opt.BarH;
            float fillW = Mathf.Clamp(barW * p, barH, barW);
            _fillClip.sizeDelta = new Vector2(fillW, barH);
            if (_head != null)
            {
                _head.anchoredPosition = new Vector2(fillW, 0f);
                _head.gameObject.SetActive(p > 0.02f && p < 0.995f);
            }
            if (_status != null)
            {
                int pct = Mathf.RoundToInt(p * 100f);
                string next;
                if (_opt.Boot && pct >= 100)
                {
                    next = string.IsNullOrEmpty(phaseLabel) ? _opt.CompleteText : phaseLabel;
                }
                else
                {
                    string lbl = string.IsNullOrEmpty(phaseLabel)
                        ? (_opt.Boot && IsWeChatRuntime ? _opt.WeChatHandoffPhaseText : _opt.DefaultPhaseText)
                        : phaseLabel;
                    next = $"{lbl}  {pct}%";
                }
                if (_lastStatusText != next)
                {
                    _lastStatusText = next;
                    _status.text = next;
                }
            }
            if (_versionTxt != null)
            {
                string ver = AppVersionInfo.Display;
                if (_versionTxt.text != ver) _versionTxt.text = ver;
            }
        }

        private void Fit()
        {
            if (_frame == null || _stage == null) return;
            Vector2 size = _frame.rect.size;
            if (size.x < 1f || size.y < 1f) return;
            float k = Mathf.Max(size.x / ArtW, size.y / ArtH);
            _stage.localScale = new Vector3(k, k, 1f);
        }

        private void Update()
        {
            Fit();
            if (_head != null && _head.gameObject.activeSelf)
            {
                float pulse = 0.86f + 0.16f * Mathf.Sin(Time.realtimeSinceStartup * 8.5f);
                _head.localScale = new Vector3(pulse, pulse, 1f);
            }
            if (_manualInspect) return;
            if (_progressProvider != null)
            {
                float raw = Mathf.Clamp01(_progressProvider());
                ApplyFill(Mathf.Lerp(0.08f, 0.94f, raw), _providerPhaseLabel);
                return;
            }
            if (_hold || _fillClip == null) return;
            float dur = _opt.Boot && IsWeChatRuntime ? 1.8f : Mathf.Max(0.2f, _opt.MinSeconds);
            float t = Mathf.Clamp01((Time.realtimeSinceStartup - _born) / dur);
            float eased = 1f - Mathf.Pow(1f - t, 2f);
            ApplyFill(Mathf.Lerp(_startFill, 0.96f, eased));
        }

        private void OnDestroy()
        {
            if (_root != null) Destroy(_root.gameObject);
            if (_ownedCanvasGo != null) Destroy(_ownedCanvasGo);
        }

        private static Sprite LoadSprite(string path, int minWidth)
        {
            if (string.IsNullOrEmpty(path)) return null;
            var sprite = Resources.Load<Sprite>(path);
            if (sprite != null && sprite.texture != null && sprite.texture.width > minWidth) return sprite;
            var tex = Resources.Load<Texture2D>(path);
            if (tex == null || tex.width <= minWidth) return null;
            return Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect);
        }

        private static Font ResolveFont(Font preferred)
        {
            if (preferred != null) return preferred;
            var f = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (f != null) return f;
            return Resources.GetBuiltinResource<Font>("Arial.ttf");
        }

        private static RectTransform CreateStretchRect(Transform parent, string name)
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

        private static RectTransform CreateCenteredRect(Transform parent, string name, Vector2 size)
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

        private static RectTransform CreateBottomDockedRect(Transform parent, string name, float width, float height, float bottomY)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0f);
            rt.pivot = new Vector2(0.5f, 0f);
            rt.sizeDelta = new Vector2(width, height);
            rt.anchoredPosition = new Vector2(0f, bottomY);
            return rt;
        }
    }
}
