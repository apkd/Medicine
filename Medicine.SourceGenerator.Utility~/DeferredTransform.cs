using Microsoft.CodeAnalysis;

/// <summary>
/// A pipeline item that is compared by <see cref="Checksum64ForCache"/> and <see cref="ParseOptions"/>, and runs its
/// transform in the next pipeline step, with <see cref="GetOutput"/>, only when one of them changes.
/// </summary>
/// <remarks>
/// When a new item equals the previous one, Roslyn keeps the previous item. The steps that follow reuse their cached outputs.
/// An item that held a semantic model or symbols would keep their compilation alive until its checksum changes.
/// <see cref="Output"/> captures them only until the next step runs the transform.
/// Then <see cref="Defer{T}"/> drops its factory, so a kept item holds only the output.
/// </remarks>
/// <typeparam name="TOutput">The transform's output.</typeparam>
public record struct DeferredTransform<TOutput> : ISourceGeneratorPassData
    where TOutput : ISourceGeneratorPassData, new()
{
    /// <inheritdoc/>
    public string? SourceGeneratorOutputFilename { get; init; }

    /// <inheritdoc/>
    public string? SourceGeneratorError { get; init; }

    /// <inheritdoc/>
    public LocationInfo? SourceGeneratorLocation { get; set; }

    /// <summary>
    /// Value compared by the incremental pipeline to decide whether the cached output is still valid.
    /// </summary>
    public ulong Checksum64ForCache { get; init; }

    /// <summary>
    /// The parse options of the target's tree. The same text parses differently under other preprocessor symbols.
    /// </summary>
    public ParseOptions? ParseOptions { get; init; }

    /// <summary>
    /// The transform; excluded from equality.
    /// </summary>
    public Defer<TOutput>? Output { get; init; }

    /// <summary>
    /// Runs the transform, or returns an output that carries this item's error.
    /// </summary>
    public readonly TOutput GetOutput()
        => Output is { } output
            ? output.Value
            : new() { SourceGeneratorError = SourceGeneratorError, SourceGeneratorLocation = SourceGeneratorLocation };
}
