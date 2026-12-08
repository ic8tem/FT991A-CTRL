using System.Collections.Concurrent;
using FT991A.Ctrl.Cat;
using FT991A.Sim;

namespace FT991A.Cat.Tests;

/// <summary>CatController collegato al FT-991A simulato, con il traffico raccolto per le verifiche.</summary>
internal sealed class CatHarness : IAsyncDisposable
{
    public CatController Cat { get; } = new() { PostWriteDelayMs = 0, DefaultTimeout = TimeSpan.FromMilliseconds(250) };
    public SimulatedTransport Port { get; }
    public Ft991Simulator Radio => Port.Radio;
    public SimFaults Faults => Port.Faults;
    public ConcurrentQueue<CatTraffic> Traffic { get; } = new();
    public ConcurrentQueue<bool> ConnectionEvents { get; } = new();

    public CatHarness(Action<SimulatedTransport>? configure = null)
    {
        Port = new SimulatedTransport();
        configure?.Invoke(Port);
        Cat.Traffic += t => Traffic.Enqueue(t);
        Cat.ConnectionChanged += c => ConnectionEvents.Enqueue(c);
        Cat.Connect(Port);
    }

    public IEnumerable<CatTraffic> Errors => Traffic.Where(t => t.Kind == CatTrafficKind.Error);

    public bool LogContains(string text) => Traffic.Any(t => t.Text.Contains(text, StringComparison.Ordinal));

    public async ValueTask DisposeAsync() => await Cat.DisposeAsync();
}

internal static class Wait
{
    public static async Task Until(Func<bool> condition, int timeoutMs = 3000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("Condizione non raggiunta entro il tempo.");
            await Task.Delay(10);
        }
    }
}
