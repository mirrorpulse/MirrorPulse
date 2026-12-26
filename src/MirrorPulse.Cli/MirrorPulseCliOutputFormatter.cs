using System.Text.Json;
using System.Text.Json.Serialization;
using MirrorPulse.Control.Contracts;
using MirrorPulse.Core;
using MirrorPulse.Core.Host;
using MirrorPulse.Core.Localization;

namespace MirrorPulse.Cli;

// Per-invocation selection keeps concurrent clients isolated without ambient state.
internal sealed class VersionedOutput(TextWriter destination) : TextWriter
{
    public override System.Text.Encoding Encoding => destination.Encoding;
    public override Task WriteLineAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default) =>
        destination.WriteLineAsync(buffer, cancellationToken);
    public override Task WriteLineAsync(string? value) => destination.WriteLineAsync(value);
}

internal sealed class LocalizedOutput(TextWriter destination, ProductText text) : TextWriter
{
    public ProductText Text { get; } = text;
    public override System.Text.Encoding Encoding => destination.Encoding;
    public override Task WriteLineAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default) =>
        destination.WriteLineAsync(buffer, cancellationToken);
    public override Task WriteLineAsync(string? value) => destination.WriteLineAsync(value);
}

public static class MirrorPulseCliOutputFormatter
{
    public const string SchemaVersion = "1";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static async Task WriteVersionAsync(
        string version,
        bool json,
        TextWriter output,
        CancellationToken cancellationToken)
    {
        if (json)
        {
            await WriteJsonAsync(output, new
            {
                SchemaVersion = output is VersionedOutput ? "2" : SchemaVersion,
                Kind = "version",
                Version = version
            }, cancellationToken).ConfigureAwait(false);
            return;
        }

        await output.WriteLineAsync($"{ProductInfo.Name} {MirrorPulseCliApplication.CommandName} {version}").ConfigureAwait(false);
    }

    public static async Task WriteHelpAsync(
        string help,
        bool json,
        TextWriter output,
        CancellationToken cancellationToken)
    {
        if (json)
        {
            await WriteJsonAsync(output, new
            {
                SchemaVersion = output is VersionedOutput ? "2" : SchemaVersion,
                Kind = "help",
                Text = help
            }, cancellationToken).ConfigureAwait(false);
            return;
        }

        await output.WriteLineAsync(output is LocalizedOutput selected ? MirrorPulseCliHelp.ForLanguage(selected.Text) : help)
            .ConfigureAwait(false);
    }

    public static async Task WriteErrorAsync(
        int exitCode,
        string code,
        string message,
        bool json,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        if (json)
        {
            await WriteJsonAsync(error, new
            {
                SchemaVersion = error is VersionedOutput ? "2" : SchemaVersion,
                Kind = "error",
                ExitCode = exitCode,
                Code = code,
                Message = message
            }, cancellationToken).ConfigureAwait(false);
            return;
        }

        string human = error is LocalizedOutput selected &&
            (selected.Text.Locale.Value != "en-US" || code is "mp.platform.unsupported" or "mp.control.invalidResponse" or
                MirrorPulseControlErrorCodes.RequestTimeout or MirrorPulseControlErrorCodes.OperationCancelled)
            ? ControlMessageText.Describe(code, selected.Text) : message;
        await error.WriteLineAsync(human).ConfigureAwait(false);
    }

    public static async Task WriteDataAsync<T>(
        T value,
        string humanText,
        bool json,
        TextWriter output,
        CancellationToken cancellationToken)
    {
        if (json && output is VersionedOutput)
        {
            string type = value switch
            {
                MirrorPulseControlOperation => "operation",
                MirrorPulseAppStatusResponse or MirrorPulseHostStatus => "runtime",
                IEnumerable<MirrorPulseControlRootStatus> => "roots",
                MirrorPulseControlConflictList => "conflicts",
                MirrorPulseControlRemoteDeletePage => "remoteDeletes",
                MirrorPulseControlRemoteRetirementPage => "remoteRetirements",
                _ => "result"
            };
            PageMetadata? page = value switch
            {
                ControlBlockedPage blocked => new(blocked.Items.Count, blocked.NextCursor),
                MirrorPulseControlConflictList conflicts => new(conflicts.Items.Count, conflicts.NextCursor),
                MirrorPulseControlRemoteDeletePage deletes => new(deletes.Entries.Count, deletes.NextCommandId?.ToString("D")),
                MirrorPulseControlRemoteRetirementPage retirements => new(retirements.Entries.Count, retirements.NextOperationId?.ToString("D")),
                _ => null
            };
            await WriteJsonAsync(output, new
            {
                SchemaVersion = "2",
                Kind = "result",
                PayloadType = type,
                PayloadVersion = 1,
                Page = page,
                Terminal = (value as MirrorPulseControlOperation)?.Terminal,
                Data = value
            }, cancellationToken).ConfigureAwait(false);
            return;
        }
        if (json)
        {
            await WriteJsonAsync(output, new
            {
                SchemaVersion,
                Kind = "result",
                Data = value
            }, cancellationToken).ConfigureAwait(false);
            return;
        }

        await output.WriteLineAsync(humanText).ConfigureAwait(false);
    }

    private sealed record PageMetadata(int Count, string? NextCursor)
    {
        public bool HasMore => NextCursor is not null;
    }

    private static async Task WriteJsonAsync<T>(
        TextWriter writer,
        T value,
        CancellationToken cancellationToken)
    {
        await writer.WriteLineAsync(
            JsonSerializer.Serialize(value, JsonOptions).AsMemory(), cancellationToken)
            .ConfigureAwait(false);
    }
}
