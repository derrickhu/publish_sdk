'use strict';

const { fetchJsonWithTimeout, httpError } = require('../http');

/**
 * 快手小游戏静默登录（code2Session）。
 * 参考快手小游戏开放平台：POST https://open.kuaishou.com/oauth2/mp/code2session (x-www-form-urlencoded)
 */
async function exchangeKuaishouCode({ appId, appSecret, code, fetchImpl }) {
  const trimmedCode = String(code || '').trim();
  if (!trimmedCode) {
    throw httpError(400, 'MISSING_CODE', '缺少快手 ks.login 返回的 code');
  }

  const form = new URLSearchParams({
    app_id: appId,
    app_secret: appSecret,
    js_code: trimmedCode,
  });

  const { ok, status, json } = await fetchJsonWithTimeout(
    'https://open.kuaishou.com/oauth2/mp/code2session',
    {
      method: 'POST',
      headers: { 'Content-Type': 'application/x-www-form-urlencoded' },
      body: form.toString(),
      fetchImpl,
    },
  );

  const result = json && json.result !== undefined ? Number(json.result) : 0;
  const openId = json && typeof json.open_id === 'string' ? json.open_id.trim() : '';
  if (!ok || (result !== 1 && result !== 0) || !openId) {
    const reason = (json && (json.error_msg || json.result)) || `HTTP ${status}`;
    throw httpError(401, 'KS_LOGIN_FAILED', `快手登录换取失败: ${reason}`);
  }

  const unionId = json && typeof json.union_id === 'string' ? json.union_id.trim() : '';
  return {
    openId,
    unionId,
    anonymousOpenId: '',
  };
}

module.exports = { exchangeKuaishouCode };
