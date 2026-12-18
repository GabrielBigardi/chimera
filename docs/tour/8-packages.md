# 8. Packages and tools

## Modules

Every `.chi` file is a module, named by its path under `src/`: `src/models/todo.chi` is the
module `models.todo`. Declarations are private to their module unless marked `export`, and
members marked `private` stay inside the module that declares their type.

```text
shop/
  chimera.toml
  src/
    main.chi
    models/
      cart.chi
```

`src/models/cart.chi`:

```chimera skip
/// Shopping carts.

/// One line of a cart.
export struct Item
{
    name: string
    price: int
    private discount: int = 0
}

/// The sum of the prices, in cents.
export function total(items: Item[]): int => items.reduce(0, (sum, item) => sum + item.price)
```

`src/main.chi`:

```chimera skip
import models.cart
import { Item } from models.cart

function main()
{
    var items: Item[] = [{ name: "tea", price: 450 }, { name: "scone", price: 300 }]
    print(cart.total(items))
}
```

`import models.cart` binds the name `cart`; `import models.cart as basket` would bind `basket`;
`import { Item } from models.cart` brings `Item` in directly. Modules may import each other in
any order, even in a circle: nothing runs when a module is imported, so there's no setup order to
get wrong. An import that isn't used is a warning.

## Packages and dependencies

A package is a folder with a `chimera.toml` and a `src/` folder. A package without `main` is a
library, for other packages to use. Add a dependency on a package on your disk:

```powershell
chi add greeter --path ../greeter
```

or in a git repository, at a tag, branch or commit:

```powershell
chi add json5 --git https://github.com/someone/json5-chi --tag v1.2.0
```

Both edit the `[dependencies]` of `chimera.toml`:

```toml
[dependencies]
greeter = { path = "../greeter" }
json5 = { git = "https://github.com/someone/json5-chi", tag = "v1.2.0" }
```

`import greeter.messages` then uses the dependency's `src/messages.chi`, and only what it
exports. Git dependencies are fetched on the first build and pinned to an exact commit in
`chimera.lock`, so every build uses the same code until `chi update` moves them forward. Commit
`chimera.lock` with an application. Dependencies are compiled from source, together with your
code.

## Tests

`test` blocks sit next to the code they test, and run only under `chi test`:

```chimera
function slugify(title: string): string => title.trim().toLower().replace(" ", "-")

function main()
{
    print(slugify("  Hello World "))
}

test "spaces become dashes"
{
    assertEqual(slugify("Hello World"), "hello-world")
}

test "ends are trimmed"
{
    assert(!slugify("  x  ").contains(" "))
}
```

```output
hello-world
```

```text
PASS  spaces become dashes
PASS  ends are trimmed

2 passed, 0 failed
```

- `assert(condition)`, `assertEqual(actual, expected)` and `assertThrows(error, action)` check
  things; a test fails when a check fails, an error escapes it or it traps.
- Each test runs in a fresh process, so one test's crash or changed variables can't affect
  another.
- Tests can use everything in their module, including what isn't exported.
- `chi test --filter text` runs only tests whose names contain `text`.

## Documentation comments

`///` comments describe the declaration below them; one at the very top of a file, followed by a
blank line, describes the module. `chi doc` turns them into Markdown pages, one per module, in
`build/doc/`. Your editor shows them on hover too. The [API reference](../api/index.md) is made
the same way, from the standard library's comments.

## Formatting

There's one way to format Chimera, and `chi fmt` applies it: four spaces, braces on their own
lines, sorted imports, long lines broken in a fixed order of preference. `chi fmt --check` only
reports, for CI. It never changes what code means, and refuses to write a file whose tokens it
would change.

## Building

| Command | |
|---|---|
| `chi build` | a debug build in `build/`: debug information for debuggers, and the leak report |
| `chi build --release` | an optimized build without either |
| `chi build -o path` | chooses the output file |
| `chi check` | type-checks, tests included, without building, which is fast |

A library package builds a static library (`.lib` on Windows, `.a` elsewhere) that C programs can
link, with functions exported to C ([next chapter](9-c.md)).

Next: [Talking to C](9-c.md).
