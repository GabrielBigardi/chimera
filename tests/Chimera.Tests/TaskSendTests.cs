using Chimera.Compiler;
using Xunit;

namespace Chimera.Tests;

// What can be sent to a task (17.4). In generic functions only their copies show it, and what functions and
// interface values have in them shows where they were made. SelfHostTests gives the same programs to the
// compiler written in Chimera.
public sealed class TaskSendTests
{
    private const string Declarations = """
        interface Waits
        {
            wait(): int
            twice(): int => wait() * 2
        }
        class Node impl Waits, Comparable<Node>
        {
            mut value: int = 1
            wait(): int => value
            compareTo(other: Node): int => value - other.value
        }
        shared class Safe impl Waits
        {
            mut value: int = 1
            wait(): int => value
        }
        struct Plain impl Waits, Comparable<Plain>
        {
            value: int = 1
            wait(): int => value
            compareTo(other: Plain): int => value - other.value
        }
        enum Level
        {
            Low
            High
        }
        struct Box<T>
        {
            value: T
            size(): int => 1
            start(): int => await spawn size()
        }
        function use<T>(value: T): int => 1
        function both<T>(first: int, second: T): int => first
        function direct<T>(value: T): int => await spawn use(value)
        function list<T>(value: T): int => await spawn use([value])
        function boxed<T>(value: T): int => await spawn use(Box(value: value))
        function second<T>(value: T): int => await spawn both(1, value)
        function member<T impl Waits>(value: T): int => await spawn value.wait()
        function inherited<T impl Waits>(value: T): int => await spawn value.twice()
        function compared<T impl Comparable<T>>(first: T, second: T): int => await spawn first.compareTo(second)
        function through<T>(value: T): int => direct(value)
        function inLambda<T>(value: T): int => [value].map(item => await spawn use(item))[0]
        function result<T>(value: T, make: (int) => T): int
        {
            var task := spawn both(1, 2)
            return use(make(await task)) + use(value)
        }

        """;

    private const string Node = "a `Node` can't be sent to another task";

    // What `main` prints, with part of the first error's message, or null for a program that's right.
    private static readonly (string Value, string? Message)[] Cases =
    [
        ("direct(Node())", Node), ("list(Node())", "a `Node[]` can't be sent to another task"), ("boxed(Node())", "a `Box<Node>` can't be sent to another task"), ("second(Node())", Node),
        ("direct<Node?>(null)", "a `Node?` can't be sent to another task"), ("direct((1, Node()))", "can't be sent to another task"),
        // A member's receiver is sent too, also when the interface implements the member itself.
        ("member(Node())", Node), ("inherited(Node())", Node), ("Box(value: Node()).start()", "a `Box<Node>` can't be sent to another task"),
        // Through another generic function, and in a lambda.
        ("through(Node())", Node), ("inLambda(Node())", Node),
        ("direct(spawn use(1))", "a `Task<int>` can't be sent to another task"),
        // Values and shared objects can be sent, and what isn't sent can be anything.
        ("direct(1) + list(\"a\") + boxed([1]) + second(Plain()) + direct<int?>(null) + through(Plain()) + inLambda(2)", null),
        ("direct(Safe()) + list(Safe()) + boxed(Safe()) + second(Safe()) + through(Safe()) + inLambda(Safe())", null),
        ("member(Plain()) + inherited(Plain()) + member(Safe()) + inherited(Safe()) + Box(value: Safe()).start()", null),
        ("use(Node()) + both(1, Node()) + result(Node(), n => Node(value: n))", null),
        // Built-in types are comparable without a function for it, which there's then no call to.
        ("compared(1, 2)", null), ("compared(\"a\", \"b\") + compared(1.5, 2) + compared('a', 'b') + compared(Level.Low, Level.High)", null),
        ("compared(Plain(), Plain(value: 2))", null), ("compared(Node(), Node())", Node),
    ];

    private const string Hiding = """
        interface Waits
        {
            wait(): int
            twice(): int => wait() * 2
            start(): int => await spawn wait()
        }
        interface Runner
        {
            run(action: () => int): int
        }
        class Node impl Waits
        {
            mut value: int = 1
            wait(): int => value
        }
        shared class Safe impl Waits
        {
            mut value: int = 1
            mut action: (() => int)? = null
            wait(): int => value
        }
        struct Plain impl Waits
        {
            value: int = 1
            wait(): int => value
        }
        struct Button
        {
            action: () => int
            press(): int => await spawn call(action)
            mut change(next: () => int) { action = next }
        }
        struct Now impl Runner
        {
            run(action: () => int): int => action()
        }
        struct Later impl Runner
        {
            run(action: () => int): int => await spawn action()
        }
        class Held
        {
            action: () => int
        }
        enum Work
        {
            None
            Some(action: () => int)
        }
        mut var last: (() => int)? = null
        mut var all: Waits[] = []

        function look(waits: Waits): int => waits.wait()
        function call(action: () => int): int => action()
        function sent(action: () => int): int => await spawn call(action)
        function sentOn(name: string, work: () => int): int => sent(work)
        function kept(action: () => int) { last = action }
        function given(action: () => int = () => 1): int => await spawn call(action)
        function same<T>(value: T): T => value
        function counting(node: Node): () => int => () => node.value
        function counter(): () => int
        {
            var node := Node()
            return () => node.value
        }
        function logged(action: () => int): () => int => () => action() + 1
        function fill(mut list: (() => int)[], action: () => int) => list.push(action)
        function again(action: () => int, times: int): () => int => times == 0 ? action : again(() => action(), times - 1)
        function through(runner: Runner, action: () => int): int => runner.run(action)

        """;

    private const string Uses = "this function uses `node`, a `Node`, so it can't be sent to another task", Kept = "can't be kept in a top-level `mut var`, where other tasks could use it";

    // What's in `main` after `var node := Node()` and `var safe := Safe()`.
    private static readonly (string Body, string? Message)[] Hidden =
    [
        // Written at the call, or in a variable first.
        ("spawn call(() => node.value)", Uses), ("spawn look(node)", Node), ("spawn node.twice()", Node), ("spawn node.start()", Node),
        ("var action := () => node.value\nspawn action()", Uses), ("var waits: Waits = node\nspawn look(waits)", Node), ("var waits: Waits? = node\nif (waits != null) { spawn look(waits) }", Node),
        ("function inner(): int => node.value\nspawn inner()", Uses), ("function inner(): int => node.value\nspawn call(inner)", Uses), ("function inner(): int => node.value\nspawn call(() => inner())", Uses),
        ("var action := () => node.value\nspawn call(() => action() + 1)", Uses), ("var nodes := [node]\nspawn call(() => nodes.length)", "this function uses `nodes`, a `Node[]`, so it can't be sent to another task"),
        ("mut var action := () => 1\naction = () => node.value\nspawn call(action)", Uses), ("mut var waits: Waits? = null\nwaits ??= node\nif (waits != null) { spawn look(waits) }", Node),
        ("spawn call(safe.value > 1 ? () => 1 : () => node.value)", Uses), ("spawn call(switch (safe.value) { 1 => () => 1\n_ => () => node.value })", Uses), ("var none: (() => int)? = null\nspawn call(none ?? (() => node.value))", Uses),
        // Inside other values.
        ("var button := Button(() => node.value)\nspawn call(button.action)", Uses), ("mut var button := Button(() => 1)\nbutton.action = () => node.value\nspawn call(button.action)", Uses),
        ("var button := Button(() => 1) with { action: () => node.value }\nspawn call(button.action)", Uses), ("var pair := (one: 1, action: () => node.value)\nspawn call(pair.action)", Uses), ("var (one, action) := (1, () => node.value)\nspawn call(action)", Uses),
        ("mut var list: Waits[] = []\nlist.push(node)\nspawn look(list[0])", Node), ("var list: Waits[] = [Plain(), node]\nfor (item in list) { spawn look(item) }", Node), ("var list: Waits[] = [Plain(), node]\nspawn look(list.filter(item => item.wait() > 1)[0])", Node),
        ("var map: Map<string, () => int> = [\"a\": () => node.value]\nvar action := map[\"a\"]\nif (action != null) { spawn action() }", Uses),
        ("var work: Work = .Some(() => node.value)\nswitch (work)\n{\n.Some(action) => { spawn action() }\n.None => { }\n}", Uses), ("var work: Work = .Some(() => node.value)\nif (work is .Some(action)) { spawn action() }", Uses),
        ("var actions := [1, 2].map(n => () => node.value)\nspawn call(actions[0])", Uses), ("[() => node.value].map(action => await spawn action())", Uses),
        ("var action := [() => 1, () => node.value].reduce(() => 0, (first, second) => second)\nspawn call(action)", Uses),
        // Functions that send what they're given.
        ("sent(() => node.value)", Uses + ", which `sent` does with `action`"), ("sentOn(\"a\", () => node.value)", Uses + ", which `sentOn` does with `work`"), ("given(() => node.value)", Uses + ", which `given` does with `action`"),
        ("Button(() => node.value).press()", Uses + ", which `Button.press` does"), ("same(sent)(() => 1)", "`sent` can't be used as a function value, because whoever calls it can't know that what it's given is sent to another task"),
        ("function local(work: () => int): int => await spawn work()\nlocal(() => node.value)", Uses + ", which `local` does with `work`"), ("through(Later(), () => node.value)", Uses + ", which `through` does with `action`"),
        ("var waits: Waits = node\nwaits.start()", Node),
        // Functions that give back, or put somewhere, what they're given or made themselves.
        ("spawn call(same(() => node.value))", Uses), ("spawn call(logged(logged(() => node.value)))", Uses), ("spawn call(counting(node))", Uses), ("spawn call(counter())", Uses), ("spawn call(again(() => node.value, 3))", Uses),
        ("mut var list: (() => int)[] = []\nfill(mut list, () => node.value)\nspawn list[0]()", Uses), ("mut var button := Button(() => 1)\nbutton.change(() => node.value)\nbutton.press()", Uses),
        // Where it was made can't be seen.
        ("var held := Held(() => 1)\nspawn call(held.action)", "what this function uses isn't known here, so it can't be sent to another task"), ("var action := safe.action\nif (action != null) { spawn action() }", "what this function uses isn't known here"),
        ("var made := await spawn counter()\nspawn call(made)", "what this function uses isn't known here"), ("var run := (action: () => int) => await spawn action()\nrun(() => 1)", "what this function uses isn't known here"),
        // Top-level variables, which every task can use.
        ("last = () => node.value", Kept), ("last ??= () => node.value", Kept), ("all.push(node)", Kept), ("all = [Plain(), node]", Kept), ("kept(() => node.value)", Kept + ", which `kept` does with `action`"),

        // What only has values and shared objects in it can be sent, however it gets there.
        ("var n := 1\nspawn call(() => n)\nspawn call(() => safe.value + safe.wait())\nspawn look(safe)\nspawn look(Plain())\nspawn safe.twice()\nspawn Plain().start()", null),
        ("function inner(): int => safe.value\nspawn inner()\nspawn call(inner)\nfunction plain(): int => 1\nspawn call(plain)", null),
        ("var list: Waits[] = [Plain(), safe]\nfor (item in list) { spawn look(item) }\nvar found := list.find(item => item.wait() > node.value)\nif (found != null) { spawn look(found) }", null),
        ("sent(() => safe.value)\nsentOn(\"a\", () => 1)\ngiven()\nButton(() => safe.value).press()\nthrough(Later(), () => safe.value)\nspawn call(same(() => 1))\nspawn call(logged(() => safe.value))\nspawn call(again(() => 1, 3))", null),
        ("mut var list: (() => int)[] = []\nfill(mut list, () => 1)\nspawn list[0]()\nlast = () => 1\nlast = null\nall.push(Plain())\nall = [safe]\nkept(() => safe.value)\nif (last != null) { }\nfor (waits in all) { spawn look(waits) }", null),
        ("var actions := [1, 2].map(n => () => n)\nspawn call(actions[0])\nactions.map(action => await spawn action())", null),
        // Nor does it matter what's never sent.
        ("print(call(() => node.value) + look(node) + node.twice() + call(Button(() => node.value).action) + call(Held(() => node.value).action))\nprint([1].map(n => n + node.value))\nspawn call(() => 1)", null),
        ("print(call(same(() => node.value)))\nspawn call(same(() => 1))\nprint(call(logged(() => node.value)))\nspawn call(logged(() => 1))", null),
        ("var held := node.value\nspawn call(() => held)\nvar numbers := [node].map(item => item.value)\nspawn call(() => numbers.length)", null),
        ("safe.action = () => node.value", null),
    ];

    // A handler that the library gives to a task for each connection.
    private static string Serving(string kind) => "import std.http\nimport std.net\n" + kind + """
         Visits
        {
            mut count: int = 0
        }
        function serveAll(server: http.Server, handler: (http.Request) => http.Response) => server.serve(handler)
        function main()
        {
            var visits := Visits()
            serveAll(http.listen("", 8080), request => http.text("{visits.count}"))
            http.listen("", 8081).serve(request => http.text("{visits.count}"))
        }

        """;

    private static string Around(string body) => Hiding + $"function main()\n{{\nvar node := Node()\nvar safe := Safe()\n{body}\nprint(node.value + safe.value)\n}}\n";

    private static string Whole(string value) => Declarations + $"function main() {{ print({value}) }}\n";
    public static IEnumerable<string> Programs => Cases.Select(item => Whole(item.Value)).Concat(Hidden.Select(item => Around(item.Body))).Append(Serving("class")).Append(Serving("shared class"));
    public static TheoryData<string, string?> Expected
    {
        get
        {
            var data = new TheoryData<string, string?>();
            foreach (var (value, message) in Cases) { data.Add(value, message); }
            return data;
        }
    }

    public static TheoryData<string, string?> ExpectedHidden
    {
        get
        {
            var data = new TheoryData<string, string?>();
            foreach (var (body, message) in Hidden) { data.Add(body, message); }
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Expected))]
    public void GenericFunctionsSendOnlyWhatTasksCanUse(string value, string? message) => Check(Whole(value), message);

    [Theory]
    [MemberData(nameof(ExpectedHidden))]
    public void FunctionsAndInterfaceValuesAreFollowedToWhereTheyreMade(string body, string? message) => Check(Around(body), message);

    [Fact]
    public void AHandlerCantUseAPlainObject()
    {
        Check(Serving("shared class"), null);
        var errors = Assert.Throws<CompilationException>(() => new Parser(new SourceText("main.chi", Serving("class"))).Parse()).Errors;
        Assert.Equal(["this function uses `visits`, a `Visits`, so it can't be sent to another task, which `serveAll` does with `handler`",
            "this function uses `visits`, a `Visits`, so it can't be sent to another task, which `Server.serve` does with `handler`"], errors.Select(error => error.Diagnostic.Message));
    }

    private static void Check(string program, string? message)
    {
        CompilationUnit Bind() => new Parser(new SourceText("main.chi", program)).Parse();
        if (message is null) { Assert.NotNull(Bind()); return; }
        // Each value that can't be sent is reported, so a call can have several.
        var error = Assert.Throws<CompilationException>(Bind).Errors[0].Diagnostic;
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
        Assert.Equal(message.Contains("top-level", StringComparison.Ordinal) ? "CHI0035" : "CHI0017", error.Code);
    }
}
