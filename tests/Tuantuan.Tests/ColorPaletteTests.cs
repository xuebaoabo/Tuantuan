using System.Windows.Media;
using Tuantuan.Features;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>验证调色盘的 HSV 换算与程序同步通知边界。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class ColorPaletteTests(HiddenWpfHost host)
{
    [Theory]
    [InlineData(0, 1, 1, "#FF0000")]
    [InlineData(60, 1, 1, "#FFFF00")]
    [InlineData(120, 1, 1, "#00FF00")]
    [InlineData(180, 1, 1, "#00FFFF")]
    [InlineData(240, 1, 1, "#0000FF")]
    [InlineData(300, 1, 1, "#FF00FF")]
    [InlineData(360, 1, 1, "#FF0000")]
    [InlineData(210, 0, 1, "#FFFFFF")]
    [InlineData(210, 0, 0.5, "#808080")]
    [InlineData(210, 1, 0, "#000000")]
    public void FromHsv_PrimaryColorsAndGrayscale_ConvertsToExpectedRgb(double hue, double saturation, double value, string expectedHex)
    {
        Color expected = (Color)ColorConverter.ConvertFromString(expectedHex);

        Assert.Equal(expected, ColorPalette.FromHsv(hue, saturation, value));
    }

    [Theory]
    [InlineData("#000000")]
    [InlineData("#FFFFFF")]
    [InlineData("#808080")]
    [InlineData("#FF0000")]
    [InlineData("#00FF00")]
    [InlineData("#0000FF")]
    [InlineData("#E4F2EB")]
    [InlineData("#251104")]
    [InlineData("#ABC123")]
    public void ToHsv_RgbRoundTrip_PreservesColor(string hex)
    {
        Color original = (Color)ColorConverter.ConvertFromString(hex);

        (double hue, double saturation, double value) = ColorPalette.ToHsv(original);

        Assert.InRange(hue, 0, 360);
        Assert.InRange(saturation, 0, 1);
        Assert.InRange(value, 0, 1);
        Assert.Equal(original, ColorPalette.FromHsv(hue, saturation, value));
    }

    [Fact]
    public void SelectedColor_ProgrammaticSynchronization_DoesNotNotifyUserChange()
    {
        host.Run(() =>
        {
            var palette = new ColorPalette();
            var changeList = new List<Color>();
            palette.ColorChanged += changeList.Add;
            Color[] colorArray = [Colors.Red, Colors.Black, Colors.Gray, Colors.White, Color.FromRgb(171, 193, 35)];

            foreach (Color color in colorArray)
            {
                palette.SelectedColor = color;
                Assert.Equal(color, palette.SelectedColor);
            }

            Assert.Empty(changeList);
        });
    }
}
