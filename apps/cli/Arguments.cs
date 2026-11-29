namespace PbiOps.Cli;

/// <summary>The command was not one that can be run as written. The message says what to change.</summary>
public sealed class UsageException(string message) : Exception(message);

/// <summary>
/// A command line taken apart: the words in order, and the options. An option
/// that takes a value is written "--name value" or "--name=value" and may be
/// repeated; a switch is written "--name".
/// </summary>
public sealed class Arguments
{
    private static readonly string[] WithValue =
        ["url", "key", "format", "param", "out", "name", "customer", "username", "role", "lifetime", "timeout",
         "item", "label", "environment", "target", "first-wave", "wave-size", "confirm"];

    private static readonly string[] Switches = ["json", "wait", "fail-if-any", "help", "version", "apply", "pause-after-first-wave"];

    private readonly Dictionary<string, List<string>> values = new(StringComparer.Ordinal);
    private readonly HashSet<string> switches = new(StringComparer.Ordinal);

    public List<string> Words { get; } = [];

    public static Arguments Parse(IReadOnlyList<string> args)
    {
        var parsed = new Arguments();
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (arg is "-h") arg = "--help";
            // A lone "-" is a word: it means "read from standard input".
            if (!arg.StartsWith("--", StringComparison.Ordinal) || arg.Length == 2)
            {
                parsed.Words.Add(arg);
                continue;
            }

            var equals = arg.IndexOf('=');
            var name = equals < 0 ? arg[2..] : arg[2..equals];
            if (Switches.Contains(name))
            {
                if (equals >= 0) throw new UsageException($"--{name} takes no value.");
                parsed.switches.Add(name);
            }
            else if (WithValue.Contains(name))
            {
                string value;
                if (equals >= 0) value = arg[(equals + 1)..];
                else if (i + 1 < args.Count) value = args[++i];
                else throw new UsageException($"--{name} needs a value.");
                if (!parsed.values.TryGetValue(name, out var list)) parsed.values[name] = list = [];
                list.Add(value);
            }
            else
            {
                throw new UsageException($"There is no option --{name}.");
            }
        }

        return parsed;
    }

    public bool Has(string name) => switches.Contains(name);

    /// <summary>The value of an option given once, or null when it was not given.</summary>
    public string? One(string name)
    {
        if (!values.TryGetValue(name, out var list)) return null;
        return list.Count == 1 ? list[0] : throw new UsageException($"Give --{name} once.");
    }

    public IReadOnlyList<string> All(string name) => values.TryGetValue(name, out var list) ? list : [];

    /// <summary>Refuses options the command does not know, so a misplaced one is not silently ignored.</summary>
    public void Allow(params string[] names)
    {
        string[] everywhere = ["url", "key", "json", "help", "version"];
        var unknown = values.Keys.Concat(switches).FirstOrDefault(x => !names.Contains(x) && !everywhere.Contains(x));
        if (unknown is not null) throw new UsageException($"--{unknown} does not go with this command.");
    }
}
