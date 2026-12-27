using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading.Channels;
using ScrcpySeamless.Core.Application.Activation;

namespace ScrcpySeamless.Infrastructure.Activation;

/// <summary>Retains the original public name for existing Windows callers.</summary>
public sealed class WindowsControlCenterActivation(string dataRoot) : ControlCenterActivation(dataRoot);

/// <summary>Coordinates one normal control center per user and data root.</summary>
public class ControlCenterActivation : IControlCenterActivation
{
    private const int ConnectionTimeoutMilliseconds = 3000;
    private const int RequestTimeoutMilliseconds = 5000;
    private const int MaximumRequestBytes = 64;
    private readonly string mutexName;
    private readonly SemaphoreSlim acquisition = new(1, 1);
    // An internal, nonblocking test observer; normal composition never installs it.
    private readonly Action<ActivationObservation>? observation;
    private readonly CancellationTokenSource lifetime = new();
    private readonly Channel<ActivationRequest> requests = Channel.CreateBounded<ActivationRequest>(
        new BoundedChannelOptions(16) { SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.Wait });
    private OwnerLease? owner;
    private Task? listener;
    private NamedPipeServerStream? activeServer;
    private bool disposed;

    internal string PipeName { get; }

    /// <summary>Uses the explicit normal data root as the scope of the activation endpoint.</summary>
    public ControlCenterActivation(string dataRoot)
        : this(dataRoot, null)
    {
    }

    /// <summary>Observes the real pipe path in controlled tests without replacing timing or transport.</summary>
    internal ControlCenterActivation(string dataRoot, Action<ActivationObservation>? observation)
    {
        this.observation = observation;
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);

        if (!Path.IsPathFullyQualified(dataRoot))
        {
            throw new ArgumentException("The data root must be absolute.", nameof(dataRoot));
        }

        string normalizedRoot = Path.GetFullPath(dataRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string userId;

        if (OperatingSystem.IsWindows())
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            userId = identity.User?.Value
                ?? throw new InvalidOperationException("The current Windows user identity is unavailable.");
            normalizedRoot = normalizedRoot.ToUpperInvariant();
        }
        else if (OperatingSystem.IsLinux())
        {
            userId = Environment.UserName;
        }
        else
        {
            throw new PlatformNotSupportedException("Control-center activation requires Windows or Linux.");
        }

        byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes(userId + "\n" + normalizedRoot));
        string name = "scrcpy-seamless-control-" + Convert.ToHexString(digest);
        mutexName = OperatingSystem.IsWindows() ? "Local\\" + name : name;
        // Use a short, fixed Unix socket path even when launches have different or long TMPDIRs.
        PipeName = OperatingSystem.IsLinux() ? "/tmp/" + name : name;
    }

    /// <summary>Starts the sole owner listener or sends a bounded activation command to it.</summary>
    public async Task<ActivationDisposition> AcquireOrForwardAsync(
        ActivationRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await acquisition.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);

            if (owner is not null)
            {
                return ActivationDisposition.PrimaryOwner;
            }

            OwnerLease candidate = await OwnerLease.TryAcquireAsync(mutexName, cancellationToken)
                .ConfigureAwait(false);

            if (candidate.IsOwner)
            {
                Observe(ActivationStage.OwnershipAcquired);
                NamedPipeServerStream server;

                try
                {
                    server = CreateServer();
                }
                catch
                {
                    candidate.Dispose();
                    throw;
                }

                owner = candidate;
                activeServer = server;
                listener = ListenAsync(server, lifetime.Token);
                return ActivationDisposition.PrimaryOwner;
            }

            candidate.Dispose();
            await ForwardAsync(request, cancellationToken).ConfigureAwait(false);
            return ActivationDisposition.ForwardedToPrimary;
        }
        finally
        {
            acquisition.Release();
        }
    }

    /// <summary>Returns only validated commands received by the primary owner.</summary>
    public IAsyncEnumerable<ActivationRequest> ObserveRequestsAsync(CancellationToken cancellationToken)
    {
        if (owner is null)
        {
            throw new InvalidOperationException("Only the primary owner can observe activation requests.");
        }

        return requests.Reader.ReadAllAsync(cancellationToken);
    }

    /// <summary>Releases the listener and the exact process-owned reservation.</summary>
    public async ValueTask DisposeAsync()
    {
        await acquisition.WaitAsync().ConfigureAwait(false);

        try
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            Observe(ActivationStage.DisposeStarted);

            try
            {
                lifetime.Cancel();
                activeServer?.Dispose();

                if (listener is not null)
                {
                    await listener.ConfigureAwait(false);
                }
            }
            finally
            {
                requests.Writer.TryComplete();
                owner?.Dispose();

                if (owner is not null)
                {
                    Observe(ActivationStage.OwnershipReleased);
                }

                lifetime.Dispose();
                Observe(ActivationStage.DisposeCompleted);
            }
        }
        finally
        {
            acquisition.Release();
        }
    }

    /// <summary>Creates the same-user, single-instance activation endpoint.</summary>
    private NamedPipeServerStream CreateServer()
    {
        NamedPipeServerStream server = new(
            PipeName,
            PipeDirection.InOut,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        Observe(ActivationStage.ListenerCreated);
        return server;
    }

    /// <summary>Emits bounded stage data only to an explicitly installed nonblocking test observer.</summary>
    private void Observe(ActivationStage stage, int byteCount = 0,
        ActivationCancellationCause cancellationCause = ActivationCancellationCause.None, int? errorHResult = null)
    {
        observation?.Invoke(new ActivationObservation(stage, Stopwatch.GetTimestamp(), byteCount, cancellationCause, errorHResult));
    }

    private async Task ListenAsync(NamedPipeServerStream server, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                Observe(ActivationStage.AcceptStarted);

                try
                {
                    await server.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (UnauthorizedAccessException exception) when (OperatingSystem.IsLinux())
                {
                    // A foreign Unix peer can fail the current-user check during accept.
                    Observe(ActivationStage.Rejected, errorHResult: exception.HResult);
                    continue;
                }

                Observe(ActivationStage.Accepted);
                await HandleRequestAsync(server, cancellationToken).ConfigureAwait(false);

                if (OperatingSystem.IsLinux())
                {
                    // Closing the Unix listener also resets peers already waiting in its accept queue.
                    server.Disconnect();
                    Observe(ActivationStage.PipeDisposed);
                    continue;
                }

                server.Dispose();
                Observe(ActivationStage.PipeDisposed);
                server = CreateServer();
                activeServer = server;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (IOException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (ObjectDisposedException) when (cancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            server.Dispose();
        }
    }

    private async Task HandleRequestAsync(NamedPipeServerStream server, CancellationToken cancellationToken)
    {
        using CancellationTokenSource requestDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        requestDeadline.CancelAfter(RequestTimeoutMilliseconds);
        Observe(ActivationStage.DeadlineArmed);

        try
        {
            ActivationRequest? request = await ReadRequestAsync(server, requestDeadline.Token, observation)
                .ConfigureAwait(false);
            if (request is not null)
            {
                await requests.Writer.WriteAsync(request, requestDeadline.Token).ConfigureAwait(false);
                Observe(ActivationStage.Delivered);
            }
            else
            {
                Observe(ActivationStage.Rejected);
            }

            Observe(ActivationStage.ResponseWriteStarted);
            await server.WriteAsync(Encoding.ASCII.GetBytes(request is null ? "NO\n" : "OK\n"), requestDeadline.Token)
                .ConfigureAwait(false);
            Observe(ActivationStage.ResponseWritten);
            await server.FlushAsync(requestDeadline.Token).ConfigureAwait(false);
            Observe(ActivationStage.ResponseFlushed);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Observe cancellation after the actual read/write settles, not via a racing token callback.
            ActivationCancellationCause cancellationCause = cancellationToken.IsCancellationRequested
                ? ActivationCancellationCause.Lifetime
                : requestDeadline.IsCancellationRequested
                    ? ActivationCancellationCause.RequestDeadline : ActivationCancellationCause.None;
            Observe(ActivationStage.DeadlineCancelled, cancellationCause: cancellationCause,
                errorHResult: exception.HResult);
            // A silent peer cannot hold the single activation listener indefinitely.
        }
        catch (IOException exception) when (!cancellationToken.IsCancellationRequested)
        {
            Observe(ActivationStage.PeerDisconnected, errorHResult: exception.HResult);
            // A disconnected peer does not change primary ownership.
        }
    }

    private async Task ForwardAsync(ActivationRequest request, CancellationToken cancellationToken)
    {
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(RequestTimeoutMilliseconds);
        await using NamedPipeClientStream client = new(".", PipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(ConnectionTimeoutMilliseconds, deadline.Token).ConfigureAwait(false);
        string command = request.Kind switch
        {
            ActivationKind.ShowControlCenter => "SHOW\n",
            ActivationKind.FocusSession => "FOCUS:" + request.SessionId!.Value.Value.ToString("D") + "\n",
            _ => throw new ArgumentOutOfRangeException(nameof(request)),
        };
        await client.WriteAsync(Encoding.ASCII.GetBytes(command), deadline.Token).ConfigureAwait(false);
        await client.FlushAsync(deadline.Token).ConfigureAwait(false);
        string? response = await ReadLineAsync(client, 3, deadline.Token).ConfigureAwait(false);

        if (response != "OK")
        {
            throw new IOException("The existing control center did not accept the activation request.");
        }
    }

    /// <summary>Validates the unchanged bounded command syntax on the production pipe path.</summary>
    private static async Task<ActivationRequest?> ReadRequestAsync(Stream stream, CancellationToken cancellationToken,
        Action<ActivationObservation>? observation)
    {
        string? command = await ReadLineAsync(stream, MaximumRequestBytes, cancellationToken, observation).ConfigureAwait(false);

        if (command == "SHOW")
        {
            return new ActivationRequest(ActivationKind.ShowControlCenter);
        }

        if (command is not null && command.StartsWith("FOCUS:", StringComparison.Ordinal) &&
            Guid.TryParseExact(command["FOCUS:".Length..], "D", out Guid sessionId) && sessionId != Guid.Empty)
        {
            return new ActivationRequest(ActivationKind.FocusSession, new Core.SessionId(sessionId));
        }

        return null;
    }

    /// <summary>Reads the bounded ASCII line and optionally observes allowlisted byte progress.</summary>
    private static async Task<string?> ReadLineAsync(Stream stream, int maximumBytes, CancellationToken cancellationToken,
        Action<ActivationObservation>? observation = null)
    {
        observation?.Invoke(new ActivationObservation(ActivationStage.ReadStarted, Stopwatch.GetTimestamp()));
        byte[] buffer = new byte[maximumBytes];
        byte[] oneByte = new byte[1];
        int length = 0;

        while (length < maximumBytes)
        {
            int count = await stream.ReadAsync(oneByte, cancellationToken).ConfigureAwait(false);
            observation?.Invoke(new ActivationObservation(ActivationStage.ReadProgress, Stopwatch.GetTimestamp(), count));

            if (count == 0)
            {
                return null;
            }

            if (oneByte[0] == (byte)'\n')
            {
                observation?.Invoke(new ActivationObservation(ActivationStage.LineComplete, Stopwatch.GetTimestamp(), length + 1));
                return Encoding.ASCII.GetString(buffer, 0, length);
            }

            if (oneByte[0] < 0x20 || oneByte[0] > 0x7E)
            {
                return null;
            }

            buffer[length++] = oneByte[0];
        }

        return null;
    }

    private sealed class OwnerLease : IDisposable
    {
        private readonly ManualResetEventSlim release = new();
        private readonly Thread thread;
        private bool disposed;

        public bool IsOwner { get; private set; }

        private OwnerLease(string name, TaskCompletionSource<bool> acquired)
        {
            thread = new Thread(() => OwnMutex(name, acquired)) { IsBackground = true, Name = "Control-center activation owner" };
            thread.Start();
        }

        public static async Task<OwnerLease> TryAcquireAsync(string name, CancellationToken cancellationToken)
        {
            TaskCompletionSource<bool> acquired = new(TaskCreationOptions.RunContinuationsAsynchronously);
            OwnerLease lease = new(name, acquired);

            try
            {
                lease.IsOwner = await acquired.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
                return lease;
            }
            catch
            {
                lease.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            release.Set();
            thread.Join();
            release.Dispose();
        }

        private void OwnMutex(string name, TaskCompletionSource<bool> acquired)
        {
            try
            {
                // Linux launches from different terminals can have different session IDs.
                using Mutex mutex = OperatingSystem.IsLinux()
                    ? new Mutex(name, new NamedWaitHandleOptions { CurrentSessionOnly = false })
                    : new Mutex(false, name);
                bool hasOwnership;

                try
                {
                    hasOwnership = mutex.WaitOne(0);
                }
                catch (AbandonedMutexException)
                {
                    hasOwnership = true;
                }

                acquired.TrySetResult(hasOwnership);

                if (hasOwnership)
                {
                    release.Wait();
                    mutex.ReleaseMutex();
                }
            }
            catch (Exception exception)
            {
                acquired.TrySetException(exception);
            }
        }
    }
}
