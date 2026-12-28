using System.Globalization;
using MirrorPulse.Control.Client;
using MirrorPulse.Control.Contracts;
using MirrorPulse.Core;
using MirrorPulse.Core.Localization;
using MirrorPulse.Core.Packaging;

namespace MirrorPulse.Cli;

/// <summary>
/// Minimal command-line entry point shared by the development executable and installed command.
/// </summary>
public sealed class MirrorPulseCliApplication
{
    public static string ProductVersion => ProductInfo.ReleaseVersion;

    internal static string CommandName => typeof(MirrorPulseCliApplication).Assembly.GetName().Name ?? "mp";

    public static async Task<int> RunAsync(
        IReadOnlyList<string> arguments,
        TextWriter? output = null,
        TextWriter? error = null,
        IMirrorPulseCliHostOperations? hostOperations = null,
        Func<bool>? isPlatformSupported = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        output ??= Console.Out;
        error ??= Console.Error;

        MirrorPulseCliParseResult parsed = MirrorPulseCliCommandLine.Parse(arguments);
        if (parsed.Options.JsonV2)
        {
            output = new VersionedOutput(output);
            error = new VersionedOutput(error);
        }
        else if (!parsed.Options.Json)
        {
            var text = ProductText.Select(parsed.Options.Language, [CultureInfo.CurrentUICulture.Name]);
            output = new LocalizedOutput(output, text);
            error = new LocalizedOutput(error, text);
        }
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (parsed.Options.Timeout is { } limit) deadline.CancelAfter(limit);
        try
        {
            deadline.Token.ThrowIfCancellationRequested();
            return await ExecuteAsync(parsed, output, error, hostOperations, isPlatformSupported, deadline.Token)
                .ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            var (exit, code, message) = failure switch
            {
                OperationCanceledException when cancellationToken.IsCancellationRequested =>
                    (MirrorPulseControlExitCodes.Cancelled, MirrorPulseControlErrorCodes.OperationCancelled,
                        "The client stopped waiting. Detached Host work may continue."),
                TimeoutException or OperationCanceledException =>
                    (MirrorPulseControlExitCodes.Timeout, MirrorPulseControlErrorCodes.RequestTimeout,
                        "The command deadline expired."),
                InvalidDataException =>
                    (MirrorPulseControlExitCodes.Internal, "mp.control.invalidResponse",
                        "The Host returned an invalid response."),
                ArgumentException or FormatException or MirrorPulseCliCredentialException or System.Text.Json.JsonException =>
                    (MirrorPulseControlExitCodes.Validation, MirrorPulseControlErrorCodes.InvalidRequest,
                        "The command input is invalid."),
                UnauthorizedAccessException =>
                    (MirrorPulseControlExitCodes.Authorization, MirrorPulseControlErrorCodes.Forbidden,
                        "Access was denied."),
                IOException =>
                    (MirrorPulseControlExitCodes.Storage, MirrorPulseControlErrorCodes.StorageFailure,
                        "The client could not complete an I/O operation."),
                _ => (MirrorPulseControlExitCodes.Internal, MirrorPulseControlErrorCodes.InternalFailure,
                    "The client could not complete the command.")
            };
            await MirrorPulseCliOutputFormatter.WriteErrorAsync(exit, code, message, parsed.Options.Json, error,
                CancellationToken.None).ConfigureAwait(false);
            return exit;
        }
    }

    private static async Task<int> ExecuteAsync(MirrorPulseCliParseResult parsed, TextWriter output,
        TextWriter error, IMirrorPulseCliHostOperations? hostOperations, Func<bool>? isPlatformSupported,
        CancellationToken cancellationToken)
    {
        if (!parsed.Succeeded)
        {
            await MirrorPulseCliOutputFormatter.WriteErrorAsync(
                parsed.InvalidArguments ? 2 : 1,
                parsed.InvalidArguments ? MirrorPulseControlErrorCodes.InvalidRequest : "mp.cli.usage",
                parsed.Error!,
                parsed.Options.Json,
                error,
                cancellationToken).ConfigureAwait(false);
            return parsed.InvalidArguments ? 2 : 1;
        }

        if (parsed.ShowHelp)
        {
            await MirrorPulseCliOutputFormatter.WriteHelpAsync(
                MirrorPulseCliHelp.Text, parsed.Options.Json, output, cancellationToken)
                .ConfigureAwait(false);
            return 0;
        }

        if (parsed.ShowVersion)
        {
            await MirrorPulseCliOutputFormatter.WriteVersionAsync(
                ProductVersion, parsed.Options.Json, output, cancellationToken)
                .ConfigureAwait(false);
            return 0;
        }

        if (parsed.Command is { Name: "help" or "version" })
        {
            if (parsed.Command.Name.Equals("version", StringComparison.OrdinalIgnoreCase))
            {
                await MirrorPulseCliOutputFormatter.WriteVersionAsync(
                    ProductVersion, parsed.Options.Json, output, cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                await MirrorPulseCliOutputFormatter.WriteHelpAsync(
                    MirrorPulseCliHelp.Text, parsed.Options.Json, output, cancellationToken)
                    .ConfigureAwait(false);
            }

            return 0;
        }

        if (parsed.Command is { Name: "completion" } completion)
        {
            var script = ShellCompletion.Generate(CommandName, completion.Arguments[0]);
            if (parsed.Options.Json)
                await MirrorPulseCliOutputFormatter.WriteDataAsync(new { Script = script }, script, true, output, cancellationToken)
                    .ConfigureAwait(false);
            else
                await output.WriteLineAsync(script).ConfigureAwait(false);
            return 0;
        }

        if (!(isPlatformSupported ?? MirrorPulseControlPlatform.IsCurrentSupported)())
        {
            await MirrorPulseCliOutputFormatter.WriteErrorAsync(
                8, "mp.platform.unsupported", MirrorPulseControlPlatform.Requirement,
                parsed.Options.Json, error, cancellationToken).ConfigureAwait(false);
            return 8;
        }

        if (parsed.Command is { Name: "update check" or "update status" or "update enable" or "update disable" } update)
        {
            var source = DesktopUpdates.Current.Releases;
            if (source is not null && update.Name is "update enable" or "update disable")
                DesktopUpdatePreferences.Automatic = update.Name == "update enable";
            bool automatic = DesktopUpdatePreferences.Automatic;
            var result = update.Name == "update check"
                ? await DesktopUpdates.Current.CheckAsync(cancellationToken).ConfigureAwait(false)
                : null;
            string state = result?.State.ToString() ?? (source is null ? "Disabled" : automatic ? "Enabled" : "Manual");
            string updateMessage = string.Empty;
            if (output is LocalizedOutput localized)
            {
                var text = localized.Text;
                updateMessage = result?.Version is { } version
                    ? text.Format("Release.Available", text.LeftToRight(version)) + Environment.NewLine + text.LeftToRight(result.ReleasePage!.AbsoluteUri)
                    : text.Get("Release." + state);
            }
            await MirrorPulseCliOutputFormatter.WriteDataAsync(new
            {
                State = state,
                Automatic = automatic,
                Installed = ProductVersion,
                Version = result?.Version,
                ReleasePage = result?.ReleasePage,
                Source = source
            }, updateMessage, parsed.Options.Json, output, cancellationToken).ConfigureAwait(false);
            return result?.State is DesktopUpdateState.Offline or DesktopUpdateState.RateLimited or
                DesktopUpdateState.InvalidResponse or DesktopUpdateState.Unavailable ? 1 : 0;
        }

        bool isHostCommand = parsed.Command!.Path.Count >= 2 &&
            parsed.Command.Path[0].Equals("host", StringComparison.OrdinalIgnoreCase);
        await using var owned = hostOperations is null ? new MirrorPulseCliHostOperations(
            MirrorPulseCliHostPathResolver.CreateDefault(parsed.Options.DeveloperMode), requestTimeout: parsed.Options.Timeout) : null;
        hostOperations ??= owned!;
        if (isHostCommand)
        {
            if (MirrorPulseCliHostOperations.GetOptionalOption(parsed.Command.Arguments, "sync-root") is { } root)
            {
                try
                {
                    await using var startup = new MirrorPulseHostStartupCoordinator(
                        options: MirrorPulseCliHostPathResolver.CreateDefault(parsed.Options.DeveloperMode));
                    await startup.SelectSyncDirectoryAsync(root, cancellationToken).ConfigureAwait(false);
                }
                catch (MirrorPulseControlException exception)
                {
                    return await MirrorPulseCliHostOperationsError.WriteAsync(exception.Error, parsed.Options.Json,
                        error, cancellationToken).ConfigureAwait(false);
                }
            }
            return await hostOperations.RunHostCommandAsync(
                parsed.Command.Path[1],
                parsed.Options.Json,
                output,
                error,
                cancellationToken).ConfigureAwait(false);
        }

        if (!parsed.Options.NoStart)
        {
            try
            {
                await hostOperations.EnsureStartedAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (MirrorPulseControlException exception)
            {
                return await MirrorPulseCliHostOperationsError.WriteAsync(
                    exception.Error,
                    parsed.Options.Json,
                    error,
                    cancellationToken).ConfigureAwait(false);
            }
        }

        if (hostOperations is IMirrorPulseCliCommandOperations commandOperations)
        {
            return await commandOperations.RunCommandAsync(
                parsed.Command, parsed.Options.Json, output, error, cancellationToken)
                .ConfigureAwait(false);
        }

        string message = $"Command '{parsed.Command!.Name}' is recognized but is not available in this milestone.";
        await MirrorPulseCliOutputFormatter.WriteErrorAsync(
            8,
            "mp.control.unsupported",
            message,
            parsed.Options.Json,
            error,
            cancellationToken).ConfigureAwait(false);
        return 8;
    }
}
