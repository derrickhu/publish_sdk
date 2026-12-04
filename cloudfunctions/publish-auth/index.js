'use strict';

/**
 * 发行统一登录云函数（publish-auth）
 *
 * 架构定位：
 * - 游戏关键主路径基础设施（与旁路系统 game-analysis 彻底物理隔离，零外部 DB 依赖，零第三方 npm 依赖）；
 * - 负责多渠道（微信 / 抖音 / 快手 / 本地匿名）静默登录换取 OpenID / UnionID 与统一 JWT 签发；
 * - 严守安全红线：AppSecret 仅驻留云函数环境变量，session_key 绝不下发客户端、绝不落库、绝不打日志。
 *
 * 标准路由（兼容直连与 CloudBase HTTP 网关 PathTransmission=1 前缀）：
 *   GET|POST /health
 *   POST     /v1/auth/login   (别名 /login, /session)
 *   POST     /v1/auth/verify  (别名 /verify)
 */

const { handleHealth, handleLogin, handleVerify } = require('./lib/auth');
const { parseEvent, preflight, respond } = require('./lib/http');

const ROUTES = {
  'GET /': handleHealth,
  'GET /health': handleHealth,
  'POST /health': handleHealth,
  'POST /v1/auth/login': handleLogin,
  'POST /login': handleLogin,
  'POST /session': handleLogin,
  'POST /v1/auth/verify': handleVerify,
  'POST /verify': handleVerify,
};

async function dispatch(event, deps = {}) {
  try {
    if (event && String(event.httpMethod || event.method || '').toUpperCase() === 'OPTIONS') {
      return preflight();
    }
    const req = parseEvent(event);
    const routeKey = `${req.method} ${req.path}`;
    const handler = ROUTES[routeKey];
    if (!handler) {
      return respond(404, {
        ok: false,
        code: 'NOT_FOUND',
        error: `未知路由: ${routeKey}`,
      });
    }
    const result = await handler(req, deps);
    return respond(200, result);
  } catch (error) {
    const status = Number(error && error.status) || 500;
    const code = (error && error.code) || 'INTERNAL_ERROR';
    const message = (error && error.message) || '服务内部错误';
    if (status >= 500) {
      console.error('[publish-auth] error:', code, message);
    }
    const payload = { ok: false, code, error: message };
    if (error && error.data !== undefined) payload.data = error.data;
    return respond(status, payload);
  }
}

exports.main = async (event) => dispatch(event);
exports.dispatch = dispatch;
