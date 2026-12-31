using System.Text;

namespace ALCops.Mcp;

/// <summary>
/// Stands in for <see cref="Console.Out"/> and writes every line to <paramref name="target"/> behind
/// <see cref="Prefix"/>. A line goes out in one piece once it is complete, so what other threads write to stderr
/// does not end up in the middle of it; <see cref="Flush"/> ends an unfinished line.
/// An unfinished line is lost when the process dies without a flush.
/// </summary>
internal sealed class StandardOutputGuard(TextWriter target) : TextWriter
{
    /// <summary>Tells a reader of the log that the line was meant for stdout, so not written by this tool.</summary>
    internal const string Prefix = "stdout> ";

    private readonly StringBuilder line = new();

    public override Encoding Encoding => target.Encoding;

    /// <summary>
    /// Sends what this process writes to <see cref="Console.Out"/> to stderr. The protocol does not notice: the MCP
    /// SDK's stdio transport writes to the stream of <see cref="Console.OpenStandardOutput()"/>, not to
    /// <see cref="Console.Out"/>.
    /// </summary>
    internal static void Install() => Console.SetOut(new StandardOutputGuard(Console.Error));

    // The other overloads of TextWriter end up here. Console.SetOut makes the writer thread-safe.
    public override void Write(char value)
    {
        if (value == '\n')
            EndLine();
        else
            line.Append(value);
    }

    public override void Flush()
    {
        if (line.Length > 0)
            EndLine();
        target.Flush();
    }

    private void EndLine()
    {
        var text = line.ToString().TrimEnd('\r');
        line.Clear();
        target.WriteLine(Prefix + text);
    }
}
