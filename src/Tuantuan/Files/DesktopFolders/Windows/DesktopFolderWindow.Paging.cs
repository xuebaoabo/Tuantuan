using System.Windows.Input;

namespace Tuantuan.Files;

public partial class DesktopFolderWindow
{
    private const int PreviewWheelDeltaPerPage = 120;
    private int _previewWheelDelta;

    private void InitializePreviewPaging()
    {
        FolderStack.PreviewMouseWheel += (_, e) =>
        {
            if (_service is null || IsClosed || _isExecuting || _isDragging || _node is null || _total <= PageSize) return;
            e.Handled = true;
            if (e.Delta == 0) return;
            if (Math.Sign(_previewWheelDelta) != Math.Sign(e.Delta)) _previewWheelDelta = 0;
            _previewWheelDelta = (int)Math.Clamp((long)_previewWheelDelta + e.Delta, -1200, 1200);
            int pages = _previewWheelDelta / PreviewWheelDeltaPerPage;
            _previewWheelDelta %= PreviewWheelDeltaPerPage;
            if (pages != 0) ChangePreviewPage(-pages);
        };
        FolderStack.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (Key.PageUp or Key.PageDown) || _service is null || _isExecuting || _isDragging || IsClosed) return;
            e.Handled = true;
            _previewWheelDelta = 0;
            ChangePreviewPage(e.Key == Key.PageDown ? 1 : -1);
        };
        FolderStack.MouseLeave += (_, _) => _previewWheelDelta = 0;
    }

    private void ChangePreviewPage(int offset)
    {
        int nextPage = Math.Clamp(_page + offset, 0, Math.Max(0, (_total - 1) / PageSize));
        if (nextPage == _page) return;
        _page = nextPage;
        RefreshFolder();
    }
}
