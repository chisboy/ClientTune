namespace ClientTune.Infrastructure.Tuning;

/// <summary>文件属性读写的最小抽象；生产实现仅调用 File.GetAttributes/SetAttributes，不读写文件内容。</summary>
public interface IFileAttributeStore
{
    bool Exists(string path);
    FileAttributes GetAttributes(string path);
    void SetAttributes(string path, FileAttributes attributes);
}

/// <summary>Windows 真实文件属性实现。SetAttributes 保留原有其他属性位，仅由服务叠加 ReadOnly。</summary>
public sealed class WindowsFileAttributeStore : IFileAttributeStore
{
    public bool Exists(string path) => File.Exists(path);
    public FileAttributes GetAttributes(string path) => File.GetAttributes(path);
    public void SetAttributes(string path, FileAttributes attributes) => File.SetAttributes(path, attributes);
}
