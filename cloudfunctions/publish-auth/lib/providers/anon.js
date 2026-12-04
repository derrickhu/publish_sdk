'use strict';

const { httpError } = require('../http');

/**
 * 本地开发 / 编辑器 / H5 预览使用的匿名登录，绝不伪装成真实平台 OpenID。
 */
function resolveAnonIdentity({ anonId, allowed }) {
  if (!allowed) {
    throw httpError(403, 'ANON_DISABLED', '服务端已关闭匿名登录');
  }
  const id = String(anonId || '').trim();
  if (!id) {
    throw httpError(400, 'MISSING_ANON_ID', '匿名登录缺少 anon_id 参数');
  }
  if (!/^[A-Za-z0-9_\-:.]{8,128}$/.test(id)) {
    throw httpError(400, 'BAD_ANON_ID', 'anon_id 格式非法（需 8~128 位字母/数字/下划线/短横线）');
  }
  return {
    openId: id,
    unionId: '',
    anonymousOpenId: id,
  };
}

module.exports = { resolveAnonIdentity };
