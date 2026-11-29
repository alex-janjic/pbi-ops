using PbiOps.Cli;

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, pressed) =>
{
    pressed.Cancel = true;
    stop.Cancel();
};

return await FleetCli.RunAsync(args, CliHost.Real(), stop.Token);
