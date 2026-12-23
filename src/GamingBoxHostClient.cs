using System.IO.Pipes;
using System.Runtime.InteropServices;

namespace HyperFluent.XiaomiGamingBox;

/// <summary>
/// Direct client for GamingBoxHost 1.4.1.858's local message-mode pipe.
/// The host runs as LocalSystem and has the only usable handle to
/// root\wmi:MICommonInterface; the plugin process needs no elevation.
///
/// The host's per-connection cleanup can delay newly opened connections, so
/// the default instances share one long-lived pipe for the lifetime of the
/// HyperFluent process. A background reader drains unsolicited telemetry and
/// completes the one in-flight request. All operations are serialized.
/// </summary>
internal sealed class GamingBoxHostClient : IGamingBoxBackend
{
    private const int ReceiveBufferSize = 256 * 1024;
    private static readonly TimeSpan MaximumConnectTimeout = TimeSpan.FromMilliseconds(2500);
    private static readonly TimeSpan DefaultResponseTimeout = TimeSpan.FromSeconds(10);
    private const int TransientAttempts = 3;
    private static int warmupStarted;

    internal static GamingBoxHostClient Shared { get; } = new();

    private readonly string pipeName;
    private readonly TimeSpan responseTimeout;
    private readonly bool checkHost;
    private readonly SemaphoreSlim requestGate = new(1, 1);
    private readonly object stateGate = new();
    private NamedPipeClientStream? pipe;
    private CancellationTokenSource? readerCancellation;
    private Task? readerTask;
    private PendingRequest? pending;

    internal GamingBoxHostClient(string pipeName = GamingBoxA7R.PipeName, TimeSpan? responseTimeout = null, bool checkHost = true)
    {
        this.pipeName = pipeName;
        this.responseTimeout = responseTimeout ?? DefaultResponseTimeout;
        this.checkHost = checkHost;
    }

    public Task<int> ReadPerformanceModeAsync(CancellationToken cancellationToken) =>
        ReadWithRetryAsync(async token =>
        {
            QuantaMessage reply = await RequestQuantaAsync(
                GamingBoxProtocol.BuildQuantaGet(QuantaCommand.PerformanceMode),
                QuantaCommand.PerformanceMode, token);
            return reply.Value;
        }, cancellationToken);

    public async Task RequestPerformanceModeAsync(int mode, CancellationToken cancellationToken)
    {
        // A performance-mode SET is idempotent: if the reply is lost, sending
        // the same SET again cannot produce a different end state. Retry it
        // through the same transient-failure policy as reads.
        await RetryTransientAsync(async token =>
        {
            _ = await RequestQuantaAsync(
                GamingBoxProtocol.BuildQuantaSet(QuantaCommand.PerformanceMode, mode),
                QuantaCommand.PerformanceMode, token);
            return true;
        }, cancellationToken);
    }

    public Task<int> ReadGraphicModeAsync(CancellationToken cancellationToken) =>
        ReadWithRetryAsync(async token =>
        {
            QuantaMessage reply = await RequestQuantaAsync(
                GamingBoxProtocol.BuildQuantaGet(QuantaCommand.GraphicMode),
                QuantaCommand.GraphicMode, token);
            return reply.Value;
        }, cancellationToken);

    public async Task RequestGraphicModeAsync(int mode, CancellationToken cancellationToken)
    {
        _ = await RequestQuantaAsync(
            GamingBoxProtocol.BuildQuantaSet(QuantaCommand.GraphicMode, mode),
            QuantaCommand.GraphicMode, cancellationToken);
    }

    public Task<int> ReadDiscreteGpuStatusAsync(CancellationToken cancellationToken) =>
        ReadWithRetryAsync(async token =>
        {
            byte[] body = await ExchangeAsync(
                GamingBoxProtocol.BuildDiscreteGpuStatusRequest(),
                GamingBoxProtocol.SystemInfoKind,
                GamingBoxProtocol.DiscreteGraphicStatusSelector, token);
            if (!GamingBoxProtocol.TryParseSystemInfoBody(body, out int selector, out int value) ||
                selector != GamingBoxProtocol.DiscreteGraphicStatusSelector)
                throw new InvalidDataException("GamingBoxHost 返回了无法识别的独立显卡状态。");
            return value;
        }, cancellationToken);

    private async Task<T> ReadWithRetryAsync<T>(Func<CancellationToken, Task<T>> read, CancellationToken cancellationToken)
    {
        return await RetryTransientAsync(read, cancellationToken);
    }

    /// <summary>
    /// Retries only reads and the idempotent performance SET. The graphics SET
    /// intentionally never goes through this helper: if its reply is lost the
    /// firmware may already be rebooting, and re-sending it could cause a
    /// second reboot.
    /// </summary>
    private static async Task<T> RetryTransientAsync<T>(Func<CancellationToken, Task<T>> read, CancellationToken cancellationToken)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await read(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (attempt < TransientAttempts && error is TimeoutException or IOException)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(250 * attempt), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task<QuantaMessage> RequestQuantaAsync(byte[] request, QuantaCommand command, CancellationToken cancellationToken)
    {
        byte[] body = await ExchangeAsync(request, GamingBoxProtocol.QuantaCommonKind, (int)command, cancellationToken);
        if (!GamingBoxProtocol.TryParseQuantaBody(body, out QuantaMessage reply))
            throw new InvalidDataException("GamingBoxHost 返回了无法识别的 QuantaCommonPipeInfo 消息。");
        return reply;
    }

    private async Task<byte[]> ExchangeAsync(byte[] request, int expectedKind, int expectedCode, CancellationToken cancellationToken)
    {
        EnsureHostSupported();
        await requestGate.WaitAsync(cancellationToken);
        try
        {
            await EnsureConnectedAsync(cancellationToken);
            NamedPipeClientStream stream;
            PendingRequest requestState;
            lock (stateGate)
            {
                stream = pipe ?? throw new IOException("GamingBoxHost 管道尚未连接。");
                requestState = new PendingRequest(expectedKind, expectedCode);
                pending = requestState;
            }

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(responseTimeout);
            try
            {
                await stream.WriteAsync(request, deadline.Token);
                await stream.FlushAsync(deadline.Token);
            }
            catch (Exception error) when (error is IOException or ObjectDisposedException or OperationCanceledException)
            {
                InvalidateConnection(stream, error);
                throw new IOException("向 GamingBoxHost 发送请求失败。", error);
            }

            try
            {
                return await requestState.Completion.Task.WaitAsync(deadline.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                var timeout = new TimeoutException("GamingBoxHost 未在预期时间内返回状态。");
                // A timed-out request leaves an unknown response outstanding.
                // Drop the stream so the next attempt starts on a fresh pipe
                // instead of pairing requests with a late reply.
                InvalidateConnection(stream, timeout);
                throw timeout;
            }
            finally
            {
                lock (stateGate)
                {
                    if (ReferenceEquals(pending, requestState)) pending = null;
                }
            }
        }
        finally
        {
            requestGate.Release();
        }
    }

    private async Task EnsureConnectedAsync(CancellationToken cancellationToken)
    {
        NamedPipeClientStream? existing;
        lock (stateGate) existing = pipe;
        if (existing != null)
        {
            try
            {
                if (existing.IsConnected) return;
            }
            catch (ObjectDisposedException)
            {
            }
            InvalidateConnection(existing, new IOException("GamingBoxHost 连接已断开。"));
        }

        var next = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            using var connect = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            TimeSpan connectTimeout = responseTimeout < MaximumConnectTimeout ? responseTimeout : MaximumConnectTimeout;
            connect.CancelAfter(connectTimeout);
            await next.ConnectAsync(connect.Token);
            TrySetMessageReadMode(next);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            next.Dispose();
            throw new InvalidOperationException(
                "无法连接小米游戏盒子的宿主服务（\\\\.\\pipe\\timi.player）。请确认 GamingBoxHost 正在运行；此插件不能替代服务本身。");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            next.Dispose();
            throw new InvalidOperationException(
                "无法连接小米游戏盒子的宿主服务（\\\\.\\pipe\\timi.player）。请确认 GamingBoxHost 正在运行且未被禁用。", error);
        }
        catch
        {
            next.Dispose();
            throw;
        }

        var cancellation = new CancellationTokenSource();
        lock (stateGate)
        {
            pipe = next;
            readerCancellation = cancellation;
            readerTask = Task.Run(() => ReadLoopAsync(next, cancellation.Token));
        }
    }

    private async Task ReadLoopAsync(NamedPipeClientStream stream, CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[ReceiveBufferSize];
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                int read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken);
                if (read <= 0) throw new IOException("GamingBoxHost 已关闭命名管道。");

                ReadOnlySpan<byte> frame = buffer.AsSpan(0, read);
                if (!GamingBoxProtocol.TryDecodeServerFrame(frame, out int kind, out int bodyOffset)) continue;
                PendingRequest? waiting;
                lock (stateGate) waiting = pending;
                if (waiting == null || waiting.Kind != kind) continue;

                ReadOnlySpan<byte> body = frame[bodyOffset..];
                if (kind == GamingBoxProtocol.QuantaCommonKind)
                {
                    if (!GamingBoxProtocol.TryParseQuantaBody(body, out QuantaMessage reply) || reply.Command != waiting.Code) continue;
                }
                else if (kind == GamingBoxProtocol.SystemInfoKind)
                {
                    if (!GamingBoxProtocol.TryParseSystemInfoBody(body, out int selector, out _) || selector != waiting.Code) continue;
                }
                else
                {
                    continue;
                }

                lock (stateGate)
                {
                    if (!ReferenceEquals(pending, waiting)) continue;
                    pending = null;
                }
                waiting.Completion.TrySetResult(body.ToArray());
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            InvalidateConnection(stream, error);
        }
    }

    private void InvalidateConnection(NamedPipeClientStream stream, Exception error)
    {
        PendingRequest? waiting = null;
        CancellationTokenSource? cancellation = null;
        lock (stateGate)
        {
            if (!ReferenceEquals(pipe, stream)) return;
            pipe = null;
            readerTask = null;
            cancellation = readerCancellation;
            readerCancellation = null;
            waiting = pending;
            pending = null;
        }
        cancellation?.Cancel();
        cancellation?.Dispose();
        try { stream.Dispose(); }
        catch (Exception disposeError) when (disposeError is IOException or ObjectDisposedException) { }
        waiting?.Completion.TrySetException(error);
    }

    private void EnsureHostSupported()
    {
        if (!checkHost) return;
        string? installed = GamingBoxA7R.InstalledBundleVersion();
        if (installed == null)
            throw new InvalidOperationException(
                $"未检测到小米游戏盒子 {GamingBoxA7R.SupportedBundleVersion} 的宿主组件；请先安装原版 GamingBox（无需启动 GamingBox.exe）。");
        if (!GamingBoxA7R.IsSupportedBundleVersion(installed))
            throw new InvalidOperationException(
                $"此插件仅验证了小米游戏盒子 {GamingBoxA7R.SupportedBundleVersion}，检测到版本 {installed}。为避免向不兼容的 EC 接口写入，已停止操作。");
    }

    /// <summary>
    /// Starts one quiet background read when the plugin is constructed. A
    /// cold Windows boot can make GamingBoxHost's first hardware request much
    /// slower than steady-state requests; the warm-up absorbs that delay (and
    /// the read retries ride out a transient timeout) before the user opens
    /// the hardware page. Errors are intentionally silent; the page performs
    /// its own read and reports real failures.
    /// </summary>
    internal static void ScheduleWarmup()
    {
        if (!GamingBoxA7R.IsMatch()) return;
        if (Interlocked.Exchange(ref warmupStarted, 1) != 0) return;
        _ = Task.Run(async () =>
        {
            try
            {
                _ = await Shared.ReadPerformanceModeAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The normal read path will retry and report if the host is still unavailable.
            }
        });
    }

    private static void TrySetMessageReadMode(NamedPipeClientStream stream)
    {
        try
        {
            uint mode = 2; // PIPE_READMODE_MESSAGE
            _ = SetNamedPipeHandleState(stream.SafePipeHandle.DangerousGetHandle(), ref mode, 0, 0);
        }
        catch (Exception error) when (error is EntryPointNotFoundException or DllNotFoundException)
        {
            // The host creates a message-mode pipe; each write is one message
            // even if switching read mode is unavailable.
        }
    }

    private sealed class PendingRequest
    {
        internal PendingRequest(int kind, int code)
        {
            Kind = kind;
            Code = code;
        }

        internal int Kind { get; }
        internal int Code { get; }
        internal TaskCompletionSource<byte[]> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetNamedPipeHandleState(nint pipe, ref uint mode, nint maximumCollectionCount, nint collectDataTimeout);
}
