using Tuantuan.AI;
using Tuantuan.Data;
using Tuantuan.Features;

namespace Tuantuan.Desktop;

/// <summary>AI 编辑器的独立宿主，实际设置入口使用统一设置页。</summary>
internal sealed class AiSettingsWindow : CardWindow
{
    internal const string SettingsKey = AiSettingsView.SettingsKey;

    internal AiSettingsWindow(DataStore store, AiClient client, Action? openSpeechSettings = null)
        : base("AI 设置", "", "#F5F4EF", 620, 610)
    {
        SettingsEditor.ApplyTheme(this);
        Editor = new AiSettingsView(store, client, SetStatus, message => ShowSuccess(message));
        var layout = new AiSettingsWindowLayout();
        layout.EditorHost.Content = Editor;
        Body.Children.Add(layout);
        Closed += (_, _) => Editor.Dispose();
    }

    internal AiSettingsView Editor { get; }
}
