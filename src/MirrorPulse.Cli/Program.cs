using MirrorPulse.Cli;

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += OnCancel;
try
{
    return await MirrorPulseCliApplication.RunAsync(args, cancellationToken: stop.Token);
}
finally
{
    Console.CancelKeyPress -= OnCancel;
}

void OnCancel(object? sender, ConsoleCancelEventArgs eventArgs)
{
    eventArgs.Cancel = true;
    stop.Cancel();
}
