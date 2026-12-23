using System.Text;
using System.Text.RegularExpressions;

namespace McpSentinel.Cli;

/// <summary>
/// What the CLI may assume about where its output goes. Colors and questions are for a person at a terminal only: a
/// pipeline (redirected streams, or a CI variable) gets plain text and is never asked anything.
/// </summary>
public static partial class Terminal
{
    private static readonly string[] CiVariables = ["CI", "TF_BUILD", "GITLAB_CI", "GITHUB_ACTIONS", "JENKINS_URL", "BUILD_BUILDID"];

    public static bool IsCi(Func<string, string?> environment) => CiVariables.Any(v => !string.IsNullOrEmpty(environment(v)));

    /// <summary>Colors: only when the stream is a terminal, and never with NO_COLOR (no-color.org), TERM=dumb or --no-color.</summary>
    public static bool UseColor(bool streamIsTerminal, Func<string, string?> environment, string[] args) =>
        streamIsTerminal && string.IsNullOrEmpty(environment("NO_COLOR")) && environment("TERM") != "dumb" && !args.Contains("--no-color");

    /// <summary>
    /// Whether escape sequences (colors, a line redrawn in place) are interpreted where the output goes. Everywhere but
    /// Windows a terminal does; a Windows console window shows them as text ("[32m✔[0m", seen in real use in cmd.exe)
    /// unless the process asks for them: this asks, and says no when the console cannot.
    /// </summary>
    public static bool EscapeSequencesWork()
    {
        if (!OperatingSystem.IsWindows()) return true;
        try
        {
            return WindowsConsole.Interpret(WindowsConsole.StandardOutput) & WindowsConsole.Interpret(WindowsConsole.StandardError);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static class WindowsConsole
    {
        public const int StandardOutput = -11;
        public const int StandardError = -12;
        private const uint EnableVirtualTerminalProcessing = 0x0004;

        /// <summary>True when the stream is not a console (nothing to ask) or the console now interprets escape sequences.</summary>
        public static bool Interpret(int stream)
        {
            var handle = GetStdHandle(stream);
            if (handle == IntPtr.Zero || handle == new IntPtr(-1) || !GetConsoleMode(handle, out var mode)) return true;
            return (mode & EnableVirtualTerminalProcessing) != 0 || SetConsoleMode(handle, mode | EnableVirtualTerminalProcessing);
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        [System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
        private static extern IntPtr GetStdHandle(int stream);

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        [System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        private static extern bool GetConsoleMode(IntPtr console, out uint mode);

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        [System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        private static extern bool SetConsoleMode(IntPtr console, uint mode);
    }

    /// <summary>
    /// A numbered choice on the terminal, or null when nobody can answer (redirected input or output, CI). The question
    /// goes to stderr so that stdout stays what the command prints. Ctrl+C ends the command as everywhere else.
    /// </summary>
    public static Func<string, IReadOnlyList<string>, string?>? ConsoleChoice(Func<string, string?> environment) =>
        ConsoleChoice(environment, atTerminal: !Console.IsInputRedirected && !Console.IsOutputRedirected && !Console.IsErrorRedirected);

    /// <summary><paramref name="atTerminal"/>: input, output and error are all a terminal. A CI variable still means nobody is there.</summary>
    public static Func<string, IReadOnlyList<string>, string?>? ConsoleChoice(Func<string, string?> environment, bool atTerminal)
    {
        if (!atTerminal || IsCi(environment)) return null;
        return (question, options) => Choose(question, options, Console.In, Console.Error);
    }

    /// <summary>A line of text from the person at the terminal, or null when nobody can answer (as <see cref="ConsoleChoice(Func{string, string?}, bool)"/>).</summary>
    public static Func<string, string?, string?>? ConsoleAsk(Func<string, string?> environment) =>
        ConsoleChoice(environment) is null ? null : (question, fallback) => Ask(question, fallback, Console.In, Console.Error);

    /// <summary>Empty input takes <paramref name="fallback"/>; end of input (nobody is there) is null.</summary>
    public static string? Ask(string question, string? fallback, TextReader input, TextWriter prompt)
    {
        prompt.Write(fallback is null ? $"{question}: " : $"{question} [{fallback}]: ");
        prompt.Flush();
        var line = input.ReadLine();
        if (line is null) return null;
        line = line.Trim();
        return line.Length == 0 ? fallback : line;
    }

    /// <summary>A secret typed at the terminal without being shown, or null when nobody can answer.</summary>
    public static Func<string, string?>? ConsoleSecret(Func<string, string?> environment) =>
        ConsoleChoice(environment) is null ? null : question =>
        {
            // The terminal stops showing what is typed from the first key query on — so before the question is
            // printed: a token pasted the moment the question appears would otherwise still be echoed.
            _ = Console.KeyAvailable;
            Console.Error.Write($"{question}: ");
            var typed = new StringBuilder();
            for (;;)
            {
                var key = Console.ReadKey(intercept: true);   // nothing is echoed, so the token is in no scrollback
                if (key.Key == ConsoleKey.Enter) break;
                if (key.Key == ConsoleKey.Backspace)
                {
                    if (typed.Length > 0) typed.Length--;
                }
                else if (!char.IsControl(key.KeyChar))
                {
                    typed.Append(key.KeyChar);
                }
            }

            Console.Error.WriteLine();
            return typed.ToString();
        };

    public static string? Choose(string question, IReadOnlyList<string> options, TextReader input, TextWriter prompt)
    {
        prompt.WriteLine(question);
        for (var i = 0; i < options.Count; i++) prompt.WriteLine($"  {i + 1}) {options[i]}");
        for (var attempt = 0; attempt < 3; attempt++)
        {
            prompt.Write($"Enter a number (1-{options.Count}), or press Ctrl+C to cancel: ");
            var line = input.ReadLine();
            if (line is null) return null;   // end of input: nobody is there
            line = line.Trim();
            if (int.TryParse(line, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) && n >= 1 && n <= options.Count) return options[n - 1];
            if (options.Contains(line)) return line;
        }

        return null;
    }

    private const string Reset = "\u001b[0m", Bold = "\u001b[1m", Dim = "\u001b[2m", Red = "\u001b[31m", Green = "\u001b[32m", Yellow = "\u001b[33m";

    /// <summary>
    /// Colors for one line of the CLI's own output: marks, verdicts, errors, warnings, headings. The text is unchanged
    /// (strip the escape codes and it is the plain output), so what tools and logs read stays identical.
    /// </summary>
    public static string Colorize(string line)
    {
        if (line.Length == 0) return line;
        if (Mark().Match(line) is { Success: true } mark)
        {
            var color = mark.Groups[2].Value switch { "✔" => Green, "✘" => Red, _ => Yellow };
            return mark.Groups[1].Value + color + mark.Groups[2].Value + Reset + line[mark.Length..];
        }

        if (Verdict().Match(line) is { Success: true } verdict)
        {
            var color = verdict.Groups[2].Value.ToLowerInvariant() switch { "passed" => Green, "failed" => Red, _ => Yellow };
            return Bold + verdict.Groups[1].Value + color + verdict.Groups[2].Value + Reset + line[verdict.Length..];
        }

        if (line.StartsWith("error:", StringComparison.Ordinal)) return Red + "error:" + Reset + line[6..];
        if (line.StartsWith("warning:", StringComparison.Ordinal)) return Yellow + "warning:" + Reset + line[8..];
        if (line.StartsWith("note:", StringComparison.Ordinal) || line.StartsWith("  … ", StringComparison.Ordinal)) return Dim + line + Reset;
        if (Issue().Match(line) is { Success: true } issue)
            return line[..issue.Groups[1].Index] + (issue.Groups[1].Value == "error" ? Red : Yellow) + issue.Groups[1].Value + Reset + line[(issue.Groups[1].Index + issue.Groups[1].Length)..];
        if (line.StartsWith("  Fix: ", StringComparison.Ordinal)) return "  " + Bold + "Fix:" + Reset + line[6..];
        if (Heading().IsMatch(line)) return Bold + line + Reset;
        return line;
    }

    [GeneratedRegex(@"^(\s*)([✔✘!?])(?= )")]
    private static partial Regex Mark();

    [GeneratedRegex(@"^(Result: |Gate: |Quality gate [^:]+: )(Passed|Failed|Errored|passed|failed|inconclusive)\b")]
    private static partial Regex Verdict();

    [GeneratedRegex(@"\)?: (error|warning) [A-Z][A-Z0-9-]*:")]
    private static partial Regex Issue();

    [GeneratedRegex(@"^(?:[A-Z][A-Za-z' ()·,-]{1,60}:|Summary|MCP TestLab .*)$")]
    private static partial Regex Heading();

    /// <summary>The terminal's width in characters, or 0 when it is not known (not a terminal).</summary>
    public static int WindowWidth()
    {
        try
        {
            return Console.WindowWidth;
        }
        catch (Exception ex) when (ex is IOException or PlatformNotSupportedException or InvalidOperationException)
        {
            return 0;
        }
    }

    /// <summary>
    /// A line that is wider than the terminal, as several lines that keep the table's shape: the rest continues under
    /// the last column (the message of a rule, the description of a tool), not at the left edge where the terminal
    /// would put it. Words are never cut, so a path or an address stays in one piece. A width of 0 changes nothing.
    /// </summary>
    public static IReadOnlyList<string> Wrap(string line, int width)
    {
        if (width < 40 || line.Length <= width) return [line];
        var leading = line.Length - line.TrimStart(' ').Length;
        // The last column starts after the last run of two or more spaces that is still in the left half.
        var indent = leading + 4;
        foreach (Match gap in Gap().Matches(line))
        {
            var column = gap.Index + gap.Length;
            if (gap.Index > leading && column <= width / 2) indent = column;
        }

        var lines = new List<string>();
        var current = new StringBuilder();
        foreach (var word in SpacesThenWord().Matches(line).Select(m => m.Value))
        {
            // A word that would not fit on a row of its own either (a long path, a hash) stays where it is: the
            // terminal wraps it, and it can still be selected and opened as one piece.
            var fitsAlone = indent + word.TrimStart(' ').Length <= width;
            if (current.Length > 0 && current.Length + word.Length > width && fitsAlone)
            {
                lines.Add(current.ToString());
                current.Clear().Append(' ', indent).Append(word.TrimStart(' '));
            }
            else
            {
                current.Append(word);
            }
        }

        if (current.Length > 0) lines.Add(current.ToString());
        return lines;
    }

    [GeneratedRegex(" {2,}")]
    private static partial Regex Gap();

    // A "word" is what must stay together: a short bracketed group ("[34 %–100 %]", "(2 of 3)") and a number with its "%".
    [GeneratedRegex(@" *(?:\[[^\]]{0,40}\]|\([^()]{0,40}\)|[^ ]+)(?: %(?= |$))?| +$")]
    private static partial Regex SpacesThenWord();

    /// <summary>
    /// The line a person watches while something runs ("  … scenario [model] trial 2/3"): on a terminal it is redrawn in
    /// place with the time it has taken so far, and removed when the next line is printed. Shared by the writers of
    /// standard output and standard error, so an error never lands in the middle of it.
    /// </summary>
    public sealed class Status(TextWriter terminal, int width, bool color, TimeSpan? redraw = null) : IDisposable
    {
        private const string Erase = "\r\u001b[2K";
        private static readonly string[] Frames = ["⠋", "⠙", "⠹", "⠸", "⠼", "⠴", "⠦", "⠧", "⠇", "⠏"];
        private readonly TimeSpan _redraw = redraw ?? TimeSpan.FromMilliseconds(200);
        private Timer? _timer;
        private string? _text;
        private long _since;
        private int _frame;

        /// <summary>Everything written to the terminal while a status may be shown is written under this lock.</summary>
        public object Gate { get; } = new();

        public const string Prefix = "  … ";

        public void Show(string line)
        {
            _text = line[Prefix.Length..];
            _since = Environment.TickCount64;
            Draw();
            _timer ??= new Timer(_ =>
            {
                lock (Gate)
                {
                    try
                    {
                        if (_text is not null) Draw();
                    }
                    catch (Exception ex) when (ex is IOException or ObjectDisposedException)
                    {
                        _text = null;   // the terminal is gone: a decoration must never end the command
                    }
                }
            }, null, _redraw, _redraw);
        }

        /// <summary>Removes the status line, if one is shown, so that the next line starts on a clean row.</summary>
        public void Clear()
        {
            if (_text is null) return;
            _text = null;
            terminal.Write(Erase);
        }

        private void Draw()
        {
            var seconds = (Environment.TickCount64 - _since) / 1000;
            var text = $"  {Frames[_frame++ % Frames.Length]} {_text}{(seconds > 0 ? $" · {seconds}s" : "")}";
            // Never wider than the row: a wrapped status could not be erased with one carriage return.
            if (width > 0 && text.Length > width - 1) text = text[..(width - 1)];
            terminal.Write(Erase + (color ? Dim + text + Reset : text));
            terminal.Flush();
        }

        public void Dispose()
        {
            lock (Gate)
            {
                _timer?.Dispose();
                _timer = null;
                Clear();
                terminal.Flush();
            }
        }
    }

    /// <summary>
    /// Writes through to <paramref name="inner"/> line by line for a person at a terminal: colors, lines fitted to the
    /// width, and progress in place. Used only when the stream is a terminal — redirected output never passes through it.
    /// </summary>
    public sealed class TerminalWriter(TextWriter inner, bool color, int width = 0, Status? status = null, bool showsStatus = false) : TextWriter
    {
        private readonly StringBuilder _line = new();
        private readonly object _gate = status?.Gate ?? new object();

        public override Encoding Encoding => inner.Encoding;

        public override void Write(char value)
        {
            lock (_gate)
            {
                if (value != '\n')
                {
                    _line.Append(value);
                    return;
                }

                var text = _line.ToString();
                _line.Clear();
                var carriage = text.EndsWith('\r');
                if (carriage) text = text[..^1];
                status?.Clear();
                if (showsStatus && status is not null && text.StartsWith(Status.Prefix, StringComparison.Ordinal))
                {
                    status.Show(text);
                    return;
                }

                var pieces = Wrap(text, width);
                for (var i = 0; i < pieces.Count; i++)
                {
                    // The first piece carries what the line is (a mark, a verdict, "error:"); the rest is its continuation.
                    inner.Write(color && i == 0 ? Colorize(pieces[i]) : pieces[i]);
                    inner.Write(carriage ? "\r\n" : "\n");
                }
            }
        }

        public override void Flush()
        {
            lock (_gate)
            {
                if (_line.Length > 0)
                {
                    status?.Clear();
                    inner.Write(_line.ToString());   // a line without its end (a prompt): as it is
                    _line.Clear();
                }

                inner.Flush();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) Flush();
            base.Dispose(disposing);
        }
    }
}
