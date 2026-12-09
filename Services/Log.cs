using System;
using System.IO;

namespace MultiCards.Services;

/// <summary>轻量日志：出问题时可把 %LOCALAPPDATA%\MultiCards\logs\app.log 发给开发者。</summary>
public static class Log
{
    private static readonly object Gate = new();

    public static string Directory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MultiCards", "logs");

    public static string LogFile => Path.Combine(Directory, "app.log");

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                System.IO.Directory.CreateDirectory(Directory);
                File.AppendAllText(LogFile, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // 日志失败不影响主流程
        }
    }

    public static void Error(string message, Exception? exception = null)
    {
        Write(exception == null ? message : message + Environment.NewLine + exception);
    }

    public static void Warn(string message) => Write("[警告] " + message);
}