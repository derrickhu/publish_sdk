import { DualSlotStorage } from '../save/DualSlotStorage';
import type { PublishStorageAdapter } from '../types';
import type { GameManageClient } from './GameManageClient';

export const STANDARD_WIPE_CONFIRM_TITLE = '确认彻底清档';
export const STANDARD_WIPE_CONFIRM_BODY =
  '将彻底清空本地双槽存档、云端存档与排行等远程档案，并重置为全新新手号。\n\n此操作不可恢复，确定继续？';

export interface GmRemoteWipeOutcome {
  available: boolean;
  success: boolean;
  error?: string;
}

export interface GmStandardWipeOptions {
  manage: GameManageClient;
  storage: PublishStorageAdapter;
  savePrimaryKey: string;
  saveBackupKey?: string;
  extraLocalKeys?: readonly string[];
  resetMemoryAndInitFresh: () => void;
  wipeRemote?: () => Promise<GmRemoteWipeOutcome>;
  reloadToFreshEntry?: () => void;
}

export interface GmStandardWipeResult {
  ok: boolean;
  permissionDenied?: boolean;
  localCleared: boolean;
  remoteAvailable: boolean;
  remoteWiped: boolean;
  error?: string;
  message: string;
}

/**
 * 全工作室标准化 GM 一键清档闭环（TS 版）：
 * 1. 校验 GmAllowed 与 wipe 权限（fail-closed）；
 * 2. 彻底清除本地主备双槽（DualSlotStorage.removeBoth）及全部附加本地键；
 * 3. 重建内存与本地全新初始新手档；
 * 4. 异步执行远端彻底清档（删除云端文档/强制覆写，不走防抖）；
 * 5. 重载回第 1 关新手入口态并返回双端真实结果。
 */
export async function executeStandardGmWipe(
  opts: GmStandardWipeOptions,
): Promise<GmStandardWipeResult> {
  if (!opts.manage.isGmAllowed()) {
    return {
      ok: false,
      permissionDenied: true,
      localCleared: false,
      remoteAvailable: false,
      remoteWiped: false,
      error: 'GM_NOT_ALLOWED',
      message: '当前账号无 GM 权限',
    };
  }
  if (!opts.manage.hasPermission('wipe')) {
    return {
      ok: false,
      permissionDenied: true,
      localCleared: false,
      remoteAvailable: false,
      remoteWiped: false,
      error: 'MISSING_WIPE_PERMISSION',
      message: '当前 GM 角色缺少 wipe 清档权限',
    };
  }

  if (opts.savePrimaryKey || opts.saveBackupKey) {
    DualSlotStorage.removeBoth(opts.storage, opts.savePrimaryKey, opts.saveBackupKey || '');
  }
  if (opts.extraLocalKeys) {
    for (const k of opts.extraLocalKeys) {
      if (k) opts.storage.remove?.(k);
    }
  }

  opts.resetMemoryAndInitFresh();

  let remoteAvailable = false;
  let remoteWiped = false;
  let remoteError = '';
  if (opts.wipeRemote) {
    try {
      const outcome = await opts.wipeRemote();
      remoteAvailable = !!outcome?.available;
      remoteWiped = !!outcome?.success;
      remoteError = outcome?.error || '';
    } catch (err) {
      remoteAvailable = true;
      remoteWiped = false;
      remoteError = err instanceof Error ? err.message : String(err);
    }
  }

  opts.reloadToFreshEntry?.();

  let message: string;
  if (!remoteAvailable) {
    message = '已完成本地彻底清档（当前为纯本地环境），已重置为第 1 关新手号';
  } else if (remoteWiped) {
    message = '已完成本地 + 云端彻底清档，已重置为第 1 关新手号！';
  } else {
    message = remoteError
      ? `本地已彻底清档，但云端清除失败（${remoteError}）`
      : '本地已彻底清档，但云端清除失败，请联网后重试清档';
  }

  return {
    ok: !remoteAvailable || remoteWiped,
    localCleared: true,
    remoteAvailable,
    remoteWiped,
    error: remoteError || undefined,
    message,
  };
}
