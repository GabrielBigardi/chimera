using System.Globalization;
using System.Text;

namespace Chimera.Compiler;

// A program's LLVM IR in the pieces NativeEmitter makes: function and global definitions, each
// with the module it belongs to (IrPiece.Owner, null for helpers and private constants that any
// module may need), and what every module shares: types, declarations and debug metadata. C can use an
// exported piece by name.
internal sealed record IrPiece(string Text, string? Owner, string? Declaration, bool Exported = false);
internal sealed record ProgramIr(string SourcePath, string Triple, bool Release, IReadOnlyList<string> TypeDefinitions, IReadOnlyList<IrPiece> Globals,
    IReadOnlyList<string> Declarations, IReadOnlyList<IrPiece> Functions, IReadOnlyList<string> Metadata, string NamedMetadata);

// Splits a debug build into one LLVM module per Chimera module, so modules compile in parallel and a
// rebuild compiles only those whose code changed (LlvmBackend.EmitObjects). Each module gets its own
// functions and globals, declarations of what it uses from other modules, and private copies of the
// helpers, constants, types and debug metadata it uses. The copies are numbered in the order the
// module first uses them, so a module's text, and the object it compiles to, change only when its
// own code does, not when another module adds a string or a type. A release build is split in much the
// same way, into units (IrUnits.cs).
internal static partial class IrPartitioner
{
    public sealed record Partition(string Name, string Text);

    private sealed class Definition(IrPiece piece, bool function)
    {
        public IrPiece Piece { get; } = piece;
        public bool Function { get; } = function;
        public string Name { get; } = NameAfterAt(piece.Text);
        // Whether something outside the program's own code can use it: C, or the runtime, which calls the entry.
        public bool Visible => Piece.Exported || Piece.Owner == NativeEmitter.ProgramOwner;
        private string[]? uses;
        // The globals its text names, each once, in the order it first does.
        public string[] Uses => uses ??= FindUses(Piece.Text);
        private static string[] FindUses(string text)
        {
            var names = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            Scan(text, (kind, name) => { if (kind == '@' && seen.Add(name)) { names.Add(name); } });
            return [.. names];
        }
    }

    // A program's code by name.
    private sealed class Code
    {
        private readonly ILookup<string, Definition> globalsOf, functionsOf;
        public ProgramIr Program { get; }
        public Dictionary<string, Definition> Definitions { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> Declarations { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> Types { get; } = new(StringComparer.Ordinal);
        public Dictionary<int, string> Metadata { get; } = [];
        public IReadOnlyList<string> Owners { get; }
        public Code(ProgramIr program)
        {
            Program = program;
            var globals = program.Globals.Select(piece => new Definition(piece, function: false)).ToArray();
            var functions = program.Functions.Select(piece => new Definition(piece, function: true)).ToArray();
            foreach (var definition in globals.Concat(functions)) { Definitions[definition.Name] = definition; }
            foreach (var declaration in program.Declarations) { Declarations[NameAfterAt(declaration)] = declaration; }
            foreach (var type in program.TypeDefinitions) { Types[TypeName(type)] = type; }
            foreach (var line in program.Metadata)
            {
                var separator = line.IndexOf(" = ", StringComparison.Ordinal);
                Metadata[int.Parse(line.AsSpan(1, separator - 1), CultureInfo.InvariantCulture)] = line[(separator + 3)..];
            }
            globalsOf = globals.Where(definition => definition.Piece.Owner is not null).ToLookup(definition => definition.Piece.Owner!, StringComparer.Ordinal);
            functionsOf = functions.Where(definition => definition.Piece.Owner is not null).ToLookup(definition => definition.Piece.Owner!, StringComparer.Ordinal);
            Owners = [.. program.Functions.Concat(program.Globals).Select(piece => piece.Owner).OfType<string>().Distinct(StringComparer.Ordinal)];
        }
        public IEnumerable<Definition> GlobalsOf(string owner) => globalsOf[owner];
        public IEnumerable<Definition> FunctionsOf(string owner) => functionsOf[owner];
    }

    // What one LLVM module defines.
    private sealed record Unit(string Name)
    {
        public List<Definition> Globals { get; } = [];
        public List<Definition> Functions { get; } = [];
        // In a release build, those of other units that it has copies of for LLVM to inline.
        public List<Definition> Imported { get; } = [];
    }

    // What a module is called in LLVM code. What belongs to none, such as the entry, is the program's.
    private static string UnitName(string owner) => owner.Length == 0 ? "program" : owner;

    // `unitSize` is about how large a release build's units are, for tests.
    public static IReadOnlyList<Partition> Split(ProgramIr program, int unitSize = UnitSize)
    {
        var code = new Code(program);
        // One at a time: as a parallel query, this crashed .NET 10 itself about once in 300 builds.
        if (program.Release)
        {
            var shared = new HashSet<string>(StringComparer.Ordinal);
            return Divide(code, unitSize, shared).Select(unit => Assemble(code, unit, shared)).ToArray();
        }
        return code.Owners.Select(owner =>
        {
            var unit = new Unit(UnitName(owner));
            unit.Globals.AddRange(code.GlobalsOf(owner));
            unit.Functions.AddRange(code.FunctionsOf(owner));
            return Assemble(code, unit, null);
        }).ToArray();
    }

    // `shared` are the names visible outside their own unit in a release build. A debug build makes everything visible.
    private static Partition Assemble(Code code, Unit unit, HashSet<string>? shared)
    {
        var sharedGlobals = new List<IrPiece>();
        var sharedFunctions = new List<IrPiece>();
        var renamed = new Dictionary<string, string>(StringComparer.Ordinal);
        var external = new List<string>();
        var usedDeclarations = new List<string>();
        var usedTypes = new List<string>();
        var metadataOrder = new Dictionary<int, int>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        queue.Enqueue(code.Program.NamedMetadata);
        foreach (var definition in unit.Globals.Concat(unit.Functions).Concat(unit.Imported))
        {
            seen.Add("@" + definition.Name);
            queue.Enqueue(definition.Piece.Text);
        }
        while (queue.Count > 0)
        {
            Scan(queue.Dequeue(), (kind, token) =>
            {
                if (kind == '!')
                {
                    var id = int.Parse(token, CultureInfo.InvariantCulture);
                    if (metadataOrder.ContainsKey(id)) { return; }
                    metadataOrder[id] = metadataOrder.Count;
                    queue.Enqueue(code.Metadata[id]);
                    return;
                }
                if (!seen.Add(kind + token)) { return; }
                if (kind == '%')
                {
                    if (code.Types.TryGetValue(token, out var type)) { usedTypes.Add(type); queue.Enqueue(type); }
                    return;
                }
                if (code.Definitions.TryGetValue(token, out var definition))
                {
                    if (definition.Piece.Owner is null)
                    {
                        // Numbered names, such as chi.literal.12, are numbered again for this module.
                        renamed[token] = Stem(token) + "." + renamed.Count.ToString(CultureInfo.InvariantCulture);
                        (definition.Function ? sharedFunctions : sharedGlobals).Add(definition.Piece);
                        queue.Enqueue(definition.Piece.Text);
                    }
                    else
                    {
                        var declaration = definition.Piece.Declaration ?? DeclarationOf(definition.Piece.Text);
                        if (shared is not null && !definition.Visible) { declaration = Hidden(declaration); }
                        external.Add(declaration);
                        queue.Enqueue(declaration);
                    }
                    return;
                }
                if (code.Declarations.TryGetValue(token, out var declared)) { usedDeclarations.Add(declared); queue.Enqueue(declared); }
            });
        }
        var text = new StringBuilder();
        text.Append("source_filename = \"").Append(unit.Name).Append("\"\ntarget triple = \"").Append(code.Program.Triple).Append("\"\n");
        foreach (var type in usedTypes) { text.Append(type).Append('\n'); }
        // In a release build, what a unit defines is visible in the program only when other units use it or it's large, and never outside.
        void Define(Definition definition, string? linkage = null)
        {
            var piece = definition.Piece.Text;
            if (shared is null || definition.Visible) { text.Append(piece).Append('\n'); return; }
            // Linkage comes after `define`, or after `@name =`.
            var before = definition.Function ? "define ".Length : piece.IndexOf(" = ", StringComparison.Ordinal) + " = ".Length;
            text.Append(piece, 0, before).Append(linkage ?? (shared.Contains(definition.Name) ? "hidden " : "internal ")).Append(piece, before, piece.Length - before).Append('\n');
        }
        foreach (var definition in unit.Globals) { Define(definition); }
        foreach (var piece in sharedGlobals) { text.Append(piece.Text).Append('\n'); }
        foreach (var line in usedDeclarations.Concat(external)) { text.Append(line).Append('\n'); }
        foreach (var definition in unit.Functions) { Define(definition); }
        foreach (var definition in unit.Imported) { Define(definition, "available_externally hidden "); }
        // Each module has its own copy of a helper, so the copies are internal.
        foreach (var piece in sharedFunctions)
        {
            text.Append(piece.Text.StartsWith("define internal ", StringComparison.Ordinal) ? piece.Text : "define internal " + piece.Text["define ".Length..]).Append('\n');
        }
        if (code.Program.NamedMetadata.Length != 0)
        {
            text.Append(code.Program.NamedMetadata);
            // In the order of their new numbers, which Rewrite gives them.
            foreach (var id in metadataOrder.OrderBy(pair => pair.Value).Select(pair => pair.Key))
            {
                text.Append('!').Append(id.ToString(CultureInfo.InvariantCulture)).Append(" = ").Append(code.Metadata[id]).Append('\n');
            }
        }
        return new(unit.Name, Rewrite(text.ToString(), renamed, metadataOrder));
    }

    // `declare` for a function another module defines, from its definition's first line, such as
    // `define ptr @"chi.markdown.inline"(ptr %env, ...) !dbg !12 {`.
    private static string DeclarationOf(string definition)
    {
        var header = definition[..definition.IndexOf('\n', StringComparison.Ordinal)];
        return "declare " + header["define ".Length..(header.LastIndexOf(')') + 1)];
    }

    // A declaration of what only the program's own code can use, which LLVM then uses directly, not through
    // a table that other libraries can change.
    private static string Hidden(string declaration) => declaration.StartsWith("declare ", StringComparison.Ordinal)
        ? "declare hidden " + declaration["declare ".Length..]
        : declaration.Replace(" = external ", " = external hidden ", StringComparison.Ordinal);

    // The name after the first `@` of a definition or declaration.
    private static string NameAfterAt(string text)
    {
        var at = text.IndexOf('@', StringComparison.Ordinal);
        if (text[at + 1] == '"') { return text[(at + 2)..text.IndexOf('"', at + 2)]; }
        var end = at + 1;
        while (end < text.Length && IsNameCharacter(text[end])) { end++; }
        return text[(at + 1)..end];
    }

    private static string TypeName(string definition) =>
        definition[1] == '"' ? definition[2..definition.IndexOf('"', 2)] : definition[1..definition.IndexOf(' ', StringComparison.Ordinal)];

    // chi.vtable.item.3.format becomes chi.vtable.item.format: the name without its numbers.
    private static string Stem(string name) =>
        string.Join('.', name.Split('.').Where(part => part.Length == 0 || !part.All(char.IsAsciiDigit)));

    private static bool IsNameCharacter(char character) => char.IsAsciiLetterOrDigit(character) || character is '$' or '.' or '_' or '-';

    // Finds the global names (`@`), named types (`%"..."`) and metadata numbers (`!12`) in IR text,
    // outside string constants. Strings never hold a raw `"`: LLVM writes it as \22.
    private static void Scan(string text, Action<char, string> found)
    {
        for (var index = 0; index < text.Length; index++)
        {
            var character = text[index];
            if (character == '"')
            {
                index = text.IndexOf('"', index + 1);
                if (index < 0) { return; }
            }
            else if (character is '@' or '%' && index + 1 < text.Length && text[index + 1] == '"')
            {
                var end = text.IndexOf('"', index + 2);
                found(character, text[(index + 2)..end]);
                index = end;
            }
            else if (character == '@' && index + 1 < text.Length && IsNameCharacter(text[index + 1]))
            {
                var end = index + 1;
                while (end < text.Length && IsNameCharacter(text[end])) { end++; }
                found('@', text[(index + 1)..end]);
                index = end - 1;
            }
            else if (character == '!' && index + 1 < text.Length && char.IsAsciiDigit(text[index + 1]))
            {
                var end = index + 1;
                while (end < text.Length && char.IsAsciiDigit(text[end])) { end++; }
                found('!', text[(index + 1)..end]);
                index = end - 1;
            }
        }
    }

    // Renames the copied helpers and constants, and numbers metadata from 0 in the order it's used.
    private static string Rewrite(string text, Dictionary<string, string> renamed, Dictionary<int, int> metadata)
    {
        var result = new StringBuilder(text.Length);
        var copied = 0;
        for (var index = 0; index < text.Length; index++)
        {
            var character = text[index];
            if (character == '"')
            {
                var end = text.IndexOf('"', index + 1);
                if (end < 0) { break; }
                index = end;
            }
            else if (character == '@' && index + 1 < text.Length && text[index + 1] == '"')
            {
                var end = text.IndexOf('"', index + 2);
                if (renamed.TryGetValue(text[(index + 2)..end], out var name))
                {
                    result.Append(text, copied, index - copied).Append("@\"").Append(name).Append('"');
                    copied = end + 1;
                }
                index = end;
            }
            else if (character is '@' or '%' && index + 1 < text.Length && text[index + 1] == '"')
            {
                index = text.IndexOf('"', index + 2);
            }
            else if (character == '!' && index + 1 < text.Length && char.IsAsciiDigit(text[index + 1]))
            {
                var end = index + 1;
                while (end < text.Length && char.IsAsciiDigit(text[end])) { end++; }
                var id = int.Parse(text.AsSpan(index + 1, end - index - 1), CultureInfo.InvariantCulture);
                result.Append(text, copied, index - copied).Append('!').Append(metadata[id].ToString(CultureInfo.InvariantCulture));
                copied = end;
                index = end - 1;
            }
        }
        return result.Append(text, copied, text.Length - copied).ToString();
    }
}
