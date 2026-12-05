using System;
using UnityEngine;

namespace Gp.PublishSdk
{
    /// <summary>
    /// 统一本地主备双槽防坏档持久化器：
    /// - 写入主槽前先将上一份 JSON 校验通过的快照轮转至备份槽（_bak）；
    /// - 读取主槽若发现空值或 JSON 损坏，自动无缝回退至备份槽，杜绝进程强杀/磁盘半写导致玩家清档。
    /// </summary>
    public static class LocalDualSlotStore
    {
        public static string ReadWithBackupFallback(
            IPublishStorage storage,
            string primaryKey,
            string backupKey,
            Func<string, bool> validator = null)
        {
            storage = storage ?? PlayerPrefsPublishStorage.Default;
            validator = validator ?? PublishJson.IsValidJsonObject;

            string primary = storage.GetString(primaryKey);
            if (!string.IsNullOrWhiteSpace(primary))
            {
                if (validator(primary)) return primary;
                Debug.LogWarning($"[PublishSdk.Save] 主存档槽({primaryKey})校验失败，自动回退备份槽({backupKey})");
            }

            if (!string.IsNullOrEmpty(backupKey))
            {
                string backup = storage.GetString(backupKey);
                if (!string.IsNullOrWhiteSpace(backup) && validator(backup))
                {
                    return backup;
                }
            }
            return null;
        }

        public static void WriteWithBackupRotation(
            IPublishStorage storage,
            string primaryKey,
            string backupKey,
            string value,
            Func<string, bool> validator = null)
        {
            storage = storage ?? PlayerPrefsPublishStorage.Default;
            validator = validator ?? PublishJson.IsValidJsonObject;

            if (!string.IsNullOrEmpty(backupKey))
            {
                string prev = storage.GetString(primaryKey);
                if (!string.IsNullOrWhiteSpace(prev) && validator(prev))
                {
                    storage.SetString(backupKey, prev);
                }
            }
            storage.SetString(primaryKey, value);
        }

        public static void RemoveBoth(IPublishStorage storage, string primaryKey, string backupKey)
        {
            storage = storage ?? PlayerPrefsPublishStorage.Default;
            if (!string.IsNullOrEmpty(primaryKey)) storage.Remove(primaryKey);
            if (!string.IsNullOrEmpty(backupKey)) storage.Remove(backupKey);
        }
    }
}
