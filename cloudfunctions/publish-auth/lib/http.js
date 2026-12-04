'use strict';

const CORS_HEADERS = {
  'Access-Control-Allow-Origin': '*',
  'Access-Control-Allow-Methods': 'GET, POST, OPTIONS',
  'Access-Control-Allow-Headers': 'Content-Type, Authorization',
  'Content-Type': 'application/json; charset=utf-8',
  'Cache-Control': 'no-store',
};

function httpError(status, code, message, data) {
  const err = new Error(message || code);
  err.status = status;
  err.code = code;
  if (data !== undefined) err.data = data;
  return err;
}

function respond(statusCode, body) {
  return {
    isBase64Encoded: false,
    statusCode,
    headers: { ...CORS_HEADERS },
    body: JSON.stringify(body),
  };
}

function preflight() {
  return {
    isBase64Encoded: false,
    statusCode: 204,
    headers: { ...CORS_HEADERS },
    body: '',
  };
}

function normalizePath(rawPath) {
  let p = String(rawPath || '/').trim();
  const qIdx = p.indexOf('?');
  if (qIdx >= 0) p = p.slice(0, qIdx);
  if (!p.startsWith('/')) p = '/' + p;
  // 兼容 CloudBase HTTP 网关 PathTransmission=1 时携带的函数路径前缀（如 /publish-auth/v1/auth/login）
  p = p.replace(/^\/publish-auth(?=\/|$)/i, '');
  if (!p) p = '/';
  if (p.length > 1 && p.endsWith('/')) p = p.slice(0, -1);
  return p;
}

function parseBody(event) {
  if (!event || event.body === undefined || event.body === null || event.body === '') {
    return {};
  }
  if (typeof event.body === 'object') {
    return event.body;
  }
  let raw = String(event.body);
  if (event.isBase64Encoded) {
    raw = Buffer.from(raw, 'base64').toString('utf8');
  }
  if (!raw.trim()) return {};
  try {
    const parsed = JSON.parse(raw);
    return parsed && typeof parsed === 'object' ? parsed : {};
  } catch {
    throw httpError(400, 'BAD_JSON', '请求体必须是合法 JSON');
  }
}

function parseHeaders(rawHeaders) {
  const out = {};
  if (!rawHeaders || typeof rawHeaders !== 'object') return out;
  for (const [k, v] of Object.entries(rawHeaders)) {
    if (k) out[String(k).toLowerCase()] = String(v ?? '');
  }
  return out;
}

function parseEvent(event) {
  const method = String((event && (event.httpMethod || event.method)) || 'POST').toUpperCase();
  const path = normalizePath(event && (event.path || event.rawPath || '/'));
  const headers = parseHeaders(event && event.headers);
  const query = (event && event.queryStringParameters) || {};
  const body = parseBody(event);
  return { method, path, headers, query, body };
}

async function fetchJsonWithTimeout(url, options, timeoutMs = 8000) {
  const fetchImpl = (options && options.fetchImpl) || globalThis.fetch;
  if (typeof fetchImpl !== 'function') {
    throw httpError(500, 'NO_FETCH', '当前 Node 运行时不支持 fetch，请使用 Node 18+');
  }
  const reqOpts = {
    method: (options && options.method) || 'GET',
    headers: {
      'User-Agent': 'PublishAuthSDK/1.0',
      ...((options && options.headers) || {}),
    },
    signal: AbortSignal.timeout(timeoutMs),
  };
  if (options && options.body !== undefined) {
    reqOpts.body = typeof options.body === 'string' ? options.body : JSON.stringify(options.body);
  }
  const res = await fetchImpl(url, reqOpts);
  const text = await res.text();
  let json = null;
  try {
    json = JSON.parse(text);
  } catch {
    json = { _raw: text.slice(0, 200) };
  }
  return { ok: res.ok, status: res.status, json };
}

module.exports = {
  CORS_HEADERS,
  httpError,
  respond,
  preflight,
  normalizePath,
  parseEvent,
  fetchJsonWithTimeout,
};
