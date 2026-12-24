using Chimera.Compiler;
using Xunit;

namespace Chimera.Tests;

public sealed class SemanticTests
{
    [Theory]
    [InlineData("function main()\n{\nvar x := 1\nx = 2\n}", "CHI0002")]
    [InlineData("function main()\n{\nvar xs := [1]\nxs.push(2)\n}", "CHI0003")]
    [InlineData("function f(x: int)\n{\nx = 2\n}\nfunction main()\n{}", "CHI0002")]
    [InlineData("function main()\n{\nmut var x := 1\nvar f := () => { x = 2 }\n}", "CHI0002")]
    [InlineData("function main()\n{\nvar x := 1\nif (true)\n{\nvar x := 2\n}\n}", "CHI0030")]
    [InlineData("function f(mut x: int)\n{}\nfunction main()\n{\nmut var x := 1\nf(x)\n}", "CHI0022")]
    [InlineData("function f(mut x: int, mut y: int)\n{}\nfunction main()\n{\nmut var x := 1\nf(mut x, mut x)\n}", "CHI0022")]
    [InlineData("mut var items: int[] = [1, 2, 3]\nfunction set(mut place: int)\n{\nitems[0] = 5\nplace = 7\n}\nfunction main()\n{\nset(mut items[1])\n}", "CHI0022")]
    [InlineData("mut var items: int[] = [1, 2, 3]\nfunction change()\n{\nitems.push(4)\n}\nfunction set(mut place: int)\n{\nchange()\nplace = 7\n}\nfunction main()\n{\nset(mut items[1])\n}", "CHI0022")]
    [InlineData("mut var items: int[] = [1, 2, 3]\nfunction set(mut place: int)\n{\nitems = []\nplace = 7\n}\nfunction outer(mut list: int[])\n{\nset(mut list[1])\n}\nfunction main()\n{\nouter(mut items)\n}", "CHI0022")]
    [InlineData("mut var items: int[] = [1, 2, 3]\nfunction run(mut place: int, action: () => void)\n{\naction()\nplace = 7\n}\nfunction main()\n{\nrun(mut items[1], () => items.push(4))\n}", "CHI0022")]
    [InlineData("struct Enemy\n{\nhp: int\n\nmut hit()\n{\nstate.enemies.clear()\nhp -= 1\n}\n}\nstruct State\n{\nenemies: Enemy[]\n}\nmut var state: State = State([Enemy(1)])\nfunction main()\n{\nstate.enemies[0].hit()\n}", "CHI0022")]
    [InlineData("var first := second\nvar second := first\nfunction main()\n{}", "CHI0007")]
    [InlineData("mut var source: int = 1\nvar copy := source\nfunction main()\n{}", "CHI0007")]
    [InlineData("function answer(): int => 42\nvar value := answer()\nfunction main()\n{}", "CHI0007")]
    [InlineData("function main()\n{\nvar x := 1\nvar y: float = x\n}", "CHI0021")]
    [InlineData("function main()\n{\nmut var x := 1\nif (x = 2)\n{}\n}", "CHI0029")]
    [InlineData("function f(): int\n{\nif (true)\n{\nreturn 1\n}\n}\nfunction main()\n{}", "CHI0023")]
    [InlineData("enum Failure impl Error\n{\nBad\n}\nfunction fail(): int => throw Failure.Bad\nfunction main()\n{\nvar f := fail\n}", "CHI0026")]
    [InlineData("enum Failure impl Error\n{\nBad\n}\nfunction fail(): int => throw Failure.Bad\nfunction main()\n{\nvar callbacks := [fail]\n}", "CHI0026")]
    [InlineData("enum Failure impl Error\n{\nBad\n}\nfunction fail(): int => throw Failure.Bad\nfunction main()\n{\nmut var f: () => int = () => 1\nf = fail\n}", "CHI0026")]
    [InlineData("enum Failure impl Error\n{\nBad\n}\nfunction fail(): int => throw Failure.Bad\nfunction pick(bad: bool): () => int => bad ? fail : () => 1\nfunction main()\n{\n}", "CHI0026")]
    [InlineData("enum Failure impl Error\n{\nBad\n}\nfunction fail(): int => throw Failure.Bad\nfunction main()\n{\nvar f := true ? fail : () => 1\n}", "CHI0026")]
    [InlineData("enum Failure impl Error\n{\nBad\n}\nfunction fail(): int => throw Failure.Bad\nfunction main()\n{\nvar f: Map<string, () => int> = [\"a\": fail]\n}", "CHI0026")]
    [InlineData("enum Failure impl Error\n{\nBad\n}\nfunction fail(): int => throw Failure.Bad\nfunction main()\n{\nmut var f: (() => int)[] = []\nf.push(fail)\n}", "CHI0026")]
    [InlineData("enum Failure impl Error\n{\nBad\n}\nfunction fail(): int => throw Failure.Bad\nfunction main()\n{\nfunction inner(): int => fail()\nvar f := inner\n}", "CHI0026")]
    [InlineData("enum Failure impl Error\n{\nBad\n}\nfunction fail(): int => throw Failure.Bad\nfunction run(action: () => int = fail): int => action()\nfunction main()\n{\n}", "CHI0026")]
    [InlineData("enum Failure impl Error\n{\nBad\n}\nfunction fail(): int => throw Failure.Bad\nmut var kept: (() => int)[] = []\nfunction keep(action: () => int)\n{\nkept.push(action)\n}\nfunction main()\n{\nkeep(fail)\n}", "CHI0026")]
    [InlineData("enum Failure impl Error\n{\nBad\n}\nfunction fail(): int => throw Failure.Bad\nfunction same(action: () => int): () => int => action\nfunction also(action: () => int): () => int => same(action)\nfunction main()\n{\nalso(fail)()\n}", "CHI0026")]
    [InlineData("enum Failure impl Error\n{\nBad\n}\nfunction fail(): int => throw Failure.Bad\nfunction later(action: () => int): () => int => () => action()\nfunction main()\n{\nlater(fail)()\n}", "CHI0026")]
    [InlineData("enum Failure impl Error\n{\nBad\n}\nfunction fail(): int => throw Failure.Bad\nfunction hold<T>(item: T): T[] => [item]\nfunction main()\n{\nvar f := hold(fail)\n}", "CHI0026")]
    [InlineData("enum Failure impl Error\n{\nBad\n}\nfunction fail(): int => throw Failure.Bad\ninterface Runner\n{\nrun(action: () => int): int\n}\nfunction use(runner: Runner): int => runner.run(fail)\nfunction main()\n{\n}", "CHI0026")]
    [InlineData("enum Failure impl Error\n{\nBad\n}\nfunction fail(): int => throw Failure.Bad\nfunction main()\n{\nvar f := fail\ntry\n{\nprint(f())\n}\ncatch (error: Failure)\n{\n}\n}", "CHI0026")]
    [InlineData("enum Failure impl Error\n{\nBad\n}\nfunction main()\n{\ntry\n{\nprint(1)\n}\ncatch (error: Failure)\n{}\n}", "CHI0011")]
    [InlineData("function clear(mut value: string?): bool\n{\nvalue = null\nreturn true\n}\nfunction main()\n{\nmut var value: string? = \"text\"\nif (value != null && clear(mut value))\n{\nprint(value.length)\n}\n}", "CHI0014")]
    [InlineData("struct P\n{\nx: int\n}\nfunction main()\n{\nvar a := P(x: 1)\nprint(a === a)\n}", "CHI0016")]
    [InlineData("class Box\n{\nmut value: int = 0\n}\nfunction use(box: Box)\n{\n}\nfunction main()\n{\nvar task := spawn use(Box())\nawait task\n}", "CHI0017")]
    [InlineData("function work(): int => 1\nfunction start(): Task<int>\n{\nreturn spawn work()\n}\nfunction main()\n{\n}", "CHI0018")]
    [InlineData("mut var total := 0\nfunction work(): int => 1\nfunction main()\n{\nvar task := spawn work()\nlock (total)\n{\ntotal += await task\n}\n}", "CHI0019")]
    [InlineData("mut var total := 0\nfunction work(): int => 1\nfunction main()\n{\nvar task := spawn work()\ntotal += await task\n}", "CHI0019")]
    [InlineData("struct T\n{\ntitle: string\n}\nfunction main()\n{\nvar make := (t: string): T => { title: t }\n}", "CHI0028")]
    [InlineData("struct T\n{\ntitle: string\n}\nfunction make(t: string): T => { title: t }\nfunction main()\n{\n}", "CHI0028")]
    [InlineData("function main()\n{\nmut var x := 1\nvar p := &x\n}", "CHI0031")]
    [InlineData("function main()\n{\nvar values: i32[2] = .filled(0)\nprint(values.pointer)\n}", "CHI0031")]
    [InlineData("@extern(\"C\")\nfunction abs(value: i32): i32\nfunction main()\n{\nprint(abs(-1))\n}", "CHI0031")]
    [InlineData("function id<T>(value: T): T => value\nfunction main()\n{\nprint(id<int, int>(1))\n}", "CHI0033")]
    [InlineData("class Box\n{\nvalue: int\n}\nmut var box: Box? = null\nfunction main()\n{\n}", "CHI0035")]
    [InlineData("struct Node\n{\nnext: Node?\n}\nfunction main()\n{\n}", "CHI0036")]
    [InlineData("interface Named\n{\nname(): string\n}\nstruct P impl Named\n{\nx: int\n}\nfunction main()\n{\n}", "CHI0037")]
    [InlineData("enum Bad impl Error\n{\nOops\n}\n@export(\"risky\")\nfunction risky(): i32\n{\nthrow Bad.Oops\n}\nfunction main()\n{\n}", "CHI0038")]
    [InlineData("enum Bad impl Error\n{\nOops\n}\ninterface Saver\n{\nsave(): void\n}\nstruct S impl Saver\n{\nsave()\n{\nthrow Bad.Oops\n}\n}\nfunction main()\n{\n}", "CHI0013")]
    [InlineData("enum Bad impl Error\n{\nOops\n}\nclass C\n{\ndestructor()\n{\nthrow Bad.Oops\n}\n}\nfunction main()\n{\n}", "CHI0013")]
    [InlineData("struct T\n{\na: int\nconstructor(x: int)\n{\nif (x > 0)\n{\nthis.a = x\n}\n}\n}\nfunction main()\n{\n}", "CHI0024")]
    [InlineData("struct C\n{\nv: int = 0\nmut bump()\n{\nv += 1\n}\n}\nfunction main()\n{\nvar c := C()\nc.bump()\n}", "CHI0003")]
    [InlineData("struct C\n{\nv: int = 0\nbump()\n{\nv += 1\n}\n}\nfunction main()\n{\n}", "CHI0002")]
    [InlineData("class C\n{\nv: int = 0\n}\nfunction main()\n{\nvar c := C()\nc.v = 2\n}", "CHI0002")]
    [InlineData("enum E\n{\nA\n}\nfunction main()\n{\nvar x := .A\n}", "CHI0027")]
    [InlineData("function largest<T impl Comparable<T>>(items: T[]): T? => items.first\nstruct P\n{\nx: int\n}\nfunction main()\n{\nprint(largest([P(x: 1)]))\n}", "CHI0099")]
    [InlineData("function main()\n{\nvar m: Map<float, int> = [:]\n}", "CHI0099")]
    [InlineData("@frobnicate\nstruct P\n{\nx: int\n}\nfunction main()\n{\n}", "CHI0099")]
    public void RejectsProgramsThatBreakValueAndFunctionRules(string text, string code)
    {
        var exception = Assert.Throws<CompilationException>(() => new Parser(new SourceText("main.chi", text)).Parse());
        Assert.Equal(code, exception.Diagnostic.Code);
        Assert.Equal("main.chi", exception.Document!.Path);
    }

    // `mut` arguments of one call can't share memory: the same variable, a variable and its
    // field, or anything in the same list. Distinct fields can (tests/run/mut_fields.chi).
    [Theory]
    [InlineData("f(mut box, mut box.size)")]
    [InlineData("f(mut box.size, mut box.size.width)")]
    [InlineData("f(mut box.size.width, mut box.size.width)")]
    [InlineData("f(mut boxes[0].size.width, mut boxes[1].size.height)")]
    [InlineData("f(mut boxes[0].size.width, mut boxes[0].origin.width)")]
    public void MutArgumentsCantOverlap(string call)
    {
        var text = "struct Size\n{\nwidth: int\nheight: int\n}\nstruct Box\n{\nsize: Size\norigin: Size\n}\n" +
            "function f<T, U>(mut first: T, mut second: U)\n{\n}\n" +
            "function main()\n{\nmut var box := Box(size: Size(width: 1, height: 2), origin: Size(width: 0, height: 0))\n" +
            "mut var boxes := [box, box]\n" + call + "\nprint(\"{box} {boxes}\")\n}";
        var exception = Assert.Throws<CompilationException>(() => new Parser(new SourceText("main.chi", text)).Parse());
        Assert.Equal("CHI0022", exception.Diagnostic.Code);
        Assert.Equal("this `mut` argument overlaps an earlier one in the call", exception.Diagnostic.Message);
    }

    // Labeled tuple literals (6.10) and `as` on lists and arrays of numbers (6.5).
    [Theory]
    [InlineData("var range: (low: int, high: int) = (high: 1, low: 2)", "this element is labeled `high`, but `(low: int, high: int)` calls it `low`")]
    [InlineData("var point := (x: 1, x: 2)", "a tuple's labels must be distinct")]
    [InlineData("var single := (x: 1)", "a tuple has at least two elements")]
    [InlineData("mut var a := 1\nmut var b := 2\n(first: a, second: b) = (b, a)", "the places a tuple is assigned to have no labels")]
    [InlineData("var names := [\"a\"]\nprint(names as int[])", "`as` converts numbers, and lists and fixed-size arrays of them")]
    [InlineData("var pair: f32[2] = [1.0, 2.0]\nprint(pair as f32[3])", "`as` converts numbers, and lists and fixed-size arrays of them")]
    [InlineData("var values := [1.5]\nprint(values as f32[1])", "`as` converts numbers, and lists and fixed-size arrays of them")]
    public void LabeledTuplesAndCollectionConversionsAreChecked(string body, string message)
    {
        var exception = Assert.Throws<CompilationException>(() =>
            new Parser(new SourceText("main.chi", "function main()\n{\n" + body + "\n}")).Parse());
        Assert.Equal(message, exception.Diagnostic.Message);
    }

    // A mutating method changes the value it's called on, so a `mut` argument can't be part of it.
    [Theory]
    [InlineData("counter.bump(mut counter.count)")]
    [InlineData("holder.counter.bump(mut holder.counter.count)")]
    [InlineData("holder.twice()")]
    public void MutArgumentsCantBeInAMutatingMethodsReceiver(string call)
    {
        var text = "struct Counter\n{\ncount: int\nmut bump(mut extra: int)\n{\ncount += 1\nextra += 10\n}\n}\n" +
            "struct Holder\n{\ncounter: Counter\nspare: int\nmut twice()\n{\ncounter.bump(mut counter.count)\n}\n}\n" +
            "function main()\n{\nmut var counter := Counter(count: 1)\nmut var holder := Holder(counter: counter, spare: 0)\n" + call + "\nprint(\"{counter} {holder}\")\n}";
        var exception = Assert.Throws<CompilationException>(() => new Parser(new SourceText("main.chi", text)).Parse());
        Assert.Equal("CHI0022", exception.Diagnostic.Code);
        Assert.Equal("this `mut` argument is part of the value `bump` changes", exception.Diagnostic.Message);
    }

    [Fact]
    public void AMutatingMethodCantPassItsOwnFieldToAnotherOnItself()
    {
        var text = "struct Counter\n{\ncount: int\nmut bump(mut extra: int)\n{\ncount += 1\nextra += 10\n}\n" +
            "mut again()\n{\nbump(mut count)\n}\n}\nfunction main()\n{\nmut var counter := Counter(count: 1)\ncounter.again()\nprint(counter)\n}";
        var exception = Assert.Throws<CompilationException>(() => new Parser(new SourceText("main.chi", text)).Parse());
        Assert.Equal("CHI0022", exception.Diagnostic.Code);
    }

    // `(a, b) = value` assigns to places that exist and can change (6.10).
    [Theory]
    [InlineData("var a := 1\nmut var b := 2\n(a, b) = (b, a)", "CHI0002")]
    [InlineData("mut var a := 1\nmut var b := 2\n(a, b) += (1, 2)", "CHI0099", "`+=` can't assign to a tuple of places")]
    [InlineData("mut var a := 1\nmut var b := 2\n(a, b) = (1, 2, 3)", "CHI0099", "a tuple assignment needs a tuple with one element for each place")]
    [InlineData("mut var a := 1\nmut var b := 2\n(a, b) = 3", "CHI0099", "a tuple assignment needs a tuple with one element for each place")]
    [InlineData("mut var a := 1\nmut var b := \"\"\n(a, b) = (\"\", 2)", "CHI0021")]
    public void TupleAssignmentNeedsMatchingPlacesThatCanChange(string body, string code, string? message = null)
    {
        var exception = Assert.Throws<CompilationException>(() =>
            new Parser(new SourceText("main.chi", "function main()\n{\n" + body + "\nprint(\"{a} {b}\")\n}")).Parse());
        Assert.Equal(code, exception.Diagnostic.Code);
        if (message is not null) { Assert.Equal(message, exception.Diagnostic.Message); }
    }

    [Fact]
    public void NamingAndUnusedValuesAreWarnings()
    {
        var unit = new Parser(new SourceText("main.chi", "function main()\n{\nvar Unused := 1\n}")).Parse();
        Assert.Contains(unit.Diagnostics, diagnostic => diagnostic.Diagnostic.Code == "CHI0300");
        Assert.Contains(unit.Diagnostics, diagnostic => diagnostic.Diagnostic.Code == "CHI0302");
        Assert.All(unit.Diagnostics, diagnostic => Assert.Equal("warning", DiagnosticCatalog.Get(diagnostic.Diagnostic.Code).Severity));
    }

    [Fact]
    public void ChangingAnObjectUsesTheVariableThatHoldsIt()
    {
        var unit = new Parser(new SourceText("main.chi", "class C\n{\nmut x: int = 0\n}\nfunction main()\n{\nvar c := C()\nc.x = 1\n}")).Parse();
        Assert.DoesNotContain(unit.Diagnostics, diagnostic => diagnostic.Diagnostic.Code == "CHI0302");
    }

    // A null check holds until something may have changed the variable: a `mut` argument, or whoever
    // has its address, wherever in the code before that happens.
    [Theory]
    [InlineData("change(mut x)\nprint(x.length)")]
    [InlineData("reach(&x)\nprint(x.length)")]
    [InlineData("var done := flag && change(mut x)\nprint(x.length)")]
    [InlineData("var done := flag || reach(&x)\nprint(x.length)")]
    [InlineData("var done := flag ? change(mut x) : false\nprint(x.length)")]
    [InlineData("var done := flag ? false : reach(&x)\nprint(x.length)")]
    [InlineData("if (reach(&x) && x.length > 0) { print(1) }")]
    [InlineData("*pointer = 1")]
    [InlineData("print(*pointer)")]
    [InlineData("var done := flag && x.length > 1 ? x.length : 2\nprint(x.length)", false)]
    [InlineData("var address := &fixed\nprint(fixed.length)", false)]
    public void ANullCheckHoldsUntilTheVariableMayChange(string body, bool refused = true)
    {
        var source = "function change(mut value: string?): bool\n{\nvalue = null\nreturn true\n}\n" +
            "function reach(value: string?*): bool\n{\nunsafe\n{\n*value = null\n}\nreturn true\n}\n" +
            "function main()\n{\nvar flag := \"a\".length == 1\nmut var x: string? = \"x\"\nvar fixed: string? = \"y\"\nvar pointer: int*? = null\n" +
            "unsafe\n{\nif (x != null && fixed != null)\n{\n" + body + "\n}\nprint(pointer == null)\n}\n}";
        if (!refused) { _ = new Parser(new SourceText("main.chi", source)).Parse(); return; }
        var exception = Assert.Throws<CompilationException>(() => new Parser(new SourceText("main.chi", source)).Parse());
        Assert.Equal("CHI0014", exception.Diagnostic.Code);
    }

    // Whoever has a variable's address can read it, and writing through a pointer reads the pointer.
    [Theory]
    [InlineData("var x := 1\nshow(&x)")]
    [InlineData("var x := (left: 1, right: 2)\nshow(&x.right)")]
    [InlineData("var x := [1, 2]\nshow(&x[1])")]
    [InlineData("var x := C()\nshow(&x.count)")]
    [InlineData("mut var target := 0\nvar x := &target\nx[0] = 1\nshow(&target)")]
    [InlineData("mut var target := 0\nvar x := &target\n*x = 1\nshow(&target)")]
    [InlineData("var x := 1", true)]
    public void TakingAnAddressUsesTheVariable(string body, bool unused = false)
    {
        var unit = new Parser(new SourceText("main.chi", "class C\n{\nmut count: int = 0\n}\nfunction show(p: int*)\n{\nunsafe\n{\nprint(*p)\n}\n}\n" +
            "function main()\n{\nunsafe\n{\n" + body + "\n}\n}")).Parse();
        Assert.Equal(unused, unit.Diagnostics.Any(diagnostic => diagnostic.Diagnostic.Code == "CHI0302"));
    }

    [Fact]
    public void CaptureNamesTheSingleDeclaredErrorType()
    {
        var unit = new Parser(new SourceText("main.chi", "enum E impl Error\n{\nBad\n}\nfunction f(): int or E => throw .Bad\n" +
            "function g(): int => f()\nfunction main()\n{\nvar a := capture(() => f())\nvar b := capture(() => g())\nprint(\"{a} {b}\")\n}")).Parse();
        var main = unit.Functions.Single(function => function.Name == "main");
        var types = main.Body!.Statements.OfType<BoundVariableStatement>().Select(statement => Types.Display(statement.Variable.Type)).ToArray();
        Assert.Equal(["Outcome<int, E>", "Outcome<int, Error>"], types);
    }

    [Fact]
    public void EveryErrorIsReportedOnceWithoutCascades()
    {
        var source = new SourceText("main.chi", "function main()\n{\nvar a := 1 + \"x\"\nprint(a.length)\nvar b: string = 2\nprint(b)\nvar c := missing\nprint(c * 2)\n}\n" +
            "function other(): int\n{\nvar text := \"a\" * 3\nreturn text\n}\n");
        var error = Assert.Throws<CompilationException>(() => new Parser(source).Parse());
        Assert.Equal(["CHI0020", "CHI0021", "CHI0099", "CHI0099"], error.Errors.Select(found => found.Diagnostic.Code).ToArray());
        Assert.Equal([3, 5, 7, 12], error.Errors.Select(found => source.GetLine(found.Diagnostic.Span).Line).ToArray());
        Assert.Equal(error.Errors[0].Diagnostic, error.Diagnostic);
    }

    // std.c's C types are the target's: `long` is 32 bits on Windows, `wchar_t` is 16 bits there,
    // unsigned 32 bits on ARM64 Linux and signed 32 bits elsewhere (19.6).
    [Theory]
    [InlineData("win-x64", "i32", "u16")]
    [InlineData("win-arm64", "i32", "u16")]
    [InlineData("linux-x64", "i64", "i32")]
    [InlineData("linux-arm64", "i64", "u32")]
    [InlineData("osx-arm64", "i64", "i32")]
    [InlineData("wasi-wasm", "i32", "i32")]
    public void CTypesHaveTheTargetsSizes(string runtimeIdentifier, string longType, string wideType)
    {
        var target = TargetPlatform.Get(runtimeIdentifier);
        bool Binds(string source)
        {
            var module = new Parser(new SourceText("main.chi", "import std.c\n\n" + source)).ParseModule("main");
            try { _ = new CompilationUnit([module], requireMain: false, target: target); return true; }
            catch (CompilationException) { return false; }
        }
        // A type converts both ways without `as` only to itself.
        foreach (var candidate in new[] { "i32", "i64" })
        { Assert.Equal(candidate == longType, Binds($"function exact(value: c.long): {candidate} => value\nfunction back(value: {candidate}): c.long => value\n")); }
        foreach (var candidate in new[] { "u16", "i32", "u32" })
        { Assert.Equal(candidate == wideType, Binds($"function exact(value: c.wchar): {candidate} => value\nfunction back(value: {candidate}): c.wchar => value\n")); }
        Assert.True(Binds("function sizes(a: c.int, b: c.size, c: c.double, d: c.char): (i32, usize, f64, u8) => (a, b, c, d)\n"));
    }

    [Fact]
    public void EverySyntaxErrorIsReported()
    {
        var source = new SourceText("main.chi", "function main()\n{\nvar a := (1\nvar b := 2\nprint(b))\n}\nlet c = 3\nstruct S\n{\nx: : int\ny: int\n}\n");
        var module = new Parser(source).ParseModule("main");
        Assert.Equal([4, 5, 7, 10], module.Errors.Select(found => source.GetLine(found.Span).Line).ToArray());
        Assert.Equal(["main", "S"], module.Declarations.Select(declaration => declaration.Name).ToArray());
        Assert.Throws<CompilationException>(() => new CompilationUnit([module], requireMain: false));
    }

    [Fact]
    public void DeeplyNestedInputProducesADiagnostic()
    {
        var expression = string.Join(" + ", Enumerable.Repeat("1", 1500));
        Assert.Throws<CompilationException>(() => new Parser(new SourceText("main.chi", "function main()\n{\nprint(" + expression + ")\n}")).Parse());
        var type = new string('(', 1000) + "int" + new string(')', 1000);
        Assert.Throws<CompilationException>(() => new Parser(new SourceText("main.chi", "function main()\n{\nvar x: " + type + " = 1\n}")).Parse());
    }
}
