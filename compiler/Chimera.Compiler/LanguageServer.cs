using System.Text;
using System.Text.Json.Nodes;

namespace Chimera.Compiler;

// `chi lsp` (22.3): a Language Server Protocol server on standard input and output. It checks a
// package whenever one of its files changes and reports diagnostics, and answers hover, go to
// definition, completion, formatting and outline requests. The compiler stops at a program's
// first error, so while code is being typed the server uses the last version that compiled for
// the parts of a file that haven't changed since, and compiles a repaired copy for completion.
public sealed class LanguageServer
{
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private readonly Stream input;
    private readonly Stream output;
    private readonly Dictionary<string, Document> documents = new(PathComparer);
    private readonly Dictionary<string, Analysis> analyses = new(PathComparer);
    private readonly List<JsonObject> outbox = [];
    private bool shuttingDown;

    private sealed record Document(string Uri, string Path, string Text);
    private sealed class Analysis
    {
        public SemanticModel? Current { get; set; }
        public SemanticModel? LastGood { get; set; }
        public HashSet<string> Published { get; } = new(PathComparer);
    }
    private sealed class MethodNotFoundException(string method) : Exception($"unsupported request {method}");

    private LanguageServer(Stream input, Stream output)
    {
        this.input = new BufferedStream(input);
        this.output = output;
    }

    public static Task<int> Run(Stream input, Stream output) => new LanguageServer(input, output).RunAsync();

    private async Task<int> RunAsync()
    {
        while (await ReadAsync() is { } message)
        {
            var method = (string?)message["method"];
            var id = message["id"]?.DeepClone();
            if (method == "exit") { return shuttingDown ? 0 : 1; }
            try
            {
                var result = Handle(method ?? "", message["params"] as JsonObject, id is not null);
                if (id is not null) { await WriteAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result }); }
            }
            catch (Exception error) when (id is not null)
            {
                await Console.Error.WriteLineAsync($"chi lsp: {method}: {error}");
                await WriteAsync(new JsonObject
                {
                    ["jsonrpc"] = "2.0", ["id"] = id,
                    ["error"] = new JsonObject { ["code"] = error is MethodNotFoundException ? -32601 : -32603, ["message"] = error.Message }
                });
            }
            catch (Exception error) { await Console.Error.WriteLineAsync($"chi lsp: {method}: {error}"); }
            foreach (var notification in outbox.ToArray()) { await WriteAsync(notification); }
            outbox.Clear();
        }
        return shuttingDown ? 0 : 1;
    }

    // Messages are `Content-Length: n` headers, a blank line, and n bytes of UTF-8 JSON.
    private async Task<JsonObject?> ReadAsync()
    {
        var length = -1;
        while (true)
        {
            var line = await ReadHeaderAsync();
            if (line is null) { return null; }
            if (line.Length == 0) { break; }
            if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) { length = int.Parse(line[15..].Trim(), System.Globalization.CultureInfo.InvariantCulture); }
        }
        if (length < 0) { throw new InvalidDataException("a message needs a Content-Length header"); }
        var body = new byte[length];
        await input.ReadExactlyAsync(body);
        return JsonNode.Parse(body) as JsonObject;
    }

    private async Task<string?> ReadHeaderAsync()
    {
        var bytes = new List<byte>();
        var buffer = new byte[1];
        while (true)
        {
            if (await input.ReadAsync(buffer) == 0) { return bytes.Count == 0 ? null : Encoding.ASCII.GetString([.. bytes]); }
            if (buffer[0] == '\n') { return Encoding.ASCII.GetString([.. bytes]).TrimEnd('\r'); }
            bytes.Add(buffer[0]);
        }
    }

    private async Task WriteAsync(JsonObject message)
    {
        var body = Encoding.UTF8.GetBytes(message.ToJsonString());
        await output.WriteAsync(Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n"));
        await output.WriteAsync(body);
        await output.FlushAsync();
    }

    private JsonNode? Handle(string method, JsonObject? parameters, bool request)
    {
        switch (method)
        {
            case "initialize":
                return new JsonObject
                {
                    ["capabilities"] = new JsonObject
                    {
                        ["textDocumentSync"] = new JsonObject { ["openClose"] = true, ["change"] = 1 },
                        ["hoverProvider"] = true,
                        ["definitionProvider"] = true,
                        ["completionProvider"] = new JsonObject { ["triggerCharacters"] = new JsonArray(".") },
                        ["documentFormattingProvider"] = true,
                        ["documentSymbolProvider"] = true,
                        ["referencesProvider"] = true,
                        ["renameProvider"] = new JsonObject { ["prepareProvider"] = true },
                        ["signatureHelpProvider"] = new JsonObject { ["triggerCharacters"] = new JsonArray("(", ","), ["retriggerCharacters"] = new JsonArray(",") }
                    },
                    ["serverInfo"] = new JsonObject { ["name"] = "chi", ["version"] = Toolchain.Version }
                };
            case "shutdown":
                shuttingDown = true;
                return null;
            case "textDocument/didOpen":
            {
                var item = parameters!["textDocument"]!;
                Open((string)item["uri"]!, (string)item["text"]!);
                return null;
            }
            case "textDocument/didChange":
            {
                var uri = (string)parameters!["textDocument"]!["uri"]!;
                if (parameters["contentChanges"] is JsonArray { Count: > 0 } changes) { Open(uri, (string)changes[^1]!["text"]!); }
                return null;
            }
            case "textDocument/didClose":
            {
                var uri = (string)parameters!["textDocument"]!["uri"]!;
                if (LocalPath(uri) is { } path && documents.Remove(path)) { Analyze(Root(path)); }
                return null;
            }
            case "textDocument/hover": return Query(parameters!, Hover);
            case "textDocument/definition": return Query(parameters!, Definition);
            case "textDocument/completion": return Query(parameters!, Completion);
            case "textDocument/formatting": return Formatting(parameters!);
            case "textDocument/documentSymbol": return Symbols(parameters!);
            case "textDocument/references": return Query(parameters!, References);
            case "textDocument/prepareRename": return Query(parameters!, PrepareRename);
            case "textDocument/rename": return Query(parameters!, (path, text, offset) => Rename(path, text, offset, (string)parameters!["newName"]!));
            case "textDocument/signatureHelp": return Query(parameters!, SignatureHelp);
            default:
                if (request && !method.StartsWith("$/", StringComparison.Ordinal)) { throw new MethodNotFoundException(method); }
                return null;
        }
    }

    // VS Code escapes a drive's colon (file:///c%3A/src/main.chi), which Uri.LocalPath doesn't
    // read as a drive, so the path is taken from the escaped form: `/c:/src/main.chi` becomes
    // `c:/src/main.chi`, and a host becomes a UNC share.
    internal static string? LocalPath(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed) || !parsed.IsFile) { return null; }
        var path = Uri.UnescapeDataString(parsed.AbsolutePath);
        if (OperatingSystem.IsWindows())
        {
            if (path.Length >= 3 && path[0] == '/' && char.IsAsciiLetter(path[1]) && path[2] == ':') { path = path[1..]; }
            else if (parsed.Host.Length > 0) { path = $"//{parsed.Host}{path}"; }
        }
        return Path.GetFullPath(path);
    }
    private static string Root(string path) => Packages.FindManifest(Path.GetDirectoryName(path)!) ?? path;
    private string UriOf(string path) => documents.TryGetValue(path, out var document) ? document.Uri : new Uri(path).AbsoluteUri;
    private static string Normalized(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    private void Open(string uri, string text)
    {
        if (LocalPath(uri) is not { } path) { return; }
        documents[path] = new(uri, path, text);
        Analyze(Root(path));
    }

    // Compiles the package with the editor's unsaved text and publishes its diagnostics.
    private void Analyze(string root)
    {
        if (PathComparer.Equals(Path.GetDirectoryName(root), StandardCopies)) { return; }
        if (!analyses.TryGetValue(root, out var analysis)) { analyses[root] = analysis = new(); }
        var diagnostics = new Dictionary<string, (SourceText Source, JsonArray Items)>(PathComparer);
        void Report(SourceText? source, Diagnostic diagnostic)
        {
            if (source is null || source.Path.StartsWith('<')) { return; }
            var path = Path.GetFullPath(source.Path);
            if (!diagnostics.TryGetValue(path, out var entry)) { diagnostics[path] = entry = (source, []); }
            entry.Items.Add(DiagnosticJson(source.Text, diagnostic));
        }
        var (model, error) = Compile(root, null);
        if (model is not null)
        {
            foreach (var module in model.Unit.Modules.Where(module => !module.Syntax.Standard))
            {
                var path = Path.GetFullPath(module.Syntax.Source.Path);
                if (!diagnostics.ContainsKey(path)) { diagnostics[path] = (module.Syntax.Source, []); }
            }
            foreach (var found in model.Unit.Diagnostics) { Report(found.Source, found.Diagnostic); }
            analysis.LastGood = model;
        }
        else if (error is CompilationException failure)
        {
            foreach (var found in failure.Errors) { Report(found.Source, found.Diagnostic); }
            if (failure.Errors.Count == 0) { Report(failure.Document, failure.Diagnostic); }
        }
        else if (error is not null)
        {
            // A broken manifest or package layout: show it on the open files of the package.
            foreach (var document in documents.Values.Where(document => PathComparer.Equals(Root(document.Path), root)))
            { Report(new SourceText(document.Path, document.Text), new Diagnostic("CHI0099", new SourceSpan(0, 0), error.Message, "fix chimera.toml or the package layout")); }
        }
        analysis.Current = model;
        foreach (var path in analysis.Published.Where(path => !diagnostics.ContainsKey(path)).ToArray())
        {
            outbox.Add(Notification("textDocument/publishDiagnostics", new JsonObject { ["uri"] = UriOf(path), ["diagnostics"] = new JsonArray() }));
            analysis.Published.Remove(path);
        }
        foreach (var (path, (_, items)) in diagnostics)
        {
            outbox.Add(Notification("textDocument/publishDiagnostics", new JsonObject { ["uri"] = UriOf(path), ["diagnostics"] = items }));
            analysis.Published.Add(path);
        }
    }

    // Compiles a package (or a single file) with the open documents, optionally with one file's text replaced.
    private (SemanticModel? Model, Exception? Error) Compile(string root, (string Path, string Text)? replacement) =>
        CompileWith(root, replacement is { } changed ? new Dictionary<string, string>(PathComparer) { [changed.Path] = changed.Text } : null);

    private (SemanticModel? Model, Exception? Error) CompileWith(string root, IReadOnlyDictionary<string, string>? replacements)
    {
        var overlay = documents.Values.ToDictionary(document => document.Path, document => document.Text, PathComparer);
        foreach (var (file, changed) in replacements ?? new Dictionary<string, string>()) { overlay[file] = changed; }
        try
        {
            var package = Packages.Load(root, overlay, fetch: false);
            var unit = package.Bind(requireMain: false, includeTests: true);
            var texts = package.Modules.Where(module => !module.Standard).ToDictionary(module => Path.GetFullPath(module.Source.Path), module => module.Source.Text, PathComparer);
            return (new SemanticModel(unit, texts), null);
        }
        catch (Exception error) when (error is CompilationException or ArgumentException or IOException or InvalidOperationException or UnauthorizedAccessException or KeyNotFoundException)
        { return (null, error); }
    }

    private static JsonObject DiagnosticJson(string text, Diagnostic diagnostic)
    {
        var severity = DiagnosticCatalog.Get(diagnostic.Code).Severity switch { "error" => 1, "warning" => 2, _ => 3 };
        return new JsonObject
        {
            ["range"] = Range(text, new SourceSpan(diagnostic.Span.Start, Math.Max(diagnostic.Span.Length, 1))),
            ["severity"] = severity,
            ["code"] = diagnostic.Code,
            ["source"] = "chi",
            ["message"] = $"{diagnostic.Message}\nhelp: {diagnostic.Help}"
        };
    }

    private static JsonObject Notification(string method, JsonObject parameters) => new() { ["jsonrpc"] = "2.0", ["method"] = method, ["params"] = parameters };

    // Positions are lines and UTF-16 columns; offsets index the text with \r\n read as \n.
    private static JsonObject Position(string text, int offset)
    {
        offset = Math.Clamp(offset, 0, text.Length);
        var lineStart = offset == 0 ? 0 : text.LastIndexOf('\n', offset - 1) + 1;
        var line = 0;
        for (var index = 0; index < lineStart; index++) { if (text[index] == '\n') { line++; } }
        return new JsonObject { ["line"] = line, ["character"] = offset - lineStart };
    }
    private static JsonObject Range(string text, SourceSpan span) => new() { ["start"] = Position(text, span.Start), ["end"] = Position(text, span.Start + span.Length) };
    private static int Offset(string text, JsonNode position)
    {
        var line = (int)position["line"]!;
        var character = (int)position["character"]!;
        var offset = 0;
        for (var current = 0; current < line; current++)
        {
            var next = text.IndexOf('\n', offset);
            if (next < 0) { return text.Length; }
            offset = next + 1;
        }
        var end = text.IndexOf('\n', offset);
        return Math.Min(offset + character, end < 0 ? text.Length : end);
    }

    private JsonNode? Query(JsonObject parameters, Func<string, string, int, JsonNode?> handler)
    {
        var uri = (string)parameters["textDocument"]!["uri"]!;
        if (LocalPath(uri) is not { } path) { return null; }
        var text = Normalized(documents.TryGetValue(path, out var document) ? document.Text : File.Exists(path) ? File.ReadAllText(path) : "");
        return handler(path, text, Offset(text, parameters["position"]!));
    }

    // The model for `path` as of now, or the last good one where the text before `end` is unchanged.
    private SemanticModel? ModelFor(string path, string text, int end)
    {
        if (!analyses.TryGetValue(Root(path), out var analysis)) { return null; }
        if (analysis.Current is { } current) { return current; }
        if (analysis.LastGood is { } last && last.Texts.TryGetValue(path, out var old))
        {
            var same = 0;
            while (same < old.Length && same < text.Length && old[same] == text[same]) { same++; }
            if (end <= same) { return last; }
        }
        return null;
    }

    private JsonNode? Hover(string path, string text, int offset)
    {
        if (SemanticModel.WordAt(text, offset) is not { } word || ModelFor(path, text, word.Start + word.Length) is not { } model) { return null; }
        var module = model.Unit.Modules.FirstOrDefault(item => !item.Syntax.Standard && PathComparer.Equals(Path.GetFullPath(item.Syntax.Source.Path), path));
        if (module is null) { return null; }
        var (target, _, type) = model.Resolve(module.Syntax.Source.Path, offset);
        if (target is null && type is null) { return null; }
        var markdown = model.Describe(target, type);
        if (markdown.Length == 0) { return null; }
        return new JsonObject { ["contents"] = new JsonObject { ["kind"] = "markdown", ["value"] = markdown }, ["range"] = Range(text, word) };
    }

    private JsonNode? Definition(string path, string text, int offset)
    {
        if (SemanticModel.WordAt(text, offset) is not { } word || ModelFor(path, text, word.Start + word.Length) is not { } model) { return null; }
        var module = model.Unit.Modules.FirstOrDefault(item => !item.Syntax.Standard && PathComparer.Equals(Path.GetFullPath(item.Syntax.Source.Path), path));
        if (module is null) { return null; }
        var (target, _, _) = model.Resolve(module.Syntax.Source.Path, offset);
        if (target is null || model.Location(target) is not var (source, name)) { return null; }
        var file = source.Path.StartsWith('<') ? StandardSource(source) : Path.GetFullPath(source.Path);
        return new JsonObject { ["uri"] = UriOf(file), ["range"] = Range(source.Text, name) };
    }

    // The symbol at `offset`, in a model of the current text (renaming needs one that compiles).
    private (SemanticModel Model, SemanticTarget Target, SourceSpan Word)? TargetAt(string path, string text, int offset, bool current)
    {
        if (SemanticModel.WordAt(text, offset) is not { } word) { return null; }
        var model = current ? analyses.GetValueOrDefault(Root(path))?.Current : ModelFor(path, text, word.Start + word.Length);
        if (model is null) { return null; }
        var module = model.Unit.Modules.FirstOrDefault(item => !item.Syntax.Standard && PathComparer.Equals(Path.GetFullPath(item.Syntax.Source.Path), path));
        if (module is null || model.Resolve(module.Syntax.Source.Path, offset).Target is not { } target) { return null; }
        return (model, target, word);
    }

    private JsonNode? References(string path, string text, int offset)
    {
        if (TargetAt(path, text, offset, false) is not var (model, target, _)) { return null; }
        var locations = new JsonArray();
        foreach (var (source, span, _) in model.References(target))
        { locations.Add(new JsonObject { ["uri"] = UriOf(Path.GetFullPath(source.Path)), ["range"] = Range(source.Text, span) }); }
        return locations;
    }

    // Only names declared in the package's own source can be renamed, while it compiles. A module has its file's name.
    private JsonNode? PrepareRename(string path, string text, int offset)
    {
        if (TargetAt(path, text, offset, true) is not var (model, target, word)) { return null; }
        if (target is BuiltinTarget or ModuleTarget || model.Location(target) is not var (source, _) || source.Path.StartsWith('<')) { return null; }
        return new JsonObject { ["range"] = Range(text, word), ["placeholder"] = text.Substring(word.Start, word.Length) };
    }

    private JsonNode? Rename(string path, string text, int offset, string newName)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(newName, "^[A-Za-z_][A-Za-z0-9_]*$") || Binder.Reserved.Contains(newName) || Types.Names.ContainsKey(newName))
        { throw new InvalidOperationException($"`{newName}` can't be a name: use letters, digits and `_`, and not a keyword or built-in type"); }
        if (TargetAt(path, text, offset, true) is not var (model, target, _))
        { throw new InvalidOperationException("there's nothing to rename here, or the package doesn't compile yet"); }
        if (target is BuiltinTarget or ModuleTarget || model.Location(target) is not var (declared, _) || declared.Path.StartsWith('<'))
        { throw new InvalidOperationException(target is ModuleTarget ? "a module is named after its file; rename the file" : "only names declared in this package can be renamed"); }
        var edits = new Dictionary<string, List<(SourceSpan Span, string Text, SourceText Source)>>(PathComparer);
        foreach (var (source, span, written) in model.References(target))
        {
            var file = Path.GetFullPath(source.Path);
            if (!edits.TryGetValue(file, out var list)) { edits[file] = list = []; }
            list.Add((span, written.Replace("$", newName, StringComparison.Ordinal), source));
        }
        // The renamed package must still compile: a new name can't collide with another.
        var renamed = edits.ToDictionary(pair => pair.Key, pair =>
        {
            var builder = new System.Text.StringBuilder(pair.Value[0].Source.Text);
            foreach (var (span, changed, _) in pair.Value.OrderByDescending(item => item.Span.Start)) { builder.Remove(span.Start, span.Length).Insert(span.Start, changed); }
            return builder.ToString();
        }, PathComparer);
        var (check, error) = CompileWith(Root(path), renamed);
        if (check is null)
        {
            var reason = error is CompilationException failure ? failure.Diagnostic.Message : error?.Message ?? "it no longer compiles";
            throw new InvalidOperationException($"renaming to `{newName}` would break the package: {reason}");
        }
        var changes = new JsonObject();
        foreach (var (file, list) in edits)
        {
            changes[UriOf(file)] = new JsonArray(list.Select(item => (JsonNode)new JsonObject
                { ["range"] = Range(item.Source.Text, item.Span), ["newText"] = item.Text }).ToArray());
        }
        return new JsonObject { ["changes"] = changes };
    }

    private JsonNode? SignatureHelp(string path, string text, int offset)
    {
        if (SemanticModel.EnclosingCall(text, offset) is not { } call || SemanticModel.WordAt(text, call.Open) is not { } callee) { return null; }
        if (ModelFor(path, text, callee.Start + callee.Length) is not { } model) { return null; }
        var module = model.Unit.Modules.FirstOrDefault(item => !item.Syntax.Standard && PathComparer.Equals(Path.GetFullPath(item.Syntax.Source.Path), path));
        if (module is null || model.CallSignature(model.Resolve(module.Syntax.Source.Path, callee.Start).Target) is not var (label, parameters, documentation)) { return null; }
        // A named argument selects its parameter; otherwise the commas count.
        var argumentStart = text.LastIndexOfAny(['(', ','], Math.Max(0, offset - 1)) + 1;
        var named = System.Text.RegularExpressions.Regex.Match(text[argumentStart..offset], "^\\s*([A-Za-z_][A-Za-z0-9_]*)\\s*:(?![:=])");
        var active = named.Success ? parameters.FindIndex(item => item.Name == named.Groups[1].Value) : call.Commas;
        var signature = new JsonObject
        {
            ["label"] = label,
            ["parameters"] = new JsonArray(parameters.Select(item => (JsonNode)new JsonObject { ["label"] = new JsonArray(item.Start, item.End) }).ToArray())
        };
        if (documentation.Length > 0) { signature["documentation"] = new JsonObject { ["kind"] = "markdown", ["value"] = documentation }; }
        return new JsonObject { ["signatures"] = new JsonArray(signature), ["activeSignature"] = 0, ["activeParameter"] = Math.Max(0, active) };
    }

    // `std` lives inside the compiler; a read-only copy on disk lets editors open it. A copy isn't
    // checked, since only the standard library itself may use what's in it.
    private static readonly string StandardCopies = Path.Combine(Path.GetTempPath(), "chimera-std", Toolchain.Version);
    private static string StandardSource(SourceText source)
    {
        Directory.CreateDirectory(StandardCopies);
        var file = Path.Combine(StandardCopies, source.Path.Trim('<', '>') + ".chi");
        if (Current()) { return file; }
        // Several servers can need the same copy at once, so it's written whole before it gets its name.
        var unfinished = $"{file}.{Guid.NewGuid():N}.tmp";
        File.WriteAllText(unfinished, source.Text);
        try { File.Move(unfinished, file, overwrite: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            File.Delete(unfinished);
            if (!File.Exists(file)) { throw; }
        }
        return file;
        bool Current()
        {
            try { return File.Exists(file) && File.ReadAllText(file) == source.Text; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    private JsonNode? Completion(string path, string text, int offset)
    {
        static bool Part(char character) => char.IsAsciiLetterOrDigit(character) || character == '_';
        var start = offset;
        while (start > 0 && Part(text[start - 1])) { start--; }
        var entries = new List<CompletionEntry>();
        if (start > 0 && text[start - 1] == '.')
        {
            var dot = start - 1;
            var receiverStart = ReceiverStart(text, dot);
            var receiver = text[receiverStart..dot];
            // Without the half-typed member the rest of the file usually compiles.
            var (repaired, _) = Compile(Root(path), (path, text.Remove(dot, offset - dot)));
            var model = repaired ?? ModelFor(path, text, dot);
            // Imports and type names sit at the top of a file and rarely change while typing.
            var names = model ?? (analyses.TryGetValue(Root(path), out var analysis) ? analysis.Current ?? analysis.LastGood : null);
            var module = names?.Unit.Modules.FirstOrDefault(item => !item.Syntax.Standard && PathComparer.Equals(Path.GetFullPath(item.Syntax.Source.Path), path));
            if (names is not null && module is not null)
            {
                var sourcePath = module.Syntax.Source.Path;
                var shadowed = model?.VisibleVariables(sourcePath, dot).Any(variable => variable.Name == receiver) ?? false;
                if (!shadowed && module.Imports.GetValueOrDefault(receiver) is ModuleAliasSymbol alias) { entries.AddRange(SemanticModel.ModuleMembers(alias.Module)); }
                else if (!shadowed && names.TypeNamed(module, receiver) is { } type) { entries.AddRange(names.StaticMembers(type)); }
                else if (model?.ReceiverType(sourcePath, dot) is { } receiverType) { entries.AddRange(model.Members(receiverType)); }
            }
        }
        else
        {
            var (repaired, _) = Compile(Root(path), (path, text.Remove(start, offset - start)));
            var model = repaired ?? ModelFor(path, text, start);
            var module = model?.Unit.Modules.FirstOrDefault(item => !item.Syntax.Standard && PathComparer.Equals(Path.GetFullPath(item.Syntax.Source.Path), path));
            if (model is not null && module is not null) { entries.AddRange(model.Names(module.Syntax.Source.Path, start)); }
            entries.AddRange(SemanticModel.Keywords());
        }
        var items = new JsonArray();
        foreach (var entry in entries.DistinctBy(entry => entry.Label))
        {
            var item = new JsonObject { ["label"] = entry.Label, ["kind"] = entry.Kind, ["detail"] = entry.Detail };
            if (entry.Documentation.Length > 0) { item["documentation"] = new JsonObject { ["kind"] = "markdown", ["value"] = entry.Documentation }; }
            items.Add(item);
        }
        return new JsonObject { ["isIncomplete"] = false, ["items"] = items };
    }

    // Where the expression before a `.` starts: names, dots, and balanced brackets.
    private static int ReceiverStart(string text, int dot)
    {
        var index = dot;
        while (index > 0)
        {
            var character = text[index - 1];
            if (char.IsAsciiLetterOrDigit(character) || character is '_' or '.' or '?' or '!') { index--; continue; }
            if (character is ')' or ']')
            {
                var depth = 0;
                var position = index - 1;
                for (; position >= 0; position--)
                {
                    if (text[position] is ')' or ']') { depth++; }
                    else if (text[position] is '(' or '[' && --depth == 0) { break; }
                }
                if (position < 0) { break; }
                index = position;
                continue;
            }
            break;
        }
        return index;
    }

    private JsonNode? Formatting(JsonObject parameters)
    {
        var uri = (string)parameters["textDocument"]!["uri"]!;
        if (LocalPath(uri) is not { } path || !documents.TryGetValue(path, out var document)) { return new JsonArray(); }
        var text = Normalized(document.Text);
        string formatted;
        try { formatted = Formatter.Format(path, text); }
        catch (Exception error) when (error is CompilationException or InvalidOperationException) { return new JsonArray(); }
        if (formatted == text) { return new JsonArray(); }
        return new JsonArray(new JsonObject { ["range"] = Range(text, new SourceSpan(0, text.Length)), ["newText"] = formatted });
    }

    // The outline: declarations and their members, from the parser alone.
    private JsonNode? Symbols(JsonObject parameters)
    {
        var uri = (string)parameters["textDocument"]!["uri"]!;
        if (LocalPath(uri) is not { } path) { return new JsonArray(); }
        var text = Normalized(documents.TryGetValue(path, out var document) ? document.Text : File.Exists(path) ? File.ReadAllText(path) : "");
        ModuleSyntax syntax;
        try { syntax = new Parser(new SourceText(path, text)).ParseModule(Path.GetFileNameWithoutExtension(path)); }
        catch (CompilationException) { return new JsonArray(); }
        JsonObject Symbol(string name, int kind, SourceSpan span, string detail = "", JsonArray? children = null)
        {
            var at = text.IndexOf(name, span.Start, Math.Max(0, Math.Min(span.Length, text.Length - span.Start)), StringComparison.Ordinal);
            var symbol = new JsonObject
            {
                ["name"] = name, ["kind"] = kind, ["detail"] = detail, ["range"] = Range(text, span),
                ["selectionRange"] = Range(text, at < 0 ? new SourceSpan(span.Start, 0) : new SourceSpan(at, name.Length))
            };
            if (children is { Count: > 0 }) { symbol["children"] = children; }
            return symbol;
        }
        IEnumerable<JsonNode> Members(IEnumerable<FunctionDeclaration> members) => members.Select(member => (JsonNode)Symbol(member.Name,
            member.Kind switch { FunctionKind.Property => 7, FunctionKind.Constructor => 9, _ => 6 }, member.Span, Documentation.Signature(syntax.Source, member.Span)));
        var result = new JsonArray();
        foreach (var declaration in syntax.Declarations)
        {
            var signature = Documentation.Signature(syntax.Source, declaration.Span);
            result.Add(declaration switch
            {
                FunctionDeclaration => Symbol(declaration.Name, 12, declaration.Span, signature),
                VariableDeclaration => Symbol(declaration.Name, 13, declaration.Span, signature),
                StructDeclaration structure => Symbol(declaration.Name, structure.IsClass ? 5 : 23, declaration.Span, signature,
                    new JsonArray([.. structure.Fields.Select(field => (JsonNode)Symbol(field.Name, 8, field.Span)), .. Members(structure.Members)])),
                EnumDeclaration enumeration => Symbol(declaration.Name, 10, declaration.Span, signature,
                    new JsonArray([.. enumeration.Cases.Select(item => (JsonNode)Symbol(item.Name, 22, item.Span)), .. Members(enumeration.Members)])),
                InterfaceDeclaration contract => Symbol(declaration.Name, 11, declaration.Span, signature, new JsonArray([.. Members(contract.Members)])),
                ExtensionDeclaration extension => Symbol(signature.Replace("export ", "", StringComparison.Ordinal).Split(" impl ")[0], 3, declaration.Span, signature, new JsonArray([.. Members(extension.Members)])),
                _ => Symbol(declaration.Name, 13, declaration.Span, signature)
            });
        }
        return result;
    }
}
