namespace ALCops.Engine.Config;

/// <summary>
/// Why the configuration cannot be used. <paramref name="Option"/> is wrong itself, or it names the file that is, and then
/// <paramref name="File"/> is its absolute path. <paramref name="Message"/> names them too, and <paramref name="Fix"/>
/// says what to change.
/// </summary>
internal sealed record ConfigError(string Option, string? File, string Message, string Fix);

/// <summary>The configuration cannot be used. An exception, because nothing can go on without it: it stops startup (D9).</summary>
internal sealed class ConfigException(ConfigError error) : Exception($"{error.Message} {error.Fix}")
{
    public ConfigError Error { get; } = error;
}
