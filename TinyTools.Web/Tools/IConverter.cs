namespace TinyTools.Web.Tools;

/// <summary>The concrete source/target formats a conversion is invoked for.</summary>
public sealed record ConversionContext(ConversionFormat From, ConversionFormat To);

/// <summary>
/// Converts the bytes of one supported format into another. Implementations
/// are plain C# classes so they can be unit-tested without MVC.
/// </summary>
public interface IConverter
{
    /// <summary>
    /// Converts <paramref name="input"/> (a stream over the source file) into
    /// the target format named by <paramref name="context"/>. Throw
    /// <see cref="ConversionException"/> for user-facing failures.
    /// </summary>
    Task<Stream> ConvertAsync(
        Stream input,
        ConversionContext context,
        CancellationToken cancellationToken = default);
}

/// <summary>Raised when a conversion fails for a reason worth showing to the user.</summary>
public sealed class ConversionException : Exception
{
    public ConversionException(string message) : base(message)
    {
    }

    public ConversionException(string message, Exception inner) : base(message, inner)
    {
    }
}
