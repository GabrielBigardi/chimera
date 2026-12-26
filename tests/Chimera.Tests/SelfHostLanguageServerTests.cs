using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Xunit;

namespace Chimera.Tests;

// The language server written in Chimera passes the same tests as the C# one, and gives the same answers
// about every program here, whole, broken and half typed.
[Collection(SelfHostCommandTests.Tests)]
public sealed partial class SelfHostLanguageServerTests(SelfHostCommandTests.Command chi) : LanguageServerTests
{
    private protected override async Task<Client> Start(string directory, IReadOnlyDictionary<string, string>? environment = null) =>
        new(await chi.Program, ["lsp"], directory, chi.Environment.Concat(environment ?? new Dictionary<string, string>()).ToDictionary());
    private Task<Client> StartOther(string directory) => base.Start(directory);

    [GeneratedRegex("//[^\n]*|\"(?:\\\\.|[^\"\\\\\n])*\"|'(?:\\\\.|[^'\\\\\n])+'|(?<name>[A-Za-z_][A-Za-z0-9_]*)")]
    private static partial Regex Names();
    // The C# server opens copies of the standard library's files, and the other the files themselves.
    [GeneratedRegex("^file:///.*/(?:chimera-std/[0-9.]+/std\\.|std/)(?=[a-z]+\\.chi$)")]
    private static partial Regex LibraryFile();

    private static JsonNode? Normalized(JsonNode? value) => value switch
    {
        // Variables come in the order each server finds them, and editors sort them.
        JsonObject { Count: 2 } list when list["items"] is JsonArray items => new JsonArray([.. items.OrderBy(item => (string)item!["label"]!, StringComparer.Ordinal).Select(item => item!.DeepClone())]),
        JsonObject fields => new JsonObject(fields.Select(pair => KeyValuePair.Create(pair.Key.StartsWith("file:", StringComparison.Ordinal) ? Address(pair.Key) : pair.Key, Normalized(pair.Value)))),
        JsonArray items => new JsonArray([.. items.Select(Normalized)]),
        JsonValue text when text.TryGetValue<string>(out var address) && address.StartsWith("file:", StringComparison.Ordinal) => Address(address),
        _ => value?.DeepClone()
    };
    private static string Address(string uri) => LibraryFile().Replace(Uri.UnescapeDataString(uri), "std:");

    // The last diagnostics each file got since the last time.
    private static string Diagnostics(Client client)
    {
        var last = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var message in client.Notifications)
        {
            last[Address((string)message["params"]!["uri"]!)] =
                string.Join("\n", ((JsonArray)message["params"]!["diagnostics"]!).Select(item => item!.ToJsonString()).Order(StringComparer.Ordinal));
        }
        client.Notifications.Clear();
        return string.Join("\n", last.Select(pair => pair.Key + "\n" + pair.Value));
    }

    // A mistake in the compiler, such as an index out of range, ends the process that has it. `chi lsp` answers for
    // that one, starts another and gives it the open files again, without the last one that changed if it can't be read.
    [Fact]
    public async Task CarriesOnAfterAMistakeInTheCompiler()
    {
        using var temporary = new TemporaryDirectory();
        string Write(string name, string text)
        {
            var path = Path.Combine(temporary.Path, name);
            File.WriteAllText(path, text);
            return new Uri(path).AbsoluteUri;
        }
        const string First = "function twice(n: int): int => n * 2\nfunction main() { print(twice(4)) }\n";
        const string Second = "function thrice(n: int): int => n * 3\nfunction main() { print(thrice(4)) }\n";
        var (first, second) = (Write("first.chi", First), Write("second.chi", Second));
        async Task Knows(Client client, string uri, string text, string name) => Assert.Contains($"function {name}(n: int): int",
            (await client.Request("textDocument/hover", At(uri, text, name + "(4)")))!["contents"]!["value"]!.ToString(), StringComparison.Ordinal);

        await using (var client = await Start(temporary.Path, new Dictionary<string, string> { ["CHIMERA_TEST_SERVER_FAULT"] = "textDocument/references" }))
        {
            await client.Request("initialize");
            await Open(client, first, First);
            await Knows(client, first, First, "twice");
            Assert.Contains("a mistake in chi", await client.Fails("textDocument/references", At(first, First, "twice")), StringComparison.Ordinal);
            await Knows(client, first, First, "twice");
            Assert.Equal(0, await client.Stop());
        }
        // The next question can come before `chi lsp` has seen that the server ended, or after.
        foreach (var wait in new[] { 0, 500 })
        {
            await using var client = await Start(temporary.Path, new Dictionary<string, string> { ["CHIMERA_TEST_SERVER_FAULT"] = "faulty" });
            await client.Request("initialize");
            await Open(client, first, First);
            await Open(client, second, Second);
            await Knows(client, second, Second, "thrice");
            await Change(client, second, Second + "// faulty\n", 2);
            await Task.Delay(wait);
            // The server that ends may get the question, and the next one, which can't read the file either, does. The one
            // after that goes without the file.
            var failures = 0;
            while (await client.Failure("textDocument/hover", At(first, First, "twice(4)")) is not null) { failures++; }
            Assert.InRange(failures, 1, 2);
            await Knows(client, first, First, "twice");
            var better = Second.Replace("thrice", "triple", StringComparison.Ordinal);
            await Change(client, second, better, 3);
            await Knows(client, second, better, "triple");
            await Knows(client, first, First, "twice");
            Assert.Equal(0, await client.Stop());
        }
    }

    [Fact]
    public async Task AnswersTheSameQuestions()
    {
        var folder = AppContext.BaseDirectory;
        var files = Directory.EnumerateFiles(Path.Combine(folder, "run"), "*.chi").Concat(Directory.EnumerateFiles(Path.Combine(folder, "examples"), "*.chi", SearchOption.AllDirectories))
            .Where(file => !file.Contains(Path.DirectorySeparatorChar + "build" + Path.DirectorySeparatorChar)).Order(StringComparer.Ordinal).ToArray();
        await chi.Program;
        var (asked, wrong) = (0, new List<string>());
        await Parallel.ForEachAsync(files.Index(), new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 4) }, async (item, _) =>
        {
            var (number, file) = item;
            var random = new Random(number);
            var text = (await File.ReadAllTextAsync(file, CancellationToken.None)).Replace("\r\n", "\n", StringComparison.Ordinal);
            var uri = new Uri(file).AbsoluteUri;
            await using var theirs = await StartOther(folder);
            await using var mine = await Start(folder);
            void Compare(string what, string expected, string actual)
            {
                lock (wrong)
                {
                    asked++;
                    if (expected != actual) { wrong.Add($"{Path.GetFileName(file)}: {what}\n--- C#: {expected}\n--- in Chimera: {actual}"); }
                }
            }
            async Task Ask(string method, JsonObject parameters)
            {
                var question = $"{method} {parameters["position"]?.ToJsonString()}";
                Compare(question, Normalized(await theirs.Request("textDocument/" + method, (JsonObject)parameters.DeepClone()))?.ToJsonString() ?? "null",
                    Normalized(await mine.Request("textDocument/" + method, parameters))?.ToJsonString() ?? "null");
            }
            async Task AskAbout(string current, int questions)
            {
                await Ask("documentSymbol", Document(uri));
                await Ask("formatting", Document(uri));
                Compare("diagnostics", Diagnostics(theirs), Diagnostics(mine));
                var names = Names().Matches(current).Where(match => match.Groups["name"].Success).ToArray();
                for (var question = 0; question < questions && names.Length > 0; question++)
                {
                    var name = names[random.Next(names.Length)];
                    var place = name.Index + random.Next(name.Length + 1);
                    foreach (var method in new[] { "hover", "definition" }) { await Ask(method, At(uri, current, place)); }
                    if (question % 5 != 0) { continue; }
                    foreach (var method in new[] { "references", "prepareRename", "signatureHelp", "completion" }) { await Ask(method, At(uri, current, place)); }
                    var anywhere = random.Next(current.Length);
                    foreach (var method in new[] { "signatureHelp", "completion" }) { await Ask(method, At(uri, current, anywhere)); }
                    var dot = current.IndexOf('.', anywhere);
                    if (dot >= 0) { await Ask("completion", At(uri, current, dot + 1)); }
                }
            }
            foreach (var client in new[] { theirs, mine })
            {
                await client.Request("initialize", new JsonObject { ["capabilities"] = new JsonObject() });
                await Open(client, uri, text);
            }
            await AskAbout(text, 12);
            string[] typed = ["(", "{", "x.", "\"", "}", " var ", ".", "é😀", "\n", "ab", "1", ""];
            for (var version = 2; version < 5; version++)
            {
                var from = random.Next(text.Length);
                var changed = text[..from] + typed[random.Next(typed.Length)] + text[Math.Min(text.Length, from + (random.Next(2) == 0 ? 0 : random.Next(10)))..];
                // Half of a character isn't text that an editor sends.
                changed = new string(changed.Where((character, index) => !char.IsSurrogate(character) || char.IsSurrogatePair(changed, char.IsHighSurrogate(character) || index == 0 ? index : index - 1)).ToArray());
                foreach (var client in new[] { theirs, mine }) { await Change(client, uri, changed, version); }
                await AskAbout(changed, 4);
            }
        });
        Assert.True(wrong.Count == 0, $"{wrong.Count} of {asked} answers differ:\n{string.Join("\n\n", wrong.Take(8))}");
        Assert.True(asked > files.Length * 40, $"only {asked} questions were asked");
    }

    // Packages in several folders, files that aren't saved yet, and ones that can't be loaded.
    [Fact]
    public async Task FollowsPackagesTheSame()
    {
        using var temp = new TemporaryDirectory();
        string Write(string path, string text)
        {
            var file = Path.Combine(temp.Path, path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, text);
            return new Uri(file).AbsoluteUri;
        }
        const string manifest = "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n";
        const string main = "import tools\nimport extra\nfunction main() { print(tools.double(extra.value)) }\n";
        Write("tools/chimera.toml", manifest.Replace("app", "tools", StringComparison.Ordinal));
        var library = Write("tools/src/main.chi", "/// Twice é.\nexport function double(value: int): int => value * 2\n");
        Write("app/chimera.toml", manifest + "[dependencies]\ntools = { path = \"../tools\" }\n");
        var uri = Write("app/src/main.chi", main);
        var unsaved = new Uri(Path.Combine(temp.Path, "app", "src", "extra.chi")).AbsoluteUri;
        await using var theirs = await StartOther(temp.Path);
        await using var mine = await Start(temp.Path);
        async Task Both(Func<Client, Task> action, string what)
        {
            await action(theirs);
            await action(mine);
            await theirs.Request("textDocument/documentSymbol", Document(uri));
            await mine.Request("textDocument/documentSymbol", Document(uri));
            Assert.True(theirs.Notifications.Count > 0, what);
            Assert.Equal((what, Diagnostics(theirs)), (what, Diagnostics(mine)));
        }
        async Task<string> Same(string method, JsonObject parameters)
        {
            var expected = Normalized(await theirs.Request("textDocument/" + method, (JsonObject)parameters.DeepClone()))?.ToJsonString() ?? "null";
            Assert.Equal(expected, Normalized(await mine.Request("textDocument/" + method, parameters))?.ToJsonString() ?? "null");
            return expected;
        }
        await theirs.Request("initialize", new JsonObject());
        await mine.Request("initialize", new JsonObject());
        await Both(client => Open(client, uri, main), "a missing module");
        await Both(client => Open(client, unsaved, "export var value := 4\n"), "a file that isn't saved yet");
        Assert.Contains("double(value: int)", await Same("hover", At(uri, main, "double(")));
        Assert.Contains("tools/src/main.chi", await Same("definition", At(uri, main, "double(")));
        Assert.Contains("double", await Same("completion", At(uri, main, "tools.double", 6)));
        Assert.Contains("extra.chi", await Same("references", At(uri, main, "value)")));
        await Both(client => Open(client, library, "export function double(value: int): string => \"\"\nfunction (\n"), "a mistake in a dependency");
        await Both(client => client.Notify("textDocument/didClose", Document(library)), "the dependency as it's saved");
        foreach (var broken in new[] { "[package]\nname = \"app\"\n", manifest + "[dependencies]\ntools = { path = \"../gone\" }\n", manifest + "[dependencies]\nfar = { git = \"https://example.com/far.git\", tag = \"v1\" }\n" })
        {
            Write("app/chimera.toml", broken);
            await Both(client => Change(client, uri, main, 2), broken);
        }
        foreach (var (method, parameters) in new[] { ("bogus", new JsonObject()), ("textDocument/rename", At(uri, main, "main()")) })
        {
            parameters["newName"] = "while";
            Assert.Equal(await theirs.Fails(method, (JsonObject)parameters.DeepClone()), await mine.Fails(method, parameters));
        }
        Assert.Equal(0, await mine.Stop());
    }
}
