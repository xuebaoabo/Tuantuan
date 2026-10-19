namespace Tuantuan.Desktop;

/// <summary>隔离源码运行与正式发布的数据目录，在打开数据库前阻止开发版使用正式数据。</summary>
internal static class AppDataDirectory
{
    internal const string DevelopmentMarkerFileName = "Tuantuan.development";

    internal static bool IsDevelopment
    {
        get
        {
#if DEBUG
            return true;
#else
            // 源码 Release 输出也带标记；正式 publish 不复制该文件。
            return File.Exists(Path.Combine(AppContext.BaseDirectory, DevelopmentMarkerFileName));
#endif
        }
    }

    internal static string Resolve(string? explicitDirectory) => Resolve(explicitDirectory,
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), IsDevelopment);

    internal static string Resolve(string? explicitDirectory, string localDirectory, bool isDevelopment)
    {
        string directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(explicitDirectory
            ?? Path.Combine(localDirectory, isDevelopment ? "Tuantuan.Development" : "Tuantuan")));
        string productionDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(localDirectory, "Tuantuan")));
        if (isDevelopment && (string.Equals(directory, productionDirectory, StringComparison.OrdinalIgnoreCase)
            || directory.StartsWith(productionDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("开发调试版不能使用安装版的数据目录或其子目录，请使用独立的数据目录。");
        return directory;
    }
}
