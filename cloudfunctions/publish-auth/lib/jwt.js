'use strict';

const crypto = require('node:crypto');

function base64UrlEncode(input) {
  const buf = Buffer.isBuffer(input) ? input : Buffer.from(String(input), 'utf8');
  return buf.toString('base64').replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/g, '');
}

function base64UrlDecode(str) {
  const padded = String(str || '').replace(/-/g, '+').replace(/_/g, '/');
  const padLen = (4 - (padded.length % 4)) % 4;
  return Buffer.from(padded + '='.repeat(padLen), 'base64').toString('utf8');
}

function signHs256(payload, secret, ttlSec) {
  if (!secret) {
    throw new Error('JWT secret 不能为空');
  }
  const nowSec = Math.floor(Date.now() / 1000);
  const expSec = nowSec + Math.max(60, Math.floor(Number(ttlSec) || 604800));
  const header = { alg: 'HS256', typ: 'JWT' };
  const fullPayload = {
    ...payload,
    iat: nowSec,
    exp: expSec,
  };
  const headerSeg = base64UrlEncode(JSON.stringify(header));
  const payloadSeg = base64UrlEncode(JSON.stringify(fullPayload));
  const signingInput = `${headerSeg}.${payloadSeg}`;
  const sig = crypto.createHmac('sha256', secret).update(signingInput).digest();
  const sigSeg = base64UrlEncode(sig);
  return {
    token: `${signingInput}.${sigSeg}`,
    issuedAt: nowSec * 1000,
    expiresAt: expSec * 1000,
    ttlSec: expSec - nowSec,
  };
}

function verifyHs256(token, secret) {
  if (!token || typeof token !== 'string') {
    throw new Error('token 缺失');
  }
  if (!secret) {
    throw new Error('服务端未配置 PUBLISH_JWT_SECRET');
  }
  const parts = token.trim().split('.');
  if (parts.length !== 3) {
    throw new Error('token 格式非法');
  }
  const [headerSeg, payloadSeg, sigSeg] = parts;
  let header;
  try {
    header = JSON.parse(base64UrlDecode(headerSeg));
  } catch {
    throw new Error('token header 非法');
  }
  if (!header || header.alg !== 'HS256') {
    throw new Error('不支持的签名算法');
  }

  const expectedSig = base64UrlEncode(
    crypto.createHmac('sha256', secret).update(`${headerSeg}.${payloadSeg}`).digest(),
  );
  const a = Buffer.from(sigSeg, 'utf8');
  const b = Buffer.from(expectedSig, 'utf8');
  if (a.length !== b.length || !crypto.timingSafeEqual(a, b)) {
    throw new Error('token 签名校验失败');
  }

  let payload;
  try {
    payload = JSON.parse(base64UrlDecode(payloadSeg));
  } catch {
    throw new Error('token payload 非法');
  }
  if (!payload || typeof payload !== 'object') {
    throw new Error('token payload 为空');
  }
  const nowSec = Math.floor(Date.now() / 1000);
  if (typeof payload.exp === 'number' && payload.exp <= nowSec) {
    throw new Error('token 已过期');
  }
  return payload;
}

module.exports = {
  signHs256,
  verifyHs256,
};
