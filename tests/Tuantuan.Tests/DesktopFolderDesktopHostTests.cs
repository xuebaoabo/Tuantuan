using Tuantuan.Files;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>只使用假 HWND 和可注入边界，绝不连接测试机器上的 Explorer。</summary>
public sealed class DesktopFolderDesktopHostTests
{
    [Fact]
    public void Constructor_DoesNotObtainHandleOrAccessDesktop()
    {
        var native = new FakeDesktopNative();
        int handleReadCount = 0;
        var host = new DesktopFolderDesktopHost(() => { handleReadCount++; return FakeDesktopNative.Widget; }, native);

        Assert.False(host.IsAttached);
        Assert.Equal(0, handleReadCount);
        Assert.Equal(0, native.ReadCount);
        Assert.Empty(native.WriteList);
    }

    [Fact]
    public void TryAttach_UsesChildStyleAndScreenToDesktopCoordinatesWithoutMutatingExplorer()
    {
        var native = new FakeDesktopNative { DesktopOrigin = new(-1920, 40) };
        var host = CreateHost(native);

        Assert.True(host.TryAttach(out string? error));

        Assert.Null(error);
        Assert.True(host.IsAttached);
        Assert.True(host.IsHealthy);
        Assert.Equal(FakeDesktopNative.DesktopView, native.Parent);
        Assert.NotEqual(0, native.Style & DesktopFolderDesktopHost.ChildStyle);
        Assert.Equal(0, native.Style & DesktopFolderDesktopHost.PopupStyle);
        Assert.NotEqual(0, native.ExtendedStyle & 0x00080000); // Existing layered rendering survives.
        Assert.NotEqual(0, native.ExtendedStyle & DesktopFolderDesktopHost.NoActivateStyle);
        Assert.Equal(0, native.ExtendedStyle & DesktopFolderDesktopHost.AppWindowStyle);
        Assert.Equal(new DesktopFolderNativePoint(1800, 160), native.LastPosition);
        Assert.Equal(new DesktopFolderNativeBounds(-120, 200, 360, 410), native.Bounds);
        Assert.All(native.WriteList, write => Assert.Equal(FakeDesktopNative.Widget, write.Handle));
        Assert.Equal(new[] { "style", "extended", "parent", "position" }, native.WriteList.Select(write => write.Operation));
    }

    [Fact]
    public void TryAttach_DpiMismatchPerformsNoWrites()
    {
        var native = new FakeDesktopNative { IsDpiMatch = false };
        var host = CreateHost(native);

        Assert.False(host.TryAttach(out string? error));

        Assert.Contains("DPI", error);
        Assert.False(host.IsAttached);
        Assert.Empty(native.WriteList);
    }

    [Theory]
    [InlineData(false, true, "窗口")]
    [InlineData(true, false, "桌面")]
    public void TryAttach_MissingWindowOrUnverifiedDesktopPerformsNoWrites(bool owned, bool verifiedDesktop, string reason)
    {
        var native = new FakeDesktopNative { IsWidgetAlive = owned, IsDesktopValid = verifiedDesktop };
        var host = CreateHost(native);

        Assert.False(host.TryAttach(out string? error));

        Assert.Contains(reason, error);
        Assert.False(host.IsAttached);
        Assert.Empty(native.WriteList);
    }

    [Fact]
    public void TryAttach_MappingFailureDoesNotChangeWindow()
    {
        var native = new FakeDesktopNative { CanMapPoint = false };
        var host = CreateHost(native);

        Assert.False(host.TryAttach(out string? error));

        Assert.Equal("fake mapping failure", error);
        Assert.False(host.IsAttached);
        Assert.Empty(native.WriteList);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void TryAttach_PartialFailureRestoresStylesParentAndScreenBounds(int failedWrite)
    {
        var native = new FakeDesktopNative { FailWriteNumber = failedWrite };
        int originalStyle = native.Style;
        int originalExtendedStyle = native.ExtendedStyle;
        DesktopFolderNativeBounds originalBounds = native.Bounds;
        var host = CreateHost(native);

        Assert.False(host.TryAttach(out string? error));

        Assert.Contains("fake write failure", error);
        Assert.False(host.IsAttached);
        Assert.Equal(IntPtr.Zero, native.Parent);
        Assert.Equal(originalStyle, native.Style);
        Assert.Equal(originalExtendedStyle, native.ExtendedStyle);
        Assert.Equal(originalBounds, native.Bounds);
        Assert.All(native.WriteList, write => Assert.Equal(FakeDesktopNative.Widget, write.Handle));
    }

    [Fact]
    public void TryAttach_ExistingHealthyAttachmentOnlyRaisesOwnChildWithoutMovingOrResizing()
    {
        var native = new FakeDesktopNative();
        var host = CreateHost(native);
        Assert.True(host.TryAttach(out _));
        DesktopFolderNativeBounds originalBounds = native.Bounds;
        native.WriteList.Clear();

        Assert.True(host.TryAttach(out _));

        Assert.Equal("position", Assert.Single(native.WriteList).Operation);
        Assert.Equal(originalBounds, native.Bounds);
        Assert.Equal((uint)0x13, native.LastPositionFlags);
        Assert.Equal(IntPtr.Zero, native.LastInsertAfter);
    }

    [Fact]
    public void TryDetach_RestoresHiddenWpfOwnerAndOriginalStyleAtDraggedPosition()
    {
        var native = new FakeDesktopNative { Parent = FakeDesktopNative.HiddenOwner };
        int originalStyle = native.Style;
        int originalExtendedStyle = native.ExtendedStyle;
        var host = CreateHost(native);
        Assert.True(host.TryAttach(out _));
        Assert.True(host.TryMoveToScreenPosition(-1600, 260, out _));

        Assert.True(host.TryDetach(out string? error));

        Assert.Null(error);
        Assert.False(host.IsAttached);
        Assert.False(host.IsHealthy);
        Assert.Equal(FakeDesktopNative.HiddenOwner, native.Parent);
        Assert.Equal(originalStyle, native.Style);
        Assert.Equal(originalExtendedStyle, native.ExtendedStyle);
        Assert.Equal(new DesktopFolderNativeBounds(-1600, 260, 360, 410), native.Bounds);
    }

    [Fact]
    public void TryDetach_FailureRemainsRetryableInsteadOfClaimingFloatingMode()
    {
        var native = new FakeDesktopNative();
        var host = CreateHost(native);
        Assert.True(host.TryAttach(out _));
        native.FailWriteNumber = native.WriteCount + 1;

        Assert.False(host.TryDetach(out string? error));
        Assert.Contains("fake write failure", error);
        Assert.True(host.IsAttached);
        Assert.True(host.TryDetach(out _));
        Assert.False(host.IsAttached);
    }

    [Fact]
    public void TryDetach_AttachedBeforeShowRetainsCurrentVisibilityAndEnabledState()
    {
        var native = new FakeDesktopNative { Style = DesktopFolderDesktopHost.PopupStyle };
        var host = CreateHost(native);
        Assert.True(host.TryAttach(out _));
        native.Style |= 0x10000000 | 0x08000000; // WPF later shows the widget and disables it during a modal operation.

        Assert.True(host.TryDetach(out _));

        Assert.NotEqual(0, native.Style & 0x10000000);
        Assert.NotEqual(0, native.Style & 0x08000000);
        Assert.NotEqual(0, native.Style & DesktopFolderDesktopHost.PopupStyle);
        Assert.Equal(0, native.Style & DesktopFolderDesktopHost.ChildStyle);
    }

    [Fact]
    public void ExplorerRestart_DestroyedChildIsUnhealthyAndCleanupNeverWritesDeadHandle()
    {
        var native = new FakeDesktopNative();
        var host = CreateHost(native);
        Assert.True(host.TryAttach(out _));
        native.IsDesktopValid = false;
        native.IsWidgetAlive = false;
        native.WriteList.Clear();

        Assert.False(host.IsHealthy);
        Assert.False(host.HasUsableHandle);
        Assert.False(host.TryGetScreenBounds(out _));
        Assert.True(host.TryDetach(out _));
        Assert.False(host.IsAttached);
        Assert.Empty(native.WriteList);
    }

    [Fact]
    public void IsHealthy_ChangedParentDpiOrStyleIsDetected()
    {
        var native = new FakeDesktopNative();
        var host = CreateHost(native);
        Assert.True(host.TryAttach(out _));
        native.Parent = IntPtr.Zero;
        Assert.False(host.IsHealthy);
        native.Parent = FakeDesktopNative.DesktopView;
        native.IsDpiMatch = false;
        Assert.False(host.IsHealthy);
        native.IsDpiMatch = true;
        native.Style = DesktopFolderDesktopHost.PopupStyle;
        Assert.False(host.IsHealthy);
        Assert.True(host.TryAttach(out _));
        Assert.True(host.IsHealthy);
    }

    [Fact]
    public void TryMoveToScreenPosition_UsesPhysicalCoordinatesAndRejectsLostParent()
    {
        var native = new FakeDesktopNative { DesktopOrigin = new(-1920, -180) };
        var host = CreateHost(native);
        Assert.True(host.TryAttach(out _));

        Assert.True(host.TryMoveToScreenPosition(-1800, -80, out _));
        Assert.Equal(new DesktopFolderNativePoint(120, 100), native.LastPosition);
        Assert.True(host.TryGetScreenBounds(out DesktopFolderNativeBounds bounds));
        Assert.Equal(new DesktopFolderNativeBounds(-1800, -80, 360, 410), bounds);
        Assert.True(host.TryGetCursorPosition(out DesktopFolderNativePoint cursor));
        Assert.Equal(native.Cursor, cursor);
        native.IsDesktopValid = false;
        int writesBefore = native.WriteCount;

        Assert.False(host.TryMoveToScreenPosition(10, 20, out _));
        Assert.Equal(writesBefore, native.WriteCount);
    }

    [Fact]
    public void TryMoveToScreenPosition_FloatingWindowUsesScreenCoordinatesAndPreservesZOrder()
    {
        var native = new FakeDesktopNative();
        var host = CreateHost(native);

        Assert.True(host.TryMoveToScreenPosition(-520, 120, out _));

        Assert.Equal(new DesktopFolderNativePoint(-520, 120), native.LastPosition);
        Assert.Equal(new DesktopFolderNativeBounds(-520, 120, 360, 410), native.Bounds);
        Assert.NotEqual(0u, native.LastPositionFlags & 0x0004);
        Assert.Equal(0, native.MapCount);
    }

    private static DesktopFolderDesktopHost CreateHost(FakeDesktopNative native) => new(() => FakeDesktopNative.Widget, native);

    private sealed class FakeDesktopNative : IDesktopFolderNative
    {
        internal static readonly IntPtr Widget = new(1);
        internal static readonly IntPtr DesktopView = new(20);
        internal static readonly IntPtr HiddenOwner = new(30);
        internal bool IsWidgetAlive { get; set; } = true;
        internal bool IsDesktopValid { get; set; } = true;
        internal bool IsDpiMatch { get; set; } = true;
        internal bool CanMapPoint { get; set; } = true;
        internal int FailWriteNumber { get; set; }
        internal int ReadCount { get; private set; }
        internal int WriteCount { get; private set; }
        internal int MapCount { get; private set; }
        internal IntPtr Parent { get; set; }
        internal int Style { get; set; } = DesktopFolderDesktopHost.PopupStyle | 0x10000000;
        internal int ExtendedStyle { get; set; } = 0x00080000 | DesktopFolderDesktopHost.AppWindowStyle;
        internal DesktopFolderNativeBounds Bounds { get; set; } = new(-120, 200, 360, 410);
        internal DesktopFolderNativePoint DesktopOrigin { get; set; } = new(-1920, 0);
        internal DesktopFolderNativePoint Cursor { get; } = new(-1800, 120);
        internal DesktopFolderNativePoint LastPosition { get; private set; }
        internal IntPtr LastInsertAfter { get; private set; }
        internal uint LastPositionFlags { get; private set; }
        internal List<(string Operation, IntPtr Handle)> WriteList { get; } = [];

        public IntPtr FindDesktopView() { ReadCount++; return DesktopView; }
        public bool IsOwnedWindow(IntPtr handle) { ReadCount++; return handle == HiddenOwner || (handle == Widget && IsWidgetAlive); }
        public bool IsDesktopView(IntPtr handle) { ReadCount++; return handle == DesktopView && IsDesktopValid; }
        public IntPtr GetParent(IntPtr handle) { ReadCount++; Assert.Equal(Widget, handle); return Parent; }
        public bool HaveMatchingDpiContexts(IntPtr first, IntPtr second) { ReadCount++; return IsDpiMatch; }

        public bool TryGetStyles(IntPtr handle, out int style, out int extendedStyle)
        {
            ReadCount++;
            style = Style;
            extendedStyle = ExtendedStyle;
            return true;
        }

        public bool TryGetScreenBounds(IntPtr handle, out DesktopFolderNativeBounds bounds)
        {
            ReadCount++;
            bounds = Bounds;
            return IsWidgetAlive;
        }

        public bool TryGetCursorPosition(out DesktopFolderNativePoint point) { ReadCount++; point = Cursor; return true; }

        public bool TryMapScreenPoint(IntPtr parent, ref int left, ref int top, out string? error)
        {
            ReadCount++;
            MapCount++;
            error = CanMapPoint ? null : "fake mapping failure";
            if (!CanMapPoint) return false;
            Assert.Equal(DesktopView, parent);
            left -= DesktopOrigin.X;
            top -= DesktopOrigin.Y;
            return true;
        }

        public bool TrySetStyle(IntPtr handle, int index, int value, out string? error)
        {
            string operation = index == DesktopFolderDesktopHost.StyleIndex ? "style" : "extended";
            if (!BeginWrite(operation, handle, out error)) return false;
            if (index == DesktopFolderDesktopHost.StyleIndex) Style = value;
            else ExtendedStyle = value;
            return true;
        }

        public bool TrySetParent(IntPtr handle, IntPtr parent, out string? error)
        {
            if (!BeginWrite("parent", handle, out error)) return false;
            Parent = parent;
            return true;
        }

        public bool TryPosition(IntPtr handle, IntPtr insertAfter, int left, int top, int width, int height, uint flags, out string? error)
        {
            if (!BeginWrite("position", handle, out error)) return false;
            LastPosition = new(left, top);
            LastInsertAfter = insertAfter;
            LastPositionFlags = flags;
            if ((flags & 0x0002) == 0)
            {
                int screenLeft = Parent == DesktopView ? left + DesktopOrigin.X : left;
                int screenTop = Parent == DesktopView ? top + DesktopOrigin.Y : top;
                Bounds = Bounds with { Left = screenLeft, Top = screenTop };
            }
            if ((flags & 0x0001) == 0) Bounds = Bounds with { Width = width, Height = height };
            return true;
        }

        private bool BeginWrite(string operation, IntPtr handle, out string? error)
        {
            WriteCount++;
            WriteList.Add((operation, handle));
            Assert.Equal(Widget, handle);
            error = WriteCount == FailWriteNumber ? "fake write failure" : null;
            return error is null;
        }
    }
}
