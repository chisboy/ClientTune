using System.Text;

namespace ClientTune.Core;

/// <summary>字节数的统一人类可读格式，命令行与界面共用，避免重复实现。</summary>
public static class SizeFormatter
{
    private static readonly string[] Units = { "KB", "MB", "GB", "TB" };

    public static string Format(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        double v = bytes;
        int u = -1;
        do { v /= 1024; u++; } while (v >= 1024 && u < Units.Length - 1);
        return $"{v:0.##} {Units[u]}";
    }
}

/// <summary>小文件原子写入：同目录临时文件 + 覆盖改名；失败时清理临时文件。</summary>
public static class AtomicFile
{
    public static void WriteAllText(string path, string content)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string tmp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(tmp, content, new UTF8Encoding(false));
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch (Exception) { }
            throw;
        }
    }
}
