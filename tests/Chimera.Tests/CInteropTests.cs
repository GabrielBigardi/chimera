using Chimera.Compiler;
using Xunit;

namespace Chimera.Tests;

// C libraries named in chimera.toml are linked into the program, and values cross C calls with
// the platform's C calling convention. CI runs these on every supported target.
public sealed class CInteropTests
{
    private static void Package(string directory, string name, string native = "", string dependencies = "")
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "chimera.toml"),
            $"[package]\nname = \"{name}\"\nversion = \"0.1.0\"\nedition = \"2026\"\n\n[dependencies]\n{dependencies}\n{native}");
    }

    private static void Source(string directory, string module, string text)
    {
        Directory.CreateDirectory(Path.Combine(directory, "src"));
        File.WriteAllText(Path.Combine(directory, "src", module + ".chi"), text);
    }

    [Fact]
    public async Task StructsCrossCCallsInBothDirections()
    {
        using var temp = new TemporaryDirectory();
        TestSupport.CopyDirectory(Path.Combine(AppContext.BaseDirectory, "interop", "structs"), temp.Path);
        await TestSupport.BuildCLibrary(Path.Combine(temp.Path, "native"), "shapes", "shapes.c");
        var result = await TestSupport.Cli(["run", .. TestSupport.BuildOptions], temp.Path);
        Assert.True(result.ExitCode == 0, result.Output + result.Error);
        Assert.Equal(TestSupport.ReadOptional(Path.Combine(temp.Path, "expected.stdout")), result.Output);
    }

    [Fact]
    public async Task ADependencysLibrariesAreLinkedIntoTheProgram()
    {
        using var temp = new TemporaryDirectory();
        var binding = Path.Combine(temp.Path, "binding");
        var application = Path.Combine(temp.Path, "application");
        Directory.CreateDirectory(Path.Combine(binding, "c"));
        Directory.CreateDirectory(application);
        File.WriteAllText(Path.Combine(binding, "c", "twice.c"), "int twice(int value) { return value * 2; }\n");
        await TestSupport.BuildCLibrary(Path.Combine(binding, "c"), "twice", "twice.c");
        Package(binding, "binding", "[native]\nlibraries = [\"twice\"]\nlibrary-paths = [\"c\"]\n");
        Source(binding, "main", "@extern(\"C\", \"twice\")\nexport function doubled(value: i32): i32\n");
        Package(application, "application", dependencies: "binding = { path = \"../binding\" }\n");
        Source(application, "main", "import binding\n\nfunction main()\n{\n    unsafe\n    {\n        print(binding.doubled(21))\n    }\n}\n");
        var result = await TestSupport.Cli(["run", .. TestSupport.BuildOptions], application);
        Assert.True(result.ExitCode == 0, result.Output + result.Error);
        Assert.Equal("42\n", result.Output);
    }

    // A program that brings a shared library finds it next to itself, on every system, and also when it's linked for
    // this system with a kit.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASharedLibraryNextToTheProgramIsFound(bool withKit)
    {
        var host = TargetPlatform.Host.RuntimeIdentifier;
        if (withKit && !File.Exists(Path.Combine(Toolchain.FindTargetKit(TargetPlatform.Host).Path, "kit.txt"))) { return; }
        using var temp = new TemporaryDirectory();
        var library = Directory.CreateDirectory(Path.Combine(temp.Path, "c")).FullName;
        await File.WriteAllTextAsync(Path.Combine(library, "answer.c"), (OperatingSystem.IsWindows() ? "__declspec(dllexport) " : "") + "int answer(void) { return 42; }\n");
        var (file, options) = OperatingSystem.IsWindows() ? ("answer.dll", new[] { "-fuse-ld=lld" }) : OperatingSystem.IsMacOS() ?
            ("libanswer.dylib", ["-Wl,-install_name,@rpath/libanswer.dylib"]) : ("libanswer.so", ["-fPIC", "-Wl,-soname,libanswer.so"]);
        var made = await TestSupport.Run(TestSupport.Clang, ["-shared", .. options, Path.Combine(library, "answer.c"), "-o", Path.Combine(library, file)]);
        Assert.True(made.ExitCode == 0, made.Error);
        Package(temp.Path, "app", "[native]\nlibraries = [\"answer\"]\nlibrary-paths = [\"c\"]\n");
        Source(temp.Path, "main", "@extern(\"C\", \"answer\")\nfunction answer(): i32\n\nfunction main()\n{\n    unsafe { print(answer()) }\n}\n");
        var program = Path.Combine(temp.Path, "out", "app" + (OperatingSystem.IsWindows() ? ".exe" : ""));
        string[] target = withKit ? ["--target", host] : [];
        var build = await TestSupport.Cli(["build", .. TestSupport.BuildOptions, .. target, "-o", program], temp.Path);
        Assert.True(build.ExitCode == 0, build.Output + build.Error);
        // Only next to the program, which runs from another folder.
        File.Move(Path.Combine(library, file), Path.Combine(temp.Path, "out", file));
        var result = await TestSupport.Run(program, [], library);
        Assert.True(result.ExitCode == 0, result.Error);
        Assert.Equal("42\n", result.Output.Replace("\r\n", "\n", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ACFunctionCanHaveADifferentChimeraName()
    {
        using var temp = new TemporaryDirectory();
        var source = Path.Combine(temp.Path, "main.chi");
        await File.WriteAllTextAsync(source, "@extern(\"C\", \"abs\")\nfunction absolute(value: i32): i32\n\n" +
            "@extern(\"C\")\nfunction Labs(value: i64): i64\n\nfunction main()\n{\n    unsafe\n    {\n        print(absolute(-5))\n    }\n}\n");
        var result = await TestSupport.Cli(["run", source, .. TestSupport.BuildOptions], temp.Path);
        Assert.True(result.ExitCode == 0, result.Error);
        Assert.Equal("5\n", result.Output);
        Assert.Contains("warning CHI0300: name `Labs` breaks Chimera's naming convention", result.Error);
        Assert.Contains("help: use camelCase, and name the C function with `@extern(\"C\", \"Labs\")`", result.Error);
    }

    [Fact]
    public async Task OnlyCLayoutStructsCrossCCalls()
    {
        using var temp = new TemporaryDirectory();
        var source = Path.Combine(temp.Path, "main.chi");
        await File.WriteAllTextAsync(source, "struct Point\n{\n    x: f32\n    y: f32\n}\n\n@extern(\"C\")\nfunction draw(point: Point)\n\nfunction main()\n{\n}\n");
        var plain = await TestSupport.Cli(["check", source], temp.Path);
        Assert.Equal(1, plain.ExitCode);
        Assert.Contains("`Point` isn't a C type", plain.Error);
        Assert.Contains("help: mark `Point` with `@layout(\"C\")` and give it only fields of C types", plain.Error);

        await File.WriteAllTextAsync(source, "@layout(\"C\")\nstruct Named\n{\n    name: string\n}\n\n@extern(\"C\")\nfunction show(value: Named)\n\nfunction main()\n{\n}\n");
        var stringField = await TestSupport.Cli(["check", source], temp.Path);
        Assert.Equal(1, stringField.ExitCode);
        Assert.Contains("help: give `Named` only fields of C types (19.6)", stringField.Error);
    }

    [Theory]
    [InlineData("var offset: i32 = 2\n    unsafe\n    {\n        print(apply(value => value + offset, 1))\n    }", "a C callback can't capture values, and this one uses `offset`")]
    [InlineData("var chosen := twice\n    unsafe\n    {\n        print(apply(chosen, 1))\n    }", "a C callback must be a function, written by name or as a lambda")]
    [InlineData("unsafe\n    {\n        print(apply(risky, 1))\n    }", "a C callback can't throw, but this one can throw `Problem`")]
    public async Task CallbacksMustBePlainFunctionsThatDontThrow(string body, string message)
    {
        using var temp = new TemporaryDirectory();
        var source = Path.Combine(temp.Path, "main.chi");
        await File.WriteAllTextAsync(source, "enum Problem impl Error\n{\n    Bad\n}\n\n@extern(\"C\")\nfunction apply(f: (i32) => i32, value: i32): i32\n\n" +
            "function twice(value: i32): i32 => value * 2\n\nfunction risky(value: i32): i32\n{\n    if (value < 0)\n    {\n        throw Problem.Bad\n    }\n    return value\n}\n\n" +
            "function main()\n{\n    " + body + "\n}\n");
        var result = await TestSupport.Cli(["check", source], temp.Path);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains(message, result.Error);
    }

    // `@export("name")` gives a top-level variable of a C type a C name (19.4).
    [Theory]
    [InlineData("@export(\"names\")\nvar names: string = \"\"", "`string` isn't a C type, so C can't use the variable")]
    [InlineData("@export(\"two words\")\nvar count: i32 = 0", "`@export` needs a C symbol name")]
    [InlineData("@export(\"first\")\n@export(\"second\")\nvar count: i32 = 0", "a variable has one C name")]
    [InlineData("@inline\nvar count: i32 = 0", "`@inline` can't be applied here")]
    [InlineData("struct Counter\n{\n    value: i32\n\n    @export(\"total\")\n    static var total: i32 = 0\n}", "`@export` can't be applied to a static variable")]
    public void OnlyTopLevelVariablesOfCTypesAreExported(string declaration, string message)
    {
        var exception = Assert.Throws<CompilationException>(() =>
            new Parser(new SourceText("main.chi", declaration + "\n\nfunction main()\n{\n}\n")).Parse());
        Assert.Equal(message, exception.Diagnostic.Message);
    }

    [Fact]
    public async Task OnlyCFunctionsTakeCallbacks()
    {
        using var temp = new TemporaryDirectory();
        var source = Path.Combine(temp.Path, "main.chi");
        await File.WriteAllTextAsync(source, "@export(\"run\")\nfunction run(f: (i32) => i32): i32 => 0\n\nfunction main()\n{\n}\n");
        var result = await TestSupport.Cli(["check", source], temp.Path);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("only `@extern` functions take callbacks", result.Error);
    }

    [Theory]
    [InlineData("[native]\nlibrary = [\"m\"]\n", "unknown key native.library; use libraries and library-paths, or a windows, linux or macos table")]
    [InlineData("[native]\nlibraries = [\"-lm\"]\n", "`-lm` isn't a library name")]
    [InlineData("[native]\nlibraries = \"m\"\n", "native.libraries must be a list of strings")]
    [InlineData("[native.linux]\nframeworks = [\"Cocoa\"]\n", "unknown key native.linux.frameworks")]
    [InlineData("[native.windows]\nsubsystem = \"gui\"\n", "native.windows.subsystem must be \"console\" or \"windows\"")]
    [InlineData("[native.windows]\nc-runtime = \"both\"\n", "native.windows.c-runtime must be \"static\" or \"dynamic\"")]
    [InlineData("[native]\nc-runtime = \"dynamic\"\n", "unknown key native.c-runtime")]
    public async Task InvalidNativeTablesAreReported(string native, string message)
    {
        using var temp = new TemporaryDirectory();
        Package(temp.Path, "app", native);
        Source(temp.Path, "main", "function main()\n{\n}\n");
        var result = await TestSupport.Cli(["check"], temp.Path);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains(message, result.Error);
    }

    [Fact]
    public async Task OnlyTheApplicationChoosesTheWindowsSubsystem()
    {
        using var temp = new TemporaryDirectory();
        var library = Path.Combine(temp.Path, "library");
        var application = Path.Combine(temp.Path, "application");
        Package(library, "library", "[native.windows]\nsubsystem = \"windows\"\n");
        Source(library, "main", "export function answer(): int => 42\n");
        Package(application, "application", dependencies: "library = { path = \"../library\" }\n");
        Source(application, "main", "import library\n\nfunction main()\n{\n    print(library.answer())\n}\n");
        var result = await TestSupport.Cli(["check"], application);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("only the application package can choose native.windows.subsystem", result.Error);
    }

    [Fact]
    public async Task AMissingLibraryPathIsReportedWhenLinking()
    {
        using var temp = new TemporaryDirectory();
        Package(temp.Path, "app", "[native]\nlibrary-paths = [\"vendor/lib\"]\n");
        Source(temp.Path, "main", "function main()\n{\n}\n");
        Assert.Equal(0, (await TestSupport.Cli(["check"], temp.Path)).ExitCode);
        var result = await TestSupport.Cli(["build", .. TestSupport.BuildOptions], temp.Path);
        Assert.Equal(1, result.ExitCode);
        // macOS reports the temporary folder through its /private/var link, so only the end is compared.
        Assert.Contains("chi: the library path ", result.Error);
        Assert.Contains($"{Path.Combine("vendor", "lib")} from chimera.toml doesn't exist", result.Error);
    }
}
