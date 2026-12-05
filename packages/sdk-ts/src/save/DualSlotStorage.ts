import type { PublishStorageAdapter } from '../types';

export function isValidJsonObject(raw: string | null | undefined): boolean {
  if (!raw || typeof raw !== 'string') return false;
  const t = raw.trim();
  if (t.length < 2 || !t.startsWith('{') || !t.endsWith('}')) return false;
  try {
    const parsed = JSON.parse(t);
    return parsed !== null && typeof parsed === 'object' && !Array.isArray(parsed);
  } catch {
    return false;
  }
}

/**
 * 统一本地主备双槽防坏档持久化器（主槽写前先轮转合法旧档至 `_bak`，主槽损坏自动无缝回退）。
 */
export const DualSlotStorage = {
  readWithBackupFallback(
    storage: PublishStorageAdapter,
    primaryKey: string,
    backupKey: string,
    validator: (raw: string) => boolean = isValidJsonObject,
  ): string | null {
    const primary = storage.get(primaryKey);
    if (primary && validator(primary)) return primary;
    const backup = storage.get(backupKey);
    if (backup && validator(backup)) return backup;
    return null;
  },

  writeWithBackupRotation(
    storage: PublishStorageAdapter,
    primaryKey: string,
    backupKey: string,
    value: string,
    validator: (raw: string) => boolean = isValidJsonObject,
  ): void {
    const prev = storage.get(primaryKey);
    if (prev && validator(prev)) {
      storage.set(backupKey, prev);
    }
    storage.set(primaryKey, value);
  },

  removeBoth(storage: PublishStorageAdapter, primaryKey: string, backupKey: string): void {
    storage.remove?.(primaryKey);
    storage.remove?.(backupKey);
  },
};
