namespace Chimera.Compiler;

public sealed record DiagnosticDescriptor(string Code, string Severity, string Message, string Help);

// Reserve every specification diagnostic now; later analysis passes supply names,
// source spans and concrete fixes as their features land.
public static class DiagnosticCatalog
{
    public static IReadOnlyList<DiagnosticDescriptor> All { get; } =
    [
        Define("CHI0001", "a `var` needs either a type or `:=`", "write `var total := 0`, or `var total: int = 0`"),
        Define("CHI0002", "this value can't be changed", "declare a mutable local with `mut var`; parameters and captured values are read-only"),
        Define("CHI0003", "this operation needs a mutable value", "declare the value with `mut var`"),
        Define("CHI0004", "Chimera doesn't use `let` or `const`", "use `var` or `mut var`"),
        Define("CHI0005", "use `function` to declare a function", "replace `func`, `fn` or `def` with `function`"),
        Define("CHI0006", "code can't run outside a function", "move the statement into `main`"),
        Define("CHI0007", "a top-level initializer must be a compile-time constant", "start an optional variable at `null` and assign it inside `main`"),
        Define("CHI0008", "an executable needs exactly one `main` function", "add a `main` function, or remove the duplicate"),
        Define("CHI0009", "this `switch` doesn't handle every possible value", "add arms for the missing cases, or `_` for everything else"),
        Define("CHI0010", "this `switch` arm can never match", "remove the duplicate or unreachable arm"),
        Define("CHI0011", "this `try` block can't throw the caught error type", "catch an error type the block can produce, or remove this `catch`"),
        Define("CHI0012", "this `catch` clause can never run", "remove it or move it before the catch-all clause"),
        Define("CHI0013", "this error isn't included in the function's contract", "add `or ErrorType` to the contract, or catch the error"),
        Define("CHI0014", "this value might be `null`", "use `?.`, `??`, or check `if (value != null)` first"),
        Define("CHI0015", "a condition must be a `bool`", "use an explicit comparison, such as `!items.isEmpty`"),
        Define("CHI0016", "identity comparison requires class instances", "compare values with `==`"),
        Define("CHI0017", "this value can't be sent to another task", "use a `shared class`, or copy the data into a struct"),
        Define("CHI0018", "a task can't outlive the function that started it", "keep the task local and `await` it before returning"),
        Define("CHI0019", "a task can't await while holding a protected variable's lock", "move the `await` outside the lock or protected statement"),
        Define("CHI0020", "a string can't be added to a non-string", "use interpolation, such as `\"total: {count}\"`"),
        Define("CHI0021", "this implicit conversion could lose information", "write an explicit checked conversion with `as`"),
        Define("CHI0022", "a mutable parameter requires `mut` at the call", "write `mut` before the argument"),
        Define("CHI0023", "this function can end without returning a value", "return a value on every path"),
        Define("CHI0024", "this value is missing required fields", "supply every field that has no default"),
        Define("CHI0025", "this expression's value isn't used", "assign the value to a variable, or remove the expression"),
        Define("CHI0026", "this interface method or stored function value must declare its errors", "add `or ErrorType` to its function type"),
        Define("CHI0027", "a leading-dot member needs an expected type", "write its full name, such as `Priority.High`"),
        Define("CHI0028", "an object literal after `=>` needs parentheses", "write `value => ({ field: value })`"),
        Define("CHI0029", "assignment is a statement and can't be used as an expression", "use `==` for comparison, or put the assignment in a separate statement"),
        Define("CHI0030", "a local or parameter with this name is already in scope", "choose a different name"),
        Define("CHI0031", "this operation requires an `unsafe` block", "wrap the pointer operation or C call in `unsafe`"),
        Define("CHI0032", "this name is already declared", "rename the declaration; use default parameters instead of overloading"),
        Define("CHI0033", "type arguments that don't fit the generic function or type", "write one type for each type parameter of a generic function or type"),
        Define("CHI0034", "a `try` needs a `catch` or `finally`", "add a handler or a `finally` block"),
        Define("CHI0035", "a protected global can't hold a plain class instance", "use a `shared class`"),
        Define("CHI0036", "this struct contains itself and would have infinite size", "use a list, an enum, or a class reference"),
        Define("CHI0037", "this type is missing required interface members", "implement the missing methods and properties"),
        Define("CHI0038", "a C-exported function can't let errors escape", "catch the errors inside the exported function"),
        Define("CHI0039", "Chimera doesn't use `new`", "use `Todo(...)` or an object literal"),
        Define("CHI0040", "errors are inferred and `try` is only a block", "use `or ErrorType` for a contract and a `try` block to handle errors"),
        Define("CHI0041", "deferred code can't leave its block early", "deferred code always runs to its end; move the decision before `defer`"),
        Define("CHI0042", "deferred code can't throw", "catch the errors inside the deferred code"),
        Define("CHI0300", "this name breaks Chimera's naming convention", "use PascalCase for types and enum cases, and camelCase for other declarations"),
        Define("CHI0301", "this import isn't used", "remove the unused import"),
        Define("CHI0302", "this variable isn't used", "remove the variable, or name it `_`"),
        Define("CHI0303", "a protected variable's lock is held across a call that can wait", "split the statement so the waiting call runs outside the lock"),
        Define("CHI0304", "another task can change this protected variable between its check and update", "put both statements inside `lock (name)`"),
        Define("CHI0400", "these error types can escape `main`", "catch them, or allow them to end the program"),
        Define("CHI0098", "this feature isn't implemented yet", "use the supported features documented in README.md"),
        Define("CHI0099", "this source has invalid syntax or an invalid literal", "use the syntax and literal forms in chimera-spec.md")
    ];

    public static DiagnosticDescriptor Get(string code) => All.Single(descriptor => descriptor.Code == code);

    private static DiagnosticDescriptor Define(string code, string message, string help) =>
        new(code, code[4] switch { '3' => "warning", '4' => "note", _ => "error" }, message, help);
}
