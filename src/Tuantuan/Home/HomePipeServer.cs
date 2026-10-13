using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Tuantuan.HomeLink;

namespace Tuantuan.Home;

/// <summary>仅当前 Windows 用户可访问的单家园管道；随机启动凭据、会话校验、长度分帧与受限并发。</summary>
internal sealed class HomePipeServer : IAsyncDisposable
{
    internal const int MaximumFrameBytes = 2 * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new() { IncludeFields = true, PropertyNameCaseInsensitive = false };
    private readonly string _pipeName;
    private readonly string _token;
    private readonly Dispatcher _dispatcher;
    private readonly Func<HomeRequest, Task<HomeReply>> _handleRequestAsync;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly SemaphoreSlim _writeSemaphore = new(1, 1);
    private readonly Dictionary<string, (string Fingerprint, Task<HomeReply> Response)> _mutationDictionary = new();
    private readonly object _mutationLock = new();
    private NamedPipeServerStream? _pipe;
    private Task? _listenerTask;
    private string _session = "";

    internal HomePipeServer(string pipeName, string token, Dispatcher dispatcher, Func<HomeRequest, Task<HomeReply>> handleRequestAsync)
    {
        _pipeName = pipeName; _token = token; _dispatcher = dispatcher; _handleRequestAsync = handleRequestAsync;
    }

    internal bool IsConnected => _pipe?.IsConnected == true && _session.Length > 0;
    internal event Action? Disconnected;

    internal void StartListening() => _listenerTask = ListenAsync();

    private async Task ListenAsync()
    {
        while (!_shutdown.IsCancellationRequested)
        {
            using var connection = new NamedPipeServerStream(_pipeName, PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 16384, 16384);
            _pipe = connection;
            var pendingTaskList = new List<Task>();
            using var connectionCancellation = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
            try
            {
                await connection.WaitForConnectionAsync(connectionCancellation.Token).ConfigureAwait(false);
                using var helloTimeout = CancellationTokenSource.CreateLinkedTokenSource(connectionCancellation.Token);
                helloTimeout.CancelAfter(TimeSpan.FromSeconds(8));
                HomeRequest hello = await ReadRequestAsync(connection, helloTimeout.Token).ConfigureAwait(false);
                if (hello.Version != 1 || hello.Operation != "hello" || !TokensMatch(hello.Token, _token))
                {
                    await WriteReplyAsync(connection, new HomeReply { Id = hello.Id, Code = "HandshakeRejected", Message = "家园连接凭据或协议版本无效。" }, helloTimeout.Token).ConfigureAwait(false);
                    continue;
                }
                _session = Guid.NewGuid().ToString("N");
                await WriteReplyAsync(connection, new HomeReply { Id = hello.Id, Session = _session, Ok = true, Operation = "hello" }, helloTimeout.Token).ConfigureAwait(false);
                while (connection.IsConnected && !connectionCancellation.IsCancellationRequested)
                {
                    using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(connectionCancellation.Token);
                    readTimeout.CancelAfter(TimeSpan.FromSeconds(20));
                    HomeRequest request = await ReadRequestAsync(connection, readTimeout.Token).ConfigureAwait(false);
                    if (request.Version != 1 || request.Session != _session || !Guid.TryParseExact(request.Id, "N", out _))
                        throw new InvalidDataException("Invalid session or command identity.");
                    if (pendingTaskList.Count(task => !task.IsCompleted) >= 12)
                    {
                        await WriteReplyAsync(connection, Failure(request, "Busy", "请求过多，请等待当前操作。"), connectionCancellation.Token).ConfigureAwait(false);
                        continue;
                    }
                    pendingTaskList.RemoveAll(task => task.IsCompleted);
                    pendingTaskList.Add(DispatchAndReplyAsync(connection, request, connectionCancellation.Token));
                }
            }
            catch (Exception exception) when (exception is IOException or OperationCanceledException or JsonException or InvalidDataException or UnauthorizedAccessException or ObjectDisposedException)
            {
                // Deliberately exclude payloads/tokens/personal content from logs.
                System.Diagnostics.Trace.TraceInformation("Home connection ended: {0}", exception.GetType().Name);
            }
            finally
            {
                _session = "";
                connectionCancellation.Cancel();
                if (ReferenceEquals(_pipe, connection)) _pipe = null;
                if (!_dispatcher.HasShutdownStarted) _ = _dispatcher.BeginInvoke(() => Disconnected?.Invoke());
                // The feature owner handles cancellation; do not block the UI dispatcher during shutdown.
                foreach (Task task in pendingTaskList)
                    _ = task.ContinueWith(completed => _ = completed.Exception, TaskContinuationOptions.OnlyOnFaulted);
            }
        }
    }

    private async Task DispatchAndReplyAsync(NamedPipeServerStream connection, HomeRequest request, CancellationToken cancellationToken)
    {
        try
        {
            Task<HomeReply> responseTask;
            bool isRead = request.Operation is "ping" or "host.state" or "notes.list" or "todos.list" or "reminders.list" or "chat.state" or "translation.state" or "groups.list";
            if (isRead) responseTask = InvokeFeatureAsync(request);
            else
            {
                HomeRequest fingerprintRequest = JsonSerializer.Deserialize<HomeRequest>(JsonSerializer.Serialize(request, JsonOptions), JsonOptions)!;
                fingerprintRequest.Session = ""; fingerprintRequest.Token = "";
                string fingerprint = JsonSerializer.Serialize(fingerprintRequest, JsonOptions);
                lock (_mutationLock)
                {
                    if (_mutationDictionary.TryGetValue(request.Id, out var existing))
                        responseTask = existing.Fingerprint == fingerprint ? existing.Response : Task.FromResult(Failure(request, "IdConflict", "同一请求编号不能用于不同操作。"));
                    else if (_mutationDictionary.Count >= 2048)
                        responseTask = Task.FromResult(Failure(request, "SessionLimit", "本次会话操作数达到上限，请保存并重新进入家园。"));
                    else
                    {
                        responseTask = InvokeFeatureAsync(request);
                        _mutationDictionary.Add(request.Id, (fingerprint, responseTask));
                    }
                }
            }
            HomeReply reply = await responseTask.ConfigureAwait(false);
            reply.Id = request.Id;
            reply.Operation = request.Operation;
            await WriteReplyAsync(connection, reply, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or OperationCanceledException or ObjectDisposedException)
        { System.Diagnostics.Trace.TraceInformation("Home response not delivered: {0}", exception.GetType().Name); }
    }

    private Task<HomeReply> InvokeFeatureAsync(HomeRequest request) => _dispatcher.InvokeAsync(() => _handleRequestAsync(request)).Task.Unwrap();

    private async Task WriteReplyAsync(Stream stream, HomeReply reply, CancellationToken cancellationToken)
    {
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(reply, JsonOptions);
        if (payload.Length > MaximumFrameBytes)
            payload = JsonSerializer.SerializeToUtf8Bytes(new HomeReply { Id = reply.Id, Code = "ResponseTooLarge", Message = "结果过大，请使用搜索或在原界面查看。" }, JsonOptions);
        byte[] prefix = BitConverter.GetBytes(payload.Length);
        await _writeSemaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await stream.WriteAsync(prefix, cancellationToken).ConfigureAwait(false);
            await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally { _writeSemaphore.Release(); }
    }

    internal static async Task<HomeRequest> ReadRequestAsync(Stream stream, CancellationToken cancellationToken)
    {
        byte[] prefix = new byte[4];
        await ReadExactlyAsync(stream, prefix, cancellationToken).ConfigureAwait(false);
        int length = BitConverter.ToInt32(prefix, 0);
        if (length <= 0 || length > MaximumFrameBytes) throw new InvalidDataException("Invalid frame length.");
        byte[] payload = new byte[length];
        await ReadExactlyAsync(stream, payload, cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Deserialize<HomeRequest>(payload, JsonOptions) ?? throw new InvalidDataException("Empty request.");
    }

    private static async Task ReadExactlyAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int count = await stream.ReadAsync(buffer.AsMemory(offset), cancellationToken).ConfigureAwait(false);
            if (count == 0) throw new EndOfStreamException();
            offset += count;
        }
    }

    private static bool TokensMatch(string supplied, string expected) => supplied != null && supplied.Length == expected.Length &&
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(supplied), Encoding.UTF8.GetBytes(expected));

    private static HomeReply Failure(HomeRequest request, string code, string message) => new() { Id = request.Id, Code = code, Message = message };

    public async ValueTask DisposeAsync()
    {
        _shutdown.Cancel(); _pipe?.Dispose();
        if (_listenerTask != null)
        {
            try { await _listenerTask.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }
        _shutdown.Dispose();
        // A canceled long-running feature may still be unwinding; its writer owns this semaphore until release.
    }
}
