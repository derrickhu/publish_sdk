'use strict';

const { httpError } = require('./http');

const DEFAULT_TTL_SEC = 7 * 24 * 3600;

const PLATFORM_ALIAS = {
  wx: 'wechat',
  weixin: 'wechat',
  wechat: 'wechat',
  dy: 'douyin',
  tt: 'douyin',
  toutiao: 'douyin',
  douyin: 'douyin',
  ks: 'kuaishou',
  kuaishou: 'kuaishou',
  anon: 'anon',
  local: 'anon',
  h5: 'anon',
};

const PLATFORM_USER_PREFIX = {
  wechat: 'wx',
  douyin: 'dy',
  kuaishou: 'ks',
  anon: 'anon',
};

const PLATFORM_ENV_SPEC = {
  wechat: {
    prefix: 'WX',
    jsonKeys: ['PUBLISH_WX_GAMES_JSON', 'WECHAT_PUBLISHER_GAME_MAPPINGS_JSON'],
  },
  douyin: {
    prefix: 'DY',
    jsonKeys: ['PUBLISH_DY_GAMES_JSON', 'DOUYIN_PUBLISHER_GAME_MAPPINGS_JSON'],
  },
  kuaishou: {
    prefix: 'KS',
    jsonKeys: ['PUBLISH_KS_GAMES_JSON'],
  },
};

function normalizeGameKey(raw) {
  const v = String(raw || '').trim();
  if (!v) throw httpError(400, 'MISSING_GAME_KEY', '缺少 game_key 参数');
  if (!/^[A-Za-z][A-Za-z0-9_\-]{0,47}$/.test(v)) {
    throw httpError(400, 'BAD_GAME_KEY', `非法 game_key: ${v}`);
  }
  return v;
}

function normalizePlatform(raw) {
  const key = String(raw || '').trim().toLowerCase();
  const mapped = PLATFORM_ALIAS[key];
  if (!mapped) {
    throw httpError(400, 'UNSUPPORTED_PLATFORM', `不支持的平台: ${raw || '(empty)'}`);
  }
  return mapped;
}

function getPlatformUserPrefix(platform) {
  return PLATFORM_USER_PREFIX[platform] || platform;
}

function readJsonMappings(env, keys) {
  for (const key of keys) {
    const raw = env[key];
    if (!raw || !String(raw).trim()) continue;
    let parsed;
    try {
      parsed = JSON.parse(String(raw));
    } catch (error) {
      throw httpError(500, 'BAD_ENV_JSON', `${key} 不是合法 JSON: ${error.message}`);
    }
    if (!Array.isArray(parsed)) {
      throw httpError(500, 'BAD_ENV_JSON', `${key} 必须是 JSON 数组`);
    }
    return parsed;
  }
  return [];
}

/**
 * 解析指定游戏+平台的 AppID / AppSecret（严格驻留服务端环境变量，永不下发客户端）。
 * 查找优先级：单游戏覆盖环境变量 > JSON 映射表。
 */
function getGameCredential(platform, gameKey, env = process.env) {
  const spec = PLATFORM_ENV_SPEC[platform];
  if (!spec) {
    throw httpError(400, 'UNSUPPORTED_PLATFORM', `平台 ${platform} 不支持服务端凭据换取`);
  }
  const upperKey = gameKey.toUpperCase().replace(/[^A-Z0-9]/g, '_');
  const directAppId = String(env[`PUBLISH_${spec.prefix}_APPID_${upperKey}`] || '').trim();
  const directSecret = String(env[`PUBLISH_${spec.prefix}_SECRET_${upperKey}`] || '').trim();
  if (directAppId && directSecret) {
    return { appId: directAppId, appSecret: directSecret };
  }

  const list = readJsonMappings(env, spec.jsonKeys);
  const found = list.find(
    (item) =>
      item &&
      typeof item.gameKey === 'string' &&
      item.gameKey.trim().toLowerCase() === gameKey.toLowerCase(),
  );
  if (found && found.appId && found.appSecret) {
    return {
      appId: String(found.appId).trim(),
      appSecret: String(found.appSecret).trim(),
    };
  }

  throw httpError(
    500,
    'MISSING_GAME_CREDENTIAL',
    `publish-auth 服务端未配置 ${platform}/${gameKey} 的 AppID 与 AppSecret`,
  );
}

function getJwtSecret(env = process.env) {
  return String(env.PUBLISH_JWT_SECRET || '').trim();
}

function getTokenTtlSec(env = process.env) {
  const n = Number(env.PUBLISH_TOKEN_TTL_SEC);
  return Number.isFinite(n) && n >= 60 ? Math.floor(n) : DEFAULT_TTL_SEC;
}

function isAnonAllowed(env = process.env) {
  const raw = String(env.PUBLISH_ALLOW_ANON ?? 'true').trim().toLowerCase();
  return raw !== 'false' && raw !== '0' && raw !== 'no';
}

function listConfiguredSummary(env = process.env) {
  const summary = {};
  for (const [platform, spec] of Object.entries(PLATFORM_ENV_SPEC)) {
    const games = new Set();
    try {
      const list = readJsonMappings(env, spec.jsonKeys);
      for (const item of list) {
        if (item && item.gameKey && item.appId && item.appSecret) {
          games.add(String(item.gameKey).trim());
        }
      }
    } catch {
      // health 检查不因配置格式崩溃
    }
    const prefix = `PUBLISH_${spec.prefix}_APPID_`;
    for (const k of Object.keys(env)) {
      if (k.startsWith(prefix) && env[k]) {
        const suffix = k.slice(prefix.length);
        if (env[`PUBLISH_${spec.prefix}_SECRET_${suffix}`]) {
          games.add(suffix.toLowerCase());
        }
      }
    }
    summary[platform] = Array.from(games).sort();
  }
  return summary;
}

module.exports = {
  DEFAULT_TTL_SEC,
  normalizeGameKey,
  normalizePlatform,
  getPlatformUserPrefix,
  getGameCredential,
  getJwtSecret,
  getTokenTtlSec,
  isAnonAllowed,
  listConfiguredSummary,
};
