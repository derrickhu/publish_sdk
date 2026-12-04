'use strict';

const { fetchJsonWithTimeout, httpError } = require('../http');

/**
 * 抖音小游戏静默登录（apps/v2/jscode2session）。
 * - 优先使用非匿名 code 换取 openid + unionid；
 * - 未登录抖音宿主时允许传 anonymous_code 兜底，但仅返回 anonymousOpenId。
 * - session_key 绝不下发客户端。
 */
async function exchangeDouyinCode({ appId, appSecret, code, anonymousCode, fetchImpl }) {
  const trimmedCode = String(code || '').trim();
  const trimmedAnon = String(anonymousCode || '').trim();
  if (!trimmedCode && !trimmedAnon) {
    throw httpError(400, 'MISSING_CODE', '缺少抖音 tt.login 返回的 code 或 anonymous_code');
  }

  const payload = {
    appid: appId,
    secret: appSecret,
  };
  if (trimmedCode) payload.code = trimmedCode;
  if (trimmedAnon) payload.anonymous_code = trimmedAnon;

  const { ok, status, json } = await fetchJsonWithTimeout(
    'https://developer.toutiao.com/api/apps/v2/jscode2session',
    {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: payload,
      fetchImpl,
    },
  );

  const errNo = json && json.err_no !== undefined ? Number(json.err_no) : 0;
  const data = (json && json.data) || json || {};
  const openId = typeof data.openid === 'string' ? data.openid.trim() : '';
  const anonymousOpenId = typeof data.anonymous_openid === 'string' ? data.anonymous_openid.trim() : '';
  const unionId = typeof data.unionid === 'string' ? data.unionid.trim() : '';

  if (!ok || errNo !== 0 || (!openId && !anonymousOpenId)) {
    const reason = (json && (json.err_tips || json.err_msg || json.err_no)) || `HTTP ${status}`;
    throw httpError(401, 'DY_LOGIN_FAILED', `抖音登录换取失败: ${reason}`);
  }

  return {
    openId: openId || anonymousOpenId,
    unionId,
    anonymousOpenId,
  };
}

module.exports = { exchangeDouyinCode };
