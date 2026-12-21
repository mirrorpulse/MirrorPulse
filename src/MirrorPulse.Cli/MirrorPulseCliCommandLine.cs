using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Localization;

namespace MirrorPulse.Cli;

public sealed record MirrorPulseCliGlobalOptions(
    bool Json = false,
    bool NoStart = false,
    TimeSpan? Timeout = null,
    bool DeveloperMode = false,
    bool JsonV2 = false,
    string? Language = null);

public sealed record MirrorPulseCliCommand(
    IReadOnlyList<string> Path,
    IReadOnlyList<string> Arguments,
    MirrorPulseCliGlobalOptions Options)
{
    public string Name => Path.Count == 0 ? string.Empty : string.Join(' ', Path);
}

public sealed record MirrorPulseCliParseResult(
    MirrorPulseCliCommand? Command,
    bool ShowHelp,
    bool ShowVersion,
    string? Error)
{
    public bool InvalidArguments { get; init; }
    public bool Succeeded => Error is null;

    public MirrorPulseCliGlobalOptions Options { get; init; } = new();
}

public static class MirrorPulseCliCommandLine
{
    public static MirrorPulseCliParseResult Parse(IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        var options = new MirrorPulseCliGlobalOptions();
        bool showHelp = false;
        bool showVersion = false;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int start = 0;
        for (int index = 0; index < arguments.Count; index++)
        {
            string token = arguments[index];
            if (!token.StartsWith('-')) break;
            if (!seen.Add(token switch { "-h" => "--help", "--json=2" => "--json", _ => token })) return Failure("Duplicate global option.", options);
            start = index + 1;
            if (token is "-h" or "--help")
            {
                showHelp = true;
                continue;
            }

            if (token.Equals("--version", StringComparison.OrdinalIgnoreCase))
            {
                showVersion = true;
                continue;
            }

            if (token.Equals("--json", StringComparison.OrdinalIgnoreCase) || token == "--json=2")
            {
                options = options with { Json = true, JsonV2 = token == "--json=2" };
                continue;
            }

            if (token.Equals("--no-start", StringComparison.OrdinalIgnoreCase))
            {
                options = options with { NoStart = true };
                continue;
            }

            if (token.Equals("--developer-mode", StringComparison.OrdinalIgnoreCase))
            {
                options = options with { DeveloperMode = true };
                continue;
            }

            if (token.Equals("--language", StringComparison.OrdinalIgnoreCase))
            {
                if (++index >= arguments.Count || !LocaleCode.TryParse(arguments[index], out var locale))
                    return Failure("Option --language requires a language tag.", options);
                start++;
                options = options with { Language = locale.Value };
                continue;
            }

            if (token.Equals("--timeout", StringComparison.OrdinalIgnoreCase))
            {
                if (++index >= arguments.Count)
                {
                    return Failure("Option --timeout requires a value in seconds.", options);
                }

                if (!double.TryParse(arguments[index], System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out double seconds) ||
                    !double.IsFinite(seconds) || seconds is < 0.001 or > 4294967.294)
                {
                    return Failure("Option --timeout requires a duration from 0.001 to 4294967.294 seconds.", options);
                }

                start++;
                options = options with { Timeout = TimeSpan.FromSeconds(seconds) };
                continue;
            }

            return Failure("Unknown option.", options);
        }

        if (showHelp || showVersion || start == arguments.Count)
        {
            if (showHelp && showVersion || start < arguments.Count)
                return Failure("Use --help or --version alone.", options);
            return new(null, !showVersion, showVersion, null) { Options = options };
        }

        string first = arguments[start].ToLowerInvariant();
        int depth = CommandSchema.Commands.Keys.FirstOrDefault(key =>
            key.Split(' ')[0] == first)?.Split(' ').Length ?? 1;
        string[] path = arguments.Skip(start).Take(depth).Select(word => word.ToLowerInvariant()).ToArray();
        if (!CommandSchema.Commands.TryGetValue(string.Join(' ', path), out var schema))
            return Failure(depth == 1 ? "Unknown command." : "Unknown subcommand.", options);
        if (!path.SequenceEqual(schema.Name.Split(' '))) return Failure("Unknown command.", options);
        if (!schema.Validate(arguments.Skip(start + depth), out var values))
            return Failure($"Expected {schema.Syntax}", options) with { InvalidArguments = true };
        if (first == "completion" && values[0] is not ("powershell" or "bash"))
            return Failure("Choose powershell or bash.", options);
        return new(new(path, values, options), first == "help", first == "version", null) { Options = options };
    }

    private static MirrorPulseCliParseResult Failure(
        string message,
        MirrorPulseCliGlobalOptions options) =>
        new(null, false, false, message) { Options = options };

}

public static class MirrorPulseCliHelp
{
    public static string Text => $"""
        {MirrorPulse.Core.ProductInfo.Name} command line

        Usage:
          {MirrorPulseCliApplication.CommandName} [global options] <command> [subcommand] [arguments]

        Global options:
          -h, --help       Show help.
          --version        Show the CLI version.
          --json           Emit schema 1 JSON. Use --json=2 for versioned payloads and paging metadata.
          --no-start       Do not start the Host automatically.
          --developer-mode Allow the configured development Host executable.
          --timeout SEC    Set the total command deadline.
          --language TAG   Choose the language for human-readable output.

        Commands:
        {CommandSchema.Help}

        Use --wait or --detach for background work. Reuse --operation-id when retrying.
        For install and update, supply either PACKAGE or --package FILE.
        For signed forms use --field KEY with a single credential source. Use --revision for edits.
        A saved reference must match the same installation, field and configuration.
        Use --password-stdin or --password-prompt to avoid exposing values in process arguments.
        Use --output only for synchronous diagnostics. Watch emits one JSON result per event.
        """;

    internal static string ForLanguage(ProductText text) => text.Locale.Value == "en-US" ? Text :
        $"""
        {text.Format("Cli.Title", MirrorPulse.Core.ProductInfo.Name)}

        {text.Get("Cli.Usage")}
          {MirrorPulseCliApplication.CommandName} [OPTIONS] <COMMAND> [SUBCOMMAND] [ARGUMENTS]

        {text.Get("Cli.Options")}
          -h, --help       {text.Get("Cli.Help")}
          --version        {text.Get("Cli.Version")}
          --json           {text.Get("Cli.Json")}
          --no-start       {text.Get("Cli.NoStart")}
          --developer-mode {text.Get("Cli.Developer")}
          --timeout SEC    {text.Get("Cli.Timeout")}
          --language TAG   {text.Get("Cli.Language")}

        {text.Get("Cli.Commands")}
        {CommandSchema.Help}

        {text.Get("Cli.Wait")}
        {text.Get("Cli.Install")}
        {text.Get("Cli.SignedForm")}
        {text.Get("Cli.Credentials")}
        {text.Get("Cli.Diagnostics")}
        """;
}
