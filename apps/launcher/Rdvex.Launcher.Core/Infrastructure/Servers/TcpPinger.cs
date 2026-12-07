using System.Diagnostics;
using System.Net.Sockets;
using Rdvex.Launcher.Core.Abstractions.Servers;

namespace Rdvex.Launcher.Core.Infrastructure.Servers;

/// <summary>
/// Latencia por TCP connect cronometrado.
///
/// <para>
/// Tres amostras, mediana: uma conexao lenta nao distorce o numero exibido e
/// o tempo HTTP (CDN/cache) nao entra na conta. O delegate de sonda existe
/// para testar a mediana sem abrir socket real.
/// </para>
/// </summary>
public sealed class TcpPinger : ITcpPinger
{
    private const int SampleCount = 3;
    private static readonly TimeSpan DefaultAttemptTimeout = TimeSpan.FromSeconds(2);

    private readonly Func<string, int, CancellationToken, Task<int?>> _probe;
    private readonly TimeSpan _attemptTimeout;

    public TcpPinger()
        : this(ProbeAsync, DefaultAttemptTimeout)
    {
    }

    /// <param name="probe">Mede uma amostra; retorna milissegundos ou nulo.</param>
    /// <param name="attemptTimeout">Prazo de cada amostra (padrao: 2s).</param>
    public TcpPinger(
        Func<string, int, CancellationToken, Task<int?>> probe,
        TimeSpan? attemptTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(probe);

        _probe = probe;
        _attemptTimeout = attemptTimeout ?? DefaultAttemptTimeout;
    }

    public async Task<int?> MeasureAsync(string host, int port, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);

        var samples = new List<int>(SampleCount);

        for (var i = 0; i < SampleCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            attemptCts.CancelAfter(_attemptTimeout);

            try
            {
                var sample = await _probe(host, port, attemptCts.Token).ConfigureAwait(false);
                if (sample is not null)
                {
                    samples.Add(sample.Value);
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // Amostra estourou o prazo; as outras ainda podem responder.
            }
            catch (SocketException)
            {
                // Conexao recusada/timeout de socket: amostra descartada.
            }
        }

        if (samples.Count == 0)
        {
            return null;
        }

        samples.Sort();
        return samples.Count % 2 == 1
            ? samples[samples.Count / 2]
            : (samples[(samples.Count / 2) - 1] + samples[samples.Count / 2]) / 2;
    }

    private static async Task<int?> ProbeAsync(string host, int port, CancellationToken cancellationToken)
    {
        using var client = new TcpClient();
        var stopwatch = Stopwatch.StartNew();
        await client.ConnectAsync(host, port, cancellationToken).ConfigureAwait(false);
        stopwatch.Stop();
        return (int)Math.Round(stopwatch.Elapsed.TotalMilliseconds);
    }
}
