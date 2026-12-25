namespace Chimera.Compiler;

public readonly record struct SourceSpan(int Start, int Length);

public sealed class SourceText
{
    public string Path { get; }
    public string Text { get; }

    public SourceText(string path, string text)
    {
        Path = path;
        Text = text.Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    // Where each line starts, for finding the line of a place without reading everything before it.
    private int[]? lines;
    private int[] FindLines()
    {
        var starts = new List<int> { 0 };
        for (var end = Text.IndexOf('\n'); end >= 0; end = Text.IndexOf('\n', end + 1)) { starts.Add(end + 1); }
        return [.. starts];
    }

    public (int Line, int Column, string Text) GetLine(SourceSpan span)
    {
        var start = Math.Clamp(span.Start, 0, Text.Length);
        var starts = lines ??= FindLines();
        var found = Array.BinarySearch(starts, start);
        // Without an exact match, the result is the complement of the next line's index.
        var line = found >= 0 ? found + 1 : ~found;
        var lineStart = starts[line - 1];
        var lineEnd = Text.IndexOf('\n', start);
        if (lineEnd < 0)
        {
            lineEnd = Text.Length;
        }
        return (line, start - lineStart + 1, Text[lineStart..lineEnd]);
    }
}

public sealed record Diagnostic(string Code, SourceSpan Span, string Message, string Help)
{
    public string Format(SourceText source)
    {
        var (line, column, text) = source.GetLine(Span);
        var width = Math.Max(1, Math.Min(Span.Length, text.Length - column + 1));
        return $"{source.Path}:{line}:{column}: {DiagnosticCatalog.Get(Code).Severity} {Code}: {Message}\n" +
            $"{line,5} | {text}\n" +
            $"      | {new string(' ', column - 1)}{new string('^', width)}\n" +
            $"  help: {Help}\n";
    }
}

// `Diagnostic` is the first error found; `Errors` lists every error, in source order.
public sealed class CompilationException(Diagnostic diagnostic, SourceText? source = null) : Exception(diagnostic.Message)
{
    private readonly IReadOnlyList<DiagnosticWithSource>? all;
    public Diagnostic Diagnostic { get; } = diagnostic;
    public SourceText? Document { get; } = source;
    public IReadOnlyList<DiagnosticWithSource> Errors
    {
        get => all ?? (Document is null ? [] : [new(Diagnostic, Document)]);
        init => all = value;
    }
    // Thrown where a name whose declaration already failed is used, so it isn't reported again.
    public bool Silent { get; init; }
}
