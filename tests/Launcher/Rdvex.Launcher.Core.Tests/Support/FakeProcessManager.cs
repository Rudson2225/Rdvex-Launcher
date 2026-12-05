using System.Threading.Channels;
using Rdvex.Launcher.Core.Abstractions;

namespace Rdvex.Launcher.Core.Tests.Support;

/// <summary>
/// <see cref="IProcessManager"/> de teste com PIDs controlados.
///
/// <para>
/// Ele conta <see cref="StartCount"/> e <see cref="KillCount"/> de proposito: a
/// reconciliacao precisa provar duas coisas ao mesmo tempo — que readotou o PID
/// vivo e que <b>nao</b> iniciou nem matou processo nenhum. Um mock que so
/// devolve handles esconderia a segunda.
/// </para>
/// </summary>
internal sealed class FakeProcessManager : IProcessManager
{
    private readonly Dictionary<int, FakeProcessState> _processes = [];
    private int _nextProcessId = 4242;

    public List<ProcessStartRequest> Requests { get; } = [];

    public int StartCount => Requests.Count;

    public int KillCount { get; private set; }

    /// <summary>Quando definido, segura o inicio ate o teste liberar (corrida controlada).</summary>
    public TaskCompletionSource? StartGate { get; set; }

    /// <summary>Sinaliza que <see cref="StartAsync"/> foi chamado e esta parado no gate.</summary>
    public TaskCompletionSource StartEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task<IProcessHandle> StartAsync(ProcessStartRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        Requests.Add(request);
        StartEntered.TrySetResult();
        if (StartGate is { } gate)
        {
            await gate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        var processId = _nextProcessId++;
        var state = new FakeProcessState(
            processId,
            Path.GetFileNameWithoutExtension(request.ExecutablePath),
            DateTimeOffset.UtcNow);
        _processes[processId] = state;

        return new FakeProcessHandle(this, state);
    }

    public Task<IProcessHandle?> TryAttachAsync(int processId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        return Task.FromResult<IProcessHandle?>(
            _processes.TryGetValue(processId, out var state)
                ? new FakeProcessHandle(this, state)
                : null);
    }

    public void AddAlive(int processId, string processName, DateTimeOffset startTimeUtc) =>
        _processes[processId] = new FakeProcessState(processId, processName, startTimeUtc);

    public bool HasAlive(int processId) => _processes.ContainsKey(processId);

    internal void MarkExited(int processId)
    {
        if (_processes.Remove(processId))
        {
            KillCount++;
        }
    }
}

internal sealed class FakeProcessState(int processId, string processName, DateTimeOffset startTimeUtc)
{
    public int ProcessId { get; } = processId;

    public string ProcessName { get; } = processName;

    public DateTimeOffset StartTimeUtc { get; } = startTimeUtc;

    public TaskCompletionSource<int> Exit { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}

internal sealed class FakeProcessHandle : IProcessHandle
{
    private readonly FakeProcessManager _manager;
    private readonly FakeProcessState _state;

    public FakeProcessHandle(FakeProcessManager manager, FakeProcessState state)
    {
        _manager = manager;
        _state = state;

        var stdout = Channel.CreateUnbounded<string>();
        stdout.Writer.Complete();
        StandardOutput = stdout.Reader;

        var stderr = Channel.CreateUnbounded<string>();
        stderr.Writer.Complete();
        StandardError = stderr.Reader;
    }

    public long ProcessId => _state.ProcessId;

    public bool HasExited => _state.Exit.Task.IsCompleted;

    public int? ExitCode => HasExited ? _state.Exit.Task.Result : null;

    public string ProcessName => _state.ProcessName;

    public DateTimeOffset? StartTimeUtc => _state.StartTimeUtc;

    public ChannelReader<string> StandardOutput { get; }

    public ChannelReader<string> StandardError { get; }

    public async Task<int> WaitForExitAsync(CancellationToken cancellationToken) =>
        await _state.Exit.Task.WaitAsync(cancellationToken).ConfigureAwait(false);

    public Task KillAsync(CancellationToken cancellationToken)
    {
        _manager.MarkExited(_state.ProcessId);
        _state.Exit.TrySetResult(0);
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        // Detach, igual ao adapter real: soltar o handle nao encerra o filho.
    }
}
