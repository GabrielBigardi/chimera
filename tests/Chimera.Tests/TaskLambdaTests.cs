using Chimera.Compiler;
using Xunit;

namespace Chimera.Tests;

// Lambdas and tasks (17.3): a lambda waits for the tasks that it spawns, so it can't return one, but it can
// return a task that it was given and await its own. SelfHostTests gives the same programs to the compiler
// written in Chimera.
public sealed class TaskLambdaTests
{
    private const string Declarations = """
        enum Fault impl Error
        {
            Missing
        }
        struct Held
        {
            name: string
            task: Task<int>
        }
        struct Late
        {
            task: Task<int> = spawn safe()
        }
        struct Starter
        {
            start: () => Task<int>
        }
        enum Job
        {
            Idle
            Running(task: Task<int>)
        }
        function risky(name: string): int or Fault => name == "" ? throw Fault.Missing : name.length
        function size(name: string): int => name.length
        function safe(): int => 1
        function apply<T>(action: () => T): T => action()
        function each(tasks: Task<int>[], change: (Task<int>) => Task<int>): int
        {
            mut var sum := 0
            for (task in tasks) { sum += await change(task) }
            return sum
        }

        """;

    private const string Spawned = "a lambda can't return a task that it spawned, because it waits for the task first", Named = "a task can't be returned, because it would outlive the function that started it",
        Captured = "a lambda can't capture task";

    private static string Program(string body) => $"function main()\n{{\nvar names := [\"a\", \"bc\"]\nmut var tasks: Task<int>[] = []\nfor (name in names) {{ tasks.push(spawn size(name)) }}\n{body}\nprint(tasks.length)\n}}";

    // Each program with part of its first error's message, or null for one that's right.
    private static readonly (string Text, string? Message)[] Cases =
    [
        // The task itself, or anything around it.
        (Program("var started := names.map(name => spawn size(name))\nfor (task in started) { print(await task) }"), Spawned),
        (Program("names.map(name => spawn size(name))"), Spawned),
        (Program("print(names.map(name => [spawn size(name)]).length)"), Spawned),
        (Program("print(names.map(name => (name, spawn size(name))).length)"), Spawned),
        (Program("print(names.map(name => [name: spawn size(name)]).length)"), Spawned),
        (Program("print(names.map(name => Held(name: name, task: spawn size(name))).length)"), Spawned),
        (Program("print(names.map(name => Job.Running(spawn size(name))).length)"), Spawned),
        (Program("print(names.map(name => Late()).length)"), Spawned),
        (Program("print(tasks.map(task => Held(name: \"\", task: task) with { task: spawn safe() }).length)"), Spawned),
        ("function compared<T impl Comparable<T>>(left: T, right: T): int => await apply(() => spawn left.compareTo(right))\nfunction main() { }", Spawned),
        // Whichever way it's returned.
        (Program("var started := names.map(name =>\n{\nvar task := spawn size(name)\nreturn task\n})\nprint(started.length)"), Spawned),
        (Program("var started := names.map(name =>\n{\nmut var own: Task<int>[] = []\nown.push(spawn size(name))\nreturn own\n})\nprint(started.length)"), Spawned),
        (Program("var kept := tasks.map(task =>\n{\nif (await task > 1) { return task }\nreturn spawn safe()\n})\nprint(kept.length)"), Spawned),
        (Program("var kept := tasks.map(task => await task > 1 ? task : spawn safe())\nprint(kept.length)"), Spawned),
        (Program("var kept := tasks.map(task => switch (await task)\n{\n1 => task\n_ => spawn safe()\n})\nprint(kept.length)"), Spawned),
        // Whatever the lambda is for.
        (Program("var start := (name: string) => spawn size(name)\nprint(await start(\"a\") + await start(\"b\"))"), Spawned),
        (Program("var start: () => Task<int> = () => spawn safe()\nprint(await start())"), Spawned),
        (Program("var starter := Starter(start: () => spawn safe())\nvar start := starter.start\nprint(await start())"), Spawned),
        (Program("print(await apply(() => spawn safe()))"), Spawned),
        (Program("print(each(tasks, task => spawn safe()))"), Spawned),
        (Program("var outer := () => () => spawn safe()\nprint(await outer()())"), Spawned),
        ("function startAll<T>(items: T[], work: (T) => int): int => items.map(item => spawn work(item)).length\nfunction main() { }", Spawned),
        // Before the errors, which can't be right if a task gets out: neither of these is about the `catch`, and the
        // last would throw from the deferred call.
        (Program("var started := names.map(name => spawn risky(name))\ntry { print(await started[0]) } catch (error: Fault) { print(error.message) }"), Spawned),
        (Program("try { names.map(name => spawn risky(name)) } catch (error: Fault) { print(error.message) }"), Spawned),
        ("function start(names: string[]): int\n{\nmut var tasks: Task<int>[] = []\ntry\n{\ntasks = names.map(name =>\n{\nvar task := spawn risky(name)\ntry { print(await task) } catch { }\nreturn task\n})\n}\ncatch { }\nreturn await tasks[0]\n}\nfunction main()\n{\ndefer start([\"\"])\n}", Spawned),
        // A local variable could hold either, if the lambda spawns something.
        (Program("print(each(tasks, task =>\n{\nspawn safe()\nvar same := task\nreturn same\n}))"), Spawned),
        // Functions with names can't return any task, and nothing can capture one.
        (Program("function start(name: string): Task<int> => spawn size(name)\nprint(await start(\"a\"))"), Named),
        (Program("function same(task: Task<int>): Task<int> => task\nprint(await same(tasks[0]))"), Named),
        (Program("print(await apply(() => tasks[0]))"), Captured),
        // Tasks that a lambda was given.
        (Program("var same := tasks.map(task => task)\nprint(await same[0])"), null),
        (Program("print(tasks.filter(task => await task > 1).length)"), null),
        (Program("print(tasks.map(task => Held(name: \"a\", task: task)).length)"), null),
        (Program("print(each(tasks, task =>\n{\nvar same := task\nreturn same\n}))"), null),
        (Program("print(each(tasks, task =>\n{\nspawn safe()\nreturn task\n}))"), null),
        (Program("print([tasks].map(group =>\n{\nspawn safe()\nreturn group[0]\n}).length)"), null),
        (Program("print(each(tasks, task => await spawn safe() > 0 ? task : task))"), null),
        // Its own, if only what they give comes out.
        (Program("print(names.map(name => await spawn size(name)))"), null),
        (Program("print(names.map(name =>\n{\nvar left := spawn size(name)\nvar right := spawn safe()\nreturn await left + await right\n}))"), null),
        (Program("print(names.map(name =>\n{\nvar own := [spawn size(name), spawn safe()]\nreturn own.length\n}))"), null),
        (Program("var log := (name: string) =>\n{\nspawn size(name)\n}\nlog(\"a\")"), null),
        (Program("try { print(names.map(name => await spawn risky(name))) } catch (error: Fault) { print(error.message) }"), null),
        (Program("var outer := () =>\n{\nvar own := spawn safe()\nvar inner := (n: int) => n + 1\nreturn inner(await own)\n}\nprint(outer())"), null),
    ];

    // Lambdas in generic functions, in copies for a task's type.
    private static readonly (string Text, string? Message)[] Copied =
    [
        ("function relay<T>(items: T[]): int => items.map(item => item).length\n" + Program("print(relay(tasks))"), null),
        ("function relay<T>(items: T[]): int => items.map(item =>\n{\nspawn safe()\nreturn item\n}).length\n" + Program("print(relay(tasks))"), null),
        ("function twice<T>(action: () => T): T[] => [action(), action()]\n" + Program("print(twice(() => await spawn safe()))"), null),
        ("function twice<T>(action: () => T): T[] => [action(), action()]\n" + Program("print(twice(() => spawn safe()).length)"), Spawned),
        ("function all<T>(items: T[], work: (T) => int): int[]\n{\nmut var tasks: Task<int>[] = []\nfor (item in items) { tasks.push(spawn work(item)) }\nreturn tasks.map(task => await task)\n}\n" + Program("print(all(names, name => name.length))"), null),
    ];

    private const string InTest = "function main() { }\ntest \"starts\"\n{\nprint(await apply(() => spawn safe()))\n}";

    public static IEnumerable<string> Programs => Cases.Select(item => Whole(item.Text)).Append(Whole(InTest));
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

    private static string Whole(string text) => Declarations + text + "\n";

    [Theory]
    [MemberData(nameof(Expected))]
    public void ALambdaCantReturnATaskThatItSpawned(string text, string? message)
    {
        CompilationUnit Bind() => new Parser(new SourceText("main.chi", Whole(text))).Parse();
        if (message is null) { Assert.NotNull(Bind()); return; }
        var error = Assert.Single(Assert.Throws<CompilationException>(Bind).Errors).Diagnostic;
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
        Assert.Equal("CHI0018", error.Code);
    }

    [Fact]
    public void NorCanALambdaInATest()
    {
        var module = new Parser(new SourceText("main.chi", Whole(InTest))).ParseModule("main");
        var error = Assert.Single(Assert.Throws<CompilationException>(() => new CompilationUnit([module], requireMain: false, includeTests: true)).Errors).Diagnostic;
        Assert.Contains(Spawned, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheErrorIsAtTheReturnedValueAndShowsTheLoop()
    {
        // Where Git checks this file out with Windows line endings, only `source` has the text that the error's place is in.
        var source = new SourceText("main.chi", Whole(Program("var started := names.map(name => Held(name: name, task: spawn size(name)))\nprint(started.length)")));
        var error = Assert.Single(Assert.Throws<CompilationException>(() => new Parser(source).Parse()).Errors).Diagnostic;
        Assert.Equal(source.Text.IndexOf("Held(name: name", StringComparison.Ordinal), error.Span.Start);
        Assert.Equal("spawn the calls in a loop, as in `for (item in items) { tasks.push(spawn work(item)) }`, or `await` the task in the lambda", error.Help);
    }
}
