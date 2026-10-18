namespace Tuantuan.UpdateSite;

/// <summary>发布与静态资源的只读文件访问，拒绝文件及祖先目录中的重解析点。</summary>
internal static class SafeFileAccess
{
    /// <summary>打开大小受限的普通文件；不存在或不安全时返回 null。返回流由调用方释放。</summary>
    internal static FileStream? OpenRead(string filePath, long maximumSize)
    {
        var file = new FileInfo(filePath);
        if (!file.Exists || file.Length > maximumSize ||
            (file.Attributes & FileAttributes.Directory) != 0 || !HasNoReparsePoints(filePath))
        {
            return null;
        }

        var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        try
        {
            if (stream.Length <= maximumSize && HasNoReparsePoints(filePath))
            {
                return stream;
            }
        }
        catch
        {
            stream.Dispose();
            throw;
        }

        stream.Dispose();
        return null;
    }

    internal static bool HasNoReparsePoints(string path)
    {
        string? currentPath = Path.GetFullPath(path);
        while (currentPath is not null)
        {
            if ((File.GetAttributes(currentPath) & FileAttributes.ReparsePoint) != 0)
            {
                return false;
            }

            currentPath = Path.GetDirectoryName(currentPath);
        }

        return true;
    }
}
