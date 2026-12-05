import type { PublishTransportAdapter } from '../types';

export const PUBLISH_SDK_VERSION = '0.4.0';

/** 工作室统一微信/抖音 request 合法主域名 */
export const DEFAULT_CLOUDBASE_ORIGIN =
  'https://rosa-env-d7grf78r5dbd37323.service.tcloudbase.com';

/** CloudBase 默认 HTTP 域名兜底（仅当主域名 statusCode === 0 不可达时自动回退） */
export const FALLBACK_CLOUDBASE_ORIGIN =
  'https://rosa-env-d7grf78r5dbd37323-1414200063.ap-shanghai.app.tcloudbase.com';

export const ANALYTICS_INGEST_PATH = '/analytics-ingest/track';
export const MANAGE_CONFIG_PATH = '/game-analysis/api/client/v1/game-config';
export const MANAGE_CLAIM_CODE_PATH = '/game-analysis/api/client/v1/identity/claim-code';

function trimSlash(url: string): string {
  return url.replace(/\/+$/, '');
}

export class CloudBaseHttpClient {
  private primaryOrigin: string;
  private fallbackOrigin: string;
  private activeOrigin: string;

  constructor(
    private readonly transport: PublishTransportAdapter,
    primaryOrigin: string = DEFAULT_CLOUDBASE_ORIGIN,
    fallbackOrigin: string = FALLBACK_CLOUDBASE_ORIGIN,
  ) {
    this.primaryOrigin = trimSlash(primaryOrigin || DEFAULT_CLOUDBASE_ORIGIN);
    this.fallbackOrigin = trimSlash(fallbackOrigin || FALLBACK_CLOUDBASE_ORIGIN);
    this.activeOrigin = this.primaryOrigin;
  }

  getActiveOrigin(): string {
    return this.activeOrigin;
  }

  async postPath(
    path: string,
    data: unknown,
    opts?: { headers?: Record<string, string>; timeoutMs?: number },
  ): Promise<{ statusCode: number; data: unknown }> {
    const normPath = path.startsWith('/') ? path : `/${path}`;
    const primary = this.activeOrigin || this.primaryOrigin;
    const reqInit = {
      method: 'POST' as const,
      headers: { 'Content-Type': 'application/json', ...(opts?.headers || {}) },
      data,
      timeoutMs: opts?.timeoutMs ?? 10_000,
    };

    let res: { statusCode: number; data: unknown } | null = null;
    let primaryErr: unknown = null;
    try {
      res = await this.transport.request({ ...reqInit, url: `${primary}${normPath}` });
    } catch (err) {
      primaryErr = err;
    }

    if (!res || res.statusCode === 0) {
      const fallback = primary === this.primaryOrigin ? this.fallbackOrigin : this.primaryOrigin;
      if (fallback && fallback !== primary) {
        try {
          const fb = await this.transport.request({ ...reqInit, url: `${fallback}${normPath}` });
          if (fb && fb.statusCode > 0) {
            this.activeOrigin = fallback;
            return fb;
          }
          res = fb;
        } catch {
          // keep primaryErr or statusCode 0
        }
      }
    }

    if (primaryErr && (!res || res.statusCode === 0)) {
      throw primaryErr;
    }
    return res ?? { statusCode: 0, data: null };
  }
}
