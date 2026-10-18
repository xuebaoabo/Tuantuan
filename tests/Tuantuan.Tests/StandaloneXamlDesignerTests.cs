using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using Tuantuan.Desktop;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>隔离应用资源与业务构造器，验证独立 XAML 声明具备设计时外观；不替代 Visual Studio 设计器验收。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class StandaloneXamlDesignerTests(HiddenWpfHost host)
{
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace Design = "http://schemas.microsoft.com/expression/blend/2008";
    private static readonly XNamespace Compatibility = "http://schemas.openxmlformats.org/markup-compatibility/2006";
    private static readonly HashSet<string> DesignAttributeNameSet =
        ["Background", "Foreground", "FontFamily", "FontSize", "Text", "Content", "Visibility", "IsExpanded",
         "HorizontalContentAlignment", "VerticalContentAlignment", "ItemsSource", "SelectedIndex", "MinHeight", "Stroke", "Cards"];
    private static readonly HashSet<string> EventAttributeNameSet =
        ["Click", "Loaded", "Unloaded", "TextChanged", "SelectionChanged", "Checked", "Unchecked", "Closing", "Closed", "Opened",
         "MouseDown", "MouseUp", "MouseMove", "MouseLeftButtonDown", "MouseLeftButtonUp", "PreviewMouseDown", "PreviewMouseDoubleClick", "KeyDown", "SizeChanged"];

    [Theory]
    [InlineData("Tuantuan.Desktop.AppUpdateLayout", "CheckButton", "SettingsPrimaryButton", "#FF587C65")]
    [InlineData("Tuantuan.Features.NotesView", "NewButton", "PrimaryButton", "#FFEDF7FF")]
    [InlineData("Tuantuan.Files.Views.FileFiltersView", "Extension", null, "#FFFFFFFF")]
    public void LoadStandaloneSource_WithoutAppResourcesOrCodeBehind_RendersOpaqueStyledControls(
        string typeName, string controlName, string? styleKey, string expectedBackground)
    {
        host.Run(() => WithEmptyApplicationResources(() =>
        {
            int windowCount = Application.Current.Windows.Count;
            UserControl view = Assert.IsType<UserControl>(LoadStandaloneSource(typeName));
            MeasureView(view);

            SolidColorBrush background = Assert.IsType<SolidColorBrush>(view.Background);
            Assert.Equal(byte.MaxValue, background.Color.A);
            Assert.True(background.Color.R > 180 && background.Color.G > 180 && background.Color.B > 180,
                "独立布局必须有不透明浅色画布，不能透出设计器的黑色底板。");
            Control control = Assert.IsAssignableFrom<Control>(view.FindName(controlName));
            object expectedStyle = styleKey is null ? view.FindResource(control.GetType()) : view.FindResource(styleKey);
            Assert.Same(expectedStyle, control.Style);
            Assert.NotNull(control.Template);
            Assert.Equal(expectedBackground, Assert.IsType<SolidColorBrush>(control.Background).Color.ToString());
            Assert.Contains(VisualDescendants(control).OfType<Border>(), border => border.CornerRadius.TopLeft > 0);
            Assert.Equal(windowCount, Application.Current.Windows.Count);
            Assert.Empty(Application.Current.Resources.MergedDictionaries);
            Assert.Empty(Application.Current.Resources);
            if (typeName == "Tuantuan.Desktop.AppUpdateLayout")
                Assert.Equal("当前版本 · 1.0.6", Assert.IsType<TextBlock>(view.FindName("Version")).Text);

            WriteIsolatedPreview(view, typeName[(typeName.LastIndexOf('.') + 1)..]);
        }));
    }

    public static IEnumerable<object[]> InterfaceTypeNames() => GetInterfaceSources()
        .Select(source => new object[] { source.ClassName });

    [Theory]
    [MemberData(nameof(InterfaceTypeNames))]
    public void LoadStandaloneSource_EveryInterfaceAfterReorganization_LoadsWithoutShowingWindow(string typeName)
    {
        host.Run(() => WithEmptyApplicationResources(() =>
        {
            HashSet<Window> existingWindowSet = Application.Current.Windows.Cast<Window>().ToHashSet();
            Control? view = null;
            try
            {
                view = LoadStandaloneSource(typeName);
                Assert.True(double.IsFinite(view.Width) && view.Width > 0, $"{typeName} 缺少有效设计宽度。");
                SolidColorBrush background = Assert.IsType<SolidColorBrush>(view.Background);
                Assert.Equal(byte.MaxValue, background.Color.A);
                Assert.NotNull(view.Foreground);

                // Window 从不 Show；测量其内容即可验证布局，最后关闭以移除 Application.Windows 登记。
                FrameworkElement surface = view is Window window
                    ? Assert.IsAssignableFrom<FrameworkElement>(window.Content) : view;
                double height = double.IsFinite(view.Height) ? view.Height : double.PositiveInfinity;
                surface.Measure(new Size(view.Width, height));
                surface.Arrange(new Rect(0, 0, view.Width, double.IsFinite(height) ? height : surface.DesiredSize.Height));
                surface.UpdateLayout();
                Assert.True(surface.ActualWidth > 0 && surface.ActualHeight > 0, $"{typeName} 设计内容未形成有效布局。");

                XElement sourceRoot = XDocument.Load(FindInterfaceSource(typeName)).Root!;
                if (sourceRoot.Attribute(Design + "DataContext") is not null) Assert.NotNull(view.DataContext);
                foreach (XElement element in sourceRoot.Descendants())
                {
                    string? name = (string?)element.Attribute(Xaml + "Name");
                    if (name is not null && element.Attribute("Style") is not null
                        && view.FindName(name) is FrameworkElement styledElement)
                        Assert.True(styledElement.Style is not null, $"{typeName}.{name} 的样式资源未加载。");
                    if (element.Name == Design + "ContentControl.Content"
                        && element.Parent?.Attribute(Xaml + "Name") is XAttribute hostName)
                        Assert.NotNull(Assert.IsType<ContentControl>(view.FindName(hostName.Value)).Content);
                }
                if (view is Window hiddenWindow) Assert.False(hiddenWindow.IsVisible);
                Assert.Empty(Application.Current.Resources.MergedDictionaries);
                Assert.Empty(Application.Current.Resources);
            }
            finally
            {
                // 解析器在构造 Window 后也可能失败，仍清理本次测试创建的窗口登记。
                foreach (Window createdWindow in Application.Current.Windows.Cast<Window>()
                             .Where(window => !existingWindowSet.Contains(window)).ToArray())
                    createdWindow.Close();
            }
            Assert.Equal(existingWindowSet.Count, Application.Current.Windows.Count);
        }));
    }

    [Fact]
    public void AllInterfaceSources_DeclareOpaqueDesignerCanvas_WithoutRequiringHostWindow()
    {
        string sourceDirectory = Path.Combine(FindWorkspaceRoot(), "src", "Tuantuan");
        string[] interfacePathArray = GetInterfaceSources().Select(source => source.Path).ToArray();
        Assert.NotEmpty(interfacePathArray);
        foreach (string path in interfacePathArray)
        {
            XElement root = XDocument.Load(path).Root!;
            string? background = (string?)root.Attribute(Design + "Background");
            Assert.True(background is not null, $"{Path.GetRelativePath(sourceDirectory, path)} 缺少独立设计器画布背景。");
            var brush = Assert.IsType<SolidColorBrush>(new BrushConverter().ConvertFromInvariantString(background!));
            Assert.Equal(byte.MaxValue, brush.Color.A);
            Assert.True(root.Attribute(Design + "DesignWidth") is not null || root.Attribute("Width") is not null,
                $"{Path.GetRelativePath(sourceDirectory, path)} 需要设计宽度；高度可由内容自适应。");
        }
    }

    [Fact]
    public void AllXamlSources_AfterReorganization_KeepLocalDictionariesAndCodeBehindResolvable()
    {
        string sourceDirectory = Path.Combine(FindWorkspaceRoot(), "src", "Tuantuan");
        foreach (string path in GetXamlSourcePaths())
        {
            XElement root = XDocument.Load(path).Root!;
            if (root.Attribute(Xaml + "Class") is not null)
                Assert.True(File.Exists(path + ".cs") || File.Exists(Path.ChangeExtension(path, ".cs")),
                    $"{Path.GetRelativePath(sourceDirectory, path)} 缺少同目录的后台代码文件。");

            foreach (XElement dictionary in root.DescendantsAndSelf().Where(element => element.Name.LocalName == "ResourceDictionary"))
            {
                string? reference = (string?)dictionary.Attribute("Source");
                if (reference is null) continue;
                const string applicationPrefix = "pack://application:,,,";
                if (reference.StartsWith(applicationPrefix, StringComparison.OrdinalIgnoreCase)) reference = reference[applicationPrefix.Length..];
                const string assemblyPrefix = "/Tuantuan;component/";
                string targetPath;
                if (reference.StartsWith(assemblyPrefix, StringComparison.OrdinalIgnoreCase))
                    targetPath = Path.Combine(sourceDirectory, reference[assemblyPrefix.Length..]);
                else if (reference.Contains(";component/", StringComparison.OrdinalIgnoreCase)) continue;
                else targetPath = Path.Combine(Path.GetDirectoryName(path)!, reference.TrimStart('/'));
                Assert.True(File.Exists(Path.GetFullPath(targetPath)),
                    $"{Path.GetRelativePath(sourceDirectory, path)} 的资源引用不存在：{reference}");
            }
        }
    }

    [Theory]
    [InlineData("Tuantuan.Desktop.AppUpdateLayout", "CheckButton", true)]
    [InlineData("Tuantuan.Features.NotesView", "NewButton", false)]
    public void CompiledRuntimeView_ParentThemeChanges_StillInheritsWindowPalette(
        string typeName, string primaryButtonName, bool settings)
    {
        host.Run(() => WithEmptyApplicationResources(() =>
        {
            var window = new Window();
            try
            {
                window.Resources.MergedDictionaries.Add(LoadDictionary("Styles.xaml"));
                if (settings) window.Resources.MergedDictionaries.Add(LoadDictionary("SettingsStyles.xaml"));
                Type viewType = typeof(SettingsWindow).Assembly.GetType(typeName, throwOnError: true)!;
                var view = Assert.IsAssignableFrom<UserControl>(Activator.CreateInstance(viewType));
                window.Content = view;
                view.Width = 540;
                view.Height = 550;
                MeasureView(view);
                Button primaryButton = Assert.IsType<Button>(view.FindName(primaryButtonName));

                // 使用实际编译后的视图，防止设计时字典意外进入运行时并遮蔽窗口换肤资源。
                window.Resources["InkBrush"] = Brushes.WhiteSmoke;
                window.Resources["AccentBrush"] = Brushes.Coral;
                window.Resources["AccentSoftBrush"] = Brushes.DarkSlateGray;
                window.Resources["PrimaryButtonBackgroundBrush"] = Brushes.MidnightBlue;
                MeasureView(view);
                Assert.Same(Brushes.WhiteSmoke, view.FindResource("InkBrush"));
                Assert.Same(Brushes.Coral, view.FindResource("AccentBrush"));
                Assert.Same(settings ? Brushes.MidnightBlue : Brushes.DarkSlateGray, primaryButton.Background);
                if (!settings) Assert.Same(Brushes.Coral, primaryButton.Foreground);
                Assert.Null(view.Background);

                window.Resources["InkBrush"] = Brushes.DarkSlateBlue;
                window.Resources["AccentBrush"] = Brushes.Teal;
                window.Resources["AccentSoftBrush"] = Brushes.LightCyan;
                window.Resources["PrimaryButtonBackgroundBrush"] = Brushes.DarkGreen;
                MeasureView(view);
                Assert.Same(Brushes.DarkSlateBlue, view.FindResource("InkBrush"));
                Assert.Same(Brushes.Teal, view.FindResource("AccentBrush"));
                Assert.Same(settings ? Brushes.DarkGreen : Brushes.LightCyan, primaryButton.Background);
                if (!settings) Assert.Same(Brushes.Teal, primaryButton.Foreground);
                Assert.False(window.IsVisible);
            }
            finally { window.Close(); }
        }));
    }

    private static Control LoadStandaloneSource(string typeName)
    {
        string sourcePath = FindInterfaceSource(typeName);
        string relativePath = Path.GetRelativePath(Path.Combine(FindWorkspaceRoot(), "src", "Tuantuan"), sourcePath);
        XElement root = XDocument.Load(sourcePath).Root!;
        if (root.Name.LocalName == "FeatureView")
        {
            XNamespace featureNamespace = root.Name.Namespace;
            root.Name = Presentation + "UserControl";
            foreach (XElement property in root.Elements().Where(element => element.Name.Namespace == featureNamespace
                         && element.Name.LocalName.StartsWith("FeatureView.", StringComparison.Ordinal)))
                property.Name = Presentation + property.Name.LocalName.Replace("FeatureView.", "UserControl.", StringComparison.Ordinal);
        }

        // XAML Designer 的 d: 数据在此显式物化；业务 x:Class 和代码事件不会加载或执行。
        foreach (XElement element in root.DescendantsAndSelf().ToArray())
        {
            if (element.Name.Namespace == Design)
            {
                // 保留 d:Border 与 d:ContentControl.Content 等样例，不将空白布局误判为可用预览。
                element.Name = Presentation + element.Name.LocalName;
            }
            foreach (XAttribute attribute in element.Attributes().ToArray())
            {
                if (attribute.IsNamespaceDeclaration)
                {
                    continue;
                }
                if (attribute.Name.Namespace == Design)
                {
                    if (attribute.Name.LocalName == "DataContext")
                    {
                        AddDesignDataContext(element, attribute.Value);
                        attribute.Remove();
                        continue;
                    }
                    string propertyName = attribute.Name.LocalName switch
                    {
                        "DesignWidth" => "Width",
                        "DesignHeight" => "Height",
                        _ => attribute.Name.LocalName
                    };
                    Assert.True(DesignAttributeNameSet.Contains(propertyName) || propertyName is "Width" or "Height",
                        $"尚未物化设计属性 {attribute.Name}，不能静默跳过设计内容。");
                    element.SetAttributeValue(propertyName, attribute.Value);
                    attribute.Remove();
                }
                else if (attribute.Name.Namespace == Compatibility
                    || attribute.Name.Namespace == Xaml && attribute.Name.LocalName is "Class" or "ClassModifier" or "FieldModifier"
                    || attribute.Name.Namespace == XNamespace.None && EventAttributeNameSet.Contains(attribute.Name.LocalName))
                    attribute.Remove();
            }
        }

        AddAssemblyToLocalClrNamespaces(root);
        var context = new ParserContext
        {
            BaseUri = new Uri($"pack://application:,,,/Tuantuan;component/{relativePath.Replace('\\', '/')}", UriKind.Absolute)
        };
        return Assert.IsAssignableFrom<Control>(XamlReader.Parse(root.ToString(SaveOptions.DisableFormatting), context));
    }

    private static void AddAssemblyToLocalClrNamespaces(XElement root)
    {
        foreach (XElement element in root.DescendantsAndSelf())
        {
            element.Name = QualifyNamespace(element.Name.Namespace) + element.Name.LocalName;
            foreach (XAttribute attribute in element.Attributes().ToArray())
            {
                if (attribute.IsNamespaceDeclaration)
                {
                    attribute.Value = QualifyNamespace(attribute.Value).NamespaceName;
                    continue;
                }
                XNamespace qualifiedNamespace = QualifyNamespace(attribute.Name.Namespace);
                if (qualifiedNamespace == attribute.Name.Namespace) continue;
                element.SetAttributeValue(qualifiedNamespace + attribute.Name.LocalName, attribute.Value);
                attribute.Remove();
            }
        }

        static XNamespace QualifyNamespace(XNamespace sourceNamespace)
        {
            string name = sourceNamespace.NamespaceName;
            return name.StartsWith("clr-namespace:", StringComparison.Ordinal) && !name.Contains(";assembly=", StringComparison.Ordinal)
                ? name + ";assembly=Tuantuan" : sourceNamespace;
        }
    }

    private static void AddDesignDataContext(XElement element, string declaration)
    {
        const string prefix = "{d:DesignInstance Type=";
        Assert.StartsWith(prefix, declaration);
        Assert.EndsWith(", IsDesignTimeCreatable=True}", declaration);
        string qualifiedName = declaration[prefix.Length..declaration.IndexOf(',')];
        string[] namePartArray = qualifiedName.Split(':');
        Assert.Equal(2, namePartArray.Length);
        XNamespace sampleNamespace = element.GetNamespaceOfPrefix(namePartArray[0])!;
        Assert.NotNull(sampleNamespace);
        element.AddFirst(new XElement(Presentation + "FrameworkElement.DataContext", new XElement(sampleNamespace + namePartArray[1])));
    }

    private static string FindInterfaceSource(string typeName) => Assert.Single(GetInterfaceSources(), source => source.ClassName == typeName).Path;

    private static IEnumerable<(string Path, string ClassName)> GetInterfaceSources()
    {
        foreach (string path in GetXamlSourcePaths())
        {
            XElement root = XDocument.Load(path).Root!;
            string? className = (string?)root.Attribute(Xaml + "Class");
            if (className is not null && root.Name.LocalName != "Application") yield return (path, className);
        }
    }

    private static IEnumerable<string> GetXamlSourcePaths() => Directory.EnumerateFiles(
            Path.Combine(FindWorkspaceRoot(), "src", "Tuantuan"), "*.xaml", SearchOption.AllDirectories)
        .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
            && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
        .Order(StringComparer.OrdinalIgnoreCase);

    private static ResourceDictionary LoadDictionary(string filename) => new()
    {
        Source = new Uri($"/Tuantuan;component/Resources/{filename}", UriKind.Relative)
    };

    private static void WithEmptyApplicationResources(Action action)
    {
        ResourceDictionary originalResources = Application.Current.Resources;
        try
        {
            Application.Current.Resources = new ResourceDictionary();
            action();
        }
        finally { Application.Current.Resources = originalResources; }
    }

    private static void MeasureView(UserControl view)
    {
        view.Measure(new Size(view.Width, view.Height));
        view.Arrange(new Rect(0, 0, view.Width, view.Height));
        view.UpdateLayout();
    }

    private static IEnumerable<DependencyObject> VisualDescendants(DependencyObject parent)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, index);
            yield return child;
            foreach (DependencyObject descendant in VisualDescendants(child)) yield return descendant;
        }
    }

    private static void WriteIsolatedPreview(UserControl view, string filename)
    {
        var output = new StackPanel { Width = view.Width, Background = Brushes.White };
        output.Children.Add(view);
        output.Children.Add(new TextBlock
        {
            Text = "独立 XAML 源 · 空应用资源 · 未运行业务构造器\n隔离离屏验证，不是 Visual Studio 设计器截图",
            Foreground = Brushes.DarkSlateGray, Background = Brushes.WhiteSmoke,
            FontFamily = new FontFamily("Microsoft YaHei UI"), FontSize = 10, Padding = new Thickness(8), TextWrapping = TextWrapping.Wrap
        });
        output.Measure(new Size(view.Width, double.PositiveInfinity));
        output.Arrange(new Rect(new Point(), output.DesiredSize));
        output.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(output.ActualWidth), (int)Math.Ceiling(output.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(output);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        string outputDirectory = Path.Combine(FindWorkspaceRoot(), "artifacts", "designer-preview");
        Directory.CreateDirectory(outputDirectory);
        string path = Path.Combine(outputDirectory, filename + ".png");
        string pendingPath = path + "." + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture) + ".tmp";
        try
        {
            using (FileStream stream = File.Create(pendingPath)) encoder.Save(stream);
            File.Move(pendingPath, path, overwrite: true);
        }
        finally { if (File.Exists(pendingPath)) File.Delete(pendingPath); }
    }

    private static string FindWorkspaceRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Tuantuan.slnx"))) return directory.FullName;
        }
        throw new DirectoryNotFoundException("未找到项目工作目录，独立 XAML 验证未读写其他目录。");
    }
}
