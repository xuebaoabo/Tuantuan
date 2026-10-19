using System.Diagnostics;
using System.Security.Cryptography;
using System.Windows;
using Tuantuan.Desktop;
using Tuantuan.Features;
using Tuantuan.Home;
using Tuantuan.HomeLink;

namespace Tuantuan;

public partial class App
{
    private HomePipeServer? _homePipeServer;
    private HomeFeatureService? _homeFeatures;
    private Process? _homeProcess;
    private bool _homeReady;
    private bool _homeFocused;
    private bool _restorePetAfterHome;
    private bool _homeReturnRequested;
    private string _homeCharacterId = "";
    private Task? _homeStopTask;
    private bool _homeExitAfterValidation;

    /// <summary>从真实 Tuantuan 启动受管理家园。握手就绪前保留桌面角色，启动凭据只通过子进程环境传递。</summary>
    private void OpenHome()
    {
        if (_homeProcess is { HasExited: false })
        {
            _tray?.ShowMessage("家园正在运行", "请从任务栏切换到家园窗口。");
            return;
        }
        try
        {
            string executable = Path.Combine(AppContext.BaseDirectory, "Home", "Tuantuan.Home.exe");
            string[] args = Environment.GetCommandLineArgs();
            string? explicitExecutable = GetArgument(args, "--home-executable");
            if (!string.IsNullOrEmpty(explicitExecutable)) executable = Path.GetFullPath(explicitExecutable);
            if (!File.Exists(executable)) throw new FileNotFoundException("当前发布目录没有 Home\\Tuantuan.Home.exe，请使用完整家园联动包。");
            StopHomeConnection();
            _homeCharacterId = _store.GetSetting("home.character-id", "");
            if (!Guid.TryParseExact(_homeCharacterId, "N", out _))
            {
                _homeCharacterId = Guid.NewGuid().ToString("N");
                _store.SetSetting("home.character-id", _homeCharacterId);
            }
            _speech ??= new SpeechService();
            _homeFeatures = new HomeFeatureService(_store, GetHomeChat, GetHomeTranslation, _speech, OpenFeature, () => _settings, Dispatcher);
            string pipeName = "Tuantuan.Home.v1." + Guid.NewGuid().ToString("N");
            string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            _homePipeServer = new HomePipeServer(pipeName, token, Dispatcher, HandleHomeRequestAsync);
            _homePipeServer.Disconnected += OnHomeDisconnected;
            _homePipeServer.StartListening();
            var start = new ProcessStartInfo(executable) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(executable)! };
            start.ArgumentList.Add("--home-managed");
            start.Environment["TUANTUAN_HOME_PIPE"] = pipeName;
            start.Environment["TUANTUAN_HOME_TOKEN"] = token;
            start.Environment["TUANTUAN_HOME_HOST_PID"] = Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string? testDirectory = GetArgument(args, "--home-world-dir");
            if (AppDataDirectory.IsDevelopment) testDirectory ??= Path.Combine(_store.DataDirectory, "home");
            _homeExitAfterValidation = testDirectory != null && args.Contains("--home-feature-validation", StringComparer.Ordinal);
            if (testDirectory != null)
            {
                string ordinaryData = Path.GetFullPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tuantuan"));
                if (string.Equals(Path.TrimEndingDirectorySeparator(_store.DataDirectory), ordinaryData, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("隔离联调必须同时使用 --data-dir 指定测试数据库。");
                Directory.CreateDirectory(Path.GetFullPath(testDirectory));
                start.ArgumentList.Add("--home-test-dir"); start.ArgumentList.Add(Path.GetFullPath(testDirectory));
                start.ArgumentList.Add("-logFile"); start.ArgumentList.Add(Path.Combine(Path.GetFullPath(testDirectory), "player.log"));
                if (args.Contains("--home-feature-validation", StringComparer.Ordinal)) start.ArgumentList.Add("--home-feature-validation");
            }
            _restorePetAfterHome = _pet?.IsVisible == true;
            _homeReady = false; _homeFocused = false;
            _homeReturnRequested = false;
            _homeProcess = Process.Start(start) ?? throw new InvalidOperationException("未能启动家园程序。");
            Process launched = _homeProcess;
            launched.EnableRaisingEvents = true;
            launched.Exited += (_, _) => Dispatcher.BeginInvoke(() =>
            {
                if (!ReferenceEquals(_homeProcess, launched)) return;
                int exitCode = launched.ExitCode;
                OnHomeDisconnected();
                StopHomeConnection();
                launched.Dispose(); _homeProcess = null;
                if (_homeExitAfterValidation) Shutdown(exitCode);
            });
        }
        catch (Exception exception)
        {
            StopHomeConnection();
            ShowError(exception, "打开家园");
        }
    }

    private ChatWindow GetHomeChat()
    {
        OpenFeature("chat", null, false);
        return (ChatWindow)_windowDictionary["chat"];
    }

    private TranslationWindow GetHomeTranslation()
    {
        OpenFeature("translation", null, false);
        return (TranslationWindow)_windowDictionary["translation"];
    }

    private async Task<HomeReply> HandleHomeRequestAsync(HomeRequest request)
    {
        if (_isExiting || _isRestoring || _homeFeatures == null)
            return new HomeReply { Code = "Unavailable", Message = "Tuantuan 正在退出或恢复数据，家园操作已暂停。" };
        if (request.Operation == "home.ready")
        {
            if (request.Status != _settings.PetAppearanceId)
                return new HomeReply { Code = "AppearanceMismatch", Message = "家园角色资源与当前 Tuantuan 形象不一致，请在形象设置中选择可用三维形象。" };
            _homeReady = true;
            _homeFocused = true;
            _homeReturnRequested = false;
            CloseRadialMenu();
            _notification?.Close(); _welcome?.Close();
            _pet?.Hide();
            UpdateAiUsageVisibility();
            return new HomeReply { Ok = true, CharacterId = _homeCharacterId, AppearanceId = _settings.PetAppearanceId, Message = "已进入家园。" };
        }
        if (request.Operation == "home.return")
        {
            OnHomeDisconnected();
            return new HomeReply { Ok = true, Message = "家园已交还桌面呈现。" };
        }
        if (request.Operation == "ping") _homeFocused = request.Flag;
        HomeReply reply = await _homeFeatures.HandleRequestAsync(request);
        if (request.Operation is "ping" or "host.state")
        {
            reply.CharacterId = _homeCharacterId;
            reply.DesktopPetVisible = _pet?.IsVisible == true;
            if (_homeReturnRequested) reply.Code = "ReturnToDesktop";
        }
        return reply;
    }

    private void OnHomeDisconnected()
    {
        _homeFeatures?.CancelOwnedOperations();
        bool wasReady = _homeReady;
        _homeReady = false; _homeFocused = false;
        if (!_isExiting && wasReady && _restorePetAfterHome)
        {
            ShowPet();
            ShowDueReminders(_store.LoadPendingOccurrences(DateTimeOffset.UtcNow));
        }
    }

    private void StopHomeConnection()
    {
        HomePipeServer? server = _homePipeServer;
        _homePipeServer = null;
        if (server != null)
        {
            server.Disconnected -= OnHomeDisconnected;
            _homeStopTask = server.DisposeAsync().AsTask();
            _ = _homeStopTask.ContinueWith(task => System.Diagnostics.Trace.TraceError("Home pipe shutdown: {0}", task.Exception?.GetType().Name),
                TaskContinuationOptions.OnlyOnFaulted);
        }
        _homeFeatures?.Dispose(); _homeFeatures = null;
        _homeReady = false; _homeFocused = false;
    }

    private static void ValidateHomeTestArguments(string[] args, string dataDirectory)
    {
        if (!args.Contains("--home-feature-validation", StringComparer.Ordinal)) return;
        string ordinary = Path.GetFullPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tuantuan"));
        if (string.IsNullOrEmpty(GetArgument(args, "--data-dir")) || string.IsNullOrEmpty(GetArgument(args, "--home-world-dir")) ||
            dataDirectory.Equals(ordinary, StringComparison.OrdinalIgnoreCase) || dataDirectory.StartsWith(ordinary + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("家园联调必须指定隔离 --data-dir 和 --home-world-dir，拒绝使用日常用户数据。");
    }
}
