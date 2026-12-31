using System.Text;

namespace ALCops.Mcp;

/// <summary>
/// Stands in for <see cref="Console.Out"/> and writes every line to <paramref name="target"/> behind
/// <see cref="Prefix"/>. A line goes out in one piece once it is complete, so what other threads write to stderr
/// does not end up in the middle of it; <see cref="Flush"/> ends an unfinished line.
/// An unfinished line is lost when the process dies without a flush.
/// </summary>
/// <remarks>
/// A write holds one monitor, that of the synchronized writer that <see cref="Console.SetOut"/> puts around the guard,
/// and never the one of <see cref="Console.Error"/>, because the guard has its own writer over the stderr stream. On
/// Linux and macOS that stream itself does <c>lock (Console.Out)</c> for every write: the guard's thread already holds
/// that monitor and enters it again, and a thread that writes to <see cref="Console.Error"/> takes it second, so the
/// order is always <see cref="Console.Error"/> before <see cref="Console.Out"/>, without a cycle.
/// </remarks>
internal sealed class StandardOutputGuard(TextWriter target) : TextWriter
{
    /// <summary>Tells a reader of the log that the line was meant for stdout, so not written by this tool.</summary>
    internal const string Prefix = "stdout> ";

    // In characters. The writer sends a line that fits in one write, so no other output ends up in the middle of it.
    private const int BufferSize = 4096;

    private readonly StringBuilder line = new();

    public override Encoding Encoding => target.Encoding;

    /// <summary>
    /// Sends what this process writes to <see cref="Console.Out"/> to stderr. The protocol does not notice: the MCP
    /// SDK's stdio transport writes to the stream of <see cref="Console.OpenStandardOutput()"/>, not to
    /// <see cref="Console.Out"/>.
    /// </summary>
    internal static void Install() => Console.SetOut(new StandardOutputGuard(
        // Not Console.Error, which can deadlock (see the remarks). Its encoding has no preamble.
        new StreamWriter(Console.OpenStandardError(), Console.Error.Encoding, BufferSize) { AutoFlush = true }));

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
        IgnoreClosedTarget(target.Flush);
    }

    private void EndLine()
    {
        var text = line.ToString().TrimEnd('\r');
        line.Clear();
        IgnoreClosedTarget(() => target.WriteLine(Prefix + text));
    }

    // The code that prints does not expect its output to fail, and there is nowhere left to report it.
    private static void IgnoreClosedTarget(Action write)
    {
        try
        {
            write();
        }
        catch (IOException)
        {
        }
    }
}
