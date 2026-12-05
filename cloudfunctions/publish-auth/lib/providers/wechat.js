'use strict';

const crypto = require('node:crypto');
const { fetchJsonWithTimeout, httpError } = require('../http');

/**
 * 可选兜底：当 jscode2session 未直接返回 unionid（例如开放平台尚未绑定同主体公众号）
 * 且客户端主动透传了 wx.getUserInfo 的 encryptedData + iv 时，仅在内存用 session_key
 * 做一次 AES-128-CBC 解密提取 unionId，随后立即丢弃 session_key。
 * 解密失败绝不阻断登录主路径（返回空串，继续走 OpenID 路径）。
 */
function tryDecryptWechatUnionId({ sessionKey, encryptedData, iv, expectedAppId }) {
  const sk = String(sessionKey || '').trim();
  const enc = String(encryptedData || '').trim();
  const ivStr = String(iv || '').trim();
  if (!sk || !enc || !ivStr) return '';
  try {
    const keyBuf = Buffer.from(sk, 'base64');
    const ivBuf = Buffer.from(ivStr, 'base64');
    const dataBuf = Buffer.from(enc, 'base64');
    if (keyBuf.length !== 16 || ivBuf.length !== 16 || dataBuf.length === 0) return '';
    const decipher = crypto.createDecipheriv('aes-128-cbc', keyBuf, ivBuf);
    decipher.setAutoPadding(true);
    const decoded = Buffer.concat([decipher.update(dataBuf), decipher.final()]).toString('utf8');
    const parsed = JSON.parse(decoded);
    const watermarkAppId = parsed && parsed.watermark && String(parsed.watermark.appid || '').trim();
    if (expectedAppId && watermarkAppId && watermarkAppId !== expectedAppId) {
      return '';
    }
    const uid = parsed && (parsed.unionId || parsed.unionid);
    return typeof uid === 'string' ? uid.trim() : '';
  } catch {
    return '';
  }
}

/**
 * 微信小游戏静默登录（sns/jscode2session）。
 *
 * 合规与安全红线：
 * - AppSecret 仅在服务端使用；
 * - 响应中的 session_key 仅在内存短暂使用后丢弃，绝不落库、绝不记录日志、绝不下发客户端；
 * - 主路径以 OpenID 为准绝不因缺 unionid 阻断登录；若开放平台已绑定或传入可选加密包，则顺带提取 unionid。
 */
async function exchangeWechatCode({ appId, appSecret, code, encryptedData, iv, fetchImpl }) {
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

  let unionId = json && typeof json.unionid === 'string' ? json.unionid.trim() : '';
  if (!unionId && encryptedData && iv && json && typeof json.session_key === 'string') {
    unionId = tryDecryptWechatUnionId({
      sessionKey: json.session_key,
      encryptedData,
      iv,
      expectedAppId: appId,
    });
  }

  return {
    openId,
    unionId,
    anonymousOpenId: '',
  };
}

module.exports = { exchangeWechatCode, tryDecryptWechatUnionId };
