using System.Diagnostics.CodeAnalysis;
using ALCops.Engine.Models;

namespace ALCops.Engine.Services.Operations;

/// <summary>
/// What an operation returns: its result model or a <see cref="ToolError"/>, never both and never neither (D2).
/// A host translates it and adds nothing. An operation throws only when its caller cancelled it; any other
/// exception is a <see cref="ToolErrorCode.Faulted"/> error.
/// </summary>
/// <typeparam name="T">The result model. A host serializes it as this type.</typeparam>
internal sealed class OperationResult<T>
    where T : class
{
    private OperationResult(T? value, ToolError? error)
    {
        Value = value;
        Error = error;
    }

    [MemberNotNullWhen(true, nameof(Value))]
    [MemberNotNullWhen(false, nameof(Error))]
    public bool Succeeded => Error is null;

    /// <summary>The result, or null when the operation failed.</summary>
    public T? Value { get; }

    /// <summary>The error, or null when the operation succeeded.</summary>
    public ToolError? Error { get; }

    public static implicit operator OperationResult<T>(T value) => new(value, null);

    public static implicit operator OperationResult<T>(ToolError error) => new(null, error);
}
