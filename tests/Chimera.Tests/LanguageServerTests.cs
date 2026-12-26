using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace Chimera.Tests;

// `chi lsp` speaks the Language Server Protocol on standard input and output (22.3). The one written in
// Chimera passes the same tests (SelfHostLanguageServerTests).
public class LanguageServerTests
{
    private protected virtual Task<Client> Start(string directory, IReadOnlyDictionary<string, string>? environment = null) =>
        Task.FromResult(new Client(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet", [typeof(Chimera.Cli.Program).Assembly.Location, "lsp"], directory, environment));

    internal sealed class Client : IAsyncDisposable
    {
        private readonly Process process;
        private readonly Stream input;
        private readonly Stream output;
        private int nextId;
        public List<JsonObject> Notifications { get; } = [];

        public Client(string program, string[] arguments, string directory, IReadOnlyDictionary<string, string>? environment = null)
        {
            var start = new ProcessStartInfo(program)
            {
                UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = directory
            };
            foreach (var argument in arguments) { start.ArgumentList.Add(argument); }
            foreach (var (name, value) in environment ?? new Dictionary<string, string>()) { start.Environment[name] = value; }
            process = Process.Start(start)!;
            process.ErrorDataReceived += (_, _) => { };
            process.BeginErrorReadLine();
            input = process.StandardInput.BaseStream;
            output = process.StandardOutput.BaseStream;
        }

        private async Task Send(JsonObject message)
        {
            var body = Encoding.UTF8.GetBytes(message.ToJsonString());
            await input.WriteAsync(Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n"));
            await input.WriteAsync(body);
            await input.FlushAsync();
        }

        private async Task<JsonObject> Receive()
        {
            var header = new StringBuilder();
            var buffer = new byte[1];
            while (!header.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
            {
                if (await output.ReadAsync(buffer).AsTask().WaitAsync(TimeSpan.FromSeconds(60)) == 0) { throw new EndOfStreamException("the server closed its output"); }
                header.Append((char)buffer[0]);
            }
            var length = int.Parse(header.ToString().Split(':')[1].Trim(), System.Globalization.CultureInfo.InvariantCulture);
            var body = new byte[length];
            await output.ReadExactlyAsync(body).AsTask().WaitAsync(TimeSpan.FromSeconds(60));
            return (JsonObject)JsonNode.Parse(body)!;
        }

        public async Task<JsonNode?> Request(string method, JsonObject? parameters = null)
        {
            var id = ++nextId;
            await Send(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters });
            while (true)
            {
                var message = await Receive();
                if (message["id"] is { } received && (int)received == id)
                {
                    Assert.True(message["error"] is null, $"{method}: {message["error"]?.ToJsonString()}");
                    return message["result"];
                }
                Notifications.Add(message);
            }
        }

        // The error message a request fails with, or null when it has an answer.
        public async Task<string?> Failure(string method, JsonObject? parameters = null)
        {
            var id = ++nextId;
            await Send(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters });
            while (true)
            {
                var message = await Receive();
                if (message["id"] is { } received && (int)received == id) { return (string?)message["error"]?["message"]; }
                Notifications.Add(message);
            }
        }

        public async Task<string> Fails(string method, JsonObject? parameters = null)
        {
            var failure = await Failure(method, parameters);
            Assert.NotNull(failure);
            return failure;
        }

        public Task Notify(string method, JsonObject parameters) => Send(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method, ["params"] = parameters });

        // The diagnostics most recently published for `uri`, after every message sent so far was handled.
        public async Task<JsonArray> Diagnostics(string uri)
        {
            await Request("textDocument/documentSymbol", Document(uri));
            var published = Notifications.LastOrDefault(message => (string?)message["method"] == "textDocument/publishDiagnostics" &&
                string.Equals((string?)message["params"]!["uri"], uri, StringComparison.OrdinalIgnoreCase));
            return (JsonArray)published!["params"]!["diagnostics"]!;
        }

        public async Task<int> Stop()
        {
            await Request("shutdown");
            await Notify("exit", new JsonObject());
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
            return process.ExitCode;
        }

        public async ValueTask DisposeAsync()
        {
            if (!process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); }
            process.Dispose();
        }
    }

    private protected static JsonObject Document(string uri) => new() { ["textDocument"] = new JsonObject { ["uri"] = uri } };
    private protected static JsonObject At(string uri, string text, string marker, int shift = 0)
    {
        var offset = text.IndexOf(marker, StringComparison.Ordinal) + shift;
        Assert.True(offset >= shift, marker);
        return At(uri, text, offset);
    }
    private protected static JsonObject At(string uri, string text, int offset)
    {
        var line = text[..offset].Count(character => character == '\n');
        var character = offset - (text.LastIndexOf('\n', Math.Max(0, offset - 1)) + 1);
        if (offset == 0 || text[offset - 1] == '\n') { character = 0; }
        return new JsonObject { ["textDocument"] = new JsonObject { ["uri"] = uri }, ["position"] = new JsonObject { ["line"] = line, ["character"] = character } };
    }
    private protected static Task Open(Client client, string uri, string text) =>
        client.Notify("textDocument/didOpen", new JsonObject { ["textDocument"] = new JsonObject { ["uri"] = uri, ["languageId"] = "chimera", ["version"] = 1, ["text"] = text } });
    private protected static Task Change(Client client, string uri, string text, int version) =>
        client.Notify("textDocument/didChange", new JsonObject
        {
            ["textDocument"] = new JsonObject { ["uri"] = uri, ["version"] = version },
            ["contentChanges"] = new JsonArray(new JsonObject { ["text"] = text })
        });

    private const string Shapes = "/// Points on a plane.\n\n/// A point.\nexport struct Point\n{\n    x: int\n    /// Up is positive.\n    y: int\n\n" +
        "    /// The sum of both coordinates.\n    total(): int => x + y\n}\n\n/// The origin of the plane.\nexport function origin(): Point => Point(x: 0, y: 0)\n";
    private const string Main = "import shapes\nimport std.fs\n\nfunction main()\n{\n    var start := shapes.origin()\n    var sum := start.total()\n    print(sum + start.y)\n}\n";

    private static async Task<(TemporaryDirectory Temp, string MainUri, string ShapesUri)> Package()
    {
        var temp = new TemporaryDirectory();
        Directory.CreateDirectory(Path.Combine(temp.Path, "src"));
        await File.WriteAllTextAsync(Path.Combine(temp.Path, "chimera.toml"), "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n");
        await File.WriteAllTextAsync(Path.Combine(temp.Path, "src", "shapes.chi"), Shapes);
        await File.WriteAllTextAsync(Path.Combine(temp.Path, "src", "main.chi"), Main);
        return (temp, new Uri(Path.Combine(temp.Path, "src", "main.chi")).AbsoluteUri, new Uri(Path.Combine(temp.Path, "src", "shapes.chi")).AbsoluteUri);
    }

    [Fact]
    public async Task DiagnosticsFollowTheEditorsUnsavedText()
    {
        var (temp, mainUri, _) = await Package();
        using var _ = temp;
        await using var client = await Start(temp.Path);
        var capabilities = await client.Request("initialize", new JsonObject { ["capabilities"] = new JsonObject() });
        Assert.True((bool)capabilities!["capabilities"]!["hoverProvider"]!);
        await client.Notify("initialized", new JsonObject());
        await Open(client, mainUri, Main);
        var diagnostics = await client.Diagnostics(mainUri);
        var unused = Assert.Single(diagnostics);
        Assert.Equal("CHI0301", (string?)unused!["code"]);
        Assert.Equal(2, (int)unused["severity"]!);
        Assert.Equal(1, (int)unused["range"]!["start"]!["line"]!);

        // Every error is published, and a name whose declaration failed isn't reported again.
        var broken = Main.Replace("start.total()", "start.total() + true", StringComparison.Ordinal).Replace("print(sum + start.y)", "print(start.z)", StringComparison.Ordinal);
        await Change(client, mainUri, broken, 2);
        var errors = await client.Diagnostics(mainUri);
        Assert.Equal(2, errors.Count);
        Assert.All(errors, error => Assert.Equal(1, (int)error!["severity"]!));
        Assert.Equal([6, 7], errors.Select(error => (int)error!["range"]!["start"]!["line"]!).ToArray());
        Assert.Contains("help:", (string?)errors[0]!["message"]);

        await Change(client, mainUri, Main.Replace("import std.fs\n", "", StringComparison.Ordinal), 3);
        Assert.Empty(await client.Diagnostics(mainUri));
        Assert.Equal(0, await client.Stop());
    }

    [Fact]
    public async Task HoverAndDefinitionFollowNames()
    {
        var (temp, mainUri, shapesUri) = await Package();
        using var _ = temp;
        await using var client = await Start(temp.Path);
        await client.Request("initialize", new JsonObject { ["capabilities"] = new JsonObject() });
        await Open(client, mainUri, Main);

        var variable = await client.Request("textDocument/hover", At(mainUri, Main, "sum + start"));
        Assert.Contains("var sum: int", (string?)variable!["contents"]!["value"]);
        var function = (string?)(await client.Request("textDocument/hover", At(mainUri, Main, "origin()", 2)))!["contents"]!["value"];
        Assert.Contains("export function origin(): Point", function);
        Assert.Contains("The origin of the plane.", function);
        var field = (string?)(await client.Request("textDocument/hover", At(mainUri, Main, "start.y)", 6)))!["contents"]!["value"];
        Assert.Contains("Point.y: int", field);
        Assert.Contains("Up is positive.", field);
        var module = (string?)(await client.Request("textDocument/hover", At(mainUri, Main, "shapes.origin")))!["contents"]!["value"];
        Assert.Contains("module shapes", module);
        Assert.Contains("Points on a plane.", module);

        var definition = await client.Request("textDocument/definition", At(mainUri, Main, "total()", 1));
        Assert.Equal(shapesUri, (string?)definition!["uri"], ignoreCase: true);
        Assert.Equal(10, (int)definition["range"]!["start"]!["line"]!);
        Assert.Equal(4, (int)definition["range"]!["start"]!["character"]!);
        var local = await client.Request("textDocument/definition", At(mainUri, Main, "start.total", 2));
        Assert.Equal(5, (int)local!["range"]!["start"]!["line"]!);
        // A file the editor hasn't opened is part of the package too.
        var annotation = await client.Request("textDocument/definition", At(shapesUri, Shapes, "Point => ", 1));
        Assert.Equal(3, (int)annotation!["range"]!["start"]!["line"]!);
        Assert.Equal(0, await client.Stop());
    }

    // Names that are easy to get wrong: in lambdas, generic and local functions, shorthand fields, labels,
    // `lock`, and members called like what they're members of.
    private static readonly string Names = """
        import std.fs

        struct Node
        {
            node: int
            depth: int = 0
        }

        mut var total := 0

        function twice<T>(value: T, make: (T) => T): T => make(make(value))

        function record(node: int): Node => ({ node })

        function main()
        {
            var factor := 3
            var node := Node(node: 2, depth: 1)
            function add(first: int, second: int = 1): int => first + second * factor
            for ((left, right) in [(1, 2)])
            {
                print(twice(left, item => item * factor) + add(right, second: 4))
            }
            lock (total)
            {
                total += node.node
            }
            for (item, position in ["a"]) { print("{item} {position} {record(1).node}") }
            try { print(fs.read("x")) } catch (problem: fs.IoError) { print(problem) }
        }

        """.Replace("\r\n", "\n", StringComparison.Ordinal);

    [Fact]
    public async Task EveryNameIsFoundWhereverItsUsed()
    {
        using var temp = new TemporaryDirectory();
        var path = Path.Combine(temp.Path, "main.chi");
        await File.WriteAllTextAsync(path, Names);
        var uri = new Uri(path).AbsoluteUri;
        await using var client = await Start(temp.Path);
        await client.Request("initialize", new JsonObject { ["capabilities"] = new JsonObject() });
        await Open(client, uri, Names);
        Assert.Empty(await client.Diagnostics(uri));
        async Task<string?> Hover(string marker, int shift = 0) => (string?)(await client.Request("textDocument/hover", At(uri, Names, marker, shift)))?["contents"]!["value"];
        Assert.Contains("make: (T) => T", await Hover("make(make"));
        Assert.Contains("var node: Node", await Hover("node.node"));
        Assert.Contains("Node.node: int", await Hover("node.node", 5));
        Assert.Contains("var left: int", await Hover("left, right"));
        Assert.Contains("var position: int", await Hover("position in"));
        Assert.Contains("mut var total: int", await Hover("total)"));
        Assert.Contains("enum IoError", await Hover("IoError"));
        var type = await client.Request("textDocument/definition", At(uri, Names, "Node(node"));
        Assert.Equal((2, 7, 11), ((int)type!["range"]!["start"]!["line"]!, (int)type["range"]!["start"]!["character"]!, (int)type["range"]!["end"]!["character"]!));

        // Renaming finds every use, or what's left wouldn't compile.
        foreach (var (marker, uses) in new[]
        {
            ("factor :=", 3), ("left, right", 2), ("second: int", 3), ("total :=", 3), ("item, position", 2), ("position in", 2), ("problem:", 2), ("value: T", 2), ("node: int\n    depth", 5), ("node: int): Node", 2)
        })
        {
            var rename = At(uri, Names, marker.Replace("\\n", "\n", StringComparison.Ordinal));
            rename["newName"] = "renamed";
            var edits = (JsonArray)((JsonObject)(await client.Request("textDocument/rename", rename))!["changes"]!).Single().Value!;
            Assert.True(edits.Count == uses, $"{marker}: {edits.Count} places");
            // `{ node }` is a field and a parameter, and only one of them changes.
            if (marker.StartsWith("node: int", StringComparison.Ordinal))
            { Assert.Contains(edits, edit => (string?)edit!["newText"] == (uses == 2 ? "node: renamed" : "renamed: node")); }
        }
        var names = Labels(await client.Request("textDocument/completion", At(uri, Names, "print(twice", 6)));
        Assert.Contains("right", names);
        Assert.DoesNotContain("(tuple)", names);
        Assert.Equal(0, await client.Stop());
    }

    private static string[] Labels(JsonNode? list) => ((JsonArray)list!["items"]!).Select(item => (string)item!["label"]!).ToArray();

    private static List<(string File, int Line, int Character)> Places(JsonNode? locations) =>
        ((JsonArray)locations!).Select(location => (Path.GetFileName(new Uri((string)location!["uri"]!).LocalPath),
            (int)location["range"]!["start"]!["line"]!, (int)location["range"]!["start"]!["character"]!)).OrderBy(place => place.Item1).ThenBy(place => place.Item2).ToList();

    [Fact]
    public async Task ReferencesFindUsesLabelsAndDeclarations()
    {
        var (temp, mainUri, shapesUri) = await Package();
        using var _ = temp;
        await using var client = await Start(temp.Path);
        var capabilities = await client.Request("initialize", new JsonObject { ["capabilities"] = new JsonObject() });
        Assert.True((bool)capabilities!["capabilities"]!["referencesProvider"]!);
        await Open(client, mainUri, Main);
        await client.Diagnostics(mainUri);

        // A field: its declaration, a use in a method, the label that builds it, and a use in another module.
        var field = Places(await client.Request("textDocument/references", At(mainUri, Main, "start.y)", 6)));
        Assert.Equal([("main.chi", 7, 22), ("shapes.chi", 7, 4), ("shapes.chi", 10, 24), ("shapes.chi", 14, 47)], field);
        // A function used from another module, and a local variable.
        Assert.Equal([("main.chi", 5, 24), ("shapes.chi", 14, 16)], Places(await client.Request("textDocument/references", At(mainUri, Main, "origin()"))));
        Assert.Equal(3, Places(await client.Request("textDocument/references", At(mainUri, Main, "start :="))).Count);
        Assert.Equal(0, await client.Stop());
    }

    [Fact]
    public async Task RenameChangesEveryReferenceOrRefuses()
    {
        var (temp, mainUri, shapesUri) = await Package();
        using var _ = temp;
        await using var client = await Start(temp.Path);
        await client.Request("initialize", new JsonObject { ["capabilities"] = new JsonObject() });
        await Open(client, mainUri, Main);
        await client.Diagnostics(mainUri);

        var prepared = await client.Request("textDocument/prepareRename", At(mainUri, Main, "start :="));
        Assert.Equal("start", (string?)prepared!["placeholder"]);
        Assert.Null(await client.Request("textDocument/prepareRename", At(mainUri, Main, "print(")));
        Assert.Null(await client.Request("textDocument/prepareRename", At(mainUri, Main, "shapes.")));

        // Renaming a field changes its declaration, the label that sets it, and its uses.
        var rename = At(shapesUri, Shapes, "x: int");
        rename["newName"] = "column";
        var changes = (JsonObject)(await client.Request("textDocument/rename", rename))!["changes"]!;
        var edits = changes.Single().Value!.AsArray();
        Assert.Equal(3, edits.Count);
        Assert.All(edits, edit => Assert.Equal("column", (string?)edit!["newText"]));

        var collision = At(mainUri, Main, "sum :=");
        collision["newName"] = "start";
        Assert.Contains("would break the package", await client.Fails("textDocument/rename", collision));
        var keyword = At(mainUri, Main, "sum :=");
        keyword["newName"] = "while";
        Assert.Contains("can't be a name", await client.Fails("textDocument/rename", keyword));
        Assert.Equal(0, await client.Stop());
    }

    [Fact]
    public async Task SignatureHelpFollowsTheArgumentBeingTyped()
    {
        var (temp, mainUri, _) = await Package();
        using var _ = temp;
        await using var client = await Start(temp.Path);
        await client.Request("initialize", new JsonObject { ["capabilities"] = new JsonObject() });
        var text = Main.Replace("    print(sum + start.y)\n", "    print(sum + start.y)\n    print(shapes.Point(x: 1, y: 2))\n", StringComparison.Ordinal);
        await Open(client, mainUri, text);
        await client.Diagnostics(mainUri);
        var first = await client.Request("textDocument/signatureHelp", At(mainUri, text, "x: 1"));
        Assert.Equal("Point(x: int, y: int)", (string?)first!["signatures"]![0]!["label"]);
        Assert.Equal(0, (int)first["activeParameter"]!);
        var second = await client.Request("textDocument/signatureHelp", At(mainUri, text, " y: 2", 1));
        Assert.Equal(1, (int)second!["activeParameter"]!);
        Assert.Equal(0, await client.Stop());
    }

    [Fact]
    public async Task DocumentsOpenWithTheUrisVisualStudioCodeSends()
    {
        var (temp, mainUri, _) = await Package();
        using var directory = temp;
        var main = EditorUri(new Uri(mainUri).LocalPath);
        await using var client = await Start(temp.Path);
        await client.Request("initialize", new JsonObject { ["capabilities"] = new JsonObject() });
        await Open(client, main, Main);
        // Only the package's deliberate unused import, not a failure to find the package.
        Assert.Equal("CHI0301", (string?)Assert.Single(await client.Diagnostics(main))!["code"]);
        var definition = await client.Request("textDocument/definition", At(main, Main, "origin"));
        Assert.Equal("shapes.chi", Path.GetFileName(new Uri((string)definition!["uri"]!).LocalPath));
        Assert.Equal(0, await client.Stop());
    }

    // A file URI as VS Code writes it: a drive letter in lower case with its colon escaped
    // (file:///c%3A/...), and spaces and other reserved characters escaped.
    private static string EditorUri(string path)
    {
        var parts = path.Replace('\\', '/').Split('/').Select((part, index) =>
            index == 0 && part.Length == 2 && part[1] == ':' ? $"{char.ToLowerInvariant(part[0])}%3A" : Uri.EscapeDataString(part));
        var joined = string.Join('/', parts);
        return "file://" + (joined.StartsWith('/') ? joined : "/" + joined);
    }

    [Fact]
    public async Task DefinitionsInTheStandardLibraryOpenACopyOfIt()
    {
        using var temp = new TemporaryDirectory();
        var path = Path.Combine(temp.Path, "main.chi");
        var text = "import std.fs\n\nfunction main()\n{\n    print(fs.exists(\"x\"))\n}\n";
        await File.WriteAllTextAsync(path, text);
        var uri = new Uri(path).AbsoluteUri;
        await using var client = await Start(temp.Path);
        await client.Request("initialize", new JsonObject { ["capabilities"] = new JsonObject() });
        await Open(client, uri, text);
        var definition = await client.Request("textDocument/definition", At(uri, text, "exists"));
        var target = new Uri((string)definition!["uri"]!).LocalPath;
        Assert.EndsWith("fs.chi", target);
        var copy = await File.ReadAllTextAsync(target);
        Assert.Contains("export function exists(path: string): bool", copy);
        // Looking at it doesn't report errors in it, though only the standard library can use what's there.
        await Open(client, (string)definition["uri"]!, copy);
        await client.Request("textDocument/documentSymbol", Document(uri));
        Assert.DoesNotContain(client.Notifications, message => ((string?)message["params"]?["uri"])?.EndsWith("fs.chi", StringComparison.Ordinal) == true);
        Assert.Equal(0, await client.Stop());
    }

    // Each window of an editor has a server, and all of them open the same copies.
    [Fact]
    public async Task ServersOpenTheStandardLibraryAtOnce()
    {
        using var temp = new TemporaryDirectory();
        var path = Path.Combine(temp.Path, "main.chi");
        const string text = "import std.fs\nimport std.http\n\nfunction main()\n{\n    print(fs.exists(\"x\"))\n    http.get(\"x\")\n}\n";
        await File.WriteAllTextAsync(path, text);
        var uri = new Uri(path).AbsoluteUri;
        var copies = Path.Combine(temp.Path, "temporary");
        Directory.CreateDirectory(copies);
        var environment = new Dictionary<string, string> { ["TEMP"] = copies, ["TMP"] = copies, ["TMPDIR"] = copies };
        var clients = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Start(temp.Path, environment)));
        foreach (var client in clients)
        {
            await client.Request("initialize", new JsonObject { ["capabilities"] = new JsonObject() });
            await Open(client, uri, text);
            await client.Diagnostics(uri);
        }
        for (var round = 0; round < 10; round++)
        {
            if (Directory.Exists(Path.Combine(copies, "chimera-std"))) { Directory.Delete(Path.Combine(copies, "chimera-std"), recursive: true); }
            foreach (var name in new[] { "exists", "get(" })
            {
                var answers = await Task.WhenAll(clients.Select(client => client.Request("textDocument/definition", At(uri, text, name))));
                Assert.All(answers, answer => Assert.True(File.Exists(new Uri((string)answer!["uri"]!).LocalPath)));
            }
        }
        foreach (var client in clients) { await client.DisposeAsync(); }
    }

    [Fact]
    public async Task CompletionWorksWhileTheCodeIsIncomplete()
    {
        var (temp, mainUri, _) = await Package();
        using var _ = temp;
        await using var client = await Start(temp.Path);
        await client.Request("initialize", new JsonObject { ["capabilities"] = new JsonObject() });
        await Open(client, mainUri, Main);

        var members = Main.Replace("print(sum + start.y)", "print(start.)", StringComparison.Ordinal);
        await Change(client, mainUri, members, 2);
        var fields = Labels(await client.Request("textDocument/completion", At(mainUri, members, "start.)", 6)));
        Assert.Contains("x", fields);
        Assert.Contains("y", fields);
        Assert.Contains("total", fields);

        var partial = Main.Replace("print(sum + start.y)", "print(fs.ex", StringComparison.Ordinal);
        await Change(client, mainUri, partial, 3);
        var module = Labels(await client.Request("textDocument/completion", At(mainUri, partial, "fs.ex", 5)));
        Assert.Contains("exists", module);
        Assert.Contains("listDirectory", module);

        var text = Main.Replace("print(sum + start.y)", "var label := \"a\"\n    print(label.)", StringComparison.Ordinal);
        await Change(client, mainUri, text, 4);
        var strings = Labels(await client.Request("textDocument/completion", At(mainUri, text, "label.)", 6)));
        Assert.Contains("padStart", strings);
        Assert.Contains("trim", strings);

        var names = Main.Replace("print(sum + start.y)", "print(su)", StringComparison.Ordinal);
        await Change(client, mainUri, names, 5);
        var visible = Labels(await client.Request("textDocument/completion", At(mainUri, names, "su)", 2)));
        Assert.Contains("sum", visible);
        Assert.Contains("start", visible);
        Assert.Contains("shapes", visible);
        Assert.Contains("while", visible);
        Assert.Contains("print", visible);
        Assert.Equal(0, await client.Stop());
    }

    [Fact]
    public async Task FormattingAndOutlineUseTheParser()
    {
        var (temp, _, shapesUri) = await Package();
        using var _ = temp;
        await using var client = await Start(temp.Path);
        await client.Request("initialize", new JsonObject { ["capabilities"] = new JsonObject() });
        var messy = Shapes.Replace("    x: int", "  x:int", StringComparison.Ordinal);
        await Open(client, shapesUri, messy);
        var edits = (JsonArray)(await client.Request("textDocument/formatting", Document(shapesUri)))!;
        Assert.Equal(Shapes, (string?)Assert.Single(edits)!["newText"]);

        var outline = (JsonArray)(await client.Request("textDocument/documentSymbol", Document(shapesUri)))!;
        Assert.Equal(["Point", "origin"], outline.Select(symbol => (string)symbol!["name"]!).ToArray());
        Assert.Equal(["x", "y", "total"], ((JsonArray)outline[0]!["children"]!).Select(symbol => (string)symbol!["name"]!).ToArray());

        await Change(client, shapesUri, "export struct Point\n{\n", 2);
        Assert.Empty((JsonArray)(await client.Request("textDocument/formatting", Document(shapesUri)))!);
        Assert.Equal(0, await client.Stop());
    }
}
