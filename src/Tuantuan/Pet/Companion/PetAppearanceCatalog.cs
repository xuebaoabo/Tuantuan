using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Media.Imaging;

namespace Tuantuan.Pet;

/// <summary>管理内置及本机导入形象；只接受 PNG 与声明式动作清单，不加载外部代码或 XAML。</summary>
internal sealed class PetAppearanceCatalog
{
    internal const string DefaultId = "default";
    internal const string BlueFatFishId = "blue-fat-fish";
    internal const string SilverDragonId = "silver-dragon";
    private const int MaximumManifestBytes = 1024 * 1024;
    private const int MaximumImageBytes = 16 * 1024 * 1024;
    private const int MaximumPackageBytes = 64 * 1024 * 1024;
    private const int MaximumFrameFiles = 256;
    private const int MaximumFrameEntries = 4096;
    private const int MaximumImageDimension = 4096;
    private const int MaximumStates = 64;
    private const int MaximumStateNameLength = 80;
    private const int MaximumDisplayNameLength = 60;
    private static readonly JsonSerializerOptions ManifestOptions = new() { PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
    private readonly string _appearanceDirectory;
    private readonly Dictionary<string, PetAppearance> _appearanceDictionary = new(StringComparer.Ordinal);

    /// <summary>加载已知内置包并扫描本机导入形象一次；损坏的可选包不影响默认团团。</summary>
    public PetAppearanceCatalog(string dataDirectory, string? builtInAssetDirectory = null)
    {
        _appearanceDirectory = Path.Combine(Path.GetFullPath(dataDirectory), "PetAppearances");
        string defaultDirectory = Path.GetFullPath(builtInAssetDirectory ?? Path.Combine(AppContext.BaseDirectory, "Resources", "Pet"));
        string[] defaultStateArray = ["idle"];
        try { defaultStateArray = ReadManifest(defaultDirectory).Keys.ToArray(); }
        catch (Exception exception) when (IsAssetException(exception))
        {
            Trace.TraceWarning("Tuantuan default appearance manifest failed: {0}", exception.Message);
        }
        _appearanceDictionary.Add(DefaultId, new(DefaultId, "团团", defaultDirectory, Path.Combine(defaultDirectory, "idle.png"), defaultStateArray));
        LoadBuiltInAppearance(BlueFatFishId, "蓝色大肥鱼", Path.Combine(defaultDirectory, "BlueFatFish"));
        LoadBuiltInAppearance(SilverDragonId, "银龙", Path.Combine(defaultDirectory, "SilverDragon"));
        LoadAppearances();
    }

    /// <summary>返回默认团团及通过校验的内置、导入形象，不重新扫描磁盘。</summary>
    public IReadOnlyList<PetAppearance> List() => _appearanceDictionary.Values.ToArray();

    /// <summary>未知或启动时失效的标识回退到默认团团。</summary>
    public PetAppearance Resolve(string? id) => id is not null && _appearanceDictionary.TryGetValue(id, out PetAppearance? appearance)
        ? appearance : _appearanceDictionary[DefaultId];

    /// <summary>用户切换前重新校验所选形象资源；不在普通位置或大小保存时调用。</summary>
    public void ValidateAppearance(string? id)
    {
        if (id is null || id == DefaultId) return;
        if (!_appearanceDictionary.TryGetValue(id, out PetAppearance? appearance))
            throw new InvalidDataException("该形象已失效，请重新导入或选择默认团团。");
        Dictionary<string, PetAnimator.PetAnimation> animationDictionary = ReadManifest(appearance.AssetDirectory);
        ValidateFrames(appearance.AssetDirectory, animationDictionary);
        _appearanceDictionary[id] = CreateAppearance(id, appearance.Name, appearance.AssetDirectory, animationDictionary);
    }

    /// <summary>验证并复制静态 PNG 或 manifest.json 动作包；失败时不改变可选列表。</summary>
    public PetAppearance Import(string selectedFile)
    {
        string sourcePath = Path.GetFullPath(selectedFile);
        bool isPng = string.Equals(Path.GetExtension(sourcePath), ".png", StringComparison.OrdinalIgnoreCase);
        if (!isPng && !string.Equals(Path.GetFileName(sourcePath), "manifest.json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择 PNG 图片或动作包中的 manifest.json。");
        string sourceDirectory = Path.GetDirectoryName(sourcePath)!;
        Dictionary<string, PetAnimator.PetAnimation> animationDictionary = isPng
            ? new() { ["idle"] = new() { Frames = [new(Path.GetFileName(sourcePath), 4000)], Loop = false } }
            : ReadManifest(sourceDirectory);
        Dictionary<string, string> framePathDictionary = ValidateFrames(sourceDirectory, animationDictionary);
        string name = isPng ? Path.GetFileNameWithoutExtension(sourcePath) : new DirectoryInfo(sourceDirectory).Name;
        if (!isPng)
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(sourcePath));
            if (document.RootElement.TryGetProperty("character", out JsonElement character) && character.ValueKind == JsonValueKind.String)
                name = character.GetString() ?? name;
        }
        name = NormalizeName(name);
        string id = Guid.NewGuid().ToString("N");
        string targetDirectory = Path.Combine(_appearanceDirectory, id);
        Directory.CreateDirectory(targetDirectory);
        try
        {
            foreach ((string relativePath, string framePath) in framePathDictionary)
            {
                string destination = Path.Combine(targetDirectory, relativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(framePath, destination);
            }
            File.WriteAllText(Path.Combine(targetDirectory, "manifest.json"), JsonSerializer.Serialize(new { version = 1, character = name, states = animationDictionary }, ManifestOptions));
            // 从副本再次校验，避免源文件在校验与复制之间变更后进入可选列表。
            ValidateFrames(targetDirectory, animationDictionary);
            PetAppearance appearance = CreateAppearance(id, name, targetDirectory, animationDictionary);
            _appearanceDictionary.Add(id, appearance);
            return appearance;
        }
        catch
        {
            // 仅清理本次生成且已经确认位于形象目录中的 GUID 子目录。
            string targetPrefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_appearanceDirectory)) + Path.DirectorySeparatorChar;
            if (Path.GetFullPath(targetDirectory).StartsWith(targetPrefix, StringComparison.OrdinalIgnoreCase))
                Directory.Delete(targetDirectory, true);
            throw;
        }
    }

    #region 清单和资源校验

    private void LoadBuiltInAppearance(string id, string name, string assetDirectory)
    {
        try
        {
            Dictionary<string, PetAnimator.PetAnimation> animationDictionary = ReadManifest(assetDirectory);
            ValidateFrames(assetDirectory, animationDictionary);
            _appearanceDictionary.Add(id, CreateAppearance(id, name, assetDirectory, animationDictionary));
        }
        catch (Exception exception) when (IsAssetException(exception))
        {
            Trace.TraceWarning("Tuantuan built-in appearance skipped ({0}): {1}", id, exception.Message);
        }
    }

    private void LoadAppearances()
    {
        try
        {
            if (!Directory.Exists(_appearanceDirectory)) return;
            foreach (string directory in Directory.EnumerateDirectories(_appearanceDirectory))
            {
                string id = Path.GetFileName(directory);
                if (!Guid.TryParseExact(id, "N", out _) || (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) continue;
                try
                {
                    Dictionary<string, PetAnimator.PetAnimation> animationDictionary = ReadManifest(directory);
                    ValidateFrames(directory, animationDictionary);
                    using JsonDocument document = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "manifest.json")));
                    string name = document.RootElement.TryGetProperty("character", out JsonElement character) && character.ValueKind == JsonValueKind.String
                        ? NormalizeName(character.GetString()) : "导入形象";
                    _appearanceDictionary.Add(id, CreateAppearance(id, name, directory, animationDictionary));
                }
                catch (Exception exception) when (IsAssetException(exception))
                {
                    Trace.TraceWarning("Tuantuan imported appearance skipped ({0}): {1}", id, exception.Message);
                }
            }
        }
        catch (Exception exception) when (IsAssetException(exception))
        {
            Trace.TraceWarning("Tuantuan appearance catalog failed: {0}", exception.Message);
        }
    }

    private static Dictionary<string, PetAnimator.PetAnimation> ReadManifest(string directory)
    {
        string manifestPath = Path.Combine(directory, "manifest.json");
        if (new FileInfo(manifestPath).Length > MaximumManifestBytes) throw new InvalidDataException("动作清单不能超过 1 MB。");
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(manifestPath));
        if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("states", out JsonElement states))
            throw new InvalidDataException("动作清单缺少 states。");
        Dictionary<string, PetAnimator.PetAnimation>? animationDictionary = JsonSerializer.Deserialize<Dictionary<string, PetAnimator.PetAnimation>>(states.GetRawText(), ManifestOptions);
        if (animationDictionary is null || !animationDictionary.ContainsKey("idle") || animationDictionary.Count > MaximumStates)
            throw new InvalidDataException("动作包必须包含 idle 待机动作，且最多包含 64 个动作。");
        int frameEntries = 0;
        foreach ((string state, PetAnimator.PetAnimation animation) in animationDictionary)
        {
            if (string.IsNullOrWhiteSpace(state) || state.Length > MaximumStateNameLength || animation is null || animation.Frames is null || animation.Frames.Length == 0)
                throw new InvalidDataException("动作清单包含空动作或无效名称。");
            frameEntries += animation.Frames.Length;
            if (frameEntries > MaximumFrameEntries || animation.Frames.Any(frame => frame is null || string.IsNullOrWhiteSpace(frame.File)))
                throw new InvalidDataException("动作清单包含无效帧或帧数超过限制。");
        }
        return animationDictionary;
    }

    private static Dictionary<string, string> ValidateFrames(string directory, Dictionary<string, PetAnimator.PetAnimation> animationDictionary)
    {
        var framePathDictionary = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string rootPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        if ((File.GetAttributes(rootPath) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("形象目录不能是符号链接或目录联接。");
        long totalBytes = 0;
        foreach (PetAnimator.PetFrame frame in animationDictionary.Values.SelectMany(animation => animation.Frames))
        {
            string relativePath = frame.File.Replace('/', Path.DirectorySeparatorChar);
            if (framePathDictionary.ContainsKey(relativePath)) continue;
            string[] segmentArray = relativePath.Split(Path.DirectorySeparatorChar);
            if (Path.IsPathRooted(frame.File) || segmentArray.Any(segment => segment is "." or ".." || string.IsNullOrWhiteSpace(segment) || segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                || !string.Equals(Path.GetExtension(frame.File), ".png", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("动作帧必须是形象目录中的 PNG 相对路径。");
            string framePath = Path.GetFullPath(Path.Combine(rootPath, frame.File));
            if (!framePath.StartsWith(rootPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("动作帧不能引用形象目录之外的文件。");
            string currentPath = rootPath;
            foreach (string segment in segmentArray)
            {
                currentPath = Path.Combine(currentPath, segment);
                if ((File.GetAttributes(currentPath) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("动作包不能包含符号链接或目录联接。");
            }
            long length = new FileInfo(framePath).Length;
            totalBytes += length;
            if (length > MaximumImageBytes || totalBytes > MaximumPackageBytes || framePathDictionary.Count >= MaximumFrameFiles)
                throw new InvalidDataException("每帧最多 16 MB，动作包最多 64 MB、256 张图片。");
            ValidatePng(framePath);
            framePathDictionary.Add(relativePath, framePath);
        }
        return framePathDictionary;
    }

    private static void ValidatePng(string path)
    {
        using FileStream stream = File.OpenRead(path);
        byte[] headerArray = new byte[24];
        stream.ReadExactly(headerArray);
        ReadOnlySpan<byte> signature = [137, 80, 78, 71, 13, 10, 26, 10];
        if (!headerArray.AsSpan(0, 8).SequenceEqual(signature) || !headerArray.AsSpan(12, 4).SequenceEqual("IHDR"u8))
            throw new InvalidDataException("形象文件不是有效的 PNG 图片。");
        uint width = BinaryPrimitives.ReadUInt32BigEndian(headerArray.AsSpan(16, 4));
        uint height = BinaryPrimitives.ReadUInt32BigEndian(headerArray.AsSpan(20, 4));
        if (width == 0 || height == 0 || width > MaximumImageDimension || height > MaximumImageDimension)
            throw new InvalidDataException("形象图片的宽和高必须在 1–4096 像素内。");
        stream.Position = 0;
        var decoder = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        BitmapFrame frame = decoder.Frames[0];
        if (frame.PixelWidth <= 0 || frame.PixelHeight <= 0 || frame.PixelWidth > MaximumImageDimension || frame.PixelHeight > MaximumImageDimension)
            throw new InvalidDataException("形象图片的宽和高必须在 1–4096 像素内。");
        // 强制解码每行，保证损坏的压缩数据在应用前就被拒绝。
        int stride = checked((frame.PixelWidth * frame.Format.BitsPerPixel + 7) / 8);
        byte[] pixelArray = new byte[stride];
        for (int row = 0; row < frame.PixelHeight; row++) frame.CopyPixels(new Int32Rect(0, row, frame.PixelWidth, 1), pixelArray, stride, 0);
    }

    private static PetAppearance CreateAppearance(string id, string name, string directory, Dictionary<string, PetAnimator.PetAnimation> animationDictionary) =>
        new(id, name, directory, Path.Combine(directory, animationDictionary["idle"].Frames[0].File), animationDictionary.Keys.ToArray());

    private static string NormalizeName(string? name)
    {
        string displayName = new((name ?? "").Where(character => !char.IsControl(character)).Take(MaximumDisplayNameLength).ToArray());
        return string.IsNullOrWhiteSpace(displayName) ? "导入形象" : displayName.Trim();
    }

    private static bool IsAssetException(Exception exception) => exception is
        IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException or
        FormatException or JsonException or COMException or System.Security.SecurityException;

    #endregion
}

/// <summary>独立于系统配色的形象信息；动作名称与预览均来自经过校验的本机副本。</summary>
internal sealed record PetAppearance(string Id, string Name, string AssetDirectory, string PreviewPath, IReadOnlyList<string> States);
