namespace AloneVpn.Cli;

/// <summary>
/// Minimal option parser: "--name value" pairs first, then positionals.
/// Parsing stops at "--" or at the first positional, so everything after
/// the wrapped command name is passed through untouched.
/// </summary>
internal sealed class ParsedArgs
{
    public Dictionary<string, string> Options { get; } = new(StringComparer.Ordinal);
    public List<string> Positional { get; } = [];

    public static ParsedArgs Parse(string[] args, params string[] valueOptions)
    {
        var parsed = new ParsedArgs();
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg == "--")
            {
                parsed.Positional.AddRange(args[(i + 1)..]);
                break;
            }

            if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                parsed.Positional.AddRange(args[i..]);
                break;
            }

            var name = arg[2..];
            if (!valueOptions.Contains(name))
                throw new UserError($"unknown option {arg}");
            if (i + 1 >= args.Length)
                throw new UserError($"option {arg} needs a value");
            parsed.Options[name] = args[++i];
        }

        return parsed;
    }
}
