using Chimera.Compiler;
using Xunit;

namespace Chimera.Tests;

// Where the errors of tasks come out (17.5): of the call that was given the task, when another function
// spawned it, and of the function that spawned it, whatever `try` the `spawn` is in. SelfHostTests gives
// the same programs to the compiler written in Chimera.
public sealed class TaskErrorTests
{
    private const string Declarations = """
        enum Fault impl Error
        {
            Missing
        }
        enum Snag impl Error
        {
            Stuck
        }
        interface Waiter
        {
            wait(task: Task<int>): int
        }
        struct Plain impl Waiter
        {
            wait(task: Task<int>): int => await task
        }
        function risky(): int or Fault => throw Fault.Missing
        function safe(): int => 1
        function waitFor(task: Task<int>): int => await task
        function waitWithContract(task: Task<int>): int or Snag => await task
        function between(task: Task<int>): int => waitFor(task)
        function all(tasks: Task<int>[]): int
        {
            mut var sum := 0
            for (task in tasks) { sum += await task }
            return sum
        }
        function firstOf<T>(tasks: Task<T>[]): T => await tasks[0]
        function apply<T>(action: (T) => int, value: T): int => action(value)
        function add<T>(mut list: T[], item: T) => list.push(item)
        function quiet(task: Task<int>): int
        {
            try { return await task } catch { return 0 }
        }
        function handled(task: Task<int>): int
        {
            try { return await task } catch (error: Fault) { return error.message.length }
        }
        function quietly(action: () => int): int
        {
            try { return action() } catch { return 0 }
        }
        function started(action: () => int)
        {
            try { spawn action() } catch { }
        }
        function dropped()
        {
            try { spawn risky() } catch { }
        }
        function both(): int
        {
            try
            {
                var first := spawn risky()
                var second := spawn risky()
                return (await first) + (await second)
            }
            catch { return 0 }
        }
        function onTheSpot(): int
        {
            try { return await spawn risky() } catch { return 0 }
        }
        function fromDefault(task: Task<int> = spawn risky()): int
        {
            try { return await task } catch { return 0 }
        }

        """;

    private const string NothingThrown = "nothing in this `try` block can throw `Fault`", Deferred = "deferred code can throw `Fault`",
        Outside = "can throw an error outside its contract", Kept = "a task can't be kept in `tasks`, which the caller passed, because it would outlive the function that started it";

    private static string Catch(string value) => $"function main()\n{{\nvar task := spawn risky()\ntry {{ print({value}) }} catch (error: Fault) {{ print(error.message) }}\n}}";
    private static string Defer(string value) => $"function main()\n{{\nvar task := spawn risky()\ndefer {value}\n}}";
    private static string Inside(string body) => $"function main()\n{{\ntry {{ {body} }} catch (error: Fault) {{ print(error.message) }}\n}}";
    private static string Lent(string body) => $"function start(mut tasks: Task<int>[], given: Task<int>)\n{{\n{body}\n}}\nfunction main() {{ }}";

    // Each program with part of its first error's message, or null for one that's right.
    private static readonly (string Text, string? Message)[] Cases =
    [
        // The two that this is about.
        (Catch("waitWithContract(task)"), null), (Catch("waitFor(task)"), null),
        (Catch("between(task)"), null), (Catch("all([task])"), null), (Catch("firstOf([task])"), null), (Catch("Plain().wait(task)"), null),
        // Through function values: what's called with the task, or passed to be called with it, awaits it.
        (Catch("[task].map(waitFor)"), null), (Catch("[task].map(given => await given)"), null), (Catch("[task].map(given => { try { return await given } catch (inner: Fault) { return inner.message.length } })"), null),
        (Catch("apply(waitFor, task)"), null), (Catch("apply(given => await given, task)"), null), (Catch("apply(given => 1, task)"), NothingThrown),
        ("function main()\n{\nvar action: (Task<int>) => int = given => await given\nvar task := spawn risky()\ntry { print(action(task)) } catch (error: Fault) { print(error.message) }\n}", null),
        ("function main()\n{\nfunction inner(given: Task<int>): int => await given\nvar task := spawn risky()\ntry { print(inner(task)) } catch (error: Fault) { print(error.message) }\n}", null),
        // Any type could implement the interface, and await the task.
        ("function use(waiter: Waiter)\n{\nvar task := spawn risky()\ntry { print(waiter.wait(task)) } catch (error: Fault) { print(error.message) }\n}\nfunction main() => use(Plain())", null),
        ("function use(waiter: Waiter)\n{\nvar task := spawn risky()\ndefer waiter.wait(task)\n}\nfunction main() => use(Plain())", Deferred),
        // Only awaiting a task throws its errors, and only the function that has the task.
        (Catch("safe()"), NothingThrown),
        ("function use(task: Task<int>): int\n{\ntry { print(safe()) } catch (error: Fault) { print(error.message) }\nreturn await task\n}\nfunction main() => print(use(spawn risky()))", NothingThrown),
        ("function use(task: Task<int>): int\n{\ntry { return await task } catch (error: Fault) { return 1 } catch (error: Snag) { return 2 } catch { return 3 }\n}\nfunction main() => print(use(spawn risky()))", null),
        // A contract covers what the function throws itself, not what the task does.
        ("function use(task: Task<int>): int or Snag => (await task) + risky()\nfunction main() => print(use(spawn safe()))", Outside),
        ("function use(): int or Snag => waitFor(spawn risky())\nfunction main() => print(use())", Outside),
        ("function use(task: Task<int>): int or Snag => waitFor(task)\nfunction main() => print(use(spawn risky()))", null),
        // Deferred code can't let the task's errors out, but may call what catches all of them.
        (Defer("await task"), Deferred), (Defer("waitFor(task)"), Deferred), (Defer("handled(task)"), Deferred), (Defer("quiet(task)"), null),
        ("function main() { defer quietly(risky) }", null), ("function main() { defer started(risky) }", Deferred),
        // A `try` around a `spawn` doesn't catch what its task throws unless it's awaited there, and an error that
        // nobody awaited comes out once the function ends. Only awaiting it on the spot is sure to prevent that.
        (Defer("dropped()"), Deferred), (Defer("both()"), Deferred), (Defer("onTheSpot()"), null), (Defer("fromDefault()"), Deferred),
        (Inside("dropped()"), null), (Inside("print(both())"), null), (Inside("print(onTheSpot())"), NothingThrown),
        (Inside("spawn risky()"), NothingThrown), (Inside("var task := spawn risky()\nprint(safe())"), NothingThrown), (Inside("spawn started(risky)"), NothingThrown),
        (Inside("var task := spawn risky()\nprint(await task)"), null), (Inside("print(await spawn risky())"), null), (Inside("print(await spawn safe())"), NothingThrown),
        (Inside("var task := spawn risky()\nprint(await spawn safe())"), NothingThrown),
        // The arguments are worked out before the task starts, so their errors are thrown there.
        (Inside("spawn print2(risky())\n} catch (error: Snag) { print(1)") + "\nfunction print2(value: int) => print(value)", "nothing in this `try` block can throw `Snag`"),
        (Inside("spawn print2(risky())") + "\nfunction print2(value: int) => print(value)", null),
        ("function use(): int or Snag\n{\ntry { var task := spawn risky(); return await task } catch { return 0 }\n}\nfunction main() => print(use())".Replace("; ", "\n", StringComparison.Ordinal), Outside),
        ("function use(): int or Snag\n{\ntry { return await spawn risky() } catch { return 0 }\n}\nfunction main() => print(use())", null),
        // Deferred code can start a task: its error is thrown after that code, when the function ends.
        ("function main() { defer spawn risky() }", null), ("function use() { defer spawn risky() }\nfunction main() { defer use() }", Deferred),
        // A task that was spawned here can't be left with the caller. One that the caller gave can.
        (Lent("tasks.push(spawn safe())"), Kept), (Lent("var own := spawn safe()\ntasks.insert(0, own)"), Kept), (Lent("tasks = [given, spawn safe()]"), Kept),
        (Lent("tasks = [spawn safe()]\ntasks.push(spawn safe())"), Kept), (Lent("tasks[0] = spawn safe()"), Kept), (Lent("add(mut tasks, spawn safe())"), Kept),
        ("function start<T>(mut tasks: Task<T>[], work: () => T) => tasks.push(spawn work())\nfunction main() { }", Kept),
        ("function start(mut found: int[]) => found.push(await spawn safe())\nfunction main() { }", null),
        (Lent("var own := spawn safe()\ntasks.push(given)\nadd(mut tasks, given)\ntasks = tasks.filter(task => await task > 0)\ntasks.clear()\ntasks = []\nmut var mine: Task<int>[] = []\nmine.push(own)\nadd(mut mine, spawn safe())\nprint(all(mine))"), null),
    ];

    public static IEnumerable<string> Programs => Cases.Select(item => Declarations + item.Text + "\n");
    public static TheoryData<string, string?> Expected
    {
        get
        {
            var data = new TheoryData<string, string?>();
            foreach (var (text, message) in Cases) { data.Add(text, message); }
            return data;
        }
    }

    [Fact]
    public void TheHelpSaysWhereASpawnedCallsErrorComesOut()
    {
        static string Help(string body) => Assert.Single(Assert.Throws<CompilationException>(() => new Parser(new SourceText("main.chi", Declarations + Inside(body) + "\n")).Parse()).Errors).Diagnostic.Help;
        const string Await = "`await` the task in the `try` block; a spawned call's error is thrown there, or when the function ends";
        Assert.Equal(Await, Help("spawn risky()"));
        Assert.Equal(Await, Help("var task := spawn both()"));
        Assert.Equal("remove this `catch`; the code in the `try` block can't fail", Help("spawn safe()"));
    }

    [Theory]
    [MemberData(nameof(Expected))]
    public void ErrorsOfATaskComeOutOfTheCallItIsGivenTo(string text, string? message)
    {
        CompilationUnit Bind() => new Parser(new SourceText("main.chi", Declarations + text + "\n")).Parse();
        if (message is null) { Assert.NotNull(Bind()); return; }
        Assert.Contains(message, Assert.Single(Assert.Throws<CompilationException>(Bind).Errors).Diagnostic.Message, StringComparison.Ordinal);
    }
}
