using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using IOPath = System.IO.Path;

namespace MultiCards.Services;

/// <summary>一个工程的会话状态：路径 + 上次看到的视口（缩放与平移）。</summary>
public sealed class SessionProjectState
{
    public string Path { get; set; } = "";
    public double Zoom { get; set; } = 1;
    public double OffsetX { get; set; } = 60;
    public double OffsetY { get; set; } = 60;
}

/// <summary>
/// 会话快照（data\session.json）：打开着哪些工程、哪个在前台、各自的视口，以及上次是否正常退出。
/// 正常关窗时写 <see cref="CleanExit"/>=true；启动时读到 false 就说明上次是崩掉或被强杀的，
/// 这时可以把工程和视口原样恢复回来。
/// </summary>
public sealed class SessionState
{
    public List<SessionProjectState> Projects { get; set; } = new();
    public string? Active { get; set; }
    public bool CleanExit { get; set; } = true;
    public string SavedAt { get; set; } = "";

    public static string FilePath => IOPath.Combine(AppPaths.Data, "session.json");

    /// <summary>上次是不是异常退出（有工程记录、且没写 clean 标记）。派生属性，不进 json。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool WasUncleanExit =>
        !CleanExit && Projects.Any(p => !string.IsNullOrWhiteSpace(p.Path) && File.Exists(p.Path));

    public static SessionState? Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            var json = File.ReadAllText(FilePath);
            if (string.IsNullOrWhiteSpace(json)) return null;
            return JsonSerializer.Deserialize<SessionState>(json);
        }
        catch (Exception ex)
        {
            Log.Warn("读取会话快照失败：" + ex.Message);
            return null;
        }
    }

    /// <summary>先写临时文件再替换，避免写到一半断电留下半个 json。</summary>
    public static void Save(SessionState state)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Data);
            state.SavedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

            var json = JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true });
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, json);

            if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null);
            else File.Move(tmp, FilePath);
        }
        catch (Exception ex)
        {
            Log.Warn("写会话快照失败：" + ex.Message);
        }
    }
}

/// <summary>
/// 工程库的每日快照：每天第一次打开某个工程时留一份 data\backups\&lt;名字&gt;-yyyyMMdd.db，
/// 万一库被写坏（断电、磁盘故障、误操作），还有最近几天可以回退。
/// </summary>
public static class ProjectBackup
{
    public static string Folder => IOPath.Combine(AppPaths.Data, "backups");

    public static string SnapshotPathFor(string dbPath)
    {
        var name = IOPath.GetFileNameWithoutExtension(dbPath);
        foreach (var bad in IOPath.GetInvalidFileNameChars()) name = name.Replace(bad, '_');
        return IOPath.Combine(Folder, $"{name}-{DateTime.Now:yyyyMMdd}.db");
    }

    /// <summary>只在今天的快照还不存在时做一次，顺带清理过老的快照。</summary>
    public static bool TryDailySnapshot(Data.Database db)
    {
        try
        {
            var target = SnapshotPathFor(db.FilePath);
            if (File.Exists(target)) return false;

            Directory.CreateDirectory(Folder);
            db.BackupTo(target);
            Prune();
            Log.Write($"工程快照已生成：{target}");
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("生成工程快照失败：" + ex.Message);
            return false;
        }
    }

    /// <summary>保留最近 7 天、最多 14 个快照文件。</summary>
    private static void Prune(int keepDays = 7, int maxFiles = 14)
    {
        try
        {
            var files = new DirectoryInfo(Folder).GetFiles("*.db")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ToList();

            var cutoff = DateTime.UtcNow.AddDays(-keepDays);
            for (var i = 0; i < files.Count; i++)
            {
                if (i >= maxFiles || files[i].LastWriteTimeUtc < cutoff)
                {
                    try { files[i].Delete(); } catch { /* 忽略 */ }
                }
            }
        }
        catch
        {
            // 清理失败不影响主流程
        }
    }
}