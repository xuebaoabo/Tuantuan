using System.IO.Enumeration;

namespace Tuantuan.Files;

/// <summary>目录授权统一按规范绝对路径、层级、排除模式和链接边界判断。</summary>
internal static class FilePathPolicy
{
    internal static bool IsWithinLocation(string path, FileLocation location, bool isDirectory = false)
    {
        if (!IsPathWithin(path, location.Path)) return false;
        string relative = Path.GetRelativePath(location.Path, path);
        if (!location.IncludeSubdirectories && relative != "." && relative.Contains(Path.DirectorySeparatorChar)) return false;
        return !MatchesPatterns(relative, location.ExcludePatterns);
    }

    internal static bool IsPathWithin(string path, string root)
    {
        string fullPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
        string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
        return fullPath.Equals(fullRoot, StringComparison.OrdinalIgnoreCase)
            || fullPath.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool MatchesPatterns(string relativePath, IEnumerable<string> patterns) => patterns.Any(pattern =>
        FileSystemName.MatchesSimpleExpression(pattern.Replace('/', '\\'), relativePath.Replace('/', '\\'), true)
        || relativePath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part => FileSystemName.MatchesSimpleExpression(pattern, part, true)));

    internal static bool HasReparsePoint(string path)
    {
        string fullPath = Path.GetFullPath(path);
        if (File.Exists(fullPath) && (File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) != 0) return true;
        for (DirectoryInfo? directory = new(Directory.Exists(fullPath) ? fullPath : Path.GetDirectoryName(fullPath)!);
             directory is not null; directory = directory.Parent)
            if (directory.Exists && (directory.Attributes & FileAttributes.ReparsePoint) != 0) return true;
        return false;
    }

    internal static bool IsProtectedForAutomatic(string path, string dataDirectory)
    {
        string[] protectedRootArray = [Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), AppContext.BaseDirectory, dataDirectory];
        if (protectedRootArray.Any(root => root.Length > 0 && IsPathWithin(path, root))) return true;
        string[] partArray = path.ToLowerInvariant().Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return partArray.Any(part => part is ".git" or ".svn" or "node_modules" or "bin" or "obj" or "venv" or ".venv")
            || Path.GetExtension(path).ToLowerInvariant() is ".safetensors" or ".gguf" or ".onnx" or ".pt" or ".pth";
    }
}
