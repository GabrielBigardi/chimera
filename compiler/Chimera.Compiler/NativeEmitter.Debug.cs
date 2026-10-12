namespace Chimera.Compiler;

internal sealed partial class NativeEmitter
{
    private readonly List<string> metadata = [];
    private readonly Dictionary<string, int> debugFiles = new(StringComparer.Ordinal);
    private readonly Dictionary<(int Scope, int Line, int Column), int> debugLocations = [];
    private int compileUnit;
    private int subroutineType;
    private readonly List<int> debugFlags = [];

    private int Metadata(string definition)
    {
        var id = metadata.Count;
        metadata.Add($"!{id} = {definition}");
        return id;
    }
    private int DebugFile(SourceText source)
    {
        var path = Path.GetFullPath(source.Path);
        if (debugFiles.TryGetValue(path, out var id)) { return id; }
        id = Metadata($"!DIFile(filename: \"{Escape(Path.GetFileName(path))}\", directory: \"{Escape(Path.GetDirectoryName(path)!)}\")");
        debugFiles.Add(path, id);
        return id;
    }
    private void InitializeDebug()
    {
        if (release) { return; }
        var file = DebugFile(unit.Modules[0].Syntax.Source);
        compileUnit = Metadata($"distinct !DICompileUnit(language: DW_LANG_C, file: !{file}, producer: \"Chimera 0.2.0\", isOptimized: false, runtimeVersion: 0, emissionKind: LineTablesOnly)");
        subroutineType = Metadata("!DISubroutineType(types: !{})");
        debugFlags.Add(Metadata("!{i32 2, !\"Debug Info Version\", i32 3}"));
        debugFlags.Add(Metadata(target.ObjectFormat == "COFF" ? "!{i32 2, !\"CodeView\", i32 1}" : "!{i32 2, !\"Dwarf Version\", i32 4}"));
    }
    private void BeginDebug(FunctionSymbol symbol)
    {
        if (release) { return; }
        var file = DebugFile(symbol.Module.Syntax.Source);
        var line = symbol.Module.Syntax.Source.GetLine(symbol.Span).Line;
        F.Subprogram = Metadata($"distinct !DISubprogram(name: \"{Escape(symbol.Test?.Name ?? symbol.Name)}\", linkageName: \"{Escape(symbol.LinkName)}\", scope: !{file}, file: !{file}, line: {line}, type: !{subroutineType}, scopeLine: {line}, spFlags: DISPFlagDefinition, unit: !{compileUnit})");
        SetDebugLocation(symbol.Span);
    }
    private void SetDebugLocation(SourceSpan span)
    {
        if (F.Subprogram is not { } scope || current.Symbol is null) { return; }
        var (line, column, _) = current.Symbol.Module.Syntax.Source.GetLine(span);
        var key = (scope, line, column);
        if (!debugLocations.TryGetValue(key, out var location))
        {
            location = Metadata($"!DILocation(line: {line}, column: {column}, scope: !{scope})");
            debugLocations.Add(key, location);
        }
        F.Location = location;
    }
    private string DebugMetadata() => release ? "" :
        $"!llvm.dbg.cu = !{{!{compileUnit}}}\n!llvm.module.flags = !{{{string.Join(", ", debugFlags.Select(id => "!" + id))}}}\n" + string.Join('\n', metadata) + "\n";
}
