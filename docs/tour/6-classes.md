# 6. Classes and memory

## Structs or classes?

Structs are values: every variable has its own copy. That's what you want almost always, and it's
why Chimera code rarely surprises you with changes made elsewhere. A **class** is for the rare
object that really is shared: a node in a tree, an open file, a connection, a game entity that
several systems point at. A class instance is a reference; copying it copies the reference, and
everyone sees the same object.

```chimera
class Counter
{
    name: string
    mut count: int = 0

    increment()
    {
        count += 1
    }
}

function main()
{
    var clicks := Counter(name: "clicks")
    var same := clicks
    same.increment()
    clicks.increment()
    print("{clicks.name}: {clicks.count}")
    print(clicks === same)
}
```

```output
clicks: 2
true
```

- A class field can change only if it's declared `mut`, and then through any reference. That's
  why class methods are never marked `mut`.
- `a === b` asks whether two references point at the same object. Classes don't get `==`,
  hashing or JSON automatically; compare or convert the fields you care about.
- There's no inheritance; classes implement interfaces with `impl`, like structs.

## Memory without a garbage collector

Chimera has no garbage collector and never pauses to look for garbage. Memory is freed the moment
nothing uses it:

- Small values (numbers, small structs) live directly in variables.
- Strings, lists and maps keep their contents in a buffer with a count of its users. Copying one
  adds a user; changing one that has other users first makes a private copy (*copy-on-write*).
  That's how values stay cheap to pass around.
- A class instance counts the references to it. When the last one goes away, it's freed at once,
  and its `destructor` runs.

The compiler adds the counting for you; you never free anything yourself.

## Destructors

A destructor runs when the last reference to an object goes away, at a predictable moment, which
makes classes the natural owners of things that must be released, such as files and sockets:

```chimera
class Connection
{
    host: string

    destructor()
    {
        print("closing {host}")
    }
}

function fetch(host: string)
{
    var connection := Connection(host: host)
    print("talking to {connection.host}")
}

function main()
{
    fetch("example.org")
    print("back in main")
}
```

```output
talking to example.org
closing example.org
back in main
```

A destructor can't throw. The standard library's `File` and sockets close themselves this way.

## Cycles and `weak`

Counting has one blind spot: two objects that point at each other keep each other's counts above
zero, so neither is ever freed. Values can't form cycles, since a list can't contain itself, only
a copy; classes can. The fix is to make the reference back to an owner `weak`: it doesn't count,
and becomes `null` when its object is freed.

```chimera
class Folder
{
    name: string
    mut children: Folder[] = []
    weak mut parent: Folder?

    add(child: Folder)
    {
        child.parent = this
        children.push(child)
    }

    path: string => (parent?.path ?? "") + "/" + name
}

function main()
{
    var root := Folder(name: "home")
    var documents := Folder(name: "documents")
    root.add(documents)
    print(documents.path)
}
```

```output
/home/documents
```

The rule of thumb: owners hold their children normally; anything that points back up is `weak`.

## Finding leaks

If you forget the `weak`, debug builds tell you. When a program ends, everything should have been
freed, so a debug build checks, and names each cycle it finds: the objects in it, where each was
created, and the field that holds the next. Without `weak` on `parent`, the example above would
end with:

```chimera
class Folder
{
    name: string
    mut children: Folder[] = []
    mut parent: Folder?

    add(child: Folder)
    {
        child.parent = this
        children.push(child)
    }
}

function main()
{
    var root := Folder(name: "home")
    root.add(Folder(name: "documents"))
}
```

```text
leak report: 4 objects were never freed, because of a reference cycle:
  Folder created at main.chi:16:17 in main
    .children holds Folder created at main.chi:17:14 in main
    .parent holds the first Folder
  and 2 values (strings, lists, maps, closures) that they hold
help: objects that hold each other are never freed; make one reference in each cycle `weak`, such as a child's reference to its parent (14.5)
note: debug builds report leaks when the program ends; CHIMERA_LEAK_REPORT=0 turns this off
```

The report goes to standard error and doesn't change the exit code. Release builds don't check.

## Sharing between tasks

A plain class instance can't be handed to another task, since two tasks changing it at once would
be a bug. A `shared class` can: each of its methods holds the object's own lock, so one task uses
it at a time. [The next chapter](7-concurrency.md) shows it.

Next: [Concurrency](7-concurrency.md).
