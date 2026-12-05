'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const { dispatch } = require('../index');

function mockFetchReturning(status, payload) {
  return async (url, init) => {
    mockFetchReturning.lastCall = { url: String(url), init };
    return {
      ok: status >= 200 && status < 300,
      status,
      text: async () => JSON.stringify(payload),
    };
  };
}

const TEST_ENV = {
  PUBLISH_WX_GAMES_JSON: JSON.stringify([
    { gameKey: 'biehuang', appId: 'wx_test_appid', appSecret: 'wx_test_secret_never_leak' },
  ]),
  PUBLISH_DY_GAMES_JSON: JSON.stringify([
    { gameKey: 'huahua', appId: 'tt_test_appid', appSecret: 'tt_test_secret_never_leak' },
  ]),
  PUBLISH_KS_GAMES_JSON: JSON.stringify([
    { gameKey: 'huahua', appId: 'ks_test_appid', appSecret: 'ks_test_secret_never_leak' },
  ]),
  PUBLISH_JWT_SECRET: 'unit_test_publish_jwt_secret_at_least_32_chars',
  PUBLISH_TOKEN_TTL_SEC: '3600',
  PUBLISH_ALLOW_ANON: 'true',
};

test('GET /health returns configured games without leaking secrets', async () => {
  const res = await dispatch({ httpMethod: 'GET', path: '/publish-auth/health' }, { env: TEST_ENV });
  assert.equal(res.statusCode, 200);
  const body = JSON.parse(res.body);
  assert.equal(body.ok, true);
  assert.equal(body.service, 'publish-auth');
  assert.equal(body.jwt_enabled, true);
  assert.deepEqual(body.configured_games.wechat, ['biehuang']);
  assert.deepEqual(body.configured_games.douyin, ['huahua']);
  assert.equal(res.body.includes('never_leak'), false);
});

test('POST /v1/auth/login WeChat returns open_id + union_id + JWT and NEVER leaks session_key', async () => {
  const fakeFetch = mockFetchReturning(200, {
    openid: 'o6_wx_openid_123',
    unionid: 'oU_wx_unionid_999',
    session_key: 'SUPER_SECRET_SESSION_KEY_MUST_NOT_LEAK',
  });
  const res = await dispatch(
    {
      httpMethod: 'POST',
      path: '/publish-auth/v1/auth/login',
      body: JSON.stringify({
        game_key: 'biehuang',
        platform: 'wechat',
        code: 'wx_js_code_001',
      }),
    },
    { env: TEST_ENV, fetchImpl: fakeFetch },
  );
  assert.equal(res.statusCode, 200);
  assert.equal(res.body.includes('SUPER_SECRET_SESSION_KEY'), false);
  assert.equal(res.body.includes('wx_test_secret'), false);

  const body = JSON.parse(res.body);
  assert.equal(body.ok, true);
  assert.equal(body.platform, 'wechat');
  assert.equal(body.user_id, 'wx:o6_wx_openid_123');
  assert.equal(body.open_id, 'o6_wx_openid_123');
  assert.equal(body.union_id, 'oU_wx_unionid_999');
  assert.equal(body.union_ready, true);
  assert.ok(body.token.split('.').length === 3);

  // Verify issued JWT
  const verifyRes = await dispatch(
    {
      httpMethod: 'POST',
      path: '/v1/auth/verify',
      headers: { Authorization: `Bearer ${body.token}` },
      body: JSON.stringify({ game_key: 'biehuang' }),
    },
    { env: TEST_ENV },
  );
  assert.equal(verifyRes.statusCode, 200);
  const verifyBody = JSON.parse(verifyRes.body);
  assert.equal(verifyBody.valid, true);
  assert.equal(verifyBody.claims.open_id, 'o6_wx_openid_123');
  assert.equal(verifyBody.claims.union_id, 'oU_wx_unionid_999');
});

test('POST /v1/auth/login Douyin returns open_id + union_id without leaking session_key', async () => {
  const fakeFetch = mockFetchReturning(200, {
    err_no: 0,
    err_tips: 'success',
    data: {
      openid: 'dy_openid_abc',
      unionid: 'dy_unionid_xyz',
      session_key: 'DY_SECRET_SESSION_KEY',
    },
  });
  const res = await dispatch(
    {
      httpMethod: 'POST',
      path: '/v1/auth/login',
      body: JSON.stringify({
        game_key: 'huahua',
        platform: 'tt',
        code: 'tt_code_001',
      }),
    },
    { env: TEST_ENV, fetchImpl: fakeFetch },
  );
  assert.equal(res.statusCode, 200);
  assert.equal(res.body.includes('DY_SECRET_SESSION_KEY'), false);
  const body = JSON.parse(res.body);
  assert.equal(body.platform, 'douyin');
  assert.equal(body.user_id, 'dy:dy_openid_abc');
  assert.equal(body.union_id, 'dy_unionid_xyz');
});

test('POST /v1/auth/login Kuaishou returns open_id + union_id', async () => {
  const fakeFetch = mockFetchReturning(200, {
    result: 1,
    open_id: 'ks_open_123',
    union_id: 'ks_union_456',
    session_key: 'KS_SECRET',
  });
  const res = await dispatch(
    {
      httpMethod: 'POST',
      path: '/v1/auth/login',
      body: JSON.stringify({
        game_key: 'huahua',
        platform: 'kuaishou',
        code: 'ks_code_001',
      }),
    },
    { env: TEST_ENV, fetchImpl: fakeFetch },
  );
  assert.equal(res.statusCode, 200);
  assert.equal(res.body.includes('KS_SECRET'), false);
  const body = JSON.parse(res.body);
  assert.equal(body.platform, 'kuaishou');
  assert.equal(body.user_id, 'ks:ks_open_123');
  assert.equal(body.union_id, 'ks_union_456');
});

test('POST /v1/auth/login rejects anon when PUBLISH_ALLOW_ANON=false', async () => {
  const res = await dispatch(
    {
      httpMethod: 'POST',
      path: '/v1/auth/login',
      body: JSON.stringify({
        game_key: 'biehuang',
        platform: 'anon',
        anon_id: 'anon_local_dev_001',
      }),
    },
    { env: { ...TEST_ENV, PUBLISH_ALLOW_ANON: 'false' } },
  );
  assert.equal(res.statusCode, 403);
  const body = JSON.parse(res.body);
  assert.equal(body.code, 'ANON_DISABLED');
});

test('POST /v1/auth/verify rejects mismatched game_key and tampered token', async () => {
  const loginRes = await dispatch(
    {
      httpMethod: 'POST',
      path: '/v1/auth/login',
      body: JSON.stringify({
        game_key: 'biehuang',
        platform: 'anon',
        anon_id: 'anon_local_dev_002',
      }),
    },
    { env: TEST_ENV },
  );
  const { token } = JSON.parse(loginRes.body);

  const mismatch = await dispatch(
    {
      httpMethod: 'POST',
      path: '/v1/auth/verify',
      headers: { Authorization: `Bearer ${token}` },
      body: JSON.stringify({ game_key: 'huahua' }),
    },
    { env: TEST_ENV },
  );
  assert.equal(mismatch.statusCode, 401);

  const tampered = await dispatch(
    {
      httpMethod: 'POST',
      path: '/v1/auth/verify',
      headers: { Authorization: `Bearer ${token}x` },
      body: JSON.stringify({ game_key: 'biehuang' }),
    },
    { env: TEST_ENV },
  );
  assert.equal(tampered.statusCode, 401);
});

test('POST /v1/auth/login WeChat non-blocking when unionid absent, and decrypts optional encrypted_data without leaking session_key', async () => {
  const crypto = require('node:crypto');

  // 1) OpenID-only non-blocking path
  const openOnlyFetch = mockFetchReturning(200, {
    openid: 'o6_only_openid_001',
    session_key: 'SECRET_SESSION_KEY_ONLY_OPEN',
  });
  const r1 = await dispatch(
    {
      httpMethod: 'POST',
      path: '/publish-auth/v1/auth/login',
      body: JSON.stringify({ game_key: 'biehuang', platform: 'wechat', code: 'wx_code_open_only' }),
    },
    { env: TEST_ENV, fetchImpl: openOnlyFetch },
  );
  assert.equal(r1.statusCode, 200);
  const b1 = JSON.parse(r1.body);
  assert.equal(b1.open_id, 'o6_only_openid_001');
  assert.equal(b1.union_id, '');
  assert.equal(b1.union_ready, false);
  assert.equal(r1.body.includes('SECRET_SESSION_KEY'), false);

  // 2) Optional AES-128-CBC encrypted_data fallback yields union_id cleanly
  const sessionKeyBuf = crypto.randomBytes(16);
  const ivBuf = crypto.randomBytes(16);
  const plain = JSON.stringify({
    openId: 'o6_only_openid_002',
    unionId: 'oU_decrypted_union_777',
    watermark: { appid: 'wx_test_appid', timestamp: Math.floor(Date.now() / 1000) },
  });
  const cipher = crypto.createCipheriv('aes-128-cbc', sessionKeyBuf, ivBuf);
  const encryptedData = Buffer.concat([cipher.update(plain, 'utf8'), cipher.final()]).toString('base64');

  const decryptFetch = mockFetchReturning(200, {
    openid: 'o6_only_openid_002',
    session_key: sessionKeyBuf.toString('base64'),
  });
  const r2 = await dispatch(
    {
      httpMethod: 'POST',
      path: '/publish-auth/v1/auth/login',
      body: JSON.stringify({
        game_key: 'biehuang',
        platform: 'wechat',
        code: 'wx_code_decrypt',
        encrypted_data: encryptedData,
        iv: ivBuf.toString('base64'),
      }),
    },
    { env: TEST_ENV, fetchImpl: decryptFetch },
  );
  assert.equal(r2.statusCode, 200);
  const b2 = JSON.parse(r2.body);
  assert.equal(b2.open_id, 'o6_only_openid_002');
  assert.equal(b2.union_id, 'oU_decrypted_union_777');
  assert.equal(b2.union_ready, true);
  assert.equal(r2.body.includes(sessionKeyBuf.toString('base64')), false);
});
