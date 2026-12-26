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
    [InlineData("struct T\n{\ntitle: string\n}\nfunction make(t: string): T => {\n    title: t,\n}\nfunction main()\n{\n}", "CHI0028")]
    [InlineData("struct T\n{\ntitle: string\n}\nfunction make(title: string): T => {\n    title\n}\nfunction main()\n{\n}", "CHI0028")]
    [InlineData("struct T\n{\ntitle: string\n}\nfunction main()\n{\nvar make := (t: string): T => {\n    title: t,\n}\n}", "CHI0028")]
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

    // Whether a type parameter supports `==` depends on its constraints, not on what else the program uses.
    [Theory]
    [InlineData("function same<T impl Walk>(a: T, b: T): bool => a == b")]
    [InlineData("struct Index<T impl Walk>\n{\nplaces: Map<T, int>\n}")]
    [InlineData("struct Index<T impl Walk>\n{\nplaces: Set<T>\n}\nfunction least<T impl Comparable<T>>(a: T): T => a")]
    public void OnlySomeConstraintsGiveEquality(string declaration)
    {
        Assert.Throws<CompilationException>(() => new Parser(new SourceText("main.chi", "interface Walk\n{\nwalk()\n}\n" + declaration + "\nfunction main()\n{\nprint(1)\n}")).Parse());
    }

    // Fields are checked against types declared after them, and against their own type's constraints.
    [Theory]
    [InlineData("struct Index\n{\nplaces: Map<Point, int>\n}\nstruct Point\n{\nx: f64\n}", "`Point` can't be a map key or set element")]
    [InlineData("struct Trip\n{\npath: Path<int>?\n}\nstruct Path<T impl Walk>\n{\nsteps: T[]\n}\ninterface Walk\n{\nwalk()\n}", "`int` doesn't implement `Walk`")]
    [InlineData("struct Index<T>\n{\nplaces: Map<T, int>\n}", "`T` can't be a map key or set element")]
    [InlineData("struct Trip\n{\npath: Path<Step>\n}\nstruct Path<T impl Walk>\n{\nsteps: T[]\n}\nstruct Step impl Walk\n{\nsize: Missing\nwalk() { }\n}\ninterface Walk\n{\nwalk()\n}", "name `Missing` isn't declared")]
    public void FieldsAreCheckedOnceEveryTypeIsDeclared(string declarations, string message)
    {
        var exception = Assert.Throws<CompilationException>(() => new Parser(new SourceText("main.chi", declarations + "\nfunction main()\n{\nprint(1)\n}")).Parse());
        Assert.Equal(message, Assert.Single(exception.Errors).Diagnostic.Message);
    }

    // What a type with an error lacks isn't an error too, even where it was already in use.
    [Theory]
    [InlineData("struct Node impl Walk\n{\nsize: Missing\nvalue: int\ntotal(): int => value\nwalk() { }\n}", "name `Missing` isn't declared")]
    [InlineData("class Node\n{\nvalue: int\nmut next: Tree<int>\ntotal(): int => value + next.item\nwalk() { }\n}\nstruct Tree<T>\n{\nitem: T\nmore: Tree<T?[]>[]\n}", "generic instantiation doesn't terminate", true)]
    public void ATypeWithAnErrorIsReportedOnce(string declaration, string message, bool stillWhole = false)
    {
        var use = stillWhole ? "print(holder.node.next.item)" : "print(holder.node.value + holder.node.total())\nvar walker: Walk = holder.node\nvar other := holder.node with { value: 3 }";
        var exception = Assert.Throws<CompilationException>(() => new Parser(new SourceText("main.chi",
            "interface Walk\n{\nwalk()\n}\nstruct Holder\n{\nnode: Node\n}\n" + declaration + $"\nfunction show(holder: Holder)\n{{\n{use}\n}}\nfunction main()\n{{\nprint(1)\n}}")).Parse());
        Assert.Equal(message, Assert.Single(exception.Errors).Diagnostic.Message);
    }

    // A null check says a variable isn't null, not that it can change (6.7, 11.4).
    [Theory]
    [InlineData("var fixed: Counter? = Counter(count: 1)\nif (fixed != null)\n{\nfixed.step()\n}", "`fixed` can't be changed because it was declared with `var`")]
    [InlineData("mut var free: Counter? = Counter(count: 1)\nif (free != null)\n{\nfree.step()\nprint(free.count)\n}", null)]
    [InlineData("var holder := Holder(inner: Counter(count: 1))\nif (holder.inner != null)\n{\nholder.inner.step()\n}", "`holder` can't be changed because it was declared with `var`")]
    public void ANullCheckDoesNotMakeAVariableChangeable(string body, string? message)
    {
        var source = $"struct Counter\n{{\ncount: int\nmut step() {{ count += 1 }}\n}}\nstruct Holder\n{{\ninner: Counter?\n}}\nfunction main()\n{{\n{body}\n}}";
        if (message is null) { Assert.NotNull(new Parser(new SourceText("main.chi", source)).Parse()); return; }
        var exception = Assert.Throws<CompilationException>(() => new Parser(new SourceText("main.chi", source)).Parse());
        Assert.Equal(message, Assert.Single(exception.Errors).Diagnostic.Message);
    }

    // What a null check proves ends with a change that can run before the use, wherever it's written.
    [Theory]
    [InlineData("try\n{\nnode = null\nprint(risky())\n}\ncatch\n{\nprint(node.value)\n}")]
    [InlineData("try\n{\nprint(risky())\n}\ncatch\n{\nnode = null\n}\nfinally\n{\nprint(node.value)\n}")]
    [InlineData("defer print(node.value)\nnode = null")]
    [InlineData("for (_ in 0..<2)\n{\nprint(node.value)\nnode = null\n}")]
    [InlineData("if (holder.node == null) { return }\nholder.clear()\nprint(holder.node.value)")]
    [InlineData("if (holder.node == null) { return }\nwipe(mut holder)\nprint(holder.node.value)")]
    [InlineData("if (holder.node == null) { return }\nholder.node = null\nprint(holder.node.value)")]
    [InlineData("if (holder.node == null) { return }\nholder = Holder(node: null)\nprint(holder.node.value)")]
    [InlineData("if (node != null && [drop(mut node)].length > 0) { print(node.value) }")]
    [InlineData("if (node != null && \"{drop(mut node)}\" != \"\") { print(node.value) }")]
    [InlineData("if (holder.node != null && holder.cleared()) { print(holder.node.value) }")]
    [InlineData("var other := find()\ndo { print(other.value) } while (other != null)")]
    public void AChangeEndsWhatANullCheckProved(string body)
    {
        var exception = Assert.Throws<CompilationException>(() => new Parser(new SourceText("main.chi", NullChecks(body))).Parse());
        Assert.Contains("might be `null`", Assert.Single(exception.Errors).Diagnostic.Message, StringComparison.Ordinal);
    }

    // Changing part of a value leaves the rest as it was.
    [Theory]
    [InlineData("mut var point: Point? = Point(x: 1, y: 2)\nif (point == null) { return }\npoint.x = 3\npoint.move()\nprint(point.x)")]
    [InlineData("mut var pair := (a: find(), b: find())\nif (pair.a == null) { return }\npair.b = null\nprint(pair.a.value)")]
    [InlineData("if (holder.node == null) { return }\nholder.count = 3\nprint(holder.node.value)")]
    [InlineData("try { print(risky()) } catch { print(node.value) } finally { print(node.value) }")]
    [InlineData("mut var items: int[]? = [1]\nif (items == null) { return }\nitems.push(2)\nitems[0] = 3\nprint(items.length)")]
    [InlineData("mut var point: Point? = Point(x: 1, y: 2)\nif (point != null && point.moved()) { print(point.x) }")]
    public void ANullCheckHoldsForWhatDoesNotChange(string body) => Assert.NotNull(new Parser(new SourceText("main.chi", NullChecks(body))).Parse());

    private static string NullChecks(string body) => $$"""
        class Node
        {
            value: int
        }

        struct Holder
        {
            node: Node?
            count: int = 0

            mut clear() { node = null }
            mut cleared(): bool
            {
                node = null
                return true
            }
        }

        struct Point
        {
            x: int
            y: int

            mut move() { x += 1 }
            mut moved(): bool
            {
                x += 1
                return true
            }
        }

        enum Fault impl Error
        {
            Missing
        }

        function risky(): int or Fault => throw Fault.Missing
        function find(): Node? => null
        function wipe(mut holder: Holder) { holder.clear() }
        function drop(mut node: Node?): bool
        {
            node = null
            return true
        }

        function main()
        {
            mut var node: Node? = Node(value: 1)
            mut var holder := Holder(node: Node(value: 1))
            if (node == null) { return }
            drop(mut holder.node)
            wipe(mut holder)
        {{body}}
        }
        """;

    // The declaration to write puts `mut` where it goes, after `export` or `static`.
    [Theory]
    [InlineData("export var limit := 3\nfunction main()\n{\nlimit = 4\n}", "export mut var limit := 3")]
    [InlineData("struct Point\n{\nx: int\nstatic var made: int = 3\n}\nfunction main()\n{\nPoint.made = 4\n}", "static mut var made: int = 3")]
    [InlineData("function main()\n{\n    var items := [1]\n    items = []\n}", "mut var items := [1]")]
    public void TheHelpShowsAValidDeclaration(string source, string declaration)
    {
        var exception = Assert.Throws<CompilationException>(() => new Parser(new SourceText("main.chi", source)).Parse());
        Assert.Equal($"declare it as `{declaration}` if it needs to change", Assert.Single(exception.Errors).Diagnostic.Help);
    }

    // One failed statement doesn't also make a function seem to lack its return.
    [Theory]
    [InlineData("function find(item: Missing): int => 1\nfunction use(): int\n{\nreturn find(3)\n}")]
    [InlineData("var broken := missing\nfunction use(given: int?): int\n{\nif (given == null) { return broken }\nreturn given\n}")]
    public void AFailedReturnStillEndsItsFunction(string declarations)
    {
        var exception = Assert.Throws<CompilationException>(() => new Parser(new SourceText("main.chi", declarations + "\nfunction main() { }")).Parse());
        Assert.Contains("issing` isn't declared", Assert.Single(exception.Errors).Diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ComparingReferencesThatAreAlwaysNullIsConstant()
    {
        var unit = new Parser(new SourceText("main.chi", "class Node\n{\nvalue: int\n}\nvar first: Node? = null\nvar same := first === first\nvar differs := first !== null\nfunction main()\n{\nprint(same)\nprint(differs)\n}")).Parse();
        Assert.Equal(true, unit.Globals.Single(variable => variable.Name == "same").Constant!.Value);
        Assert.Equal(false, unit.Globals.Single(variable => variable.Name == "differs").Constant!.Value);
    }

    [Theory]
    [InlineData("u8", "255", "the raw value of `B`, 256, doesn't fit `u8`")]
    [InlineData("i8", "127", "the raw value of `B`, 128, doesn't fit `i8`")]
    [InlineData("u64", "18446744073709551615", "the raw value of `B`, 18446744073709551616, doesn't fit `u64`")]
    [InlineData("u8", "254", null)]
    public void ACountedRawValueMustFit(string type, string value, string? message)
    {
        var source = new SourceText("main.chi", $"enum Coded: {type}\n{{\nA = {value}\nB\n}}\nfunction main()\n{{\nprint(Coded.B)\n}}");
        if (message is null) { Assert.NotNull(new Parser(source).Parse()); return; }
        var exception = Assert.Throws<CompilationException>(() => new Parser(source).Parse());
        Assert.Equal(message, Assert.Single(exception.Errors).Diagnostic.Message);
    }

    // A constant is the nearest number, as when it's worked out while running, and rounded only once.
    [Theory]
    [InlineData("var a: float = 18446744073709551615", 18446744073709551616.0)]
    [InlineData("var a := 9223372036854775807 as float", 9223372036854775808.0)]
    [InlineData("var a: f32 = 1152921573326323713", 1152921642045800448.0)]
    [InlineData("var a := 1152921573326323713 as f32", 1152921642045800448.0)]
    [InlineData("var a: float = -9007199254740995", -9007199254740996.0)]
    [InlineData("var a: float = 36893488147419107329", 36893488147419111424.0)]
    [InlineData("var a: f32 = 0x8_0000_0800_0000_0001", 147573970181862457344.0)]
    public void AnIntegerConstantBecomesTheNearestFloat(string declaration, double expected)
    {
        var unit = new Parser(new SourceText("main.chi", declaration + "\nfunction main() { print(a) }")).Parse();
        Assert.Equal(expected, unit.Globals.Single(variable => variable.Name == "a").Constant!.Value);
    }

    // The index is tried as part of a place first, and then as a value; its error is reported once, as it is.
    [Fact]
    public void AnErrorInALambdaInsideAPlaceIsReportedAsItIs()
    {
        var exception = Assert.Throws<CompilationException>(() => new Parser(new SourceText("main.chi",
            "class Node\n{\nmut x: int\n}\nfunction main()\n{\nvar nodes := [Node(x: 1)]\nnodes[[1].map((n): int => { return missing })[0]].x = 3\n}")).Parse());
        Assert.Equal("name `missing` isn't declared", Assert.Single(exception.Errors).Diagnostic.Message);
    }

    [Fact]
    public void AListInATupleIsNamedInTheErrorAboutIt()
    {
        var exception = Assert.Throws<CompilationException>(() => new Parser(new SourceText("main.chi",
            "mut var state := (items: [1, 2], count: 0)\nfunction change(mut item: int)\n{\nstate.items.push(3)\nitem = 9\n}\nfunction main()\n{\nchange(mut state.items[0])\n}")).Parse());
        Assert.StartsWith("`change` is given an element of `state.items` as `mut`", Assert.Single(exception.Errors).Diagnostic.Message, StringComparison.Ordinal);
    }

    // The argument is bound once to infer the type argument and again as that type.
    [Fact]
    public void AWarningIsGivenOnce()
    {
        var unit = new Parser(new SourceText("main.chi", "struct Box<T>\n{\nvalue: T\n}\nfunction main()\n{\nvar box := Box(value: [1].map(n => 3))\nprint(box.value)\n}")).Parse();
        Assert.Equal("variable `n` isn't used", Assert.Single(unit.Diagnostics).Diagnostic.Message);
    }

    [Fact]
    public void AGuardCountsAsReadingAProtectedVariable()
    {
        var unit = new Parser(new SourceText("main.chi", "mut var total: int = 0\nfunction main()\n{\nswitch (1)\n{\n1 when total > 3 => total += 1\n_ => { }\n}\n}")).Parse();
        Assert.Equal("CHI0304", Assert.Single(unit.Diagnostics).Diagnostic.Code);
    }

    // Binds a `main` that has a task which changes a protected variable, and gives the warnings, without
    // those about variables that `body` doesn't use.
    private static Diagnostic[] WithTask(string body) => new Parser(new SourceText("main.chi",
        "shared class Holder\n{\nmut items: int[]\nmut total: int\n}\nmut var low := 1\nmut var high := 2\nmut var values := [0, 0]\nmut var entries: Map<int, int> = [:]\n" +
        "mut var spare: int?[] = [null]\nmut var holders: Holder[] = []\nfunction next(): int\n{\nlow += 1\nreturn 0\n}\nfunction slow(): int => await spawn next()\n" +
        "function main()\n{\nmut var local := [0, 0]\nvar task := spawn next()\n" + body + "\nprint(\"{local} {await task}\")\n}")).Parse()
        .Diagnostics.Select(diagnostic => diagnostic.Diagnostic).Where(diagnostic => diagnostic.Code != "CHI0302").ToArray();

    // A statement that uses a protected variable holds the lock while it finds the place it assigns to
    // as well, so if it awaited there, a task that needs the lock could never finish (17.6).
    [Theory]
    [InlineData("values[await task] = low")]
    [InlineData("values[await task] = 1")]
    [InlineData("values[await task] += 1")]
    [InlineData("local[await task] = low")]
    [InlineData("local[await task] += low")]
    [InlineData("entries[await task] = 1")]
    [InlineData("entries[await task] += 1")]
    [InlineData("spare[await task] ??= 1")]
    // The place is in an object, but a protected variable is what leads to it.
    [InlineData("holders[0].items[await task] = 1")]
    [InlineData("holders[0].total = await task")]
    [InlineData("holders[await task].total += 1")]
    [InlineData("(values[await task], _) = (1, 2)")]
    [InlineData("(low, values[await task]) = (1, 2)")]
    [InlineData("(low, _) = (await task, high)")]
    public void AStatementCantAwaitWhileItHoldsTheLock(string statement)
    {
        var exception = Assert.Throws<CompilationException>(() => WithTask(statement));
        Assert.Equal("CHI0019", Assert.Single(exception.Errors).Diagnostic.Code);
    }

    // A tuple assignment takes the lock for its value only if the value uses a protected variable, and
    // place by place if one of them awaits.
    [Theory]
    [InlineData("local[await task] = 1")]
    [InlineData("(low, values[0]) = (await task, 1)")]
    [InlineData("(local[await task], low) = (1, 2)")]
    [InlineData("(local[await task], _) = (low, 1)")]
    public void AStatementCanAwaitWhereItHoldsNoLock(string statement) => Assert.Empty(WithTask(statement));

    // A call that waits stalls the tasks that need the lock, wherever it is in a statement that holds it (17.6).
    [Theory]
    [InlineData("low = slow()")]
    [InlineData("values[slow()] = 1")]
    [InlineData("local[slow()] = low")]
    [InlineData("entries[slow()] = 1")]
    [InlineData("spare[slow()] ??= 1")]
    [InlineData("holders[0].total = slow()")]
    [InlineData("(values[slow()], _) = (1, 2)")]
    // The value takes the lock, and keeps it while the places are assigned.
    [InlineData("(local[slow()], _) = (low, 1)")]
    // The places are assigned under one lock, so another place needing it is enough.
    [InlineData("(local[slow()], low) = (1, 2)")]
    [InlineData("local[slow()] = 1", false)]
    [InlineData("(low, _) = (slow(), 1)", false)]
    [InlineData("(local[slow()], _) = (1, 2)", false)]
    // A place awaits, so each is assigned on its own.
    [InlineData("(local[slow()], local[await task]) = (low, 1)", false)]
    [InlineData("(local[await task], local[slow()], low) = (1, 2, 3)", false)]
    public void ACallThatWaitsWhileAStatementHoldsTheLockIsAWarning(string statement, bool warned = true) =>
        Assert.Equal(warned ? ["CHI0303"] : [], WithTask(statement).Select(diagnostic => diagnostic.Code));

    // A tuple assignment is one step, so no other task can change a variable between its value and its places,
    // unless a place awaits (17.6).
    [Theory]
    [InlineData("(low, high) = (high, low)")]
    [InlineData("(low, high) = (high, low)\n(low, high) = (high, low)")]
    [InlineData("(values[0], values[1]) = (values[1], values[0])")]
    [InlineData("(values[low], low) = (1, 2)")]
    [InlineData("(local[await task], low) = (1, low + 1)", "low")]
    [InlineData("(local[await task], low, high) = (1, high, low)", "low", "high")]
    [InlineData("if (low > 1) { (low, high) = (high, low) }", "low")]
    [InlineData("(local[0], high) = (low, 1)\nlow = 3\nhigh = 4", "low")]
    public void ATupleAssignmentIsOneStep(string body, params string[] warned)
    {
        var diagnostics = WithTask(body);
        Assert.All(diagnostics, diagnostic => Assert.Equal("CHI0304", diagnostic.Code));
        Assert.Equal(warned, diagnostics.Select(diagnostic => diagnostic.Message.Split('`')[1]));
    }

    // An import can be there only for the extensions its module exports.
    [Theory]
    [InlineData("print(3.doubled())", false)]
    [InlineData("print(3)", true)]
    public void AnImportIsUsedWhenItsExtensionsAre(string statement, bool unused)
    {
        ModuleSyntax Module(string key, string text) => new Parser(new SourceText(key + ".chi", text)).ParseModule(key) with { Key = key };
        var modules = new[] { Module("main", $"import numbers\nfunction main()\n{{\n{statement}\n}}"), Module("numbers", "export extension int\n{\ndoubled(): int => this * 2\n}") };
        var unit = new CompilationUnit(modules, requireMain: true);
        Assert.Equal(unused, unit.Diagnostics.Any(diagnostic => diagnostic.Diagnostic.Code == "CHI0301"));
    }

    // Each needs itself with ever larger arguments, without end.
    [Theory]
    [InlineData("class Node<T>\n{\nmut next: Node<Node<T>>? = null\n}")]
    [InlineData("struct Pair<A, B>\n{\nother: Pair<(A, A), B>*\n}")]
    [InlineData("enum Tree<T>\n{\nLeaf\nBranch(both: Tree<Tree<T>>[])\n}")]
    public void TypesThatNeedEverLargerOnesAreReported(string declaration)
    {
        var exception = Assert.Throws<CompilationException>(() => new Parser(new SourceText("main.chi", declaration + "\nfunction main()\n{\nprint(1)\n}")).Parse());
        Assert.Equal("generic instantiation doesn't terminate", Assert.Single(exception.Errors).Diagnostic.Message);
    }

    // So do functions that call themselves, or each other, with ever larger types.
    [Theory]
    [InlineData("function grow<T>(value: T, times: int): int => times == 0 ? 0 : grow([value], times - 1) + 1", "grow(1, 3)")]
    [InlineData("function left<T>(value: T, n: int): int => n == 0 ? 1 : right((value, 1), n - 1)\nfunction right<T>(value: T, n: int): int => n == 0 ? 1 : left([value], n - 1)", "left(1, 3)")]
    [InlineData("struct Box<T>\n{\nvalue: T\nwrap(n: int): int => n == 0 ? 1 : Box(value: [value]).wrap(n - 1)\n}", "Box(value: 1).wrap(3)")]
    public void FunctionsThatNeedEverLargerTypesAreReported(string declarations, string call)
    {
        var exception = Assert.Throws<CompilationException>(() => new Parser(new SourceText("main.chi", declarations + $"\nfunction main()\n{{\nprint({call})\n}}")).Parse());
        Assert.Equal("generic instantiation doesn't terminate", Assert.Single(exception.Errors).Diagnostic.Message);
    }

    [Fact]
    public void AnUnexpectedCharacterIsShownWhole()
    {
        var exception = Assert.Throws<CompilationException>(() => new Parser(new SourceText("main.chi", "function main()\n{\nvar x := 😀\n}")).Parse());
        Assert.Equal("unexpected character `😀`", exception.Diagnostic.Message);
        Assert.Equal(2, exception.Diagnostic.Span.Length);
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
    [InlineData("switch (1)\n{\n1 =>\n{\nif (later == null) { return }\nprint(later.length)\n}\n_ => print(later.length)\n}")]
    [InlineData("switch (1)\n{\n1 => { if (later == null) { return } }\n_ => {}\n}\nprint(later.length)")]
    [InlineData("switch (1)\n{\n1 => change(mut x)\n_ => {}\n}\nprint(x.length)")]
    [InlineData("switch (1)\n{\n1 when change(mut x) => print(1)\n_ => print(x.length)\n}")]
    [InlineData("switch (1)\n{\n1 => { if (later == null) { return } }\n_ => return\n}\nprint(later.length)", false)]
    [InlineData("var length := switch (1)\n{\n1 => x.length\n_ => fixed.length\n}\nprint(x.length)", false)]
    [InlineData("*pointer = 1")]
    [InlineData("print(*pointer)")]
    [InlineData("var done := flag && x.length > 1 ? x.length : 2\nprint(x.length)", false)]
    [InlineData("var address := &fixed\nprint(fixed.length)", false)]
    public void ANullCheckHoldsUntilTheVariableMayChange(string body, bool refused = true)
    {
        var source = "function change(mut value: string?): bool\n{\nvalue = null\nreturn true\n}\n" +
            "function reach(value: string?*): bool\n{\nunsafe\n{\n*value = null\n}\nreturn true\n}\n" +
            "function main()\n{\nvar flag := \"a\".length == 1\nmut var x: string? = \"x\"\nvar fixed: string? = \"y\"\nvar later: string? = flag ? null : \"z\"\nvar pointer: int*? = null\n" +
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
        type = "int" + string.Concat(Enumerable.Repeat("[]", 5000));
        Assert.Throws<CompilationException>(() => new Parser(new SourceText("main.chi", "function main()\n{\nvar x: " + type + " = []\n}")).Parse());
        var branches = string.Join(" else ", Enumerable.Repeat("if (true) { }", 5000));
        Assert.Throws<CompilationException>(() => new Parser(new SourceText("main.chi", "function main()\n{\n" + branches + "\n}")).Parse());
    }
}
