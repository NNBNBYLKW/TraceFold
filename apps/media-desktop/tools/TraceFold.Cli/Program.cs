using TraceFold.Cli;

using var cancellation = new CancellationTokenSource();
ConsoleCancelEventHandler cancelHandler = (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancellation.Cancel();
};
Console.CancelKeyPress += cancelHandler;
try
{
    return await new CliApplication(new NamedPipeIpcClient()).RunAsync(
        args,
        Console.OpenStandardInput(),
        Console.OpenStandardOutput(),
        cancellation.Token);
}
finally
{
    Console.CancelKeyPress -= cancelHandler;
}
