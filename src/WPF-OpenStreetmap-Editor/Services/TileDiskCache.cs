using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace WPF_OpenStreetmap_Editor.Services;

/// <summary>磁盘瓦片缓存维护：按文件过期时间和总字节数进行 LRU 清理</summary>
public static class TileDiskCache {
    public const long DefaultMaxBytes = 1024L * 1024 * 1024;    // 默认 1GB
    public static readonly TimeSpan DefaultMaxAge = TimeSpan.FromDays(30); // 默认 30 天过期
    private static readonly TimeSpan MaintenanceInterval = TimeSpan.FromMinutes(10); // 两次维护最小间隔
    private static long _nextMaintenanceUtcTicks; // 下次维护时间（用于限频）

    /// <summary>计划维护：至少间隔 10 分钟才执行一次，后台异步执行 Trim</summary>
    public static void ScheduleMaintenance(string cacheRoot) {
        ScheduleMaintenance(cacheRoot, DefaultMaxBytes, DefaultMaxAge);
    }

    public static void ScheduleMaintenance(string cacheRoot, long maxBytes, TimeSpan maxAge, bool force = false) {
        var now = DateTime.UtcNow;
        var nextTicks = Volatile.Read(ref _nextMaintenanceUtcTicks);
        if (!force && now.Ticks < nextTicks) return;

        var updatedTicks = now.Add(MaintenanceInterval).Ticks;
        if (!force &&
            Interlocked.CompareExchange(ref _nextMaintenanceUtcTicks, updatedTicks, nextTicks) != nextTicks) {
            return;
        }
        if (force) {
            Volatile.Write(ref _nextMaintenanceUtcTicks, updatedTicks);
        }

        _ = Task.Run(() => Trim(cacheRoot, maxBytes, maxAge, now));
    }

    /// <summary>
    /// 清理缓存：1) 删除超过 maxAge 的文件；2) 按最后写入时间从旧到新删除，
    /// 直到总字节小于 maxBytes；3) 清理空目录。
    /// </summary>
    public static void Trim(string cacheRoot, long maxBytes, TimeSpan maxAge, DateTime? nowUtc = null) {
        if (maxBytes < 0) throw new ArgumentOutOfRangeException(nameof(maxBytes));
        if (maxAge < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(maxAge));
        if (!Directory.Exists(cacheRoot)) return;

        try {
            var cutoff = (nowUtc ?? DateTime.UtcNow) - maxAge;
            var files = EnumerateFiles(cacheRoot);
            var remainingFiles = new List<CachedFile>(files.Count);
            long totalBytes = 0;
            foreach (var file in files) {
                if (file.LastWriteTimeUtc < cutoff && TryDelete(file.Path)) continue;

                remainingFiles.Add(file);
                totalBytes = checked(totalBytes + file.Length);
            }

            foreach (var file in remainingFiles.OrderBy(static file => file.LastWriteTimeUtc)) {
                if (totalBytes <= maxBytes) break;
                if (!TryDelete(file.Path)) continue;

                totalBytes -= file.Length;
            }

            RemoveEmptyDirectories(cacheRoot);
        } catch (Exception ex) {
            Logger.Error("Failed to trim tile cache", ex);
        }
    }

    private static List<CachedFile> EnumerateFiles(string cacheRoot) {
        var options = new EnumerationOptions {
            IgnoreInaccessible = true,
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        };
        var files = new List<CachedFile>();
        foreach (var path in Directory.EnumerateFiles(cacheRoot, "*", options)) {
            var info = new FileInfo(path);
            try {
                files.Add(new CachedFile(path, info.Length, info.LastWriteTimeUtc));
            } catch (FileNotFoundException) {
                // Tile files may be removed while maintenance snapshots the cache.
            } catch (DirectoryNotFoundException) {
                // A parent directory may be removed by concurrent cache maintenance.
            }
        }

        return files;
    }

    private readonly record struct CachedFile(string Path, long Length, DateTime LastWriteTimeUtc);

    private static bool TryDelete(string path) {
        try {
            File.Delete(path);
            return true;
        } catch {
            return false;
        }
    }

    private static void RemoveEmptyDirectories(string cacheRoot) {
        var options = new EnumerationOptions {
            IgnoreInaccessible = true,
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        };
        foreach (var directory in Directory.EnumerateDirectories(cacheRoot, "*", options)
                     .OrderByDescending(static path => path.Length)) {
            try {
                if (!Directory.EnumerateFileSystemEntries(directory).Any()) {
                    Directory.Delete(directory);
                }
            } catch {
            }
        }
    }
}
