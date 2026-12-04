'use strict';

const { fetchJsonWithTimeout, httpError } = require('../http');

/**
 * 微信小游戏静默登录（sns/jscode2session）。
 *
 * 合规与安全红线：
 * - AppSecret 仅在服务端使用；
 * - 响应中的 session_key 仅在内存丢弃，绝不落库、绝不记录日志、绝不下发客户端；
 * - 若小游戏已绑定同一微信开放平台且用户满足开放平台关联条件（如已关注同主体公众号），
 *   微信会自动返回 unionid，跨全部同主体微信小游戏保持唯一一致。
 */
async function exchangeWechatCode({ appId, appSecret, code, fetchImpl }) {
  const trimmedCode = String(code || '').trim();
  if (!trimmedCode) {
    throw httpError(400, 'MISSING_CODE', '缺少微信 wx.login 返回的 code');
  }

  const url =
    'https://api.weixin.qq.com/sns/jscode2session' +
    `?appid=${encodeURIComponent(appId)}` +
    `&secret=${encodeURIComponent(appSecret)}` +
    `&js_code=${encodeURIComponent(trimmedCode)}` +
    '&grant_type=authorization_code';

  const { ok, status, json } = await fetchJsonWithTimeout(url, { method: 'GET', fetchImpl });
  const openId = json && typeof json.openid === 'string' ? json.openid.trim() : '';
  const errCode = json && json.errcode !== undefined ? Number(json.errcode) : 0;

  if (!ok || errCode !== 0 || !openId) {
    const reason = (json && (json.errmsg || json.errcode)) || `HTTP ${status}`;
    throw httpError(401, 'WX_LOGIN_FAILED', `微信登录换取失败: ${reason}`);
  }

  const unionId = json && typeof json.unionid === 'string' ? json.unionid.trim() : '';
  return {
    openId,
    unionId,
    anonymousOpenId: '',
  };
}

module.exports = { exchangeWechatCode };
