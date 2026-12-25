using System.Globalization;
using System.Text;

namespace Chimera.Compiler;

// A program's LLVM IR in the pieces NativeEmitter makes: function and global definitions, each
// with the module it belongs to (IrPiece.Owner, null for helpers and private constants that any
// module may need), and what every module shares: types, declarations and debug metadata.
internal sealed record IrPiece(string Text, string? Owner, string? Declaration);
internal sealed record ProgramIr(string SourcePath, string Triple, IReadOnlyList<string> TypeDefinitions, IReadOnlyList<IrPiece> Globals,
    IReadOnlyList<string> Declarations, IReadOnlyList<IrPiece> Functions, IReadOnlyList<string> Metadata, string NamedMetadata);

// Splits a debug build into one LLVM module per Chimera module, so modules compile in parallel and a
// rebuild compiles only those whose code changed (LlvmBackend.EmitObjects). Each module gets its own
// functions and globals, declarations of what it uses from other modules, and private copies of the
// helpers, constants, types and debug metadata it uses. The copies are numbered in the order the
// module first uses them, so a module's text, and the object it compiles to, change only when its
// own code does, not when another module adds a string or a type.
internal static class IrPartitioner
{
    public sealed record Partition(string Name, string Text);

    private sealed class Definition(IrPiece piece, bool function)
    {
        public IrPiece Piece { get; } = piece;
        public bool Function { get; } = function;
    }

    public static IReadOnlyList<Partition> Split(ProgramIr program)
    {
        var definitions = new Dictionary<string, Definition>(StringComparer.Ordinal);
        foreach (var piece in program.Globals) { definitions[NameAfterAt(piece.Text)] = new(piece, function: false); }
        foreach (var piece in program.Functions) { definitions[NameAfterAt(piece.Text)] = new(piece, function: true); }
        var declarations = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var declaration in program.Declarations) { declarations[NameAfterAt(declaration)] = declaration; }
        var types = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var type in program.TypeDefinitions) { types[TypeName(type)] = type; }
        var metadata = new Dictionary<int, string>();
        foreach (var line in program.Metadata)
        {
            var separator = line.IndexOf(" = ", StringComparison.Ordinal);
            metadata[int.Parse(line.AsSpan(1, separator - 1), CultureInfo.InvariantCulture)] = line[(separator + 3)..];
        }
        var owners = program.Functions.Concat(program.Globals).Select(piece => piece.Owner).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        // One at a time: as a parallel query, this crashed .NET 10 itself about once in 300 builds.
        return owners.Select(owner => Assemble(program, owner, definitions, declarations, types, metadata)).ToArray();
    }

    private static Partition Assemble(ProgramIr program, string owner, Dictionary<string, Definition> definitions,
        Dictionary<string, string> declarations, Dictionary<string, string> types, Dictionary<int, string> metadata)
    {
        var ownGlobals = program.Globals.Where(piece => piece.Owner == owner).ToList();
        var ownFunctions = program.Functions.Where(piece => piece.Owner == owner).ToList();
        var sharedGlobals = new List<IrPiece>();
        var sharedFunctions = new List<IrPiece>();
        var renamed = new Dictionary<string, string>(StringComparer.Ordinal);
        var external = new List<string>();
        var usedDeclarations = new List<string>();
        var usedTypes = new List<string>();
        var metadataOrder = new Dictionary<int, int>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        foreach (var piece in ownGlobals.Concat(ownFunctions)) { seen.Add("@" + NameAfterAt(piece.Text)); }
        queue.Enqueue(program.NamedMetadata);
        foreach (var piece in ownGlobals.Concat(ownFunctions)) { queue.Enqueue(piece.Text); }
        while (queue.Count > 0)
        {
            Scan(queue.Dequeue(), (kind, token) =>
            {
                if (kind == '!')
                {
                    var id = int.Parse(token, CultureInfo.InvariantCulture);
                    if (metadataOrder.ContainsKey(id)) { return; }
                    metadataOrder[id] = metadataOrder.Count;
                    queue.Enqueue(metadata[id]);
                    return;
                }
                if (!seen.Add(kind + token)) { return; }
                if (kind == '%')
                {
                    if (types.TryGetValue(token, out var type)) { usedTypes.Add(type); queue.Enqueue(type); }
                    return;
                }
                if (definitions.TryGetValue(token, out var definition))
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
                        external.Add(declaration);
                        queue.Enqueue(declaration);
                    }
                    return;
                }
                if (declarations.TryGetValue(token, out var declared)) { usedDeclarations.Add(declared); queue.Enqueue(declared); }
            });
        }
        var text = new StringBuilder();
        var name = owner.Length == 0 ? "program" : owner;
        text.Append("source_filename = \"").Append(name).Append("\"\ntarget triple = \"").Append(program.Triple).Append("\"\n");
        foreach (var type in usedTypes) { text.Append(type).Append('\n'); }
        foreach (var piece in ownGlobals) { text.Append(piece.Text).Append('\n'); }
        foreach (var piece in sharedGlobals) { text.Append(piece.Text).Append('\n'); }
        foreach (var line in usedDeclarations.Concat(external)) { text.Append(line).Append('\n'); }
        foreach (var piece in ownFunctions) { text.Append(piece.Text).Append('\n'); }
        // Each module has its own copy of a helper, so the copies are internal.
        foreach (var piece in sharedFunctions)
        {
            text.Append(piece.Text.StartsWith("define internal ", StringComparison.Ordinal) ? piece.Text : "define internal " + piece.Text["define ".Length..]).Append('\n');
        }
        if (program.NamedMetadata.Length != 0)
        {
            text.Append(program.NamedMetadata);
            // In the order of their new numbers, which Rewrite gives them.
            foreach (var id in metadataOrder.OrderBy(pair => pair.Value).Select(pair => pair.Key))
            {
                text.Append('!').Append(id.ToString(CultureInfo.InvariantCulture)).Append(" = ").Append(metadata[id]).Append('\n');
            }
        }
        return new(name, Rewrite(text.ToString(), renamed, metadataOrder));
    }

    // `declare` for a function another module defines, from its definition's first line, such as
    // `define ptr @"chi.markdown.inline"(ptr %env, ...) !dbg !12 {`.
    private static string DeclarationOf(string definition)
    {
        var header = definition[..definition.IndexOf('\n', StringComparison.Ordinal)];
        return "declare " + header["define ".Length..(header.LastIndexOf(')') + 1)];
    }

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
