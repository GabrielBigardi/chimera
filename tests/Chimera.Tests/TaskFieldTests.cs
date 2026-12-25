using Chimera.Compiler;
using Xunit;

namespace Chimera.Tests;

// What can hold a task (17.3): structs, tuples and enums, which are copied, but not objects, errors or
// interface values, through which the task could outlive the function that started it. SelfHostTests gives
// the same programs to the compiler written in Chimera.
public sealed class TaskFieldTests
{
    private const string Declarations = """
        enum Fault impl Error
        {
            Missing
        }
        interface Waits
        {
            wait(): int
            twice(): int => wait() * 2
        }
        interface Source<T>
        {
            get(): T
        }
        struct Held impl Waits
        {
            task: Task<int>
            wait(): int => await task
        }
        struct Number impl Waits
        {
            value: int
            wait(): int => value
        }
        struct Box<T> impl Source<T>
        {
            value: T
            get(): T => value
        }
        struct Stack<T>
        {
            items: T[] = []
            mut push(item: T) { items.push(item) }
            mut pop(): T? => items.pop()
        }
        enum Job
        {
            Idle
            Running(name: string, task: Task<int>)
        }
        class Node<T>
        {
            value: T
            mut next: Node<T>? = null
        }
        class Phantom<T>
        {
            count: int = 0
            sizeOf(value: T): int => 1
        }
        extension Task<int> impl Waits
        {
            wait(): int => await this
        }
        function risky(): int or Fault => throw Fault.Missing
        function safe(): int => 1
        function waitFor<T impl Waits>(value: T): int => value.wait()

        """;

    private const string InClass = "a task can't be stored in a class", InError = "a task can't be stored in an error", InNode = "a task can't be stored in `Node<Task<int>>`, which is a class",
        AsWaits = "a `Held` can hold a task, so it can't be used as a `Waits`";

    private static string Program(string body) => $"function main()\n{{\n{body}\n}}";
    private static string Declared(string declaration) => declaration + "\nfunction main() { }";

    // Each program with part of its first error's message, or null for one that's right.
    private static readonly (string Text, string? Message)[] Cases =
    [
        // Values can, and the task's errors come out where it's awaited.
        (Program("var held := Held(task: spawn risky())\ntry { print(held.wait() + await held.task) } catch (error: Fault) { print(error.message) }"), null),
        (Program("var box := Box(value: spawn risky())\ntry { print(await box.get()) } catch (error: Fault) { print(error.message) }"), null),
        (Program("mut var stack := Stack<Task<int>>()\nstack.push(spawn risky())\nvar top := stack.pop()\nif (top != null)\n{\ntry { print(await top) } catch (error: Fault) { print(error.message) }\n}"), null),
        (Program("var job: Job = .Running(\"a\", spawn safe())\nswitch (job)\n{\n.Running(name, task) => print(\"{name} {await task}\")\n.Idle => print(0)\n}"), null),
        (Program("var named: (name: string, task: Task<int>)[] = [(name: \"a\", task: spawn safe())]\nfor (item in named) { print(\"{item.name} {await item.task}\") }"), null),
        (Program("var tasks: Map<string, Box<Task<int>?>> = [\"a\": Box<Task<int>?>(value: spawn safe())]\nprint(tasks.length)"), null),
        (Program("print(waitFor(Held(task: spawn safe())) + waitFor(spawn safe()))"), null),
        (Program("var phantom := Phantom<Task<int>>()\nprint(phantom.sizeOf(spawn safe()))"), null),
        (Program("var node := Node(value: 1)\nvar number: Waits = Number(value: await spawn safe())\nprint(node.value + number.twice())"), null),
        (Program("var held := Held(task: spawn safe())\nvar other := held with { task: spawn safe() }\nprint(held.wait() + other.wait())"), null),
        // A task that a field's default spawns is of the function that makes the value.
        ("struct Late { task: Task<int> = spawn risky() }\n" + Program("try { print(await Late().task) } catch (error: Fault) { print(error.message) }"), null),
        (Declared("struct Late { task: Task<int> = spawn safe() }\nfunction start(mut late: Late) { late = Late() }"), "a task can't be kept in `late`, which the caller passed"),
        // But they stay in the function, as tasks themselves do.
        (Declared("function start(): Held => Held(task: spawn safe())"), "a task can't be returned"),
        (Declared("function start(): Box<Task<int>?> => Box<Task<int>?>(value: spawn safe())"), "a task can't be returned"),
        (Declared("function start(mut held: Held) { held = Held(task: spawn safe()) }"), "a task can't be kept in `held`, which the caller passed"),
        (Declared("function start(mut stack: Stack<Task<int>>) => stack.push(spawn safe())"), "a task can't be kept in `stack`, which the caller passed"),
        (Declared("struct Pair { left: Stack<Task<int>> }\nfunction start(mut pair: Pair) { pair.left.push(spawn safe()) }"), "a task can't be kept in `pair`, which the caller passed"),
        (Declared("function start(mut held: Held, task: Task<int>) { held = held with { task: task } }"), null),
        (Declared("struct Pool\n{\ntasks: Task<int>[] = []\nmut start() { tasks.push(spawn safe()) }\n}"), "a task can't be kept in `this`, which the caller passed"),
        (Declared("struct Pool\n{\ntasks: Task<int>[] = []\nmut add(task: Task<int>) { tasks.push(task) }\n}"), null),
        (Program("var held := Held(task: spawn safe())\nvar later := () => held.wait()\nprint(later())"), "a lambda can't capture task `held`"),
        (Program("var held := Held(task: spawn safe())\nprint(await spawn waitFor(held))"), "a `Held` can't be sent to another task"),
        // A class can't, whatever is around the task.
        (Declared("class Keeper { task: Task<int> }"), InClass), (Declared("class Keeper { mut task: Task<int>? = null }"), InClass), (Declared("class Keeper { mut tasks: Map<string, Task<int>[]> = [:] }"), InClass),
        (Declared("shared class Keeper { mut held: Held? = null }"), InClass), (Declared("class Keeper { job: (int, Job) }"), InClass), (Declared("class Keeper<T> { task: Task<T> }"), InClass),
        (Declared("class Keeper { box: Box<Task<int>> }"), InClass), (Declared("class Bad impl Error { task: Task<int> }"), InClass),
        // Only the class itself is wrong, not what uses it.
        ("class Keeper { task: Task<int> }\nclass Outer { keeper: Keeper }\nfunction start(): Keeper => Keeper(task: spawn safe())\nfunction main() { print(await start().task) }", InClass),
        // Nor can one that's given a task's type.
        (Declared("function use(node: Node<Task<int>>) { }"), InNode), (Declared("struct Keeper { nodes: Node<Task<int>>[] }"), InNode), (Declared("class Keeper { node: Node<Task<int>>? }"), InNode),
        (Program("var node: Node<Task<int>>? = null\nprint(node == null)"), InNode), (Program("var node := Node<Task<int>>(value: spawn safe())\nprint(await node.value)"), InNode),
        (Program("var node := Node(value: spawn safe())\nprint(await node.value)"), InNode), (Program("var node := Box(value: Node(value: spawn safe()))\nprint(await node.value.value)"), InNode),
        (Program("var node := Node(value: Held(task: spawn safe()))\nprint(node.value.wait())"), "a task can't be stored in `Node<Held>`, which is a class"),
        (Declared("function wrap<T>(task: Task<T>) => print(Node(value: task).next == null)"), "a task can't be stored in `Node<Task<T>>`, which is a class"),
        ("function wrap<T>(value: T): Node<T> => Node(value: value)\n" + Program("print(await wrap(spawn safe()).value)"), InNode),
        ("import std.sync\n" + Program("var channel := sync.Channel<Task<int>>()\nchannel.send(spawn safe())"), "a task can't be stored in `ChannelState<Task<int>>`, which is a class"),
        // An error is thrown out of the function.
        (Declared("enum Bad impl Error { Running(task: Task<int>) }"), InError), (Declared("struct Bad impl Error { held: Held }"), InError),
        ("enum Bad<T> impl Error { Running(value: T) }\n" + Program("var bad := Bad.Running(spawn safe())\nprint(bad.message)"), "a task can't be stored in `Bad<Task<int>>`, which is an error"),
        (Declared("enum Bad<T> impl Error { Running(value: T) }\nfunction start(): int or Bad<Task<int>> => 1"), "a task can't be stored in `Bad<Task<int>>`, which is an error"),
        // An interface value says nothing of the task that's in it.
        (Declared("function start(): Waits => Held(task: spawn safe())"), AsWaits), (Declared("function start(): Waits? => Held(task: spawn safe())"), AsWaits),
        (Declared("function start(mut all: Waits[]) { all.push(Held(task: spawn safe())) }"), AsWaits), (Declared("function start(waits: Waits = Held(task: spawn safe())) { }"), AsWaits),
        (Program("var held: Held? = Held(task: spawn safe())\nvar waits: Waits? = held\nprint(waits == null)"), "so it can't be used as a `Waits`"),
        (Declared("function start(): Waits => spawn safe()"), "a `Task<int>` is a task, so it can't be used as a `Waits`"),
        (Declared("function start(): Source<Task<int>> => Box(value: spawn safe())"), "a `Box<Task<int>>` can hold a task, so it can't be used as a `Source<Task<int>>`"),
        // A member that the interface has a default for is called through an interface value (13.3). What the
        // `catch` is for can't be known, but that isn't the mistake.
        (Program("var held := Held(task: spawn risky())\ntry { print(held.twice()) } catch (error: Fault) { print(error.message) }"), AsWaits),
        ("function use(waits: Waits): int => waits.wait()\n" + Program("var held := Held(task: spawn risky())\ntry { print(use(held)) } catch (error: Fault) { print(error.message) }"), AsWaits),
    ];

    // Where only the copy of a generic function for a task's type shows that there's one.
    private static readonly (string Text, string? Message)[] Copied =
    [
        ("function same<T>(value: T): T => value\n" + Program("print(await same(spawn safe()))"), null),
        ("function count<T>(value: T): int\n{\nvar node := Node(value: value)\nreturn node.next == null ? 1 : 2\n}\n" + Program("print(count(1))"), null),
        ("function count<T>(value: T): int\n{\nvar node := Node(value: value)\nreturn node.next == null ? 1 : 2\n}\n" + Program("print(count(spawn safe()))"), InNode),
        ("function first<T>(value: T): int => second(Box(value: value))\nfunction second<T>(value: T): int => Node(value: value).next == null ? 1 : 2\n" + Program("print(first(spawn safe()))"), "a task can't be stored in `Node<Box<Task<int>>>`, which is a class"),
        ("function later<T>(value: T): () => T => () => value\n" + Program("print(later(1)())"), null),
        ("function later<T>(value: T): () => T => () => value\n" + Program("print(await later(spawn safe())())"), "a lambda can't capture task `value`"),
        ("function hide<T>(box: Box<T>): Source<T> => box\n" + Program("print(hide(Box(value: 1)).get())"), null),
        ("function hide<T>(box: Box<T>): Source<T> => box\n" + Program("print(await hide(Box(value: spawn safe())).get())"), "a `Box<Task<int>>` can hold a task, so it can't be used as a `Source<Task<int>>`"),
        ("function twice<T impl Waits>(value: T): int => value.twice()\n" + Program("print(twice(Number(value: 1)))"), null),
        ("function twice<T impl Waits>(value: T): int => value.twice()\n" + Program("print(twice(Held(task: spawn safe())))"), AsWaits),
    ];

    public static IEnumerable<string> Programs => Cases.Select(item => Whole(item.Text));
    public static IEnumerable<string> CopiedPrograms => Copied.Select(item => Whole(item.Text));
    public static TheoryData<string, string?> Expected
    {
        get
        {
            var data = new TheoryData<string, string?>();
            foreach (var (text, message) in Cases.Concat(Copied)) { data.Add(text, message); }
            return data;
        }
    }

    // Imports come before the declarations.
    private static string Whole(string text) => text.StartsWith("import ", StringComparison.Ordinal)
        ? text[..(text.IndexOf('\n') + 1)] + Declarations + text[(text.IndexOf('\n') + 1)..] + "\n" : Declarations + text + "\n";

    [Theory]
    [MemberData(nameof(Expected))]
    public void TasksAreHeldOnlyByValuesThatStay(string text, string? message)
    {
        CompilationUnit Bind() => new Parser(new SourceText("main.chi", Whole(text))).Parse();
        if (message is null) { Assert.NotNull(Bind()); return; }
        var error = Assert.Single(Assert.Throws<CompilationException>(Bind).Errors).Diagnostic;
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
        Assert.Equal(message.Contains("sent to another task", StringComparison.Ordinal) ? "CHI0017" : "CHI0018", error.Code);
    }
}
