// Reads the uninstall command lines that installers register, without ever running them through a shell.

namespace Removexa.Windows;

/// <param name="Arguments">Passed on unchanged, because every vendor has its own quoting.</param>
public sealed record CommandLine(string Program, string Arguments);

public static class WinCommand
{
    public static string Expand(string text) =>
        text.Contains('%') ? Environment.ExpandEnvironmentVariables(text) : text;

    /// <summary>System32, from the environment that Windows sets up for every process.</summary>
    public static string SystemDirectory() =>
        Path.Combine(Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows", "System32");

    /// <summary><c>{8-4-4-4-12}</c> in hexadecimal, in upper case.</summary>
    public static string? ProductCode(string text)
    {
        if (text.Length != 38 || text[0] != '{' || text[^1] != '}')
        {
            return null;
        }
        var groups = text[1..^1].Split('-');
        int[] lengths = [8, 4, 4, 4, 12];
        return groups.Length == lengths.Length
            && groups.Zip(lengths).All(pair => pair.First.Length == pair.Second && pair.First.All(char.IsAsciiHexDigit))
                ? text.ToUpperInvariant()
                : null;
    }

    /// <summary>The product code of a command such as <c>MsiExec.exe /I{...}</c>.</summary>
    public static string? MsiCommand(string line)
    {
        line = line.Trim().TrimStart('"');
        var lower = line.ToLowerInvariant();
        var found = lower.IndexOf("msiexec", StringComparison.Ordinal);
        if (found < 0)
        {
            return null;
        }
        var end = found + "msiexec".Length;
        // "msiexec" has to be the program, not a part of an argument.
        if (lower[..end].Contains(".exe", StringComparison.Ordinal) || lower[..end].Contains(" /", StringComparison.Ordinal))
        {
            return null;
        }
        var open = line.IndexOf('{', end);
        return open >= 0 && open + 38 <= line.Length ? ProductCode(line.Substring(open, 38)) : null;
    }

    /// <summary>
    /// Splits program and arguments. Installers often forget the quotes around a path with spaces; then the shortest
    /// existing program wins, like in <c>CreateProcess</c>, but only with a full path. Throws
    /// <see cref="FormatException"/> with the reason for the user.
    /// </summary>
    public static CommandLine Parse(string line, Func<string, bool> exists)
    {
        line = Expand(line.Trim());
        if (line.AsSpan().ContainsAny('\0', '\n', '\r'))
        {
            throw new FormatException("The registered uninstall command is damaged");
        }
        CommandLine command;
        if (line.StartsWith('"'))
        {
            var close = line.IndexOf('"', 1);
            if (close < 0)
            {
                throw new FormatException("The registered uninstall command is damaged");
            }
            command = new CommandLine(line[1..close], line[(close + 1)..].Trim());
        }
        else
        {
            CommandLine? existing = null;
            for (var end = 0; end <= line.Length && existing is null; end++)
            {
                if ((end == line.Length || char.IsWhiteSpace(line[end]))
                    && line[..end] is var program
                    && Path.IsPathFullyQualified(program)
                    && exists(program))
                {
                    existing = new CommandLine(program, line[end..].Trim());
                }
            }
            var space = line.AsSpan().IndexOfAny(' ', '\t');
            command = existing
                ?? (space < 0 ? new CommandLine(line, string.Empty) : new CommandLine(line[..space], line[space..].Trim()));
        }
        // A bare name such as "rundll32.exe" may only mean the one that belongs to Windows.
        string resolved;
        if (Path.IsPathFullyQualified(command.Program))
        {
            resolved = command.Program;
        }
        else if (command.Program.Length > 0 && !command.Program.AsSpan().ContainsAny('\\', '/', ':'))
        {
            resolved = Path.Combine(SystemDirectory(), Path.ChangeExtension(command.Program, "exe"));
        }
        else
        {
            throw new FormatException("The registered uninstall command has no full path");
        }
        return exists(resolved)
            ? command with { Program = resolved }
            : throw new FormatException($"The registered uninstaller {resolved} does not exist any more");
    }
}
