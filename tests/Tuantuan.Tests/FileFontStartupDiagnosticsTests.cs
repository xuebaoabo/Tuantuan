using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Tuantuan.Files;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>两个场景应分别在新测试进程中运行；只诊断包内字体，不创建窗口或修改系统字体。</summary>
[Collection("Hidden WPF draft lifecycle")]
[Trait("Category", "PerformanceDiagnostic")]
public sealed class FileFontStartupDiagnosticsTests(HiddenWpfHost host)
{
    [Fact]
    public void DesignFont_ColdProcess_RecordsFirstTextMeasureCosts()
    {
        var measurementList = new List<object>();
        MeasureTextFaces(measurementList);
        SaveMeasurements("cold", new { TextMeasurements = measurementList });
    }

    [Fact]
    public async Task DesignFont_PreloadedGlyphFacesOnBackgroundThread_RecordsFirstTextMeasureCosts()
    {
        int uiThreadId = 0;
        host.Run(() => uiThreadId = Environment.CurrentManagedThreadId);
        // GlyphTypeface 不是 DispatcherObject。每份实例只由后台创建和读取，不把 WPF 控件传到后台。
        Assert.False(typeof(DispatcherObject).IsAssignableFrom(typeof(GlyphTypeface)));
        var preloadTimer = Stopwatch.StartNew();
        List<object> preloadMeasurementList = await Task.Run(() => PreloadGlyphFaces(uiThreadId));
        double preloadMs = preloadTimer.Elapsed.TotalMilliseconds;
        var measurementList = new List<object>();
        MeasureTextFaces(measurementList);
        SaveMeasurements("prewarmed", new
        {
            PreloadMs = preloadMs,
            PreloadMeasurements = preloadMeasurementList,
            TextMeasurements = measurementList
        });
    }

    private void MeasureTextFaces(List<object> measurementList)
    {
        host.Run(() =>
        {
            var familyTimer = Stopwatch.StartNew();
            FontFamily family = FileUi.DesignFont;
            measurementList.Add(new { Operation = "FileUi.DesignFont", ElapsedMs = familyTimer.Elapsed.TotalMilliseconds });
            foreach ((string name, FontWeight weight) in new[]
            {
                ("Regular", FontWeights.Normal), ("Medium", FontWeights.Medium),
                ("SemiBold", FontWeights.SemiBold), ("Bold", FontWeights.Bold)
            })
            {
                foreach ((string language, string text) in new[]
                {
                    ("English", "Tuantuan Workspace · Document preview 2026"),
                    ("Chinese", "团团文件管理 · 工作文档与设备协议 · 图片及收纳集合"),
                    ("Symbols", "🐾 📁 ⚡ ✓ ☆ ★ ⊞ ⇄ …")
                })
                {
                    var constructionTimer = Stopwatch.StartNew();
                    var textBlock = new TextBlock
                    {
                        Text = text, FontFamily = family, FontWeight = weight, FontSize = 14,
                        TextWrapping = TextWrapping.NoWrap
                    };
                    double constructorMs = constructionTimer.Elapsed.TotalMilliseconds;
                    var measureTimer = Stopwatch.StartNew();
                    textBlock.Measure(new Size(1000, 100));
                    double firstMeasureMs = measureTimer.Elapsed.TotalMilliseconds;
                    Assert.True(textBlock.DesiredSize.Width > 0 && textBlock.DesiredSize.Height > 0);
                    textBlock.InvalidateMeasure();
                    measureTimer.Restart();
                    textBlock.Measure(new Size(1000, 100));
                    measurementList.Add(new
                    {
                        Weight = name, Language = language,
                        ConstructorMs = constructorMs, FirstMeasureMs = firstMeasureMs,
                        RepeatMeasureMs = measureTimer.Elapsed.TotalMilliseconds,
                        Width = textBlock.DesiredSize.Width, Height = textBlock.DesiredSize.Height
                    });
                }
            }
            Assert.Empty(Application.Current.Windows.Cast<Window>());
        });
    }

    private static List<object> PreloadGlyphFaces(int uiThreadId)
    {
        Assert.NotEqual(uiThreadId, Environment.CurrentManagedThreadId);
        var measurementList = new List<object>();
        foreach (string fileName in new[]
        {
            "PlusJakartaSans-Medium.ttf", "PlusJakartaSans-SemiBold.ttf", "PlusJakartaSans-Bold.ttf",
            "NotoSansSC-Regular.ttf", "NotoSansSC-Medium.ttf", "NotoSansSC-SemiBold.ttf", "NotoSansSC-Bold.ttf"
        })
        {
            var timer = Stopwatch.StartNew();
            var glyphFace = new GlyphTypeface(new Uri("pack://application:,,,/Tuantuan;component/Resources/Files/Fonts/" + fileName));
            int character = fileName.StartsWith("Noto", StringComparison.Ordinal) ? '团' : 'A';
            Assert.True(glyphFace.CharacterToGlyphMap.TryGetValue(character, out ushort glyphIndex));
            double advance = glyphFace.AdvanceWidths[glyphIndex];
            Assert.True(advance > 0);
            measurementList.Add(new
            {
                FontFile = fileName, ElapsedMs = timer.Elapsed.TotalMilliseconds,
                GlyphIndex = glyphIndex, Advance = advance, Height = glyphFace.Height,
                ThreadId = Environment.CurrentManagedThreadId
            });
        }
        return measurementList;
    }

    private static void SaveMeasurements(string scenario, object measurements)
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Tuantuan.slnx"))) directory = directory.Parent;
        Assert.NotNull(directory);
        string outputPath = Path.Combine(directory.FullName, "artifacts", "folder-intake-build", "font-open-" + scenario + ".json");
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        File.WriteAllText(outputPath, JsonSerializer.Serialize(measurements, new JsonSerializerOptions { WriteIndented = true }));
    }
}
