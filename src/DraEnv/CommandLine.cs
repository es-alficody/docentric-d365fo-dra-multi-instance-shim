using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Docentric.DraEnv;

/// <summary>A mistake in how the tool was invoked. Printed without a stack trace.</summary>
internal sealed class UsageException(string message) : Exception(message);

/// <summary>
/// <c>DraEnv &lt;command&gt; [name] [--option value | --option=value | --flag]...</c>
/// </summary>
internal sealed class CommandLine
{
    private readonly Dictionary<string, string> options;

    private CommandLine(string command, string target, Dictionary<string, string> options)
    {
        Command = command;
        Target = target;
        this.options = options;
    }

    public string Command { get; }

    /// <summary>The one plain argument after the command, such as the environment name.</summary>
    public string Target { get; }

    public static CommandLine Parse(string[] args)
    {
        string command = null;
        string target = null;
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int i = 0;

        if (args.Length > 0 && !args[0].StartsWith("-", StringComparison.Ordinal) && args[0] != "/?")
        {
            command = args[0].ToLowerInvariant();
            i = 1;
        }

        for (; i < args.Length; i++)
        {
            string token = args[i];
            if (token is "-h" or "--help" or "/?")
            {
                return new CommandLine("help", null, options);
            }

            if (!token.StartsWith("--", StringComparison.Ordinal) || token.Length == 2)
            {
                if (target != null || token.StartsWith("-", StringComparison.Ordinal))
                {
                    throw new UsageException($"Unexpected argument '{token}'.");
                }

                target = token;
                continue;
            }

            string name = token.Substring(2);
            string value;
            int eq = name.IndexOf('=');
            if (eq >= 0)
            {
                value = name.Substring(eq + 1);
                name = name.Substring(0, eq);
            }
            else if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                value = args[++i];
            }
            else
            {
                value = "true"; // a flag, such as --force
            }

            options[name] = value;
        }

        return new CommandLine(command, target, options);
    }

    /// <summary>Rejects options the current command does not understand, so typos fail loudly.</summary>
    public void AllowOnly(params string[] names)
    {
        string unknown = options.Keys.FirstOrDefault(k => !names.Contains(k, StringComparer.OrdinalIgnoreCase));
        if (unknown != null)
        {
            throw new UsageException($"'{Command}' does not take --{unknown}.");
        }
    }

    public bool Has(string name) => options.ContainsKey(name);

    public string Get(string name) => options.TryGetValue(name, out string value) ? value : null;

    public string GetPath(string name)
    {
        string value = Get(name);
        return string.IsNullOrWhiteSpace(value) ? null : NormalizePath(value);
    }

    public int? GetInt(string name, int min, int max)
    {
        string value = Get(name);
        if (value == null)
        {
            return null;
        }

        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int result) || result < min || result > max)
        {
            throw new UsageException($"--{name} must be a whole number from {min} to {max}.");
        }

        return result;
    }

    public static string NormalizePath(string path)
    {
        string full = Path.GetFullPath(path.Trim().Trim('"'));
        string root = Path.GetPathRoot(full);
        return full.Length > root.Length ? full.TrimEnd('\\') : full;
    }

    /// <summary>Quotes one argument so that the Windows argv parser reads it back unchanged.</summary>
    public static string Quote(string arg)
    {
        if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '"' }) < 0)
        {
            return arg;
        }

        var sb = new StringBuilder("\"");
        int backslashes = 0;
        foreach (char c in arg)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }

            if (c == '"')
            {
                sb.Append('\\', backslashes * 2 + 1).Append('"');
            }
            else
            {
                sb.Append('\\', backslashes).Append(c);
            }

            backslashes = 0;
        }

        return sb.Append('\\', backslashes * 2).Append('"').ToString();
    }

    public static string Join(IEnumerable<string> args) => string.Join(" ", args.Select(Quote));
}
