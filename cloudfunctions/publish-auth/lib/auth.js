'use strict';

const {
  getGameCredential,
  getJwtSecret,
  getPlatformUserPrefix,
  getTokenTtlSec,
  isAnonAllowed,
  listConfiguredSummary,
  normalizeGameKey,
  normalizePlatform,
} = require('./config');
const { httpError } = require('./http');
const { signHs256, verifyHs256 } = require('./jwt');
const { resolveAnonIdentity } = require('./providers/anon');
const { exchangeDouyinCode } = require('./providers/douyin');
const { exchangeKuaishouCode } = require('./providers/kuaishou');
const { exchangeWechatCode } = require('./providers/wechat');

const AUTH_SCHEMA_VERSION = 1;

async function handleLogin(req, deps = {}) {
  const env = deps.env || process.env;
  const fetchImpl = deps.fetchImpl;
  const body = req.body || {};

  const gameKey = normalizeGameKey(body.game_key || body.gameKey);
  const platform = normalizePlatform(body.platform);

  let identity;
  if (platform === 'wechat') {
    const cred = getGameCredential('wechat', gameKey, env);
    identity = await exchangeWechatCode({
      appId: cred.appId,
      appSecret: cred.appSecret,
      code: body.code,
      encryptedData: body.encrypted_data || body.encryptedData,
      iv: body.iv,
      fetchImpl,
    });
  } else if (platform === 'douyin') {
    const cred = getGameCredential('douyin', gameKey, env);
    identity = await exchangeDouyinCode({
      appId: cred.appId,
      appSecret: cred.appSecret,
      code: body.code,
      anonymousCode: body.anonymous_code || body.anonymousCode,
      fetchImpl,
    });
  } else if (platform === 'kuaishou') {
    const cred = getGameCredential('kuaishou', gameKey, env);
    identity = await exchangeKuaishouCode({
      appId: cred.appId,
      appSecret: cred.appSecret,
      code: body.code,
      fetchImpl,
    });
  } else if (platform === 'anon') {
    identity = resolveAnonIdentity({
      anonId: body.anon_id || body.anonId,
      allowed: isAnonAllowed(env),
    });
  } else {
    throw httpError(400, 'UNSUPPORTED_PLATFORM', `不支持的平台: ${platform}`);
  }

  const userPrefix = getPlatformUserPrefix(platform);
  const userId = `${userPrefix}:${identity.openId}`;
  const unionId = identity.unionId || '';
  const now = Date.now();
  const ttlSec = getTokenTtlSec(env);
  const jwtSecret = getJwtSecret(env);

  let token = '';
  let expiresAt = now + ttlSec * 1000;
  if (jwtSecret) {
    const signed = signHs256(
      {
        sub: userId,
        open_id: identity.openId,
        union_id: unionId,
        game_key: gameKey,
        platform,
      },
      jwtSecret,
      ttlSec,
    );
    token = signed.token;
    expiresAt = signed.expiresAt;
  }

  return {
    ok: true,
    schema_version: AUTH_SCHEMA_VERSION,
    game_key: gameKey,
    platform,
    user_id: userId,
    open_id: identity.openId,
    union_id: unionId,
    anonymous_open_id: identity.anonymousOpenId || '',
    union_ready: unionId.length > 0,
    token,
    expires_at: expiresAt,
    ttl_sec: ttlSec,
    server_time: now,
  };
}

function extractBearerToken(req) {
  const auth = (req.headers && req.headers.authorization) || '';
  const m = /^Bearer\s+(.+)$/i.exec(auth.trim());
  if (m && m[1]) return m[1].trim();
  const body = req.body || {};
  if (typeof body.token === 'string' && body.token.trim()) return body.token.trim();
  return '';
}

async function handleVerify(req, deps = {}) {
  const env = deps.env || process.env;
  const jwtSecret = getJwtSecret(env);
  if (!jwtSecret) {
    throw httpError(500, 'JWT_NOT_CONFIGURED', '服务端未配置 PUBLISH_JWT_SECRET');
  }
  const token = extractBearerToken(req);
  if (!token) {
    throw httpError(401, 'MISSING_TOKEN', '缺少 Bearer token');
  }
  let claims;
  try {
    claims = verifyHs256(token, jwtSecret);
  } catch (error) {
    throw httpError(401, 'INVALID_TOKEN', error.message || 'token 校验失败');
  }

  const expectedGame = String((req.body && (req.body.game_key || req.body.gameKey)) || '').trim();
  if (expectedGame && claims.game_key && claims.game_key !== expectedGame) {
    throw httpError(401, 'GAME_KEY_MISMATCH', 'token 归属游戏与请求不匹配');
  }

  return {
    ok: true,
    valid: true,
    claims: {
      sub: claims.sub || '',
      open_id: claims.open_id || '',
      union_id: claims.union_id || '',
      game_key: claims.game_key || '',
      platform: claims.platform || '',
      iat: claims.iat || 0,
      exp: claims.exp || 0,
    },
  };
}

function handleHealth(_req, deps = {}) {
  const env = deps.env || process.env;
  return {
    ok: true,
    service: 'publish-auth',
    schema_version: AUTH_SCHEMA_VERSION,
    jwt_enabled: Boolean(getJwtSecret(env)),
    anon_allowed: isAnonAllowed(env),
    configured_games: listConfiguredSummary(env),
    ts: Date.now(),
  };
}

module.exports = {
  AUTH_SCHEMA_VERSION,
  handleLogin,
  handleVerify,
  handleHealth,
};
