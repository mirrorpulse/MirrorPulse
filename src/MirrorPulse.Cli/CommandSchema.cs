namespace MirrorPulse.Cli;

internal sealed class CommandSchema
{
    // Lower-case words form a command path. Brackets mark optional arguments,
    // an ellipsis permits repetition and a value placeholder follows its option.
    private const string Usage = """
        help
        version
        update check
        update status
        update enable
        update disable
        completion SHELL
        status
        host status
        host start [--sync-root PATH]
        host stop
        host restart
        host backup
        sync status
        sync blocked [--limit N] [--cursor CURSOR]
        sync pin --path RELATIVE_PATH [--operation-id GUID] [--wait] [--detach]
        sync free-space --path RELATIVE_PATH [--operation-id GUID] [--wait] [--detach]
        sync refresh [--force] [--operation-id GUID] [--wait] [--detach]
        adapter list [--search TEXT] [--sort name|version|maintenance]
        adapter review --package FILE [--public-key PEM]
        adapter publishers
        adapter trust --package FILE --public-key PEM --fingerprint SHA256 --adapter-id ID --publisher NAME --signer NAME --package-sha256 SHA256 [--replace-key SHA256] --confirm
        adapter revoke --adapter-id ID --fingerprint SHA256 --confirm
        adapter install [PACKAGE] [--package FILE] [--operation-id GUID] [--wait] [--detach]
        adapter update [PACKAGE] [--package FILE] [--operation-id GUID] [--wait] [--detach]
        adapter remove --adapter-id ID [--install-id ID]
        adapter uninstall --adapter-id ID [--install-id ID]
        instance list [--search TEXT] [--sort name|version|maintenance]
        instance create --install-id ID --name NAME [--config KEY=VALUE]... [--root KEY=LABEL]... [--secret VALUE] [--password VALUE] [--token VALUE] [--password-stdin] [--password-prompt] [--credential-ref GUID] [--field KEY] [--secret-field KEY=VALUE]... [--authorization ID]... [--disabled] [--first-deployment-only]
        instance configure --instance-id ID --name NAME [--revision GUID] [--config KEY=VALUE]... [--root KEY=LABEL]... [--secret VALUE] [--password VALUE] [--token VALUE] [--password-stdin] [--password-prompt] [--credential-ref GUID] [--field KEY] [--secret-field KEY=VALUE]... [--clear-secret-field KEY]... [--authorization ID]... [--remove-credential]
        credential set --instance-id ID [--revision GUID] [--password VALUE] [--token VALUE] [--password-stdin] [--password-prompt] [--credential-ref GUID] [--field KEY]
        credential remove --instance-id ID [--revision GUID] [--field KEY]
        instance auth-start --install-id ID --callback ID [--config KEY=VALUE]... [--instance-id ID] [--revision GUID] [--draft-id ID]
        instance auth-poll AUTHORIZATION_ID
        instance auth-cancel AUTHORIZATION_ID
        instance check-update --instance-id ID
        instance install-update OFFER_ID
        instance enable --instance-id ID
        instance disable --instance-id ID
        instance retry --instance-id ID
        instance select-version --instance-id ID --install-id ID
        instance remove --instance-id ID [--preview] [--confirm]
        root list
        root prepare-rename ROOT_ID LABEL
        root execute-rename OPERATION_ID
        root cancel-rename OPERATION_ID
        root recover OPERATION_ID
        conflict list [--history] [--limit 1..1000] [--cursor CURSOR]
        conflict show --conflict-id ID [--operation-id GUID]
        conflict snooze --conflict-id ID
        conflict refresh-version --conflict-id GUID --operation-id GUID
        conflict resolve --conflict-id GUID --action ACTION [--snapshot HEX] [--operation-id GUID] [--confirm] [--preserved-side local|remote] [--preserved-path FILE] [--wait]
        operation get --operation-id GUID
        operation cancel --operation-id GUID
        operation watch --operation-id GUID [--cursor N]
        config [--locale LOCALE] [--theme THEME] [--start-with-windows BOOL] [--reset-preferences] [--preview-removal] [--remove-placeholders DIGEST] [--release-online] [--remount] [--unregister-empty-root] [--confirm]
        developer-mode
        startup [--start-with-windows BOOL]
        diagnostics [--preview] [--include-logs] [--output FILE] [--operation-id GUID] [--wait] [--detach]
        namespace member inspect RELATIVE_PATH [--directory]
        namespace member tree MEMBER_ID
        namespace member prepare-move MEMBER_ID PARENT_ID NAME [--operation-id GUID]
        namespace member move OPERATION_ID
        namespace member move-status OPERATION_ID
        namespace member create PARENT_ID NAME [--directory] [--operation-id GUID]
        namespace member prepare-import PARENT_ID NAME SOURCE_PATH [--operation-id GUID]
        namespace member import OPERATION_ID
        namespace member import-status OPERATION_ID
        namespace member prepare-replace MEMBER_ID SOURCE_PATH [--operation-id GUID]
        namespace member replace OPERATION_ID
        namespace member replace-recover OPERATION_ID
        namespace member replacement-status OPERATION_ID
        namespace protection captures ROOT_ID [--after MANIFEST_ID]
        namespace protection recover-tree MANIFEST_ID
        namespace protection initialize [--operation-id GUID]
        namespace protection recover-current [--operation-id GUID]
        namespace protection recover-root ROOT_ID [--operation-id GUID]
        namespace protection initialization-status OPERATION_ID
        namespace protection initializations [--after OPERATION_ID]
        namespace member prepare-retire MEMBER_ID [--recursive] [--operation-id GUID]
        namespace member retire OPERATION_ID [--recursive]
        namespace member retirement-status OPERATION_ID [--recursive]
        namespace remote retirement-status OPERATION_ID
        namespace remote retirements ROOT_ID [--after-operation-id OPERATION_ID] [--limit 1..64]
        namespace remote delete-status COMMAND_ID
        namespace remote update-status OPERATION_ID
        namespace transfer status OPERATION_ID
        namespace transfer list ROOT_ID
        namespace transfer prepare OPERATION_ID SOURCE_MEMBER_ID TARGET_PARENT_ID NAME
        namespace transfer move OPERATION_ID SOURCE_MEMBER_ID TARGET_PARENT_ID NAME
        namespace transfer resume OPERATION_ID
        namespace remote updates ROOT_ID
        namespace remote recover-update OPERATION_ID
        namespace remote deletes ROOT_ID [--after-command-id COMMAND_ID] [--limit 1..64]
        namespace remote recover-delete COMMAND_ID
        namespace birth recover RECOVERY_ID
        """;

    private sealed record Option(bool RequiresValue, bool Required, bool Repeat);
    private readonly Dictionary<string, Option> _options = new(StringComparer.OrdinalIgnoreCase);
    private readonly int _positions;
    internal string Name { get; }
    internal string Syntax { get; }
    internal static readonly Dictionary<string, CommandSchema> Commands = Usage.Split('\n',
        StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .Select(line => new CommandSchema(line)).ToDictionary(item => item.Name, StringComparer.OrdinalIgnoreCase);

    private CommandSchema(string line)
    {
        Syntax = line;
        var words = line.Split(' ');
        Name = string.Join(' ', words.TakeWhile(word => char.IsAsciiLetterLower(word[0])));
        for (int i = Name.Split(' ').Length; i < words.Length; i++)
        {
            string word = words[i];
            string key = word.Trim('[', ']', '.');
            if (!key.StartsWith("--", StringComparison.Ordinal)) { _positions++; continue; }
            bool value = !word.EndsWith(']') && i + 1 < words.Length &&
                !words[i + 1].StartsWith('[') && !words[i + 1].StartsWith("--", StringComparison.Ordinal);
            if (value) i++;
            _options.Add(key, new(value, !word.StartsWith('['), words[i].EndsWith("...", StringComparison.Ordinal)));
        }
    }

    internal bool Validate(IEnumerable<string> arguments, out List<string> normalized)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        normalized = [];
        var positional = new List<string>();
        using var input = arguments.GetEnumerator();
        while (input.MoveNext())
        {
            string word = input.Current;
            if (string.IsNullOrWhiteSpace(word) && !(word.Length == 0 && Name == "namespace member inspect"))
                return false;
            if (!word.StartsWith("--", StringComparison.Ordinal))
            {
                if (word.StartsWith('-') || positional.Count == _positions) return false;
                positional.Add(word);
                continue;
            }
            int equals = word.IndexOf('=');
            string name = (equals < 0 ? word : word[..equals]).ToLowerInvariant();
            if (!_options.TryGetValue(name, out var option) || !seen.Add(name) && !option.Repeat) return false;
            normalized.Add(name);
            if (!option.RequiresValue)
            {
                if (equals >= 0) return false;
                continue;
            }
            string? value = equals >= 0 ? word[(equals + 1)..] : input.MoveNext() ? input.Current : null;
            if (string.IsNullOrWhiteSpace(value) || value.StartsWith("--", StringComparison.Ordinal)) return false;
            normalized.Add(value);
        }
        if (_options.Any(item => item.Value.Required && !seen.Contains(item.Key))) return false;
        int sources = seen.Count(key => key is "--password" or "--password-stdin" or "--password-prompt"
            or "--token" or "--credential-ref" or "--secret");
        if (sources > 1 || sources > 0 && seen.Contains("--remove-credential") ||
            sources == 0 && (Name == "credential set" || seen.Contains("--field") && Name != "credential remove"))
            return false;
        if (seen.Contains("--preview") && seen.Overlaps(["--wait", "--detach", "--output"])) return false;
        if (seen.Contains("--wait") && seen.Contains("--detach")) return false;
        if (seen.Contains("--output") && seen.Overlaps(["--wait", "--detach", "--operation-id"])) return false;
        if (Name is "adapter install" or "adapter update")
        {
            if (seen.Contains("--package") == (positional.Count == 1)) return false;
        }
        else if (positional.Count != _positions) return false;
        normalized.InsertRange(0, positional);
        return true;
    }

    internal static IReadOnlyDictionary<string, SortedSet<string>> Suggestions()
    {
        var result = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        SortedSet<string> At(string key)
        {
            if (!result.TryGetValue(key, out var found))
                result[key] = found = new(StringComparer.Ordinal);
            return found;
        }
        At("").UnionWith(["--help", "--version", "--json", "--json=2", "--no-start", "--developer-mode", "--timeout", "--language"]);
        foreach (var rule in Commands.Values)
        {
            string path = "";
            foreach (string word in rule.Name.Split(' '))
            {
                At(path).Add(word);
                path = path.Length == 0 ? word : path + " " + word;
            }
            At(path).UnionWith(rule._options.Keys);
        }
        At("completion").UnionWith(["bash", "powershell"]);
        return result;
    }

    internal static string Help => string.Join(Environment.NewLine, Commands.Values.Select(rule => "  " + rule.Syntax));
}
