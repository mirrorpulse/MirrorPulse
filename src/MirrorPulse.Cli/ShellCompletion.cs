namespace MirrorPulse.Cli;

internal static class ShellCompletion
{
    internal static string Generate(string alias, string shell)
    {
        var paths = CommandSchema.Suggestions();
        if (shell == "powershell")
        {
            var rows = paths.Select(pair => $"        '{pair.Key}' = '{string.Join(' ', pair.Value)}'");
            return $$"""
                Register-ArgumentCompleter -Native -CommandName '{{alias.Replace("'", "''", StringComparison.Ordinal)}}' -ScriptBlock {
                    param($wordToComplete, $commandAst, $cursorPosition)
                    $paths = @{
                {{string.Join(Environment.NewLine, rows)}}
                    }
                    $path = ''
                    $skip = $false
                    foreach ($part in ($commandAst.CommandElements | Select-Object -Skip 1)) {
                        if ($part.Extent.EndOffset -ge $cursorPosition) { break }
                        $word = $part.Extent.Text
                        if ($skip) { $skip = $false; continue }
                        if ($word -in @('--timeout', '--language')) { $skip = $true; continue }
                        if ($word.StartsWith('-')) { continue }
                        $next = "$path $word".Trim()
                        if ($paths.ContainsKey($next)) { $path = $next }
                    }
                    $paths[$path].Split(' ') | Where-Object {
                        $_ -and $_.StartsWith($wordToComplete, [StringComparison]::OrdinalIgnoreCase)
                    }
                }
                """;
        }

        var cases = paths.Select(pair => $"            '{pair.Key}') choices='{string.Join(' ', pair.Value)}' ;;");
        return $$"""
            _mirrorpulse_complete() {
                local path='' word choices i
                for ((i=0; i<COMP_CWORD; i++)); do
                    word="${COMP_WORDS[i]}"
                    if ((i == 0)); then word=''; fi
                    if [[ $word == --timeout || $word == --language ]]; then ((i+=1)); continue; fi
                    if [[ $word == -* ]]; then continue; fi
                    case "${path:+$path }$word" in
            {{string.Join(Environment.NewLine, cases)}}
                        *) continue ;;
                    esac
                    path="${path:+$path }$word"
                done
                COMPREPLY=()
                for word in $choices; do
                    [[ $word == "${COMP_WORDS[COMP_CWORD]}"* ]] && COMPREPLY+=("$word")
                done
                return 0
            }
            complete -F _mirrorpulse_complete '{{alias.Replace("'", "'\\''", StringComparison.Ordinal)}}'
            """;
    }
}
