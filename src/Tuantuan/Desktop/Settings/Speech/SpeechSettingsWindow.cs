using Tuantuan.AI;
using Tuantuan.Data;
using Tuantuan.Features;

namespace Tuantuan.Desktop;

/// <summary>独立宿主兼容现有调用；应用内入口由统一设置窗口承载相同的语音编辑器。</summary>
internal sealed class SpeechSettingsWindow : CardWindow
{
    internal SpeechSettingsWindow(DataStore store, Func<IReadOnlyList<WindowsSpeechVoice>>? getWindowsVoices = null)
        : base("语音设置", "", "#F7F8F4", 480, 680)
    {
        SettingsEditor.ApplyTheme(this);
        Editor = new SpeechSettingsView(store, SetStatus, message => ShowSuccess(message), getWindowsVoices: getWindowsVoices);
        var layout = new SpeechSettingsWindowLayout();
        layout.EditorHost.Content = Editor;
        Body.Children.Add(layout);
        Closed += (_, _) => Editor.Dispose();
    }

    internal SpeechSettingsView Editor { get; }
}
