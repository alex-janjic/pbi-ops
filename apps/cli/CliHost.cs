namespace PbiOps.Cli;

/// <summary>
/// What the command line needs from the world around it: where to write, the
/// environment, the network, the folder it runs in and a way to wait. Tests
/// stand in for each of them.
/// </summary>
/// <param name="Handler">Makes the handler requests are sent through. The command line only ever talks to a PBI-Ops server.</param>
/// <param name="Directory">The folder relative file names are read from and written to.</param>
/// <param name="Wait">Waits between two looks at something that is still running.</param>
public sealed record CliHost(
    TextWriter Out,
    TextWriter Error,
    TextReader In,
    Func<string, string?> Environment,
    Func<HttpMessageHandler> Handler,
    string Directory,
    Func<TimeSpan, CancellationToken, Task> Wait)
{
    public static CliHost Real() => new(
        Console.Out,
        Console.Error,
        Console.In,
        System.Environment.GetEnvironmentVariable,
        () => new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(2) },
        System.IO.Directory.GetCurrentDirectory(),
        Task.Delay);
}
