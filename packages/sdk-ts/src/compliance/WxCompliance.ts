export const HEALTH_GAME_NOTICE =
  '抵制不良游戏，拒绝盗版游戏。注意自我保护，谨防受骗上当。\n适度游戏益脑，沉迷游戏伤身。合理安排时间，享受健康生活。';

export const CADPA_AGE_LABELS = {
  AGE_8: '8+',
  AGE_12: '12+',
  AGE_16: '16+',
} as const;

export function isPlaceholderWxNickname(nickName: string | null | undefined): boolean {
  if (!nickName) return true;
  const t = nickName.trim();
  return !t || t === '微信用户' || t === 'WeChat User';
}

interface MiniGameGlobal {
  requirePrivacyAuthorize?: (opts: { success?: () => void; fail?: (err?: { errMsg?: string }) => void }) => void;
  getPrivacySetting?: (opts: { success?: (res?: { needAuthorization?: boolean }) => void; fail?: () => void }) => void;
  setClipboardData?: (opts: { data: string; success?: () => void; fail?: () => void }) => void;
  hideLoadingPage?: () => void;
  getAccountInfoSync?: () => { miniProgram?: { appId?: string; envVersion?: string; version?: string } };
}

export interface AppVersionSnapshot {
  /** 纯数字语义版本号（正式版优先取微信线上版本号，体验版/开发版取构建版本号）。 */
  rawVersion: string;
  /** 构建版本号。 */
  buildVersion: string;
  /** 运行时环境：release | trial | develop | local。 */
  envVersion: 'release' | 'trial' | 'develop' | 'local';
  /** 非正式环境中文标识（正式版为空字符串）。 */
  envTag: string;
  /** 极简展示（如 v1.0.3），用于启动页角落水印与日志。 */
  shortDisplay: string;
  /** 标准展示（正式版 v1.0.3，体验版 v1.0.3 (体验版)）。 */
  display: string;
  /** 账号诊断弹窗详版（如 v1.0.3 [trial]）。 */
  diagnosticSummary: string;
}

function normalizeSemver(raw?: string | null): string {
  if (!raw) return '';
  return raw.trim().replace(/^v+/i, '').trim();
}

export function resolveAppVersion(buildVersion?: string): AppVersionSnapshot {
  const build = normalizeSemver(buildVersion) || '1.0.0';
  let envVersion: AppVersionSnapshot['envVersion'] = 'local';
  let online = '';
  const wx = getWxGlobal();
  if (wx && typeof wx.getAccountInfoSync === 'function') {
    try {
      const mp = wx.getAccountInfoSync()?.miniProgram;
      const ev = String(mp?.envVersion || '').trim().toLowerCase();
      if (ev === 'release' || ev === 'trial' || ev === 'develop') {
        envVersion = ev;
      }
      online = normalizeSemver(mp?.version);
    } catch {
      // ignore host errors
    }
  }
  const rawVersion = envVersion === 'release' && online ? online : build;
  const envTag = envVersion === 'trial' ? '体验版' : envVersion === 'develop' ? '开发版' : '';
  const shortDisplay = `v${rawVersion}`;
  const display = envTag ? `${shortDisplay} (${envTag})` : shortDisplay;
  return {
    rawVersion,
    buildVersion: build,
    envVersion,
    envTag,
    shortDisplay,
    display,
    diagnosticSummary: `${shortDisplay} [${envVersion}]`,
  };
}

export function formatVersionFooter(gameName: string, buildVersion?: string, playerCode?: string): string {
  const ver = resolveAppVersion(buildVersion);
  const title = gameName && gameName.trim() ? `${gameName.trim()} ` : '';
  const code = playerCode && playerCode.trim() ? ` · 短码 ${playerCode.trim()}` : '';
  return `${title}${ver.display}${code}`;
}

function getWxGlobal(): MiniGameGlobal | null {
  const g = globalThis as unknown as { tt?: unknown; wx?: MiniGameGlobal };
  if (g.tt) return null; // 严格先 tt 再 wx，抖音宿主不走微信隐私 API
  return g.wx ?? null;
}

export class WxPrivacyGate {
  private agreed = false;
  private inflight: Promise<boolean> | null = null;

  isAgreed(): boolean {
    return this.agreed;
  }

  resetForTest(): void {
    this.agreed = false;
    this.inflight = null;
  }

  ensurePrivacy(interactive = true, timeoutMs = 25_000): Promise<boolean> {
    if (this.agreed) return Promise.resolve(true);
    const wx = getWxGlobal();
    if (!wx) {
      this.agreed = true;
      return Promise.resolve(true);
    }

    if (!interactive && typeof wx.getPrivacySetting === 'function') {
      return new Promise<boolean>((resolve) => {
        wx.getPrivacySetting!({
          success: (res) => {
            const ok = Boolean(res && !res.needAuthorization);
            if (ok) this.agreed = true;
            resolve(ok);
          },
          fail: () => resolve(false),
        });
      });
    }

    if (typeof wx.requirePrivacyAuthorize !== 'function') {
      this.agreed = true;
      return Promise.resolve(true);
    }

    if (this.inflight) return this.inflight;
    this.inflight = new Promise<boolean>((resolve) => {
      let settled = false;
      const done = (ok: boolean) => {
        if (settled) return;
        settled = true;
        clearTimeout(timer);
        if (ok) this.agreed = true;
        this.inflight = null;
        resolve(ok);
      };
      const timer = setTimeout(() => done(false), timeoutMs);
      try {
        wx.requirePrivacyAuthorize!({
          success: () => done(true),
          fail: () => done(false),
        });
      } catch {
        done(false);
      }
    });
    return this.inflight;
  }
}

export const defaultWxPrivacyGate = new WxPrivacyGate();

export function copyToClipboard(text: string): boolean {
  if (!text) return false;
  const wx = getWxGlobal();
  if (wx && typeof wx.setClipboardData === 'function') {
    wx.setClipboardData({ data: text });
    return true;
  }
  const nav = (globalThis as unknown as { navigator?: { clipboard?: { writeText?: (s: string) => Promise<void> } } }).navigator;
  if (nav?.clipboard?.writeText) {
    void nav.clipboard.writeText(text);
    return true;
  }
  return false;
}

export function hideWxLoadingPage(): void {
  const wx = getWxGlobal();
  if (wx && typeof wx.hideLoadingPage === 'function') {
    try {
      wx.hideLoadingPage();
    } catch {
      // ignore
    }
  }
}
