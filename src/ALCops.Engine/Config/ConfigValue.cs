namespace ALCops.Engine.Config;

/// <summary>Where a value comes from: an option, with the file it names if it names one, or the default.</summary>
internal sealed record ConfigSource(string Name, string? File = null)
{
    public static ConfigSource Default { get; } = new("default");

    public override string ToString() => File is null ? Name : $"{Name} {File}";
}

internal sealed record ConfigValue<T>(T Value, ConfigSource Source);
