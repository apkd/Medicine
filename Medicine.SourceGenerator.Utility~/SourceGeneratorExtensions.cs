using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

// ReSharper disable UnusedMember.Global

/// <summary>
/// These extensions wrap various <see cref="IncrementalValueProviderExtensions"/> and
/// <see cref="IncrementalGeneratorInitializationContext"/> methods so that we can have more control over the generator lifecycle.
/// This lets us catch exceptions and handle errors, name the pipeline steps so that their timings can be measured,
/// and wrap the code generation process in a simpler API based on <see cref="SourceWriter"/>.
/// </summary>
public static class SourceGeneratorExtensions
{
    extension<TSource>(IncrementalValueProvider<TSource> source)
    {
        /// <summary>
        /// Projects each input into zero or more outputs with exception handling and a step name.
        /// </summary>
        /// <typeparam name="TResult">Output item type.</typeparam>
        /// <param name="selector">Projection function.</param>
        /// <returns>A provider that emits the projected outputs.</returns>
        public IncrementalValuesProvider<TResult> SelectManyEx<TResult>(
            Func<TSource, CancellationToken, ImmutableArray<TResult>> selector,
            [CallerArgumentExpression(nameof(selector))] string selectorExpression = "",
            [CallerLineNumber] int line = 0
        )
            where TResult : ISourceGeneratorPassData, new()
            => source
                .SelectMany((input, ct) => TrySelectMany(input, ct, selector))
                .WithTrackingName(StepName(selectorExpression, line));

        /// <summary>
        /// Projects each input into zero or more outputs with exception handling and a step name.
        /// </summary>
        /// <typeparam name="TResult">Output item type.</typeparam>
        /// <param name="selector">Projection function.</param>
        /// <returns>A provider that emits the projected outputs.</returns>
        public IncrementalValuesProvider<TResult> SelectManyEx<TResult>(
            Func<TSource, CancellationToken, IEnumerable<TResult>> selector,
            [CallerArgumentExpression(nameof(selector))] string selectorExpression = "",
            [CallerLineNumber] int line = 0
        )
            where TResult : ISourceGeneratorPassData, new()
            => source
                .SelectMany((input, ct) => TrySelectMany(input, ct, (x, y) => selector(x, y).ToImmutableArray()))
                .WithTrackingName(StepName(selectorExpression, line));

        /// <summary>
        /// Projects each input into a single output with exception handling and a step name.
        /// </summary>
        /// <typeparam name="TResult">Output item type.</typeparam>
        /// <param name="selector">Projection function.</param>
        /// <returns>A provider that emits the projected output.</returns>
        public IncrementalValueProvider<TResult> SelectEx<TResult>(
            Func<TSource, CancellationToken, TResult> selector,
            [CallerArgumentExpression(nameof(selector))] string selectorExpression = "",
            [CallerLineNumber] int line = 0
        )
            where TResult : ISourceGeneratorPassData, new()
            => source
                .Select((input, ct) => TrySelect(input, ct, selector))
                .WithTrackingName(StepName(selectorExpression, line));

        /// <summary>
        /// Combines three incremental providers into a single tuple provider.
        /// </summary>
        /// <typeparam name="T2">Second provider value type.</typeparam>
        /// <typeparam name="T3">Third provider value type.</typeparam>
        /// <param name="provider2">Second provider.</param>
        /// <param name="provider3">Third provider.</param>
        /// <returns>A provider that yields values from all three inputs.</returns>
        public IncrementalValueProvider<(TSource First, T2 Second, T3 Third)> Combine<T2, T3>(IncrementalValueProvider<T2> provider2, IncrementalValueProvider<T3> provider3)
            => source
                .Combine(provider2)
                .Combine(provider3)
                .Select((tuple, token) => (tuple.Left.Left, tuple.Left.Right, tuple.Right));
    }

    extension<TSource>(IncrementalValuesProvider<TSource> source)
    {
        /// <summary>
        /// Projects each input into zero or more outputs with exception handling and a step name.
        /// </summary>
        /// <typeparam name="TResult">Output item type.</typeparam>
        /// <param name="selector">Projection function.</param>
        /// <returns>A provider that emits the projected outputs.</returns>
        public IncrementalValuesProvider<TResult> SelectManyEx<TResult>(
            Func<TSource, CancellationToken, ImmutableArray<TResult>> selector,
            [CallerArgumentExpression(nameof(selector))] string selectorExpression = "",
            [CallerLineNumber] int line = 0
        )
            where TResult : ISourceGeneratorPassData, new()
            => source
                .SelectMany((input, ct) => TrySelectMany(input, ct, selector))
                .WithTrackingName(StepName(selectorExpression, line));

        /// <summary>
        /// Projects each input into zero or more outputs with exception handling and a step name.
        /// </summary>
        /// <typeparam name="TResult">Output item type.</typeparam>
        /// <param name="selector">Projection function.</param>
        /// <returns>A provider that emits the projected outputs.</returns>
        public IncrementalValuesProvider<TResult> SelectManyEx<TResult>(
            Func<TSource, CancellationToken, IEnumerable<TResult>> selector,
            [CallerArgumentExpression(nameof(selector))] string selectorExpression = "",
            [CallerLineNumber] int line = 0
        )
            where TResult : ISourceGeneratorPassData, new()
            => source
                .SelectMany((input, ct) => TrySelectMany(input, ct, (x, y) => selector(x, y).ToImmutableArray()))
                .WithTrackingName(StepName(selectorExpression, line));

        /// <summary>
        /// Projects each input into a single output with exception handling and a step name.
        /// </summary>
        /// <typeparam name="TResult">Output item type.</typeparam>
        /// <param name="selector">Projection function.</param>
        /// <returns>A provider that emits the projected output.</returns>
        public IncrementalValuesProvider<TResult> SelectEx<TResult>(
            Func<TSource, CancellationToken, TResult> selector,
            [CallerArgumentExpression(nameof(selector))] string selectorExpression = "",
            [CallerLineNumber] int line = 0
        )
            where TResult : ISourceGeneratorPassData, new()
            => source
                .Select((input, ct) => TrySelect(input, ct, selector))
                .WithTrackingName(StepName(selectorExpression, line));

        /// <summary>
        /// Combines an incremental sequence with two additional providers into a tuple sequence.
        /// </summary>
        /// <typeparam name="T2">Second provider value type.</typeparam>
        /// <typeparam name="T3">Third provider value type.</typeparam>
        /// <param name="provider2">Second provider.</param>
        /// <param name="provider3">Third provider.</param>
        /// <returns>A provider that yields values from all three inputs.</returns>
        public IncrementalValuesProvider<(TSource First, T2 Second, T3 Third)> Combine<T2, T3>(IncrementalValueProvider<T2> provider2, IncrementalValueProvider<T3> provider3)
            => source
                .Combine(provider2)
                .Combine(provider3)
                .Select((tuple, token) => (tuple.Left.Left, tuple.Left.Right, tuple.Right));


    }

    extension(IncrementalGeneratorInitializationContext init)
    {
        /// <summary>
        /// Registers source generation for a single-value provider using the wrapped error-handling pipeline.
        /// </summary>
        /// <typeparam name="TInput">Input item type.</typeparam>
        /// <param name="source">Source provider to consume.</param>
        /// <param name="action">Generation callback that writes into a <see cref="SourceWriter"/>.</param>
        public void RegisterSourceOutputEx<TInput>(
            IncrementalValueProvider<TInput> source,
            Action<SourceProductionContext, SourceWriter, TInput> action
        ) where TInput : ISourceGeneratorPassData
            => init.RegisterSourceOutput(
                source,
                action: (context, input) => GenerateSource(context, input, action)
            );

        /// <summary>
        /// Registers source generation for a multi-value provider using the wrapped error-handling pipeline.
        /// </summary>
        /// <typeparam name="TInput">Input item type.</typeparam>
        /// <param name="source">Source provider to consume.</param>
        /// <param name="action">Generation callback that writes into a <see cref="SourceWriter"/>.</param>
        public void RegisterSourceOutputEx<TInput>(
            IncrementalValuesProvider<TInput> source,
            Action<SourceProductionContext, SourceWriter, TInput> action
        ) where TInput : ISourceGeneratorPassData
            => init.RegisterSourceOutput(
                source,
                action: (context, input) => GenerateSource(context, input, action)
            );

        /// <summary>
        /// Registers implementation-only source generation for a single-value provider.
        /// </summary>
        /// <typeparam name="TInput">Input item type.</typeparam>
        /// <param name="source">Source provider to consume.</param>
        /// <param name="action">Generation callback that writes into a <see cref="SourceWriter"/>.</param>
        public void RegisterImplementationSourceOutputEx<TInput>(
            IncrementalValueProvider<TInput> source,
            Action<SourceProductionContext, SourceWriter, TInput> action
        ) where TInput : ISourceGeneratorPassData
            => init.RegisterImplementationSourceOutput(
                source,
                action: (context, input) => GenerateSource(context, input, action)
            );

        /// <summary>
        /// Registers implementation-only source generation for a multi-value provider.
        /// </summary>
        /// <typeparam name="TInput">Input item type.</typeparam>
        /// <param name="source">Source provider to consume.</param>
        /// <param name="action">Generation callback that writes into a <see cref="SourceWriter"/>.</param>
        public void RegisterImplementationSourceOutputEx<TInput>(
            IncrementalValuesProvider<TInput> source,
            Action<SourceProductionContext, SourceWriter, TInput> action
        ) where TInput : ISourceGeneratorPassData
            => init.RegisterImplementationSourceOutput(
                source,
                action: (context, input) => GenerateSource(context, input, action)
            );

        /// <summary>
        /// Finds the declarations with an attribute, like <see cref="SyntaxValueProvider.ForAttributeWithMetadataName{T}"/>,
        /// and transforms them with exception handling and a step name. See <see cref="SyntaxScan.ForAttribute"/>.
        /// </summary>
        /// <typeparam name="TResult">Output item type.</typeparam>
        /// <param name="fullyQualifiedMetadataName">Attribute metadata name to match.</param>
        /// <param name="predicate">Syntax predicate used to prefilter nodes.</param>
        /// <param name="transform">Transform applied to each matching attribute context.</param>
        /// <returns>A provider that emits transformed outputs.</returns>
        public IncrementalValuesProvider<TResult> ForAttributeEx<TResult>(
            string fullyQualifiedMetadataName,
            Func<SyntaxNode, CancellationToken, bool> predicate,
            Func<AttributeSyntaxContext, CancellationToken, TResult> transform,
            [CallerLineNumber] int line = 0
        ) where TResult : ISourceGeneratorPassData, new()
            => init
                .ForAttribute(fullyQualifiedMetadataName, predicate)
                .Select((context, ct) =>
                    {
                        try
                        {
                            return transform(context, ct);
                        }
                        catch (Exception exception) when (exception is not OperationCanceledException)
                        {
                            return ErrorResult<TResult>(exception, context.TargetNode.GetLocation());
                        }
                    }
                )
                .WithTrackingName(StepName(fullyQualifiedMetadataName, line));
    }

    /// <summary>
    /// Names a pipeline step after the method that its selector calls and the line of the call,
    /// e.g. <c>TransformBase:136</c>, so that step timings can be told apart.
    /// </summary>
    static string StepName(string selector, int line)
    {
        int arrow = selector.IndexOf("=>", StringComparison.Ordinal);
        var name = arrow < 0 ? selector.Substring(selector.LastIndexOf('.') + 1)
            : calledMethod.Match(selector, arrow) is { Success: true } match ? match.Groups[1].Value
            : "lambda";

        return $"{name}:{line}";
    }

    static readonly Regex calledMethod = new(@"(\w+)\s*[(<]", RegexOptions.CultureInvariant);

    static TResult TrySelect<TSource, TResult>(
        TSource input,
        CancellationToken ct,
        Func<TSource, CancellationToken, TResult> selector
    ) where TResult : ISourceGeneratorPassData, new()
    {
        try
        {
            return selector(input, ct);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ErrorResult<TResult>(exception, input);
        }
    }

    static ImmutableArray<TResult> TrySelectMany<TSource, TResult>(
        TSource input,
        CancellationToken ct,
        Func<TSource, CancellationToken, ImmutableArray<TResult>> selector
    ) where TResult : ISourceGeneratorPassData, new()
    {
        try
        {
            return selector(input, ct);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ImmutableArray.Create(ErrorResult<TResult>(exception, input));
        }
    }

    static TResult ErrorResult<TResult>(Exception exception, object? locationSource) where TResult : ISourceGeneratorPassData, new()
        => locationSource switch
        {
            ISourceGeneratorPassData { SourceGeneratorLocation: { IsInSource: true } location }
                => new() { SourceGeneratorError = $"{exception}", SourceGeneratorLocation = location },
            Location location
                => new() { SourceGeneratorError = $"{exception}", SourceGeneratorLocation = new LocationInfo(location) },
            LocationInfo { IsInSource: true } locationInfo
                => new() { SourceGeneratorError = $"{exception}", SourceGeneratorLocation = locationInfo },
            _
                => new() { SourceGeneratorError = $"{exception}" },
        };

    static void GenerateSource<TInput>(
        SourceProductionContext context,
        TInput input,
        Action<SourceProductionContext, SourceWriter, TInput> action
    ) where TInput : ISourceGeneratorPassData
    {
        using var writer = new SourceWriter();
        string? error = input.SourceGeneratorError;

        // we try to provide the output path even in case of errors
        if (error is not { Length: > 0 } && input.SourceGeneratorOutputFilename is not { Length: > 0 })
            error = "No output filename specified. This is a bug in the source generator.";

        if (error is not { Length: > 0 })
        {
            // main path - try to generate the source
            try
            {
                action(context, writer, input);
                if (writer.IsDirty)
                    AddOutputSourceTextToCompilation(input.SourceGeneratorOutputFilename!, context, writer);

                return;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                error = $"{exception}";
            }
        }

        // handle errors/exceptions
        try
        {
            var errorLocation = input.SourceGeneratorLocation?.ToLocation();
            context.ReportDiagnostic(Diagnostic.Create(descriptor: Utility.ExceptionDiagnosticDescriptor, location: errorLocation, messageArgs: error));

            string filename = input.SourceGeneratorOutputFilename ?? Utility.GetErrorOutputFilename(input.SourceGeneratorLocation, error);
            AddOutputSourceTextToCompilation(filename, context, writer);
        }
        catch (Exception exception)
        {
            context.ReportDiagnostic(Diagnostic.Create(descriptor: Utility.ExceptionDiagnosticDescriptor, location: Location.None, messageArgs: $"{error}\n{exception}"));
        }
    }

    static void AddOutputSourceTextToCompilation(string filename, SourceProductionContext context, SourceWriter writer)
        => context.AddSource(filename, SourceText.From(writer.ToString(), Encoding.UTF8));
}


