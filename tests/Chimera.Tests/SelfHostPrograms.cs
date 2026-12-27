using System.Text;

namespace Chimera.Tests;

// Programs whose function bodies cover what the binder does, for SelfHostTests to give both compilers.
internal static class SelfHostPrograms
{
    // Declarations without errors, of every kind that the bodies use.
    public const string Declarations = """
        import std.fs
        import std.c
        import std.math as numbers
        import other
        import { Vault, Safe } from other
        import tools
        import std.time
        import std.env

        interface Describable
        {
            describe(): string
            size: int
            twice(): int => size * 2
        }

        struct Point impl Describable, Comparable<Point>
        {
            x: int
            y: int = 2
            label: string? = null

            total(): int => x + y
            half: int => x / 2
            size: int => 2
            describe(): string => "{x}, {y}"
            compareTo(other: Point): int => x - other.x
            mut move(by: int, times: int = 1) { x += by * times }
            mut grow(mut by: int) { by += x }
            private secret(): int => 1
            static origin(): Point => Point(x: 0)
            static zero: int => 0
            static mut var made: int = 3
            private static var hidden: int = 4
        }

        class Node
        {
            value: int
            mut next: Node? = null
            weak mut parent: Node? = null
            mut tags: string[] = []
            mut place: Point = Point(x: 1)

            grow(by: int): int
            {
                tags.push("{by}")
                return value + by
            }
        }

        class Account
        {
            mut owner: string
            mut balance: float
            mut limits: (low: int, high: int)

            constructor(owner: string, start: float = 0.5)
            {
                this.owner = owner
                balance = start
                limits = (1, 2)
            }
        }

        shared class Counter
        {
            mut count: int = 0
        }

        enum Shape
        {
            Circle(radius: float)
            Square(side: int, name: string)
            Group(parts: Shape[])
            Empty

            area(): float
            {
                switch (this)
                {
                    .Circle(radius) => return radius * radius
                    .Square(side, _) => return (side * side) as float
                    _ => return 0
                }
            }
        }

        enum Level: u8
        {
            Low
            Middle = 5
            High
        }

        enum Fault impl Error
        {
            Missing
            Broken(code: int)
        }

        enum Tree<T>
        {
            Leaf(value: T)
            Fork(left: Tree<T>, right: Tree<T>)
        }

        struct Box<T>
        {
            value: T
            spare: T? = null

            get(): T => value
            static of(value: T): Box<T> => Box(value: value)
        }

        struct Countdown impl Iterator<int>
        {
            left: int

            mut next(): int?
            {
                if (left == 0) { return null }
                left -= 1
                return left
            }
        }

        interface Resettable
        {
            mut reset()
            private hidden(): int => 1
        }

        struct Dial impl Resettable
        {
            turns: int = 0
            mut reset() { turns = 0 }
        }

        struct Pairs impl Iterator<(string, int)>
        {
            mut next(): (string, int)? => null
        }

        @layout("C")
        struct Native
        {
            a: i32
            b: f32
        }

        extension int[]
        {
            second: int? => get(1)
            doubled(): int[] => map(item => item * 2)
        }

        extension Shape
        {
            isEmpty: bool => this is .Empty
        }

        @extern("C")
        function callBack(action: (i32) => i32, value: i32): i32

        @extern("C")
        function fill(target: u8*, size: usize)

        mut var total: int = 0
        mut var names: string[] = ["a"]
        var limit := 10
        var ratio: f32 = 1.5
        var origin := Point(x: 1, y: limit * 2)
        var shapes: Shape[] = [.Circle(radius: 2), .Empty]
        var greeting: string = "limit {limit}, {origin} and {shapes}"
        var missing: string? = null
        var counter := limit > 5 ? limit - 5 : 0
        var masks := (0xFF & ~0x0F, 1 << 4, -7 / 2, -7 % 3, 250 &+ 10, !(limit == 3))
        var byKey: Map<string, int> = ["one": 1, "two": 2]

        function add(a: int, b: int = 2, c: int = 3): int => a + b + c
        function risky(n: int): int or Fault => n > 3 ? throw Fault.Broken(code: n) : n
        function unknown(n: int): int => risky(n)
        function risky2(): int or Fault => 1
        function risky3(): void or Fault { throw Fault.Missing }
        function stop(): never { panic("stop") }
        function swap(mut a: int, mut b: int) { (a, b) = (b, a) }
        function bump(mut point: Point) { point.x += 1 }
        function largest<T impl Comparable<T>>(items: T[]): T?
        {
            mut var best: T? = null
            for (item in items)
            {
                if (best == null || item > best) { best = item }
            }
            return best
        }
        function apply<T, R>(value: T, change: (T) => R): R => change(value)
        function fillWith<T>(count: int, value: T): T[] => (0..<count).map(_ => value)
        function show(item: Describable): string => "{item.describe()} {item.twice()}"
        function shown<T impl Describable>(item: T): string => item.describe()
        function changeAll<T>(mut items: T[], value: T) { items.push(value) }
        function pick(point: Point?, shape: Shape): Point? => point
        function work(n: int): int => n
        function forget(mut n: int?): bool
        {
            n = null
            return true
        }
        function makeNode(): Node => Node(value: 1)
        var maybeLimit: int? = 3
        mut var maybeTotal: int? = 3

        enum Snag impl Error
        {
            Bad
        }

        interface Copyable
        {
            copy(): Copyable
            merged(other: Copyable): int => 1
        }

        struct Stamp impl Copyable
        {
            ink: int = limit
            boxes: Box<int> = Box(value: counter)
            press: (int) => int = n => n + limit
            node: Node? = null

            copy(): Copyable => this
            merged(other: Copyable): int => ink
            mut clear() { node = null }
            mut wiped(): bool
            {
                node = null
                return true
            }
        }

        class Cell<T>
        {
            mut value: T
            links: Cell<T>[] = []
        }

        extension Dial impl Iterator<int>
        {
            mut next(): int? => turns > 3 ? null : turns
        }

        function dup<T impl Copyable>(item: T): Copyable => item.copy()
        function later<T>(make: () => T, then: (T) => int): int => then(make())
        function second<A, B>(pair: (A, B)): B => pair is (_, last) ? last : panic("")
        function keysOf<K impl Hashable, V>(map: Map<K, V>): K[] => map.keys
        function find(): Node? => null
        function wipe(mut stamp: Stamp) { stamp.clear() }
        function takeTree(tree: Tree<int>) { }

        extension Level
        {
            static adder: (int) => int => n => n + 1
        }
        """;

    // Another module, with members that only it can use.
    public const string Other = """
        export struct Vault
        {
            private code: int = 1
            open: int = secret - 1
            private crack(): int => code
            private static mut var key: int = 3
            private static make(): Vault => Vault()
        }

        export class Safe
        {
            private mut inner: int = 0
            mut outer: int = 0
        }

        function inside(): int => Vault().crack() + Vault.key
        export function outside(): int => inside()
        var secret := 3
        export var open := 4
        export mut var shared1 := 4

        export extension int
        {
            tripled(): int => this * 3
            private halved(): int => this / 2
        }
        """;

    // One that main uses only for its extension.
    public const string Tools = """
        export extension int
        {
            squared(): int => this * this
        }
        """;

    // Statements without errors, one function's body on each line or raw block.
    public static readonly string[] Right =
    [
        "print(other.outside() + other.open + 3.tripled() + Vault().open)\nother.shared1 = 3\nSafe().outer = 3\nmut var dial := Dial()\ndial.reset()\nother.shared1 += 1",
        "var a := 1\nmut var b := a + 2 * 3\nb += a\nb = -b\nprint(b)",
        "var p := Point(3)\nvar q := p with { y: 4, label: \"q\" }\nprint(q.total() + q.half + Point.zero + Point.made)",
        "mut var p: Point = { x: 1 }\np.move(2, times: 3)\np.move(times: 1, by: 2)\nbump(mut p)\np.x = 3\nprint(p < Point.origin())",
        "mut var n := 1\nmut var p := Point(x: 1)\np.grow(mut n)\nswap(mut p.x, mut p.y)\nswap(mut n, mut p.x)",
        "var node := Node(value: 1)\nnode.next = Node(value: 2)\nif (node.next !== null) { print(1) }\nnode.tags.push(\"x\")\nnode.place.x = 4\nprint(node.next?.value ?? 0)\nprint(node.next?.grow(by: 2) ?? 1)\nprint(node === node.next)",
        "var node: Node? = Node(value: 1)\nif (node != null && node.value > 1)\n{\nprint(node.value)\n}\nif (node == null) { return }\nprint(node.grow(1))",
        "var account := Account(\"me\")\naccount.balance += 2\nprint(account.limits.low + account.limits.high)",
        "var shape: Shape = .Square(side: 2, name: \"s\")\nswitch (shape)\n{\n.Circle(r) when r > 2.0 => print(r)\n.Circle(_) or .Empty => { }\n.Square(name: n, side: s) => print(\"{n} {s}\")\n.Group(..) => print(shape.area())\n}",
        "var level := Level.High\nprint(level.rawValue)\nprint(level as int)\nprint(Level.fromRaw(5) ?? .Low)\nprint(level > .Low)",
        "var text := switch (limit)\n{\n0 => \"zero\"\n1..<5 or 7 => \"few\"\nn when n > 100 => \"{n}\"\n_ => \"many\"\n}\nprint(text.length)",
        "var maybe: int? = 3\nvar word := switch (maybe)\n{\nnull => \"none\"\n1 => \"one\"\nn => \"{n}\"\n}\nprint(word)\nprint(maybe is null)\nif (maybe is 3) { print(maybe + 1) }",
        "var pair := (1, \"a\")\nvar (a, b) := pair\nvar (c, _) := (a: 1, b: 2)\nprint(a + c)\nprint(b)\nvar named: (a: int, b: f32) = (a: 1, b: 2)\nprint(named.b)\nif (pair is (1, name)) { print(name) }",
        "mut var a := 1\nmut var b := 2\nmut var items := [1, 2]\n(a, b) = (b, a)\n(a, items[0]) = (3, 4)\n(a, _) = (b, \"skipped\")\nvar whole := (5, 6)\n(a, b) = whole",
        "for (i in 0..<3) { print(i) }\nfor (item, i in [1.5, 2]) { print(item * (i as float)) }\nfor ((key, value) in byKey) { print(\"{key}{value}\") }\nfor ((_, value), i in byKey) { print(value + i) }",
        "for (n in Countdown(left: 3))\n{\nif (n == 1) { continue }\nprint(n)\n}\nfor ((name, count), i in Pairs())\n{\nprint(name)\nprint(count + i)\nbreak\n}",
        "outer: for (i in 1..=3)\n{\nmut var n := i\nwhile (true)\n{\nn += 1\nif (n > 5) { continue outer }\nif (n == 3) { break outer }\n}\n}",
        "mut var n := 0\ndo\n{\nn += 1\nvar once := n\n} while (n < 3)\nwhile (n > 0) { n -= 1 }",
        "try\n{\nprint(risky(5))\n}\ncatch (error: Fault)\n{\nprint(error.message)\n}\ncatch\n{\nprint(\"other\")\n}\nfinally\n{\nprint(\"done\")\n}",
        "defer print(\"last\")\nmut var n := 1\ndefer\n{\nfor (i in 0..<n) { if (i == 1) { break } }\n}\nn = 2",
        "var double := (n: int) => n * 2\nvar three: (int, int) => int = (a, b) => a + b\nprint(double(2) + three(1, 2))\nprint(apply(3, n => n + 1))\nprint(apply(\"a\", (text) => { return text.length }))",
        "var items := [3, 1, 2]\nprint(items.map(n => \"{n}\").join(\", \"))\nprint(items.filter(n => n > limit).sortBy(n => -n, descending: true))\nprint(items.reduce(0.5, (sum, n) => sum + (n as float)))\nprint(items.sum() + (items.min() ?? 0) + (items.second ?? 0))\nprint(items.doubled()[0..<1])\nprint(items.slice(1))",
        "mut var items: string[] = []\nitems.push(\"a\")\nitems.append([\"b\"])\nitems.insert(at: 0, value: \"c\")\nprint(items.pop() ?? \"\")\nprint(items.removeAt(0))\nprint(items.first ?? \"none\")\nitems.clear()",
        "mut var map: Map<string, int[]> = [:]\nmap[\"a\"] = [1]\nmap[\"a\"] = (map[\"a\"] ?? []) + [2]\nprint(map.get(\"a\")?.length ?? 0)\nprint(map.remove(\"a\"))\nprint(map.keys.contains(\"b\"))",
        "mut var set: Set<int> = [1, 2]\nset.add(3)\nprint(set.contains(1) && !set.isEmpty)\nprint(set.union([5]).length)\nvar arrays: int[3] = [1, 2, 3]\nprint(arrays[0] + arrays.length)\nvar zeros: f32[4] = .filled(0.5)\nprint(zeros)",
        "var text := \"hello\"\nprint(text.slice(1, to: 3).toUpper() + text.padStart(8))\nprint(text.chars()[0].isDigit)\nprint((text.indexOf(\"l\") ?? 0) + text.bytes().length)\nprint('a'.code)\nprint(char.fromCode(97) ?? 'b')\nprint(string.fromUtf8([104]) ?? \"\")",
        "print(int.parse(\"3\") ?? 0)\nprint((float.parse(\"3\") ?? 0.0).format(decimals: 2))\nprint((-3).abs() + 3.max(4))\nprint(255.format(radix: 16))\nprint(3.7 as int)\nprint([1, 2] as float[])\nprint((3 as u8) as f32)",
        "var small: u8 = 200\nvar wide: i32 = small\nvar huge: u64 = 18446744073709551615\nvar single: f32 = 0.1\nvar sum := single + 2\nvar both := wide + 1\nprint(huge &+ 1)\nprint(sum * single)\nprint(both << 2)\nprint(small ^ 3)",
        "var box := Box(value: 3)\nvar other: Box<float> = Box(value: 3)\nvar made := Box<string>(value: \"a\")\nprint(box.get() + 1)\nprint(other.get())\nprint(made.spare ?? made.value)\nvar tree := Tree.Fork(left: Tree.Leaf(value: 1), right: .Leaf(value: 2))\nif (tree is .Fork(.Leaf(a), _)) { print(a) }",
        "print(largest([1, 2]) ?? 0)\nprint(largest<float>([1, 2]) ?? 0.0)\nvar fs32: f32[] = fillWith(3, 0.5)\nprint(fs32)\nmut var words := [\"a\"]\nchangeAll(mut words, \"b\")\nprint(show(Point(x: 1)))\nprint(shown(Point(x: 1)))",
        "var stored: Describable = Point(x: 1)\nvar maybe: Describable? = Point(x: 2)\nprint(stored.size + stored.twice())\nprint(maybe?.describe() ?? \"\")\nvar errors: Error[] = [Fault.Missing]\nprint(errors[0].message)",
        "unsafe\n{\nmut var n: i32 = 3\nvar p := &n\n*p = 4\nprint(*(p + 0))\nprint(p[0])\np[0] = 5\nvar room := c.strlen(\"a\".cString)\nvar q := p as u8*\nprint(q == null)\nprint(p as usize > 0)\n}",
        "unsafe\n{\nprint(callBack(n => n + 1, 2))\nmut var data: u8[] = [1, 2]\nfill(data.pointer, 2)\nvar native := Native(a: 1, b: 2)\nprint(native.b)\n}",
        "function inner(n: int, by: int = limit): int\n{\nif (n == 0) { return by }\nreturn inner(n - 1)\n}\nprint(inner(3))\nprint(inner(by: 2, n: 3))\nvar saved := inner\nprint(saved(1, 2))",
        "var outside := 3\nvar box := Box(value: 1)\nvar nested := () => () => outside + box.value\nprint(nested()())\nfunction local(): int => outside + limit\nprint(local())",
        "var task := spawn work(3)\nvar other := spawn risky(1)\nprint(await task)\ntry { print(await other) } catch { }\nvar shared1 := Counter()\nspawn work(shared1.count)",
        "lock (total, names)\n{\ntotal += 1\nnames.push(\"b\")\n}\ntotal = total + 1\nPoint.made = 4\nPoint.made += total",
        "assert(limit > 3, \"message\")\nassert(message: \"m\", condition: true)\nassertEqual(1.5, 1)\nassertEqual(expected: [1], actual: [2])\nassertThrows(Fault.Missing, () => risky(9))\nprint(capture(() => risky(3)))\nprint(capture(() => unknown(3)))\nprint(sizeOf(Point) + alignOf(int[4]) + sizeOf(Native))",
        "print(origin.toJson())\nprint(Point.fromJson(\"\") == origin)\nprint(origin.toString())\nprint(byKey.toString())\nprint(numbers.pi)\nprint(fs.exists(\"a\"))\nprint(false ? 1.5 : 2)",
        "var x: int? = limit > 3 ? 4 : null\nmut var y: int? = null\ny ??= 3\nprint((x ?? y) ?? 0)\nif (x == null || x > 3) { print(\"big\") }\nif (!(x == null)) { print(x + 1) }\nvar z := x != null ? x : 0\nprint(z)",
        "mut var p: Point? = Point(x: 1)\nif (p != null)\n{\np.move(3)\nprint(p.x)\np.x = 3\np = null\n}\nprint(p?.total() ?? 0)\np?.move(by: 2)",
        "var kind: Shape = .Empty\nif (kind is .Circle(r) && r > 2.0) { print(r) }\nif (!(kind is .Square(s, _))) { return }\nprint(s)\nprint(kind.isEmpty)",
        "var point: (x: int, y: (a: int, b: int)?) = (x: 1, y: (a: 2, b: 3))\nprint(point.y?.b ?? 0)\nvar held := point.y\nif (held != null) { print(held.a) }\nif (limit == 3) { stop() } else { throw Fault.Missing }",
    ];

    // More without errors, for what null checks prove, inference and constants.
    public static readonly string[] MoreRight =
    [
        "print(3.squared())\nprint(env.programPath.length)", "var limit := \"local\"\nvar s := Stamp()\nprint(s.ink + s.press(2) + s.boxes.value)\nprint(limit.length)", "print(Stamp().copy().merged(Stamp()) + dup(Stamp()).merged(Stamp()))\nvar c: Copyable = Stamp()\nprint(c.merged(Stamp()) + Stamp().merged(Stamp()))",
        "print(later(() => 1, n => n))\nprint(later(make: () => \"a\", then: t => t.length))\nprint(later(then: (n: int) => n + 1, make: () => 1))\nprint(apply(3, work))\nprint([1].map(work))", "print(second((1, \"a\")))\nprint(keysOf(byKey))\nprint(keysOf([1: \"a\"])[0])", "mut var c := Cell(value: 1)\nc.value = 2\nvar d := Cell<float>(value: 1)\nvar e: Cell<string> = Cell(value: \"a\", links: [])\nprint(c.value + e.links.length)\nprint(d.value)",
        "var b: Box<int> = .of(value: 1)\nvar p: Point = .origin()\nprint(b.value + p.x)", "mut var arr: int[3] = [1, 2, 3]\narr[0] = 2\narr[1] += arr[0]\nprint(arr as float[3])\nunsafe\n{\nprint(arr.pointer[0])\nprint((3 as usize) as u8* == null)\n}", "for (i in Dial(turns: 1)) { print(i) }\nfor (i in Dial()) { print(i) }\nfor (i in Countdown(left: 1)) { print(i) }",
        "lock (total) { total += 1 }\nprint(await spawn work(1))\nunsafe { print(1) }", "var tree: Tree<int> = .Leaf(value: 1)\nspawn takeTree(tree)\nprint(Shape.Empty.toJson())\nprint(Shape.fromJson(\"\"))\nprint(tree == .Leaf(value: 1))", "var f: float = switch (limit)\n{\n1 => 1\n_ => 2.5\n}\nvar o: int? = switch (limit)\n{\n1 => null\n_ => 3\n}\nvar d: Describable = switch (limit)\n{\n1 => panic(\"\")\n_ => origin\n}\nprint(f)\nprint(o ?? d.size)",
        "var stored: Describable = origin\nvar one: Describable? = null\nvar two: Describable? = stored\nvar three: Describable? = two\nvar four: Describable = stored\nprint((one ?? two ?? three ?? four).size)", "var e: Error = Fault.Missing\nvar g: Error? = Fault.Missing\nprint(e.message)\nprint(limit > 1 ? null : 3)\nprint(limit > 1 ? 3 : null)", "print([ratio, 1.5])\nprint([1.5, 2, limit as float])\nprint([limit as i32, limit])\nvar some: int?[] = [null, 1, null]\nprint(some)\nprint(-ratio + 2)\nprint(2 - -limit)",
        "print(time.now())\nvar start := time.now\nprint(false && true || !false)\nprint(limit == 3 && limit > 2)", "mut var p: Point? = Point(x: 1)\nif (p == null) { return }\np.x = 3\np.move(1)\nprint(p.x)\nif (p != null) { print(p.y) }", "mut var pair := (a: find(), b: find())\nif (pair.a == null) { return }\npair.b = null\nprint(pair.a.value)\nprint(pair.a != null)",
        "mut var l: int[]? = [1]\nif (l == null) { return }\nl.push(2)\nl[0] = 3\nl[0] += 1\nprint(l.length)", "mut var m: Map<string, Point>? = [:]\nif (m == null) { return }\nm[\"a\"] = origin\nprint(m.length)", "var a: int? = 1\nif (null != a) { print(a) }\nif (null == a) { return }\nprint(a)",
        "while (true)\n{\nif (limit > 1) { print(1) }\nelse if (limit > 2) { break }\ntry { print(1) } finally { }\nswitch (limit)\n{\n1 => print(1)\n_ => { }\n}\n}", "switch ('c')\n{\n'a'..='z' => print(1)\n'0'..<'9' or '_' => print(2)\n_ => print(3)\n}\nvar o: Shape? = .Empty\nswitch (o)\n{\n.Empty or null => print(1)\n_ => print(2)\n}", "print(capture(risky2))\nvar held: () => int or Fault = () => risky(1)\nprint(capture(held))\nprint(capture(() => Point.fromJson(\"\")))\nprint(capture(() => limit > 1 ? risky(1) : 0))",
        "mut var a: int? = 1\nmut var b: int? = 2\nif (a != null && b != null) { print(a + b) }\nif (a == null || b == null) { return }\nprint(a + b)\na = null\nprint(a ?? 0)", "mut var a: int? = 1\nwhile (a != null)\n{\nprint(a + 1)\na = null\n}", "var a: int? = 1\nvar b := a != null ? a + 1 : 0\nvar c := a == null ? 0 : a + 1\nvar d := a != null && a > 1 || a == null\nprint(b + c)\nprint(d)\nprint(!(a == null) && a > 2)",
        "var held := Point(x: 1, label: \"a\")\nif (held.label != null) { print(held.label.length) }\nif (held.label == null) { return }\nprint(held.label.length)", "mut var a: int? = 1\nif (a == null)\n{\na = 2\n}\nelse\n{\nprint(a + 1)\nreturn\n}\nprint(a ?? 1)", "var a: int? = 1\nif (a == null) { throw Fault.Missing }\nprint(a + 1)\nfor (i in 0..<a) { print(a) }\nprint(a)",
        "mut var a: int? = 1\nif (a == null) { return }\ntry { print(a + 1) } catch { print(a + 1) } finally { print(a + 1) }", "var a: int? = 1\nswitch (limit)\n{\n1 =>\n{\nif (a == null) { return }\n}\n_ =>\n{\nif (a == null) { return }\n}\n}\nprint(a + 1)", "if (maybeLimit != null) { print(maybeLimit + 1) }\nvar s: Shape? = .Empty\nif (s is .Circle(r)) { print(s.area() + r) }\nif (s != null && s is .Empty) { print(s.area()) }",
        "makeNode().tags.push(\"a\")\nmakeNode().place.x = 2\nmakeNode().next = null\nmut var l := [Point(x: 1), Point(x: 2)]\nmut var n := 1\nswap(mut l[0].x, mut n)\nl[0].y += 2\nprint(l[1].x)", "print(capture(() =>\n{\nfor (i in [risky(1)]) { return i }\nwhile (limit > 9) { return risky(2) }\nswitch (limit)\n{\n1 => throw Fault.Missing\n_ => { }\n}\nif (limit > 2) { return 3 }\nreturn 1\n}))\nprint(capture(() => limit > 1 ? throw Fault.Missing : 1))\nprint(capture(() =>\n{\ntry { return risky(1) } catch { throw Snag.Bad }\n}))", "print(Level.adder(1))\nprint(Level.High as u8)\nprint(Level.High as float)\nprint((0..<3).map(n => n * 2).length + (1..=3).sum())\nprint([[1], [2, 3]].flatten())\nprint([1.5].map(n => (n, \"a\"))[0])\nspawn add(limit)",
        "print([1, 2, 3].any(n => n > 2) && [1].all(n => n == 1))\nprint([1].find(n => n > 0) ?? 0)\nprint([\"b\", \"a\"].sorted())\nprint([1, 2].count(n => n > 1) + ([1].findIndex(n => n == 1) ?? 0))\nprint([1].contains(1))\nprint([1].reversed().last ?? 0)",
    ];

    // Each has at least one error, and together they have every one that the binder finds in bodies.
    public static readonly string[] Wrong =
    [
        "print(later(then: n => n + 1, make: () => 1))", "var n: int = .parse(\"1\") ?? 0", "print([1, 2, limit as float])", "print([null, 1, null])",
        "print(capture(() =>\n{\nmut var x := 1\nx = risky(1)\nreturn 1\n}))", "print(capture(() =>\n{\nnames[risky(1)] = \"a\"\nreturn 1\n}))", "print(capture(() =>\n{\nif (risky(1) > 1) { }\nreturn 1\n}))",
        "print(capture(() =>\n{\nif (limit > 1) { risky3() }\nreturn 1\n}))", "print(capture(() =>\n{\nif (limit > 1) { } else { risky3() }\nreturn 1\n}))", "print(capture(() =>\n{\nwhile (risky(1) > 1) { }\nreturn 1\n}))",
        "print(capture(() =>\n{\nwhile (limit > 99) { risky3() }\nreturn 1\n}))", "print(capture(() =>\n{\nfor (i in [risky(1)]) { }\nreturn 1\n}))", "print(capture(() =>\n{\nfor (i in [1]) { risky3() }\nreturn 1\n}))",
        "print(capture(() =>\n{\ntry { } finally { risky3() }\nreturn 1\n}))", "print(capture(() =>\n{\ntry { print(1) } catch { risky3() }\nreturn 1\n}))", "print(capture(() =>\n{\nswitch (risky(1))\n{\n_ => { }\n}\nreturn 1\n}))",
        "print(capture(() =>\n{\nswitch (limit)\n{\nn when risky(n) > 1 => { }\n_ => { }\n}\nreturn 1\n}))", "print(capture(() =>\n{\nswitch (limit)\n{\n_ => risky3()\n}\nreturn 1\n}))", "print(capture(() =>\n{\nlock (total) { risky3() }\nreturn 1\n}))",
        "print(capture(() =>\n{\nvar (x, y) := (risky(1), 2)\nreturn 1\n}))", "print(capture(() =>\n{\nreturn add(risky(1))\nreturn 1\n}))", "print(capture(() =>\n{\nreturn [1, 2][risky(1)]\nreturn 1\n}))",
        "print(capture(() =>\n{\nreturn \"{risky(1)}\".length\nreturn 1\n}))", "print(capture(() =>\n{\nreturn Box(value: risky(1)).value\nreturn 1\n}))", "print(capture(() =>\n{\nreturn switch (limit)\n{\nn when risky(n) > 1 => 1\n_ => 2\n}\nreturn 1\n}))",
        "print(capture(() =>\n{\nreturn switch (limit)\n{\n1 => risky(1)\n_ => 2\n}\nreturn 1\n}))", "print(capture(() =>\n{\nreturn switch (risky(1))\n{\n_ => 2\n}\nreturn 1\n}))", "print(capture(() =>\n{\nvar p := Point(x: 1) with { y: risky(1) }\nreturn 1\n}))",
        "print(capture(() =>\n{\nreturn (risky(1) as u8) as int\nreturn 1\n}))", "print(capture(() =>\n{\nreturn Node(value: risky(1)).value\nreturn 1\n}))", "print(capture(() =>\n{\nreturn maybeLimit?.max(risky(1)) ?? 1\nreturn 1\n}))",
        "print(capture(() =>\n{\nreturn byKey[\"a\"] ?? risky(1)\nreturn 1\n}))", "print(capture(() =>\n{\nif (risky(1) is 3) { }\nreturn 1\n}))", "print(capture(() =>\n{\nvar s: Shape = .Square(side: risky(1), name: \"\")\nreturn 1\n}))",
        "print(capture(() =>\n{\nreturn await spawn risky(1)\nreturn 1\n}))", "print(capture(() =>\n{\nrisky3()\nreturn unknown(1)\nreturn 1\n}))", "print(capture(() =>\n{\nreturn -risky(1)\nreturn 1\n}))",
        "print(capture(() =>\n{\ntotal = risky(1)\nreturn 1\n}))", "mut var a: int? = 1\nif (a == null && limit > 1) { } else { print(a + 1) }", "mut var a: int? = 1\nif (a != null || limit > 1) { print(a + 1) }",
        "mut var a: int? = 1\nif (limit > 1) { print(1) } else { return }\nprint(a + 1)", "var a: int? = 1\nif (a == null || limit > 1) { return }\nprint(a + 1)", "mut var a: int? = 1\nif (a == null) { return }\nswitch (limit)\n{\n1 when forget(mut a) => { }\n2 => print(a + 1)\n_ => { }\n}",
        "mut var a: int? = 1\nif (a == null) { return }\ntry\n{\na = null\nrisky(1)\n}\ncatch { print(a + 1) }", "mut var a: int? = 1\nif (a == null) { return }\ntry { risky(1) } catch { a = null } finally { print(a + 1) }", "mut var a: int? = 1\nif (a == null) { return }\ndefer print(a + 1)\na = null",
        "mut var a: int? = 1\nif (a == null) { return }\nfor (_ in 0..<2)\n{\nprint(a + 1)\na = null\n}", "var a := find()\ndo { print(a.value) } while (a != null)", "mut var s := Stamp()\nif (s.node == null) { return }\ns.clear()\nprint(s.node.value)",
        "mut var s := Stamp()\nif (s.node == null) { return }\nwipe(mut s)\nprint(s.node.value)", "mut var s := Stamp()\nif (s.node != null && s.wiped()) { print(s.node.value) }", "mut var s := (a: Stamp(), b: 1)\nif (s.a.node == null) { return }\ns.a.clear()\nprint(s.a.node.value)",
        "mut var s := (a: Stamp(), b: 1)\nif (s.a.node == null) { return }\ns.b = 2\nprint(s.a.node.value)\ns.a = Stamp()\nprint(s.a.node.value)", "mut var a: int? = 1\nif (a != null && [forget(mut a)].length > 0) { print(a + 1) }", "mut var a: int? = 1\nif (a != null && \"{forget(mut a)}\" != \"\") { print(a + 1) }",
        "mut var a: int? = 1\nif (a != null && (forget(mut a), 1) == (true, 1)) { print(a + 1) }", "mut var a: int? = 1\nif (a != null && forget(mut a) is true) { print(a + 1) }", "mut var a: int? = 1\nif (a != null && (limit > 1 ? true : forget(mut a))) { print(a + 1) }",
        "mut var a: int? = 1\nif (a != null && ((forget(mut a) ? names : names).first ?? \"\") == \"\") { print(a + 1) }", "mut var a: int? = 1\nif (a != null && (forget(mut a) ? names : names)[0] == \"\") { print(a + 1) }", "mut var a: int? = 1\nif (a != null && add(forget(mut a) ? 1 : 0) > 1) { print(a + 1) }",
        "while (true)\n{\nvar f := () => { break }\n}", "unsafe\n{\nmut var n := 1\nvar p := &n\nvar f := () => *p\n}", "lock (total)\n{\nvar f := () => await spawn work(1)\nprint(await spawn work(1))\n}",
        "var f := (n: void) => 1", "print(capture(() => panic(\"x\")))", "sizeOf(void)",
        "print(add.toString())", "print([Node(value: 1)].contains(Node(value: 1)))", "print([1].reduce(0, add))",
        "print([1].map(\"a\"))", "print([1].filter(add))", "apply(3, (n: int) => print(n))",
        "apply(3, swap)", "later(n => n, n => n)", "later(() => print(1), n => 1)",
        "later(() => 1, (n: string) => 1)", "byKey.remove(\"one\")", "var s: Set<int> = [1]\ns.add(2)",
        "names.clear()\nlimit.toString()", "print(Shape.fromRaw(1))", "print(Node.fromJson(\"\"))",
        "Cell<int>(value: \"a\")", "Cell<int, int>(value: 1)", "function inner(n: int): int => n\ninner<int>(1)",
        "Point.zero<int>()", "print(c.stringAt(null))", "var v := Vault.make\nvar w := Vault.key",
        "var d: Describable = origin\nvar e: Resettable = d", "var h: Hashable = 1", "var n: int = add",
        "var f: (string) => int = work", "var f: (int) => string = work", "print(true as int)",
        "print([1] as int)", "print([1.5] as int[2])", "var a: int[3] = [1, 2, 3]\nprint(a as float[2])\nprint(a as float[])",
        "print(2 + [1])", "print(1 + \"a\")", "print(null === 3)",
        "print(null === find())\nprint(find() === 1)\nprint(find() !== null)\nprint(origin === origin)", "print(null == 3)\nprint(null == find())\nprint(maybeLimit == null)\nprint(Node(value: 1) == null)", "var e: Error = Fault.Missing\nprint(e == e)",
        "mut var n := [1, 2]\nspawn swap(mut n[0], mut n[1])", "unsafe\n{\nmut var n := 1\nvar p := &n\nprint(p as i32)\nprint((3 as u8) as u8*)\n}", "unsafe\n{\nmut var n := 1\nvar p := &n\nprint(p as i32)\n}",
        "unsafe { print((3 as u8) as u8*) }", "unsafe\n{\nmut var n := 1\nvar p := &n\np[0] = 2\n}", "print(\"a\".rawValue)",
        "print(3.length)", "print(byKey.first)", "print(limit.cString)",
        "print(Shape.Empty.rawValue)", "var s: string = switch (limit)\n{\n1 => 1\n_ => \"a\"\n}", "var m := [1: print(1)]",
        "var p: Point? = origin\nprint(p with { x: 1 })", "print(-maybeLimit)", "print(~maybeLimit)",
        "print(3 && true)", "print(true || 3)", "var l: int[]? = [1]\nprint(l[0])",
        "mut var l: int[]? = [1]\nl[0] = 2\nl.push(1)", "var o: int? = 1\nswitch (o)\n{\nn => { }\n1 => { }\nnull => { }\n}", "var s: Shape = .Empty\nswitch (s)\n{\n.Circle(a) or .Square(b, _) => { }\n_ => { }\n}",
        "switch (limit > 1)\n{\nfalse => { }\n}", "var o: Shape? = .Empty\nswitch (o)\n{\n.Circle(_) => { }\n.Square(..) => { }\n.Group(..) => { }\n.Empty => { }\n}", "var s: Shape = .Empty\nswitch (s)\n{\n.Square(side: a, side: b) => { }\n_ => { }\n}",
        "mut var l := [1, 2]\nswap(mut l[0], mut l[1])", "mut var l := [Point(x: 1)]\nswap(mut l[0].x, mut l[0].y)", "mut var m := [1: 1]\nswap(mut m[1], mut m[2])",
        "for (i in Countdown(left: 1)) { print(i) }\nvar i := 3\nprint(i)\nprint(j)", "defer\n{\nif (limit > 1) { } else { return }\n}", "defer\n{\ntry { } catch { return }\n}",
        "defer\n{\ntry { } finally { return }\n}", "defer\n{\nlock (total) { return }\n}", "defer\n{\nunsafe { return }\n}",
        "defer\n{\ndefer return\n}", "defer\n{\nvar f := () => { return }\nf()\n}", "names[[1].map(n => { return nothing2 })[0]].x = 3",
        "(() => origin)().x = 3", "var x := limit > 1 ? 1 : \"a\"", "print(unknown2(1), 2)",
        "var p: Point = .missing()\nvar q: Point = .missing", "var f := Stamp().press\nprint(f(1, 2))\nprint(Stamp().press(\"a\"))\nprint(Stamp().ink(1))",
        "mut var a: int? = 1\nif (a != null)\n{\na = null\nprint(a + 1)\n}", "mut var a: int? = 1\nif (a != null)\n{\nwhile (limit > 3)\n{\nprint(a + 1)\na = null\n}\n}", "mut var a: int? = 1\nif (a != null && forget(mut a)) { print(a + 1) }",
        "mut var a: int? = 1\nif (a != null)\n{\nforget(mut a)\nprint(a + 1)\n}", "var a: int? = 1\nvar b := a != null ? 1 : a + 1", "var a: int? = 1\nprint(a == null && a > 1)",
        "var a: int? = 1\nprint(a != null || a > 1)", "mut var held := Point(x: 1, label: \"a\")\nif (held.label != null)\n{\nheld.label = null\nprint(held.label.length)\n}", "var n := Node(value: 1)\nif (n.next != null) { print(n.next.value) }",
        "var a: int? = 1\nif (a != null)\n{\nvar f := () => a + 1\n}", "mut var a: int? = 1\nif (a == null) { return }\nfor (i in 0..<3) { print(i) }\nprint(a + 1)", "mut var a: int? = 1\nif (a == null) { return }\ntry { print(1) } finally { }\nprint(a + 1)",
        "mut var a: int? = 1\nif (a == null) { return }\nswitch (limit)\n{\n1 => a = null\n2 => print(a + 1)\n_ => return\n}\nprint(a + 1)", "var a: int? = 1\nswitch (limit)\n{\n1 when a != null => print(a + 1)\n2 => print(a + 1)\n_ => { }\n}", "mut var a: int? = 1\nif (a == null) { return }\nswitch (limit)\n{\n1 when forget(mut a) => print(a + 1)\n2 => print(a + 1)\n_ => { }\n}",
        "unsafe\n{\nmut var a: int? = 1\nif (a != null)\n{\nvar p := &a\nprint(a + 1)\n}\nif (a != null && &a != null) { print(a + 1) }\n}", "if (maybeTotal != null) { print(maybeTotal + 1) }", "var s: Shape? = .Empty\nif (s is null) { return }\nprint(s.area())",
        "var s: Shape? = .Empty\nif (!(s is .Empty)) { print(s.area()) }", "mut var a: int? = 1\nif (a != null && (limit > 1 ? forget(mut a) : true)) { print(a + 1) }", "mut var a: int? = 1\nif (a != null && names[forget(mut a) ? 0 : 1] == \"a\") { print(a + 1) }",
        "mut var a: int? = 1\nif (a != null && (origin.label?.padStart(forget(mut a) ? 1 : 0) ?? \"\") == \"\") { print(a + 1) }", "mut var a: int? = 1\nif (a != null && !forget(mut a)) { print(a + 1) }", "mut var a: int? = 1\nif (a != null && (forget(mut a) ? origin : origin).x > 1) { print(a + 1) }",
        "mut var a: int? = 1\nif (a != null && limit > (forget(mut a) ? 1 : 0)) { print(a + 1) }", "mut var a: int? = 1\nif (a != null && [forget(mut a)].contains(forget(mut a))) { print(a + 1) }", "mut var l: int[]? = [1]\nif (l != null && l.pop() != null) { print(l.length) }",
        "mut var l: int[]? = [1]\nif (l != null)\n{\nl.push(2)\nprint(l.length)\nl = null\nprint(l.length)\n}", "mut var a: int? = 1\nif (a == null) { return }\nvar b := limit > 1 && forget(mut a)\nprint(a + 1)", "mut var a: int? = 1\nif (a == null) { return }\nvar b := limit > 1 ? forget(mut a) : true\nprint(a + 1)",
        "mut var a: int? = 1\nif (a == null) { return }\nif (limit > 1) { forget(mut a) }\nprint(a + 1)", "mut var a: int? = 1\nif (a == null) { return }\nif (limit > 1) { print(1) } else { a = null }\nprint(a + 1)", "mut var a: int? = 1\nif (a == null) { return }\n(a, _) = (3, 4)\nprint(a + 1)",
        "mut var l := [Point(x: 1), Point(x: 2)]\nswap(mut l[0].x, mut l[1].x)", "add(1).x = 3\norigin.total().x = 3", "for (i in [1]) { }\nbreak",
        "while (limit > 99) { }\ncontinue", "defer\n{\nouter: while (true)\n{\nwhile (true) { break outer }\nbreak elsewhere\n}\n}", "var f: (int, int) => void = swap",
        "print((0..<3) == (0..<3))", "print(print(1) == print(1))", "var a: int[3] = [1, 2, 3]\nprint(a[0..<1])",
        "print(Level.High as string)", "print(-true)", "print(Level.adder())",
        "print(Level.adder(1, 2))", "var d: Describable? = 3", "var d: Describable? = null\nvar e: Describable = d",
        "var e: Comparable<int> = 1", "print([1].sortBy(n => print(n)))", "print([1].sortBy(n => Node(value: n)))",
        "print([1].filter(n => n))", "print((0..<3).missing())", "print((0..<3).toList(1))",
        "print(3.max(\"a\"))", "print(3.format())", "var o: int? = 1\nswitch (o)\n{\nnull => { }\n1 => { }\n}",
        "switch (names)\n{\n1 => { }\n_ => { }\n}", "var t: (int, string)? = null\nvar (a, b) := t", "fillWith(3, print(1))",
        "largest([])", "apply(3, n => print(n))\napply(value: 3, change: 4)", "changeAll(names, \"a\")",
        "mut var l: int[] = []\nchangeAll(mut l, \"a\")", "mut var l: float[] = []\nchangeAll(mut l, 1)\nchangeAll(l, 1)", "var s := Shape.Square(name: \"a\", side: 1)\nvar u := Shape.Square(1, side: 2)",
        "byKey[\"a\"] += 1", "mut var m := [1: 2]\nm[1] = \"a\"\nm[\"a\"] = 1\nm[1] = 3",
        "print(Vault().code)", "print(Vault().crack())", "print(other.inside())", "print(other.secret)", "print(Vault.key)", "Vault.key = 3", "print(Vault.make())", "other.open = 3", "Safe().inner = 3", "print(Vault(code: 3))", "print(Vault() with { code: 2 })", "print(3.halved())", "print(other.missing(1))", "var a: other.Missing = 3", "print(other)", "other.outside",
        "var r: Resettable = Dial()\nr.reset()", "print(Dial().hidden())", "var x: limit.Missing = 3", "unsafe { var p: never* = 3 }", "unsafe { callBack(largest, 3) }", "mut var d := Dial()\nspawn d.reset()", "var a: int[] = [1, 2.5]", "add(1).x = 3", "origin.total() = 3", "mut var o: Point? = null\no.x = 3\no?.x = 3", "var o: Point? = null\no?.move(1)", "missing.x = 3", "missing[0] = 3", "limit.x = 3", "names[\"a\"] = \"b\"", "names[0] = 3", "byKey[\"a\"] = 3", "greeting[0] = 'a'",
        "print(nothing)", "print(_)", "print(this)", "var a := 1\nvar a := 2", "var int := 3", "var a: int", "var n := null", "var f := () => { }\nvar v := f()",
        "limit = 3", "var a := 1\na = 2", "var a := [1]\na.push(2)\na[0] = 3", "origin.x = 3", "var n := Node(value: 1)\nn.value = 2", "for (i in 0..<3) { i = 2 }", "3 = 4", "add(1) = 3", "(1, 2) = (3, 4)",
        "var p: Point? = Point(x: 1)\nif (p != null) { p.move(1) }", "Point(x: 1).move(2)", "mut var a := 1\nvar f := () => { a = 2 }", "var a := 1\na + 2", "print(1 + true)", "print(\"a\" + 1)", "print([1] + 2)", "print(1.5 & 2)", "print(true + false)",
        "print(1 << 2.5)", "print(\"a\" * 2)", "var a: int = \"text\"", "var a: u8 = 300", "var a: u8 = -1", "var a: f32 = 1e300", "var a: int = 1.5", "var a: i32 = limit", "var a := 1 ? 2 : 3", "if (1) { }", "while (\"\") { }", "var a := !3", "var a := -\"a\"", "var a: u8 = 3\nprint(-a)", "print(~1.5)",
        "print(limit == \"a\")", "print(print == print)", "print(add == add)", "print(Node(value: 1) == Node(value: 1))", "print(1 === 2)", "print(Point(x: 1) < Node(value: 1))", "print(() => 1 < 2)", "print(Shape.Empty < Shape.Empty)", "print([Node(value: 1)] == [])",
        "var p: Point? = null\nprint(p.x)\nprint(p.total())\nprint(p + 1)", "print(origin?.x)\nprint(origin?.total())", "print(limit ?? 3)", "mut var a := 1\na ??= 2", "print(origin.missing)", "print(origin.missing())", "print(origin.total)", "print(origin.half())", "print(origin.secret())", "print(limit.missing)",
        "print([1].missing())", "print(byKey.missing())", "print(\"a\".missing())", "mut var s: Set<int> = [1]\ns.missing()", "print(3.missing())", "print([1].toString(2))", "print([1].toJson(2))", "print((() => 1).toJson())", "print([1].flatten())", "print([\"a\"].sum())", "print([1].join(\",\"))", "print([Node(value: 1)].sorted())", "print([Shape.Empty].max())", "print([1].reduce(0))", "print([1].reduce(0, (a) => a))", "print([1].map(n => print(n)))",
        "add()", "add(1, 2, 3, 4)", "add(b: 1)", "add(a: 1, 2)", "add(1, a: 2)", "add(\"a\")", "add(d: 1, a: 2)", "add(mut limit)", "limit(3)", "origin()", "var f := (n: int) => n\nf()\nf(1, 2)\nf(\"a\")", "swap(1, 2)", "mut var a := 1\nswap(a, a)", "mut var a := 1\nswap(mut a, mut a)", "mut var p := Point(x: 1)\nswap(mut p.x, mut p.x)", "mut var p := Point(x: 1)\np.grow(mut p.x)", "mut var a: u8 = 1\nmut var b := 2\nswap(mut a, mut b)",
        "Point()", "Point(1, 2, null, 4)", "Point(x: 1, x: 2)", "Point(\"a\")", "var a := 1\nPoint(mut a)", "var p: Point = { z: 1 }", "var p := { x: 1 }", "var a: Account = { owner: \"\" }", "print(origin with { z: 1 })", "print(origin with { x: 1, x: 2 })", "print(Node(value: 1) with { value: 2 })", "print(limit with { x: 1 })", "Account()", "Box()", "Box(spare: null)", "Tree.Leaf()", "Tree.Fork(left: Tree.Leaf(value: 1))",
        "print(Shape.Circle)", "print(Shape.Missing)", "print(Shape.Missing(1))", "print(Shape.Square(1))", "print(Shape.Empty(1))", "var s: Shape = .Missing", "var s: Shape = .Circle", "print(.Circle)", "print(.Circle(1))", "print(Point.missing)", "print(Point.missing())", "print(Point.made())", "print(Point.zero())", "print(Point.hidden)", "print(Point)", "print(fs)", "print(fs.missing)", "print(fs.missing())",
        "print(u8.parse(\"1\"))", "print(int.missing(\"1\"))", "largest([Node(value: 1)])", "largest()", "fillWith<int, int>(1, 2)", "fillWith<string>(1, 2)", "add<int>(1)", "Box<int, int>(value: 1)", "Point<int>(x: 1)", "limit<int>(3)", "var f := largest", "apply(1, 2)", "apply(1, (a, b) => a)", "shown(3)", "var d: Describable = 3", "var d: Describable = Node(value: 1)", "var d: Describable = Point(x: 1)\nd.move(1)",
        "var e: Equatable = 1", "var f := n => n", "var f: (int) => int = (a, b) => a", "var f: (int) => int = n => \"a\"", "var f := (mut n: int) => n", "var f: (string) => int = add", "var f := origin.total", "var m := [:]", "var l := []", "var a: int[2] = [1]", "var l := [1, \"a\"]", "var m := [1: 1, \"a\": 2]", "var m := [1.5: 1]", "var m: Map<float, int> = [:]", "var s: Set<Node> = []", "print(limit[0])", "print(\"abc\"[0])", "print([1][\"a\"])", "print(byKey[1])",
        "var (a, b) := (1, 2, 3)", "var (a, b) := 3", "var t: (int, int) = (1, 2, 3)", "var t: (a: int, b: int) = (b: 1, a: 2)", "var t := (a: 1, a: 2)", "var t: (a: int, a: int) = (1, 2)", "mut var a := 1\n(a, a) = 3", "mut var a := 1\n(a, a) = (1, 2, 3)", "mut var a := 1\n(a, a) += (1, 2)", "mut var a := 1\n(x: a, y: a) = (1, 2)", "print((1, 2).a)",
        "for (i in 3) { }", "for (i in origin) { }", "for ((a, b) in [1]) { }", "for ((a, b, c) in byKey) { }", "var o: int[]? = null\nfor (i in o) { }", "break", "while (true) { break nowhere }", "continue", "for (limit in [1]) { }\nfor (int in [1]) { }", "return 3", "for (i, i in [1]) { }",
        "switch (limit) { }", "switch (limit)\n{\n1 => { }\n}", "switch (limit)\n{\n_ => { }\n1 => { }\n}", "switch (limit)\n{\n1 => { }\n1 => { }\n_ => { }\n}", "switch (origin)\n{\n.Circle(r) => { }\n_ => { }\n}", "var s: Shape = .Empty\nswitch (s)\n{\n.Circle(r) => { }\n.Empty => { }\n}", "var s: Shape = .Empty\nswitch (s)\n{\n.Circle(a, b) => { }\n_ => { }\n}", "var s: Shape = .Empty\nswitch (s)\n{\n.Square(size: a, name: b) => { }\n_ => { }\n}", "var s: Shape = .Empty\nswitch (s)\n{\nLevel.Low => { }\n_ => { }\n}", "var s: Shape = .Empty\nswitch (s)\n{\n.Square(a, a) => { }\n_ => { }\n}",
        "var s: Shape = .Empty\nswitch (s)\n{\n.Circle(a) or .Empty => { }\n_ => { }\n}", "var s: Shape = .Empty\nswitch (s)\n{\n.Circle(a) or .Square(a, _) => { }\n_ => { }\n}", "switch (limit)\n{\nnull => { }\n_ => { }\n}", "switch (limit)\n{\n\"a\" => { }\n_ => { }\n}", "switch (\"a\")\n{\n1..<2 => { }\n_ => { }\n}", "switch ((1, 2))\n{\n(1, 2, 3) => { }\n_ => { }\n}", "switch (limit > 1)\n{\ntrue => { }\n}", "var v := switch (limit)\n{\n1 => 2\n_ => \"a\"\n}", "var o: int? = 1\nswitch (o)\n{\nn => { }\nm => { }\nnull => { }\n}", "var o: Shape? = null\nvar v := switch (o)\n{\n.Empty => 1\nnull => 2\n}", "switch (limit)\n{\nn when n => { }\n_ => { }\n}",
        "throw 3", "throw Point(x: 1)", "try { } catch (e: Point) { }", "try { } catch { } catch (e: Fault) { }", "try { } catch (e: Fault) { } catch (f: Fault) { }", "defer return", "while (true)\n{\ndefer break\n}", "defer\n{\ntry { continue } finally { }\n}", "defer\n{\nif (limit > 1) { return } else { switch (limit)\n{\n_ => return\n}\n}\n}",
        "print(await 3)", "lock (total)\n{\nprint(await spawn work(1))\n}", "spawn limit", "spawn print(1)", "mut var a := 1\nspawn swap(mut a, mut a)", "mut var a := 1\nmut var b := 2\nspawn swap(mut a, mut b)", "function take(n: Node) { }\nspawn take(Node(value: 1))", "var n := Node(value: 1)\nvar f := () => n.value\nspawn f()", "lock (limit) { }", "lock (nothing) { }", "var a := 1\nlock (a) { }",
        "print(&total)", "unsafe\n{\nprint(*limit)\n*limit = 3\n}", "unsafe { print(&3) }", "unsafe { print(limit as u8*) }", "unsafe { print(1.5 as u8*) }", "unsafe { callBack(3, 3) }", "callBack(n => n, 3)", "unsafe\n{\nvar k: i32 = 3\ncallBack(n => n + k, 3)\n}", "unsafe\n{\nvar f: (i32) => i32 = n => n\ncallBack(f, 3)\n}", "unsafe { print(1) }\nc.strlen(limit)", "var data: u8[] = [1]\nprint(data.pointer)\nprint(\"a\".cString)", "unsafe\n{\nmut var n := 1\nvar p: int*? = &n\nprint(*p)\n}", "unsafe\n{\nmut var n := 1\nvar p := &n\nprint(p + 1.5)\np[\"a\"] = 3\n}",
        "print(\"a\" as int)", "print(origin as int)", "print([\"a\"] as int[])", "print(1, 2)", "print()", "print(mut limit)", "print(add)", "print(\"{add}\")", "panic()", "panic(3)", "assert(3)", "assertEqual(1)", "assertEqual(1, \"a\")", "assertEqual(add, add)", "assertThrows(1)", "assertThrows(1, () => 1)", "assertThrows(Fault.Missing, 3)", "assertThrows(Fault.Missing, (n: int) => n)", "capture()", "capture(3)", "capture(() => print(1))", "sizeOf()", "sizeOf(3)", "sizeOf(Describable)", "sizeOf(missing)", "print(sizeOf(a: int))",
        "function local<T>(a: T): T => a\nprint(local(1))", "function local(a: int, a: int) { }", "function local(limit: int): int { }", "function local(a: int = \"b\") { }\nlocal()", "function local(a: int) { }\nlocal()\nlocal(b: 1)", "var a := 1\nfunction local(a: int) { }", "function inner(): int => outer()\nfunction outer(): int => inner()", "var x: Missing = 3\nprint(x)\nx.y()", "var x: Point<int> = 3", "var x: Box = 3", "var x: Map<int> = [:]", "var x: numbers.Missing = 3", "var x: limit = 3", "var x: void = 3",
        "print(-9223372036854775809)", "print(9223372036854775808)", "print(99999999999999999999999999)", "print(((((((((1 + 2)))))))))", "print(origin.x.y.z)", "print([1, 2, null])", "print([null])", "var a := null ?? 3", "print(null == null)", "print(null)", "print(1 == null)", "print(origin.label.length)", "print(names[0].length + names[\"a\"])", "print(Fault.Missing.message.length.message)",
    ];

    // Declarations with errors in what they compute: constants, constructors, defaults and members.
    public static readonly string[] WrongDeclarations =
    [
        "var a: float = 18446744073709551615\nvar b := 9223372036854775807 as float\nvar c: f32 = 1152921573326323713\nvar d := 1152921573326323713 as f32\nvar e: float = -9007199254740995\nvar f := 9007199254740993 as float",
        "class Other3\n{\nmut a: int\nmut o: Other3?\nconstructor(p: Other3)\n{\np.a = 1\n}\n}", "class Default3\n{\na: int = limit\nb: int[] = [limit]\nmut c: int\nd: int? = null\nconstructor(limit: string) { c = limit.length }\n}", "@export(\"p\")\nvar a: u8*? = null\n@export(\"q\")\nvar b: Native = Native(a: 1, b: 2)\n@export(\"r\")\nvar c: int? = null",
        "extension Vault\n{\nsteal() { key = 3 }\npeek(): int => code + key\n}", "function points(p: int*)\n{\n*p = 2\n}", "function use(f: () => int or Fault, g: () => int) { print(capture(() => f()))\nprint(capture(() => g()))\nprint(capture(f)) }",
        "var a: f32 = 0.0 / 0.0\nvar b: f32 = 1.0 / 0.0\nvar c := \"{1.0 / 0.0} {-1.0 / 0.0} {0.0 / 0.0} {(1.0 / 0.0) as f32}\"\nvar d := 0.0 / 0.0 < 1.0\nvar e := 0.0 / 0.0 >= 1.0", "var a: i8 = -128 % -1", "var a: i8 = 127 % -1\nvar b: i8 = -127 / -1\nvar c: i8 = -128 % 1\nvar d: i8 = -128 / 1",
        "var a := maybeLimit == 4\nvar b := maybeLimit != 3\nvar c := Shape.Circle(radius: 1) == Shape.Empty\nvar d := \"k\" > \"l\"\nvar e := \"k\" <= \"k\"\nvar f := \"k\" >= \"l\"\nvar g := Level.Low >= Level.High\nvar h := limit == 3 && 1 / 0 == 1\nvar i := limit == 10 || 1 / 0 == 1", "struct Deep\n{\na: Inner = Inner()\nb: Inner?\nc: Map<string, Inner>\n}\nstruct Inner\n{\nx: int = limit + 1\ny: string = \"{limit}\"\nz: (int, string) = (1, \"a\")\nw: Shape = .Empty\n}\nfunction use(): Deep => Deep.fromJson(\"\")", "struct Fielded\n{\nlink: (int) => int\nplain: int\nboth: int\n}\nextension Fielded\n{\nlink2(): int => link(1)\n}\nfunction use(f: Fielded): int => f.link(1) + f.link2() + f.plain(1) + f.link",
        "enum Wide: u64\n{\nA = 18446744073709551615\nB\n}", "class Loop3\n{\nmut next: Loop3?\nvalue: int\n}\nfunction walk(start: Loop3?): int\n{\nmut var current := start\nmut var sum := 0\nwhile (current != null)\n{\nsum += current.value\ncurrent = current.next\n}\nreturn sum\n}",
        "function loop(): int\n{\nwhile (true)\n{\nif (limit > 1) { break }\n}\n}", "function loop(): int\n{\nwhile (true)\n{\nif (limit > 1) { } else { break }\n}\n}", "function loop(): int\n{\nwhile (true)\n{\ntry { break } catch { }\n}\n}",
        "function loop(): int\n{\nwhile (true)\n{\ntry { } catch { break }\n}\n}", "function loop(): int\n{\nwhile (true)\n{\ntry { } finally { break }\n}\n}", "function loop(): int\n{\nwhile (true)\n{\nwhile (true) { break }\n}\n}",
        "function loop(): int\n{\nwhile (true)\n{\nfor (i in [1]) { break }\n}\n}", "function loop(): int\n{\nwhile (true)\n{\nswitch (limit)\n{\n1 => break\n_ => { }\n}\n}\n}", "function loop(): int\n{\nwhile (true)\n{\nlock (total) { break }\n}\n}",
        "function loop(): int\n{\nwhile (true)\n{\nunsafe { break }\n}\n}", "function loop(): int\n{\nwhile (true)\n{\ncontinue\n}\n}", "function end(): int\n{\nif (limit > 1) { return 1 } else { return 2 }\n}",
        "function end(): int\n{\nif (limit > 1) { return 1 } else { }\n}", "function end(): int\n{\ntry { return 1 } finally { }\n}", "function end(): int\n{\ntry { } finally { return 1 }\n}",
        "function end(): int\n{\ntry { return 1 } catch { }\n}", "function end(): int\n{\ntry { throw Fault.Missing } catch { return 1 }\n}", "function end(): int\n{\nlock (total) { return 1 }\n}",
        "function end(): int\n{\nunsafe { return 1 }\n}", "function end(): int\n{\ndo { return 1 } while (true)\n}", "function end(): int\n{\nwhile (true) { return 1 }\n}",
        "function end(): int\n{\nfor (i in [1]) { return 1 }\n}", "function end(): int\n{\ndefer print(1)\nreturn 1\n}", "function end(): int\n{\nswitch (limit)\n{\n1 => return 1\n_ => { }\n}\n}",
        "function end(): int\n{\nswitch (limit)\n{\n1 => throw Fault.Missing\n_ => panic(\"\")\n}\n}", "function end(): int\n{\nstop()\n}", "function end(): int\n{\nreturn stop()\n}",
        "function end(): int\n{\nfunction inner(): int { return 1 }\n}", "function end(): int\n{\nreturn missing\nprint(1)\n}", "var c0 := 1 < 2\nvar c1 := -1 < 1\nvar c2 := -2 < -1\nvar c3 := 2 < 2\nvar c4 := 1.5 < 1.5\nvar c5 := 0.0 < -0.0\nvar c6 := 'x' < 'y'",
        "var c0 := 1 <= 2\nvar c1 := -1 <= 1\nvar c2 := -2 <= -1\nvar c3 := 2 <= 2\nvar c4 := 1.5 <= 1.5\nvar c5 := 0.0 <= -0.0\nvar c6 := 'x' <= 'y'", "var c0 := 1 > 2\nvar c1 := -1 > 1\nvar c2 := -2 > -1\nvar c3 := 2 > 2\nvar c4 := 1.5 > 1.5\nvar c5 := 0.0 > -0.0\nvar c6 := 'x' > 'y'", "var c0 := 1 >= 2\nvar c1 := -1 >= 1\nvar c2 := -2 >= -1\nvar c3 := 2 >= 2\nvar c4 := 1.5 >= 1.5\nvar c5 := 0.0 >= -0.0\nvar c6 := 'x' >= 'y'",
        "var c0 := 1 == 2\nvar c1 := -1 == 1\nvar c2 := -2 == -1\nvar c3 := 2 == 2\nvar c4 := 1.5 == 1.5\nvar c5 := 0.0 == -0.0\nvar c6 := 'x' == 'y'", "var c0 := 1 != 2\nvar c1 := -1 != 1\nvar c2 := -2 != -1\nvar c3 := 2 != 2\nvar c4 := 1.5 != 1.5\nvar c5 := 0.0 != -0.0\nvar c6 := 'x' != 'y'", "var c0 := \"k\" < \"l\"\nvar c1 := \"k\" == \"k\"\nvar c2 := \"\u00e9\" > \"e\"\nvar c3 := Level.High > Level.Low\nvar c4 := Shape.Circle(radius: 1) == Shape.Circle(radius: 1)\nvar c5 := Shape.Circle(radius: 1) == Shape.Circle(radius: 2)\nvar c6 := [1, 2] == [1, 2]\nvar c7 := [1] == [1, 2]\nvar c8 := (1, \"k\") == (1, \"l\")\nvar c9 := origin == Point(x: 1, y: 20)\nvar c10 := maybeLimit == 3\nvar c11 := maybeLimit == null\nvar c12 := missing == null\nvar c13 := true == false\nvar c14 := 1.0 / 0.0 > 1.0\nvar c15 := 0.0 / 0.0 == 0.0 / 0.0",
        "var a: u64 = 18446744073709551615 + 1", "var a: u64 = 18446744073709551615 * 2", "var a: u64 = 3 - 4",
        "var a: i64 = -9223372036854775807 - 1\nvar b := a - 1", "var a: i8 = 127 &+ 1\nvar b: i8 = -128 &- 1\nvar c: i8 = 64 &* 2\nvar d: u8 = 200 << 1\nvar e: i8 = -7 >> 1\nvar f: i8 = -128 >> 7\nvar g: i8 = ~5 & 0x0F | 1 ^ 3", "var a: f32 = 0.1 + 0.2\nvar b: f32 = 1.0 / 3.0\nvar c := 0.1 as f32\nvar d := (0.1 as f32) as float\nvar e := 16777217 as f32\nvar f := \"{0.1 as f32} {1e21} {1e-7} {100000.0} {-0.0}\"",
        "var a := 1e39 as f32", "var a := -1 as u8", "var a := 1e19 as int\nvar b := 1e19 as u64\nvar c := -0.5 as u8\nvar d := -1.5 as u8",
        "var a := limit as u8 + 250", "var a := maybeLimit ?? (1 / 0)\nvar b: float? = 3\nvar c := b ?? 1\nvar d: float? = maybeLimit", "var a := [1, 2] as float[]",
        "var a: Describable = origin", "var a := origin with { x: 3 }", "var a := limit is 10",
        "var a := () => 3", "var a := &limit", "var a := stop",
        "var a: Error = Fault.Missing", "var a := true ? 1 : 1 / 0\nvar b := false ? 1 : 1 / 0", "function pointers(p: int*, q: int*?)\n{\nprint(p + 1)\nprint(p[0])\np[0] = 1\nprint(*p)\nprint(p as usize)\nunsafe\n{\nprint(*q)\nif (q != null) { print(*q) }\nprint(p - 1)\nprint(p == q)\n}\n}",
        "function h<T>(b: Box<T>, other: T): T => other\nfunction use()\n{\nprint(h(Box(value: 1), 2))\nprint(h(Box(value: \"a\"), 2))\nprint(h(b: Box(value: 1.5), other: 2))\nprint(h<string>(Box(value: \"a\"), \"b\"))\nprint(h<float>(Box(value: 1), 1))\n}", "function pair<A, B>(a: A, b: B, join: (A, B) => string): string => join(a, b)\nfunction use()\n{\nprint(pair(1, \"a\", (a, b) => \"{a}{b}\"))\nprint(pair(1, \"a\", (a, b) => a))\nprint(pair(join: (a: int, b: int) => \"\", a: 1, b: 2))\n}", "function opt<T>(a: T?): T? => a\nfunction both<T>(a: T, b: T): T => a\nfunction use()\n{\nprint(opt(3))\nprint(opt(null))\nvar x: string? = opt(null)\nprint(both(1, 2.5))\nprint(both(1.5, 1))\nprint(both([1], []))\nprint(both([], [1]))\nvar y: f32 = both(1, 2)\nvar z: float[] = both([1], [2])\n}",
        "function each<T impl Iterator<int>>(items: T) { for (i in items) { print(i) } }\nfunction each2(items: Iterator<int>) { for (i in items) { print(i) } }\nfunction each3<T impl Iterator<T>>(items: T) { for (i in items) { print(i) } }\nfunction each4<T>(items: T) { for (i in items) { print(i) } }", "function two(n: int): int or Fault or Snag\n{\nif (n > 1) { throw .Missing }\nif (n > 2) { throw Snag.Bad }\nthrow Fault.Missing\n}", "struct Stack<T impl Describable>\n{\nitems: T[]\nindex: Map<string, T>\nfirst: T? => items.first\nmut add(item: T): Stack<T>\n{\nitems.push(item)\nindex[item.describe()] = item\nreturn this\n}\nall(): string => items.map(item => item.describe()).join(\",\")\nstatic empty(): Stack<T> => Stack(items: [], index: [:])\nsame(other: T): bool => items[0] == other\n}\nfunction use()\n{\nmut var s: Stack<Point> = Stack.empty()\ns.add(origin)\nprint(s.first?.x ?? 0)\nvar u := Stack.empty()\nvar w := Stack(items: [origin], index: [:])\nvar x := Stack(items: [1], index: [:])\n}",
        "class Base\n{\nmut items: Box<int>[] = [Box(value: limit)]\nmut other: Base? = Base2()\nname: string = \"n{limit}\"\n}\nfunction Base2(): Base? => null\nfunction use(): Base => Base()\nfunction use2(): Base => Base(name: \"a\", items: [])", "struct Late<T>\n{\nitems: T[] = []\ncount: int = 0\nspare: T?\n}\nfunction use()\n{\nvar a: Late<int> = Late()\nvar b := Late<int>(count: 2)\nvar c := Late(items: [1])\nvar d: Late<int> = { count: 3 }\n}", "@inline\nfunction square(x: int): int => x * x\nmut var changing := 3\nvar fixedOne := changing\nvar negative := -changing",
        "function shadow(limit: int, Point: int): int => limit + Point\nfunction shadow2(add: (int) => int): int => add(3)\nfunction shadow3()\n{\nvar limit := \"a\"\nprint(limit.length)\nvar print2 := print\n}", "export function named(n: int, by: int = 2): int => n * by\nvar aName := 3\nfunction use(): int => named(by: 3, n: aName) + main.limit + main.named(2) + main.missing",
        "var a: f32 = 340282356779733661637539395458142568448", "var a: float = -0x" + new string('F', 260), "var a: float = 1" + new string('0', 5_000), "var a: float = 18446744073709551616 / 0\nvar b := 18446744073709551616",
        Suffixed("[]", 256), Branches(257),
        "var a := add(1)", "var a := total", "var a := b\nvar b := a", "var a: int = 1 / 0", "var a := 9223372036854775807 + 1", "var a: u8 = 250 + 10", "var a := 1 << 64", "var a := -9223372036854775807 - 2", "var a: i8 = -128 / -1", "var a := (1e30 as int)", "var a: f32 = 1e30 * 1e30", "var a := 5 % 0", "var a := 0..<3", "var a := [1, 2][0]", "var a := \"a\" + \"b\" == \"ab\"", "var a := (1.5 as int, 300 as u8)", "var a := 1.0 / 0.0", "var a := Node(value: 1)", "var a: Node? = null\nvar b := a === a", "mut var a: Node? = null", "mut var a: Node[] = []", "var a: Task<int>? = null",
        "var a := null", "var a: int", "var a: int?", "var a := origin.x", "var a := &limit", "var a := ~5\nvar b := +5\nvar c := !true", "var a := -limit * 3 - -4", "var a := \"{1.5} {'c'} {null} {[1]} {(1, \"x\")} {[\"k\": 1]} {Level.High} {Shape.Circle(radius: 1)}\"", "var a := [3: \"a\", 3: \"b\"]\nvar s: Set<int> = [1, 1]\nvar t := \"{a} {s}\"", "var a := limit == 10 && 1 / 0 == 1", "var a := limit == 10 || 1 / 0 == 1", "var a := missing ?? \"x\"\nvar b: int? = 3\nvar c := b ?? 4", "var a := (1, 2) == (1, 2)\nvar b := Shape.Empty == Shape.Empty\nvar c := \"a\" < \"b\"\nvar d := Level.Low < Level.High\nvar e := 0.1 + 0.2 != 0.3", "@export(\"x\")\nvar a := \"text\"", "@export(\"x\")\nvar a := 3",
        "class Late\n{\nmut a: int\nb: string\nconstructor(n: int)\n{\na = n\n}\n}", "class Early\n{\na: int\nconstructor(n: int)\n{\nif (n > 1) { a = 1 } else { a = 2 }\nreturn 3\n}\n}", "struct Self\n{\na: int = \"b\"\nb: int = missing\nc: int = 3\n}\nfunction use(): Self => Self()", "struct Fine\n{\na: int\nconstructor(a: int, b: int = a)\n{\nthis.a = a + b\nif (a == 0) { return }\nif (b == 0) { panic(\"\") }\n}\n}\nvar f := Fine(1)", "class Partly\n{\na: int\nb: int\nconstructor(ok: bool)\n{\nif (ok) { a = 1 } else { throw Fault.Missing }\na = 2\n}\n}",
        "function noReturn(n: int): int\n{\nif (n > 1) { return 1 }\n}", "function endless(): int\n{\nwhile (true) { }\n}", "function broken(): int\n{\nwhile (true) { break }\n}", "function never1(): never { }", "function never2(): never { return }", "function never3(): never { throw Fault.Missing }", "function nothing() { return 3 }", "function something(): int { return }", "function something2(): int => \"a\"", "function thrown(): int or Fault { throw Fault.Broken(code: \"a\") }", "function thrown2(n: int): int or Fault => n > 1 ? throw .Missing : 1", "function allPaths(n: int): int\n{\nswitch (n)\n{\n1 => return 1\n_ => return 2\n}\n}", "function guarded(): int\n{\ntry { return 1 } catch { return 2 }\n}", "function defaults(a: int = b, b: int = 1) { }", "function odd<T>(a: T<int>) { }", "function change(n: int, p: Point, l: int[])\n{\nn = 3\np.move(1)\np.x = 2\nl.push(1)\nl[0] = 2\n}", "struct Gaps impl Iterator<int?> { mut next(): int? => null }\nfunction use() { for (i in Gaps()) { } }", "struct Still\n{\nx: int\nstep() { x = 3 }\nstep2() { this.x += 1 }\nmut step3() { step() \nx += 1 }\nstep4() { step3() }\nstep5(): () => int => () => x\nmut step6()\n{\nvar f := () => { x = 2 }\n}\n}", "function defaults2(a: int, b: int = a * 2, c: int = \"d\") { }",
        "extension Point\n{\nquarter: int => half / 2 + missing\nstatic var extra: int = 5\nstatic made2(): int => extra + made\n}", "extension int\n{\nplus(n: int): int => this + n + abs()\n}\nfunction use(): int => 3.plus(4)", "extension string\n{\nshout(): string => toUpper() + trim()\nbad(): int => length + missing\n}", "extension int[]\n{\nlast2: int => this[length - 1] + sum()\n}", "interface Shown\n{\nshow(): string => \"{this}\"\nother(): int => show().length\n}\nstruct S impl Shown { a: int }\nfunction use(): int => S(a: 1).other()",
        "enum Coded: int\n{\nA = 1 + 2\nB = 3\n}", "enum Coded: int\n{\nA = 1 + 2\nB\nC = \"a\"\n}", "enum Coded: u8\n{\nA = 255\nB\n}", "enum Coded: int\n{\nA = limit\nB = add(1)\n}", "enum Coded: int\n{\nA = 6 / 2 * 2\nB = -4 >> 1\nC = 0xF0 ^ 0xFF\n}", "test \"one\" { assert(origin.secret() == 1) }\ntest \"one\" { }\ntest \"two\" { print(missing2) }", "struct Holder\n{\nitem: Box<int>\nbroken: Missing\n}\nfunction use(h: Holder): int => h.item.value", "struct Json\n{\na: int = 3\nb: string[] = [\"x\"].map(t => t + \"y\")\nc: int = add(1)\n}\nfunction use(): Json => Json.fromJson(\"\")\nfunction use2(): Json => Json.fromJson(\"\")", "struct Json\n{\na: Node\n}\nfunction use(): Json => Json.fromJson(\"\")",
    ];

    // Programs without errors in their bodies, for the checks that need the whole program. Those stop at the
    // first error, so each of these is a program of its own; many are right, or only have warnings.
    public static readonly string[] Whole =
    [
        "function use()\n{\nif (limit > 1) { var f := () => risky(1) }\n}\n\nfunction main() { }", "function use()\n{\nif (limit > 1) { } else { var f := () => risky(1) }\n}\n\nfunction main() { }",
        "function use()\n{\nwhile (limit > 99) { var f := () => risky(1) }\n}\n\nfunction main() { }", "function use()\n{\nfor (i in [1]) { var f := () => risky(1) }\n}\n\nfunction main() { }",
        "function use()\n{\ntry\n{\nprint(risky(1))\nvar f := () => risky(1)\n}\ncatch { }\n}\n\nfunction main() { }", "function use()\n{\ntry { print(risky(1)) } catch { var f := () => risky(1) }\n}\n\nfunction main() { }",
        "function use()\n{\ntry { print(1) } finally { var f := () => risky(1) }\n}\n\nfunction main() { }", "function use()\n{\nswitch (limit)\n{\n1 => { }\n_ =>\n{\nvar f := () => risky(1)\n}\n}\n}\n\nfunction main() { }",
        "function use()\n{\nlock (total) { var f := () => risky(1) }\n}\n\nfunction main() { }", "function use()\n{\nunsafe { var f := () => risky(1) }\n}\n\nfunction main() { }",
        "function dflt(b: Box<() => int> = Box(value: () => risky(1))) { }\n\nfunction main() { }", "interface Taker3 { take(f: () => int): int }\nfunction given<T impl Taker3>(t: T): int => t.take(() => risky(1))\n\nfunction main() { }",
        "function spawnedInside(): int\n{\nmut var t := spawn work(1)\ntry { t = spawn risky(1) } catch { }\nreturn await t\n}\nfunction awaitedInLambda(): int\n{\nvar t := spawn risky(1)\ntry { print(await t) } catch { }\nvar f := () => 1\nreturn f()\n}\nfunction limited(): int or Snag\n{\nmut var t := spawn work(1)\ntry { t = spawn risky(1) } catch { }\nreturn 2\n}\n\nfunction main() { }", "mut var grid: Map<string, int[]> = [:]\nfunction use()\n{\nprint(total)\ntry { print(1) } finally { total = 1 }\n}\nfunction use2()\n{\nprint(names.length)\ngrid[names[0]] = [1]\nnames = []\n}\nfunction use3()\n{\ntotal += 1\ntotal = 2\n}\nfunction use4()\n{\nmut var own := [1]\nprint(own.length)\nown.push(2)\nswap(mut own[0], mut total)\ntotal = 1\n}\n\nfunction main() { }",
        "function lent(mut p: Point, n: int = refill()) { p.x = n }\nmut var held2 := [Point(x: 1)]\nfunction refill(): int\n{\nheld2.push(Point(x: 2))\nreturn 1\n}\nfunction use() { lent(mut held2[0]) }\n\nfunction main() { }", "mut var twoLists := (a: [Point(x: 1)], b: [Point(x: 2)])\nfunction both2(mut p: Point)\n{\ntwoLists.b.push(p)\np.x = 1\n}\nfunction outer2(mut s: (a: Point[], b: Point[]))\n{\nboth2(mut s.a[0])\nboth2(mut s.b[0])\n}\nfunction use() { outer2(mut twoLists) }\n\nfunction main() { }",
        "function changeEach(items: int[], change: (int) => int): int[] => items.map(change)\nfunction twiceOver(f: () => int): int\n{\nfunction g(): int => f()\nreturn g() + f()\n}\nfunction chosen(f: () => int, g: () => int): int => limit > 1 ? f() : 1\nfunction passes(f: () => int): int => chosen(f, () => 1) + chosen(() => 1, f)\nfunction defaulted(n: int = unknown(1), f: () => int = () => 1): int => n + f()\nfunction viaDefault(): int => defaulted()\nfunction viaTwice(): int => twiceOver(() => risky(1))\nfunction viaPasses(): int => passes(() => risky(1))\nfunction viaMethod(): int => Stamp().press(risky(1))\nfunction case0(): int\n{\nmut var x := 1\nx = risky(1)\nreturn 1\n}\nfunction case1(): int\n{\nnames[risky(1)] = \"a\"\nreturn 1\n}\nfunction case2(): int\n{\nif (risky(1) > 1) { }\nreturn 1\n}\nfunction case3(): int\n{\nif (limit > 1) { risky3() }\nreturn 1\n}\nfunction case4(): int\n{\nif (limit > 1) { } else { risky3() }\nreturn 1\n}\nfunction case5(): int\n{\nif (limit > 1) { } else if (risky(1) > 1) { }\nreturn 1\n}\nfunction case6(): int\n{\nwhile (risky(1) > 1) { }\nreturn 1\n}\nfunction case7(): int\n{\nwhile (limit > 99) { risky3() }\nreturn 1\n}\nfunction case8(): int\n{\ndo { print(1) } while (risky(1) > 1)\nreturn 1\n}\nfunction case9(): int\n{\nfor (i in [risky(1)]) { }\nreturn 1\n}\nfunction case10(): int\n{\nfor (i in [1]) { risky3() }\nreturn 1\n}\nfunction case11(): int\n{\nfor (n in Countdown(left: risky(1))) { }\nreturn 1\n}\nfunction case12(): int\n{\ntry { } finally { risky3() }\nreturn 1\n}\nfunction case13(): int\n{\ntry { risky3() } catch { }\nreturn 1\n}\nfunction case14(): int\n{\ntry { risky3() } catch (e: Fault) { throw Snag.Bad }\nreturn 1\n}\nfunction case15(): int\n{\ntry { print(1) } catch { risky3() }\nreturn 1\n}\nfunction case16(): int\n{\nswitch (risky(1))\n{\n_ => { }\n}\nreturn 1\n}\nfunction case17(): int\n{\nswitch (limit)\n{\nn when risky(n) > 1 => { }\n_ => { }\n}\nreturn 1\n}\nfunction case18(): int\n{\nswitch (limit)\n{\n_ => risky3()\n}\nreturn 1\n}\nfunction case19(): int\n{\nlock (total) { risky3() }\nreturn 1\n}\nfunction case20(): int\n{\nunsafe { risky3() }\nreturn 1\n}\nfunction case21(): int\n{\nvar (x, y) := (risky(1), 2)\nreturn 1\n}\nfunction case22(): int\n{\nvar y := add(risky(1))\nreturn 1\n}\nfunction case23(): int\n{\nvar y := [1, 2][risky(1)]\nreturn 1\n}\nfunction case24(): int\n{\nvar y := \"{risky(1)}\"\nreturn 1\n}\nfunction case25(): int\n{\nvar y := Box(value: risky(1))\nreturn 1\n}\nfunction case26(): int\n{\nvar y := switch (limit)\n{\nn when risky(n) > 1 => 1\n_ => 2\n}\nreturn 1\n}\nfunction case27(): int\n{\nvar y := switch (limit)\n{\n1 => risky(1)\n_ => 2\n}\nreturn 1\n}\nfunction case28(): int\n{\nvar y := switch (risky(1))\n{\n_ => 2\n}\nreturn 1\n}\nfunction case29(): int\n{\nvar y := Point(x: 1) with { y: risky(1) }\nreturn 1\n}\nfunction case30(): int\n{\nvar y := risky(1) as u8\nreturn 1\n}\nfunction case31(): int\n{\nvar y := Node(value: risky(1)).value\nreturn 1\n}\nfunction case32(): int\n{\nvar y := maybeLimit?.max(risky(1))\nreturn 1\n}\nfunction case33(): int\n{\nvar y := byKey[\"a\"] ?? risky(1)\nreturn 1\n}\nfunction case34(): int\n{\nvar y := risky(1) is 3\nreturn 1\n}\nfunction case35(): int\n{\nvar s: Shape = .Square(side: risky(1), name: \"\")\nreturn 1\n}\nfunction case36(): int\n{\nvar y := await spawn risky(1)\nreturn 1\n}\nfunction case37(): int\n{\nspawn risky(1)\nreturn 1\n}\nfunction case38(): int\n{\nvar y := -risky(1)\nreturn 1\n}\nfunction case39(): int\n{\nmut var k: Map<string, int> = [:]\nk[\"{risky(1)}\"] = 1\nreturn 1\n}\nfunction case40(): int\n{\nvar y := Point.fromJson(\"\")\nreturn 1\n}\nfunction case41(): int\n{\nvar y := [1].map(risky)\nreturn 1\n}\nfunction case42(): int\n{\nvar y := [1].filter(n => risky(n) > 1)\nreturn 1\n}\nfunction case43(): int\n{\nvar y := limit > 1 ? risky(1) : 2\nreturn 1\n}\nfunction case44(): int\n{\nvar y := limit > 1 && risky(1) > 1\nreturn 1\n}\nfunction case45(): int\n{\nmut var l := [1]\nl.push(risky(1))\nreturn 1\n}\nfunction case46(): int\n{\nvar f := () => 1\nvar y := f()\nreturn 1\n}\nfunction case47(): int\n{\nfunction inner(): int => risky(1)\nvar y := inner()\nreturn 1\n}\nfunction case48(): int\n{\nfunction inner(): int => risky(1)\nfunction outer(): int => inner()\nvar y := outer()\nreturn 1\n}\nfunction case49(): int\n{\nvar f: () => int or Snag = () => 1\nvar y := f()\nreturn 1\n}\nfunction case50(): int\n{\nvar f: (() => int or Snag)? = null\nvar y := f == null ? 1 : f()\nreturn 1\n}\nfunction case51(): int\n{\nvar y := apply(1, limit > 1 ? (n: int) => risky(n) : work)\nreturn 1\n}\nfunction case52(): int\n{\nvar y := apply(1, switch (limit)\n{\n1 => (n: int) => risky(n)\n_ => work\n})\nreturn 1\n}\nfunction case53(): int\n{\nvar g: ((int) => int)? = null\nvar y := apply(1, g ?? ((n: int) => risky(n)))\nreturn 1\n}\nfunction case54(): int\n{\nvar y := apply(1, risky)\nreturn 1\n}\nfunction case55(): int\n{\nvar y := changeEach([1], risky)\nreturn 1\n}\nfunction case56(): int\n{\nassertEqual(risky(1), 1)\nreturn 1\n}\nfunction case57(): int\n{\nassert(risky(1) > 1)\nreturn 1\n}\nfunction case58(): int\n{\nprint(risky(1))\nreturn 1\n}\nfunction case59(): int\n{\nprint(sizeOf(int) + risky(1))\nreturn 1\n}\nfunction case60(): int\n{\nif (limit > 1) { throw Fault.Broken(code: risky(1)) }\nreturn 1\n}\n\nfunction main() { }", "struct Declared\n{\nf: () => int or Fault\ng: (() => int or Fault)?\n}\nclass DeclaredClass { mut f: () => int or Fault }\nenum DeclaredEnum\n{\nHas(f: () => int or Fault)\nNone\n}\nfunction returned(): () => int or Fault => () => risky(1)\nfunction taken(f: () => int or Fault = () => risky(2)): int => f()\ninterface Taker2 { take(f: () => int or Fault): int or Fault }\nstruct Taking impl Taker2 { take(f: () => int or Fault): int => f() }\nfunction generic<T impl Taker2>(t: T): int => t.take(() => risky(1))\nfunction case0(): int\n{\nvar s := Declared(f: () => risky(1), g: null)\nprint(s.f())\nreturn 1\n}\nfunction case1(): int\n{\nvar s := Declared(f: () => 1, g: () => risky(1)) with { f: () => risky(2) }\nreturn 1\n}\nfunction case2(): int\n{\nvar c := DeclaredClass(f: () => risky(1))\nc.f = () => risky(2)\nreturn 1\n}\nfunction case3(): int\n{\nvar m: Map<string, () => int or Fault> = [\"a\": () => risky(1)]\nprint(m.length)\nreturn 1\n}\nfunction case4(): int\n{\nvar x: (n: int, f: () => int or Fault) = (n: 1, f: () => risky(1))\nvar xf := x.f\nprint(xf())\nreturn 1\n}\nfunction case5(): int\n{\nmut var l: (() => int or Fault)[] = [() => risky(1)]\nl.push(() => risky(2))\nl.insert(0, () => risky(3))\nprint(l[0]())\nreturn 1\n}\nfunction case6(): int\n{\nvar a: (() => int or Fault)[2] = .filled(() => risky(1))\nprint(a[0]())\nreturn 1\n}\nfunction case7(): int\n{\nvar e: DeclaredEnum = .Has(f: () => risky(1))\nprint(1)\nif (e is .Has(f)) { print(f()) }\nreturn 1\n}\nfunction case8(): int\n{\nprint(returned()())\nprint(taken(() => risky(1)))\nprint(taken())\nreturn 1\n}\nfunction case9(): int\n{\nvar t: Taker2 = Taking()\nprint(t.take(() => risky(1)))\nprint(generic(Taking()))\nreturn 1\n}\n\nfunction main() { }",
        "mut var state2 := State2()\nstruct State2\n{\nitems: Point[] = [Point(x: 1)]\nindex: Map<string, int> = [:]\nmut touch() { items[0].x = 1 }\n}\nfunction case0()\n{\nnames[\"{total}\".length] = \"a\"\ntotal = 1\n}\nfunction case1()\n{\nnames[total] = \"a\"\nnames[total] = \"b\"\ntotal = 2\n}\nfunction case2()\n{\nprint(total)\ntotal += total\ntotal -= 1\n}\nfunction case3()\n{\nprint(total)\nlock (total)\n{\ntotal = 1\nprint(total)\nlock (names) { names = [] }\n}\ntotal = 2\n}\nfunction case4()\n{\nstate2.items[total].x = 1\nprint(state2.items.length)\nstate2.items[0].x = total\ntotal = 3\n}\nfunction case5()\n{\nprint(state2.items.length)\nstate2.touch()\nstate2.items = []\n}\nfunction case6()\n{\nprint(names.length)\nchangeAll(mut names, \"a\")\n}\nfunction case7()\n{\nif (limit > 1)\n{\nprint(total)\n}\nelse\n{\ntotal = 1\n}\ntotal = 2\n}\nfunction case8()\n{\nprint(limit)\nmut var n := 1\nn = 2\nprint(origin.x)\n}\nfunction case9()\n{\nprint(total)\nmut var n := 1\nswap(mut total, mut n)\n}\nfunction case10()\n{\nprint(names)\nnames.append([\"a\"])\nprint(names)\nnames.removeAt(0)\n}\nfunction case11()\n{\nprint(state2.index[\"{total}\"] ?? 0)\nstate2.index[\"{total}\"] = 1\ntotal = 1\n}\nfunction case12()\n{\ntotal = names.length\nnames = [\"{total}\"]\n}\n\nfunction main() { }", "mut var state3 := State3()\nstruct State3\n{\ndeep: Deep3 = Deep3()\npair: (list: int[], n: int) = (list: [1], n: 2)\nmut touch() { change(mut deep.items[0]) }\nmut pass() { touchAll(mut deep) }\n}\nstruct Deep3\n{\nitems: Point[] = [Point(x: 1)]\nmore: Point[] = []\nmut own() { change(mut items[0]) }\n}\nfunction change(mut p: Point)\n{\nstate3.deep.items.push(p)\np.x = 1\n}\nfunction touchAll(mut d: Deep3) { change(mut d.items[0]) }\nfunction use() { state3.touch() }\n\nfunction main() { }",
        "mut var state3 := State3()\nstruct State3\n{\ndeep: Deep3 = Deep3()\npair: (list: int[], n: int) = (list: [1], n: 2)\nmut touch() { change(mut deep.items[0]) }\nmut pass() { touchAll(mut deep) }\n}\nstruct Deep3\n{\nitems: Point[] = [Point(x: 1)]\nmore: Point[] = []\nmut own() { change(mut items[0]) }\n}\nfunction change(mut p: Point)\n{\nstate3.deep.items.push(p)\np.x = 1\n}\nfunction touchAll(mut d: Deep3) { change(mut d.items[0]) }\nfunction use() { state3.pass() }\n\nfunction main() { }", "mut var state3 := State3()\nstruct State3\n{\ndeep: Deep3 = Deep3()\npair: (list: int[], n: int) = (list: [1], n: 2)\nmut touch() { change(mut deep.items[0]) }\nmut pass() { touchAll(mut deep) }\n}\nstruct Deep3\n{\nitems: Point[] = [Point(x: 1)]\nmore: Point[] = []\nmut own() { change(mut items[0]) }\n}\nfunction change(mut p: Point)\n{\nstate3.deep.items.push(p)\np.x = 1\n}\nfunction touchAll(mut d: Deep3) { change(mut d.items[0]) }\nfunction use() { state3.deep.own() }\n\nfunction main() { }",
        "mut var state3 := State3()\nstruct State3\n{\ndeep: Deep3 = Deep3()\npair: (list: int[], n: int) = (list: [1], n: 2)\nmut touch() { change(mut deep.items[0]) }\nmut pass() { touchAll(mut deep) }\n}\nstruct Deep3\n{\nitems: Point[] = [Point(x: 1)]\nmore: Point[] = []\nmut own() { change(mut items[0]) }\n}\nfunction change(mut p: Point)\n{\nstate3.deep.items.push(p)\np.x = 1\n}\nfunction touchAll(mut d: Deep3) { change(mut d.items[0]) }\nfunction use() { touchAll(mut state3.deep) }\n\nfunction main() { }", "mut var state3 := State3()\nstruct State3\n{\ndeep: Deep3 = Deep3()\npair: (list: int[], n: int) = (list: [1], n: 2)\nmut touch() { change(mut deep.items[0]) }\nmut pass() { touchAll(mut deep) }\n}\nstruct Deep3\n{\nitems: Point[] = [Point(x: 1)]\nmore: Point[] = []\nmut own() { change(mut items[0]) }\n}\nfunction change(mut p: Point)\n{\nstate3.deep.items.push(p)\np.x = 1\n}\nfunction touchAll(mut d: Deep3) { change(mut d.items[0]) }\nfunction use() { change(mut state3.deep.more[0]) }\n\nfunction main() { }",
        "mut var state3 := State3()\nstruct State3\n{\ndeep: Deep3 = Deep3()\npair: (list: int[], n: int) = (list: [1], n: 2)\nmut touch() { change(mut deep.items[0]) }\nmut pass() { touchAll(mut deep) }\n}\nstruct Deep3\n{\nitems: Point[] = [Point(x: 1)]\nmore: Point[] = []\nmut own() { change(mut items[0]) }\n}\nfunction change(mut p: Point)\n{\nstate3.deep.items.push(p)\np.x = 1\n}\nfunction touchAll(mut d: Deep3) { change(mut d.items[0]) }\nfunction other3(mut n: int)\n{\nstate3.pair.list.clear()\nn = 1\n}\nfunction use() { other3(mut state3.pair.list[0]) }\n\nfunction main() { }", "mut var state3 := State3()\nstruct State3\n{\ndeep: Deep3 = Deep3()\npair: (list: int[], n: int) = (list: [1], n: 2)\nmut touch() { change(mut deep.items[0]) }\nmut pass() { touchAll(mut deep) }\n}\nstruct Deep3\n{\nitems: Point[] = [Point(x: 1)]\nmore: Point[] = []\nmut own() { change(mut items[0]) }\n}\nfunction change(mut p: Point)\n{\nstate3.deep.items.push(p)\np.x = 1\n}\nfunction touchAll(mut d: Deep3) { change(mut d.items[0]) }\nfunction use()\n{\nmut var local := Deep3()\ntouchAll(mut local)\nlocal.own()\nchange(mut local.items[0])\n}\n\nfunction main() { }",
        "enum Named\n{\nFine\nBad_method(): int => 1\nstatic Other_one: int => 2\n}\nstruct Named2\n{\na: int\nstatic Under_score(): int => 1\n}\n\nfunction main() { }", "test \"waits\" { var t := spawn work(1)\nprint(await t) }\ntest \"holds\"\n{\nvar t := spawn work(1)\nvar f := () => await t\nprint(f())\n}\n\nfunction main() { }",
        "function use()\n{\ntry { print(1) } catch (e: Fault) { print(e.message) }\n}\n\nfunction main() { }", "function use()\n{\ntry { print(risky(1)) } catch (e: Snag) { print(e.message) }\n}\n\nfunction main() { }", "function use()\n{\ntry { print(risky(1)) } catch (e: Fault) { print(e.message) } catch (s: Snag) { print(s.message) }\n}\n\nfunction main() { }",
        "function use()\n{\ntry { print(risky(1)) } catch (e: Fault) { throw Snag.Bad }\n}\n\nfunction main() { }", "function use()\n{\ntry\n{\ntry { risky3() } catch (e: Fault) { print(e.message) }\n}\ncatch (e: Fault) { print(e.message) }\n}\n\nfunction main() { }", "function use()\n{\ntry\n{\ntry { risky3() } catch { throw Snag.Bad }\n}\ncatch (e: Fault) { print(e.message) }\n}\n\nfunction main() { }",
        "function use()\n{\ntry\n{\ntry { print(1) } finally { risky3() }\n}\ncatch (e: Fault) { print(e.message) }\n}\n\nfunction main() { }", "function use()\n{\nvar e: Error = Fault.Missing\ntry { throw e } catch (s: Snag) { print(s.message) }\n}\n\nfunction main() { }", "function use()\n{\ntry { print(1) } catch { print(2) }\n}\n\nfunction main() { }",
        "function use()\n{\nvar task := spawn risky(1)\ntry { print(await task) } catch (e: Fault) { print(e.message) }\n}\n\nfunction main() { }", "function use()\n{\nvar task := spawn work(1)\ntry { print(await task) } catch (e: Fault) { print(e.message) }\n}\n\nfunction main() { }", "function use()\n{\nvar f := () =>\n{\ntry { print(1) } catch (e: Fault) { print(e.message) }\n}\nf()\n}\n\nfunction main() { }",
        "function use()\n{\ntry { print(Point.fromJson(\"\")) } catch (e: Fault) { print(e.message) }\n}\n\nfunction main() { }", "function use()\n{\ntry { unknown(9) } catch (e: Fault) { print(e.message) }\n}\n\nfunction main() { }", "function use()\n{\ntry { print([1].map(n => risky(n))) } catch (e: Fault) { print(e.message) }\n}\n\nfunction main() { }",
        "function use()\n{\nswitch (limit)\n{\nn when risky(n) > 1 => risky3()\n_ => throw Snag.Bad\n}\n}\n\nfunction main() { }", "function use()\n{\nwhile (risky(1) > 1) { risky3() }\nfor (i in [risky(1)]) { print(i) }\nlock (total) { risky3() }\nvar (a, b) := (risky(1), 2)\nprint(a + b)\ntotal = risky(1)\n}\n\nfunction main() { }", "function use()\n{\ndefer risky3()\n}\n\nfunction main() { }",
        "function use()\n{\ndefer\n{\ntry { risky3() } catch { }\n}\n}\n\nfunction main() { }", "function use()\n{\ndefer\n{\ntry { risky3() } catch (e: Fault) { throw Snag.Bad }\n}\n}\n\nfunction main() { }", "function use()\n{\ndefer print(1)\ndefer unknown(3)\n}\n\nfunction main() { }",
        "function use()\n{\nif (limit > 1) { defer risky3() }\n}\n\nfunction main() { }", "function use()\n{\nvar task := spawn risky(1)\ndefer print(await task)\n}\n\nfunction main() { }", "function keep(f: () => int): Box<() => int> => Box(value: f)\nfunction call(f: () => int): int => f()\nfunction deep(f: () => int): Box<() => int> => keep(f)\nfunction maybe(f: (() => int)? = null): int => f == null ? 0 : f()\nfunction use()\n{\nvar f := () => risky(1)\n}\n\nfunction main() { }",
        "function keep(f: () => int): Box<() => int> => Box(value: f)\nfunction call(f: () => int): int => f()\nfunction deep(f: () => int): Box<() => int> => keep(f)\nfunction maybe(f: (() => int)? = null): int => f == null ? 0 : f()\nfunction use()\n{\nvar f: () => int = () => risky(1)\n}\n\nfunction main() { }", "function keep(f: () => int): Box<() => int> => Box(value: f)\nfunction call(f: () => int): int => f()\nfunction deep(f: () => int): Box<() => int> => keep(f)\nfunction maybe(f: (() => int)? = null): int => f == null ? 0 : f()\nfunction use()\n{\nvar f: () => int or Snag = () => risky(1)\n}\n\nfunction main() { }", "function keep(f: () => int): Box<() => int> => Box(value: f)\nfunction call(f: () => int): int => f()\nfunction deep(f: () => int): Box<() => int> => keep(f)\nfunction maybe(f: (() => int)? = null): int => f == null ? 0 : f()\nfunction use()\n{\nvar f: () => int or Fault = () => risky(1)\n}\n\nfunction main() { }",
        "function keep(f: () => int): Box<() => int> => Box(value: f)\nfunction call(f: () => int): int => f()\nfunction deep(f: () => int): Box<() => int> => keep(f)\nfunction maybe(f: (() => int)? = null): int => f == null ? 0 : f()\nfunction use()\n{\nvar f: () => int or Error = () => risky(1)\n}\n\nfunction main() { }", "function keep(f: () => int): Box<() => int> => Box(value: f)\nfunction call(f: () => int): int => f()\nfunction deep(f: () => int): Box<() => int> => keep(f)\nfunction maybe(f: (() => int)? = null): int => f == null ? 0 : f()\nfunction use()\n{\nmut var f := () => 1\nf = () => risky(1)\n}\n\nfunction main() { }", "function keep(f: () => int): Box<() => int> => Box(value: f)\nfunction call(f: () => int): int => f()\nfunction deep(f: () => int): Box<() => int> => keep(f)\nfunction maybe(f: (() => int)? = null): int => f == null ? 0 : f()\nfunction use()\n{\nvar b := Box(value: () => risky(1))\n}\n\nfunction main() { }",
        "function keep(f: () => int): Box<() => int> => Box(value: f)\nfunction call(f: () => int): int => f()\nfunction deep(f: () => int): Box<() => int> => keep(f)\nfunction maybe(f: (() => int)? = null): int => f == null ? 0 : f()\nfunction use()\n{\nvar l := [() => 1]\nvar m := [() => risky(1)]\n}\n\nfunction main() { }", "function keep(f: () => int): Box<() => int> => Box(value: f)\nfunction call(f: () => int): int => f()\nfunction deep(f: () => int): Box<() => int> => keep(f)\nfunction maybe(f: (() => int)? = null): int => f == null ? 0 : f()\nfunction use()\n{\nmut var l: (() => int)[] = []\nl.push(() => risky(1))\n}\n\nfunction main() { }", "function keep(f: () => int): Box<() => int> => Box(value: f)\nfunction call(f: () => int): int => f()\nfunction deep(f: () => int): Box<() => int> => keep(f)\nfunction maybe(f: (() => int)? = null): int => f == null ? 0 : f()\nfunction use()\n{\nmut var l: (() => int)[] = []\nl.insert(0, () => risky(1))\n}\n\nfunction main() { }",
        "function keep(f: () => int): Box<() => int> => Box(value: f)\nfunction call(f: () => int): int => f()\nfunction deep(f: () => int): Box<() => int> => keep(f)\nfunction maybe(f: (() => int)? = null): int => f == null ? 0 : f()\nfunction use()\n{\nvar t := (1, () => risky(1))\n}\n\nfunction main() { }", "function keep(f: () => int): Box<() => int> => Box(value: f)\nfunction call(f: () => int): int => f()\nfunction deep(f: () => int): Box<() => int> => keep(f)\nfunction maybe(f: (() => int)? = null): int => f == null ? 0 : f()\nfunction use()\n{\nvar m := [\"a\": () => risky(1)]\n}\n\nfunction main() { }", "function keep(f: () => int): Box<() => int> => Box(value: f)\nfunction call(f: () => int): int => f()\nfunction deep(f: () => int): Box<() => int> => keep(f)\nfunction maybe(f: (() => int)? = null): int => f == null ? 0 : f()\nfunction use()\n{\nvar f := risky\n}\n\nfunction main() { }",
        "function keep(f: () => int): Box<() => int> => Box(value: f)\nfunction call(f: () => int): int => f()\nfunction deep(f: () => int): Box<() => int> => keep(f)\nfunction maybe(f: (() => int)? = null): int => f == null ? 0 : f()\nfunction use()\n{\nkeep(() => risky(1))\n}\n\nfunction main() { }", "function keep(f: () => int): Box<() => int> => Box(value: f)\nfunction call(f: () => int): int => f()\nfunction deep(f: () => int): Box<() => int> => keep(f)\nfunction maybe(f: (() => int)? = null): int => f == null ? 0 : f()\nfunction use()\n{\ncall(() => risky(1))\n}\n\nfunction main() { }", "function keep(f: () => int): Box<() => int> => Box(value: f)\nfunction call(f: () => int): int => f()\nfunction deep(f: () => int): Box<() => int> => keep(f)\nfunction maybe(f: (() => int)? = null): int => f == null ? 0 : f()\nfunction use()\n{\ndeep(() => risky(1))\n}\n\nfunction main() { }",
        "function keep(f: () => int): Box<() => int> => Box(value: f)\nfunction call(f: () => int): int => f()\nfunction deep(f: () => int): Box<() => int> => keep(f)\nfunction maybe(f: (() => int)? = null): int => f == null ? 0 : f()\nfunction use()\n{\nmaybe(() => risky(1))\n}\n\nfunction main() { }", "function keep(f: () => int): Box<() => int> => Box(value: f)\nfunction call(f: () => int): int => f()\nfunction deep(f: () => int): Box<() => int> => keep(f)\nfunction maybe(f: (() => int)? = null): int => f == null ? 0 : f()\nfunction use()\n{\nkeep(limit > 1 ? () => risky(1) : () => 2)\n}\n\nfunction main() { }", "function keep(f: () => int): Box<() => int> => Box(value: f)\nfunction call(f: () => int): int => f()\nfunction deep(f: () => int): Box<() => int> => keep(f)\nfunction maybe(f: (() => int)? = null): int => f == null ? 0 : f()\nfunction use()\n{\nkeep(switch (limit)\n{\n1 => () => risky(1)\n_ => () => 1\n})\n}\n\nfunction main() { }",
        "function keep(f: () => int): Box<() => int> => Box(value: f)\nfunction call(f: () => int): int => f()\nfunction deep(f: () => int): Box<() => int> => keep(f)\nfunction maybe(f: (() => int)? = null): int => f == null ? 0 : f()\nfunction use()\n{\nfunction local(): int => risky(1)\nkeep(local)\n}\n\nfunction main() { }", "function keep(f: () => int): Box<() => int> => Box(value: f)\nfunction call(f: () => int): int => f()\nfunction deep(f: () => int): Box<() => int> => keep(f)\nfunction maybe(f: (() => int)? = null): int => f == null ? 0 : f()\nfunction use()\n{\nfunction local(): int => risky(1)\nvar f := local\nprint(f())\n}\n\nfunction main() { }", "function keep(f: () => int): Box<() => int> => Box(value: f)\nfunction call(f: () => int): int => f()\nfunction deep(f: () => int): Box<() => int> => keep(f)\nfunction maybe(f: (() => int)? = null): int => f == null ? 0 : f()\nfunction use()\n{\nfunction local(): int => risky(1)\nprint(local())\nprint(call(local))\n}\n\nfunction main() { }",
        "function keep(f: () => int): Box<() => int> => Box(value: f)\nfunction call(f: () => int): int => f()\nfunction deep(f: () => int): Box<() => int> => keep(f)\nfunction maybe(f: (() => int)? = null): int => f == null ? 0 : f()\nfunction use()\n{\nvar g: (() => int)? = null\nkeep(g ?? (() => risky(1)))\n}\n\nfunction main() { }", "function keep(f: () => int): Box<() => int> => Box(value: f)\nfunction call(f: () => int): int => f()\nfunction deep(f: () => int): Box<() => int> => keep(f)\nfunction maybe(f: (() => int)? = null): int => f == null ? 0 : f()\nfunction use()\n{\nvar arr: (() => int)[2] = .filled(() => risky(1))\n}\n\nfunction main() { }", "function keep(f: () => int): Box<() => int> => Box(value: f)\nfunction call(f: () => int): int => f()\nfunction deep(f: () => int): Box<() => int> => keep(f)\nfunction maybe(f: (() => int)? = null): int => f == null ? 0 : f()\nfunction use()\n{\nvar s := Stamp(press: n => risky(n))\n}\n\nfunction main() { }",
        "function keep(f: () => int): Box<() => int> => Box(value: f)\nfunction call(f: () => int): int => f()\nfunction deep(f: () => int): Box<() => int> => keep(f)\nfunction maybe(f: (() => int)? = null): int => f == null ? 0 : f()\nfunction use()\n{\nvar s := Stamp() with { press: n => risky(n) }\n}\n\nfunction main() { }", "function keep(f: () => int): Box<() => int> => Box(value: f)\nfunction call(f: () => int): int => f()\nfunction deep(f: () => int): Box<() => int> => keep(f)\nfunction maybe(f: (() => int)? = null): int => f == null ? 0 : f()\nfunction use()\n{\nvar c := Cell(value: () => 1)\nc.value = () => risky(1)\n}\n\nfunction main() { }", "function keep(f: () => int): Box<() => int> => Box(value: f)\nfunction call(f: () => int): int => f()\nfunction deep(f: () => int): Box<() => int> => keep(f)\nfunction maybe(f: (() => int)? = null): int => f == null ? 0 : f()\nfunction use()\n{\nvar c := Cell(value: () => risky(1))\n}\n\nfunction main() { }",
        "function keep(f: () => int): Box<() => int> => Box(value: f)\nfunction call(f: () => int): int => f()\nfunction deep(f: () => int): Box<() => int> => keep(f)\nfunction maybe(f: (() => int)? = null): int => f == null ? 0 : f()\nfunction use()\n{\nvar tree := Tree.Leaf(value: () => risky(1))\n}\n\nfunction main() { }", "function keep(f: () => int): Box<() => int> => Box(value: f)\nfunction call(f: () => int): int => f()\nfunction deep(f: () => int): Box<() => int> => keep(f)\nfunction maybe(f: (() => int)? = null): int => f == null ? 0 : f()\nfunction use()\n{\nvar f := (g: () => int) => keep(g)\nf(() => risky(1))\n}\n\nfunction main() { }", "function keep(f: () => int): Box<() => int> => Box(value: f)\nfunction call(f: () => int): int => f()\nfunction deep(f: () => int): Box<() => int> => keep(f)\nfunction maybe(f: (() => int)? = null): int => f == null ? 0 : f()\nfunction use()\n{\nvar f := (g: () => int) => g()\nf(() => risky(1))\n}\n\nfunction main() { }",
        "function keep(f: () => int): Box<() => int> => Box(value: f)\nfunction call(f: () => int): int => f()\nfunction deep(f: () => int): Box<() => int> => keep(f)\nfunction maybe(f: (() => int)? = null): int => f == null ? 0 : f()\nfunction use()\n{\nprint([1].map(n => risky(n)))\nprint([2, 1].sortBy(n => risky(n)))\n}\n\nfunction main() { }", "function keep(f: () => int): Box<() => int> => Box(value: f)\nfunction call(f: () => int): int => f()\nfunction deep(f: () => int): Box<() => int> => keep(f)\nfunction maybe(f: (() => int)? = null): int => f == null ? 0 : f()\nfunction use()\n{\nprint([1].reduce(0, (a, n) => a + risky(n)))\n}\n\nfunction main() { }", "function keep(f: () => int): Box<() => int> => Box(value: f)\nfunction call(f: () => int): int => f()\nfunction deep(f: () => int): Box<() => int> => keep(f)\nfunction maybe(f: (() => int)? = null): int => f == null ? 0 : f()\nfunction use()\n{\nprint(apply(3, n => risky(n)))\nprint(later(() => risky(1), n => risky(n)))\n}\n\nfunction main() { }",
        "function keep(f: () => int): Box<() => int> => Box(value: f)\nfunction call(f: () => int): int => f()\nfunction deep(f: () => int): Box<() => int> => keep(f)\nfunction maybe(f: (() => int)? = null): int => f == null ? 0 : f()\nfunction use()\n{\nassertThrows(Fault.Missing, () => risky(1))\nprint(capture(() => risky(1)))\n}\n\nfunction main() { }", "function a(): void or Snag { risky3() }\n\nfunction main() { }", "function a(): void or Fault { risky3() }\n\nfunction main() { }",
        "function a(): void or Snag or Fault { risky3() }\n\nfunction main() { }", "function a(): void or Error { risky3() }\n\nfunction main() { }", "function a(n: int = unknown(1)): int or Snag => n\n\nfunction main() { }",
        "function a(): int or Snag => [1].map(n => risky(n))[0]\n\nfunction main() { }", "function a(f: () => int): int or Snag => f()\nfunction b(): int => a(() => risky(1))\n\nfunction main() { }", "function a(f: () => int or Fault): int or Snag => f()\n\nfunction main() { }",
        "function a(): int or Snag => await spawn risky(1)\n\nfunction main() { }", "function a(): Point or Snag => Point.fromJson(\"\")\n\nfunction main() { }", "function a(n: int): int => n > 1 ? b(n) : 1\nfunction b(n: int): int => n > 2 ? a(n) : risky(n)\nfunction d2(): int or Snag => a(1)\n\nfunction main() { }",
        "function a(): int or Snag\n{\nfunction inner(): int => risky(1)\nreturn inner()\n}\n\nfunction main() { }", "function a(): int or Snag\n{\nvar f := () => { throw Fault.Missing }\nreturn 1\n}\n\nfunction main() { }", "@export(\"a\")\nfunction a() { risky3() }\n\nfunction main() { }",
        "@export(\"a\")\nfunction a()\n{\ntry { risky3() } catch { }\n}\n\nfunction main() { }", "class Closing\n{\nvalue: int\ndestructor() { risky3() }\n}\n\nfunction main() { }", "class Closing\n{\nvalue: int\ndestructor() { print(value) }\n}\n\nfunction main() { }",
        "interface Runner { run(): int }\nstruct Fast impl Runner\n{\nrun(): int => risky(1)\n}\n\nfunction main() { }", "interface Runner { run(): int or Fault }\nstruct Fast impl Runner\n{\nrun(): int => risky(1)\n}\n\nfunction main() { }", "interface Runner { run(): int or Snag }\nstruct Fast impl Runner\n{\nrun(): int or Fault or Snag => risky(1)\n}\n\nfunction main() { }",
        "interface Runner { run(): int or Error }\nstruct Fast impl Runner\n{\nrun(): int => risky(1)\n}\n\nfunction main() { }", "interface Runner { run(): int }\nextension Point impl Runner\n{\nrun(): int => risky(1)\n}\n\nfunction main() { }", "interface Runner { run(): int\nready: bool => risky(1) > 1 }\nstruct Fast impl Runner\n{\nrun(): int => 1\n}\n\nfunction main() { }",
        "interface Loader<T> { load(): T or Fault }\nstruct Slow impl Loader<int>\n{\nload(): int or Snag => throw Snag.Bad\n}\n\nfunction main() { }", "struct Bad impl Iterator<int> { mut next(): int? => risky(1) }\n\nfunction main() { }", "struct Odd impl Comparable<Odd>\n{\na: int\ncompareTo(other: Odd): int => risky(a - other.a)\n}\n\nfunction main() { }",
        "function a(r: Resettable, f: () => int) { print(f()) }\ninterface Taker { take(f: () => int): int }\nfunction b(t: Taker): int => t.take(() => risky(1))\n\nfunction main() { }", "function a() { unsafe { print(callBack(n => risky(n as int) as i32, 1)) } }\n\nfunction main() { }", "function a() { unsafe { print(callBack(n => n + 1, 1)) } }\nfunction b(n: i32): i32 => unknown(n) as i32\nfunction d2() { unsafe { print(callBack(b, 1)) } }\n\nfunction main() { }",
        "mut var state := State()\nstruct State\n{\nitems: Point[] = [Point(x: 1)]\nother: Point[] = []\nindex: Map<string, int> = [:]\nmaybe: int[]? = null\n}\nfunction change(mut p: Point)\n{\nstate.items.push(p)\np.x = 1\n}\nfunction use() { change(mut state.items[0]) }\n\nfunction main() { }", "mut var state := State()\nstruct State\n{\nitems: Point[] = [Point(x: 1)]\nother: Point[] = []\nindex: Map<string, int> = [:]\nmaybe: int[]? = null\n}\nfunction change(mut p: Point)\n{\nstate.other.push(p)\np.x = 1\n}\nfunction use() { change(mut state.items[0]) }\n\nfunction main() { }", "mut var state := State()\nstruct State\n{\nitems: Point[] = [Point(x: 1)]\nother: Point[] = []\nindex: Map<string, int> = [:]\nmaybe: int[]? = null\n}\nfunction change(mut p: Point)\n{\nadd2()\np.x = 1\n}\nfunction add2() { state.items.clear() }\nfunction use() { change(mut state.items[0]) }\n\nfunction main() { }",
        "mut var state := State()\nstruct State\n{\nitems: Point[] = [Point(x: 1)]\nother: Point[] = []\nindex: Map<string, int> = [:]\nmaybe: int[]? = null\n}\nfunction change(mut p: Point)\n{\nstate = State()\np.x = 1\n}\nfunction use() { change(mut state.items[0]) }\n\nfunction main() { }", "mut var state := State()\nstruct State\n{\nitems: Point[] = [Point(x: 1)]\nother: Point[] = []\nindex: Map<string, int> = [:]\nmaybe: int[]? = null\n}\nfunction change(mut n: int)\n{\nstate.items[0].y = 3\nn = 1\n}\nfunction use() { change(mut state.items[0].x) }\n\nfunction main() { }", "mut var state := State()\nstruct State\n{\nitems: Point[] = [Point(x: 1)]\nother: Point[] = []\nindex: Map<string, int> = [:]\nmaybe: int[]? = null\n}\nfunction change(mut s: State) { move(mut s.items[0]) }\nfunction move(mut p: Point)\n{\nstate.items.push(p)\np.x = 2\n}\nfunction use() { change(mut state) }\n\nfunction main() { }",
        "mut var state := State()\nstruct State\n{\nitems: Point[] = [Point(x: 1)]\nother: Point[] = []\nindex: Map<string, int> = [:]\nmaybe: int[]? = null\n}\nfunction change(mut l: Point[]) { outer(mut l) }\nfunction outer(mut l: Point[]) { move(mut l[0]) }\nfunction move(mut p: Point)\n{\nstate.items = []\np.x = 2\n}\nfunction use() { change(mut state.items) }\n\nfunction main() { }", "mut var state := State()\nstruct State\n{\nitems: Point[] = [Point(x: 1)]\nother: Point[] = []\nindex: Map<string, int> = [:]\nmaybe: int[]? = null\n}\nfunction change(mut p: Point, f: () => void)\n{\nf()\np.x = 1\n}\nfunction use() { change(mut state.items[0], () => state.items.clear()) }\n\nfunction main() { }", "mut var state := State()\nstruct State\n{\nitems: Point[] = [Point(x: 1)]\nother: Point[] = []\nindex: Map<string, int> = [:]\nmaybe: int[]? = null\n}\nfunction change(mut n: int) { [1].map(i => put(i)) }\nfunction put(i: int): int\n{\nstate.index[\"a\"] = i\nreturn i\n}\nfunction use() { change(mut state.index[\"b\"]) }\n\nfunction main() { }",
        "mut var state := State()\nstruct State\n{\nitems: Point[] = [Point(x: 1)]\nother: Point[] = []\nindex: Map<string, int> = [:]\nmaybe: int[]? = null\n}\nfunction use()\n{\nfunction inner(mut p: Point)\n{\nstate.items.push(p)\np.x = 1\n}\ninner(mut state.items[0])\n}\n\nfunction main() { }", "mut var state := State()\nstruct State\n{\nitems: Point[] = [Point(x: 1)]\nother: Point[] = []\nindex: Map<string, int> = [:]\nmaybe: int[]? = null\n}\nextension Point\n{\nmut shift()\n{\nstate.items.clear()\nx = 1\n}\n}\nfunction use() { state.items[0].shift() }\n\nfunction main() { }", "mut var state := State()\nstruct State\n{\nitems: Point[] = [Point(x: 1)]\nother: Point[] = []\nindex: Map<string, int> = [:]\nmaybe: int[]? = null\n}\nmut var pair := (list: [1, 2], count: 0)\nfunction change(mut n: int)\n{\npair.list.push(1)\nn = 1\n}\nfunction use() { change(mut pair.list[0]) }\n\nfunction main() { }",
        "mut var state := State()\nstruct State\n{\nitems: Point[] = [Point(x: 1)]\nother: Point[] = []\nindex: Map<string, int> = [:]\nmaybe: int[]? = null\n}\nmut var pair := ([1, 2], 0)\nfunction change(mut n: int)\n{\npair = ([1], 2)\nn = 1\n}\n\nfunction main() { }", "mut var state := State()\nstruct State\n{\nitems: Point[] = [Point(x: 1)]\nother: Point[] = []\nindex: Map<string, int> = [:]\nmaybe: int[]? = null\n}\nfunction change(mut p: Point, n: int = 1)\n{\np.x = state.items.length + n\n}\nfunction use() { change(mut state.items[0]) }\n\nfunction main() { }", "mut var state := State()\nstruct State\n{\nitems: Point[] = [Point(x: 1)]\nother: Point[] = []\nindex: Map<string, int> = [:]\nmaybe: int[]? = null\n}\nfunction change(mut n: int)\n{\nstate.maybe?.push(1)\nn = 1\n}\nfunction use()\n{\nif (limit > 1) { change(mut names2[0]) }\n}\nmut var names2 := [1]\n\nfunction main() { }",
        "function a(): Task<int> => spawn work(1)\n\nfunction main() { }", "function a(): Task<int>[] => []\n\nfunction main() { }", "struct Held { task: Task<int>? }\nfunction a(): Held => Held(task: null)\n\nfunction main() { }",
        "function use()\n{\nvar task := spawn work(1)\nvar f := () => await task\nprint(f())\n}\n\nfunction main() { }", "function use()\n{\nvar task := spawn work(1)\nfunction inner(): int => await task\nprint(inner())\n}\n\nfunction main() { }", "function use()\n{\nvar task := spawn work(1)\nvar f := (t: Task<int>) => await t\nprint(f(task))\n}\n\nfunction main() { }",
        "function use()\n{\ntotal += await spawn work(1)\n}\n\nfunction main() { }", "function use()\n{\ntotal = await spawn work(1)\n}\n\nfunction main() { }", "function use()\n{\nvar n := total + await spawn work(1)\nprint(n)\n}\n\nfunction main() { }",
        "function use()\n{\nprint(await spawn work(1))\ntotal = 1\n}\n\nfunction main() { }", "function use()\n{\nif (total > await spawn work(1)) { }\n}\n\nfunction main() { }", "function use()\n{\nnames[await spawn work(1)] = \"a\"\n}\n\nfunction main() { }",
        "function use()\n{\nnames.push(\"{await spawn work(1)}\")\n}\n\nfunction main() { }", "function use()\n{\nprint(add(total, await spawn work(1)))\n}\n\nfunction main() { }", "function use()\n{\nlock (total)\n{\ntime.sleep(1)\ntotal = 1\n}\n}\n\nfunction main() { }",
        "function use()\n{\nlock (total) { slow() }\n}\nfunction slow() { fs.exists(\"a\") }\n\nfunction main() { }", "function use()\n{\ntotal = slow()\n}\nfunction slow(): int => fs.exists(\"a\") ? 1 : 2\n\nfunction main() { }", "function use()\n{\nprint(total + slow())\n}\nfunction slow(): int\n{\nprint(await spawn work(1))\nreturn 1\n}\n\nfunction main() { }",
        "function use()\n{\nif (fs.exists(\"a\") && total > 1) { }\n}\n\nfunction main() { }", "function use()\n{\nif (total > 1) { total -= 1 }\n}\n\nfunction main() { }", "function use()\n{\nif (total > 1)\n{\nprint(1)\n}\nelse { total = 3 }\n}\n\nfunction main() { }",
        "function use()\n{\nvar n := total\ntotal = n + 1\n}\n\nfunction main() { }", "function use()\n{\ntotal += 1\ntotal += 1\n}\n\nfunction main() { }", "function use()\n{\nvar n := total\ntotal += 1\ntotal += 1\n}\n\nfunction main() { }",
        "function use()\n{\nwhile (total > 1) { total -= 1 }\n}\n\nfunction main() { }", "function use()\n{\nfor (name in names) { names.push(name) }\n}\n\nfunction main() { }", "function use()\n{\nfor (name in names) { print(name) }\nnames = []\n}\n\nfunction main() { }",
        "function use()\n{\nswitch (total)\n{\n1 => total = 2\n_ => names = []\n}\n}\n\nfunction main() { }", "function use()\n{\nswitch (limit)\n{\n1 when total > 3 => total = 2\n_ => { }\n}\n}\n\nfunction main() { }", "function use()\n{\ntry { print(total + risky(1)) } catch { total = 1 } finally { names.clear() }\n}\n\nfunction main() { }",
        "function use()\n{\nprint(names.length)\nlock (names) { names.push(\"a\") }\nprint(names.length)\nnames.push(\"b\")\n}\n\nfunction main() { }", "function use()\n{\nlock (total)\n{\nif (total > 1) { total -= 1 }\n}\n}\n\nfunction main() { }", "function use()\n{\nprint(total)\nmut var n := 1\nswap(mut n, mut total)\n}\n\nfunction main() { }",
        "function use()\n{\nprint(names[0])\nnames[0] = \"a\"\nnames[0] += \"b\"\n}\n\nfunction main() { }", "function use()\n{\nvar (a, b) := (total, 1)\nprint(a + b)\ntotal = a\n}\n\nfunction main() { }", "function use()\n{\nvar f := () => total\ntotal = f()\nprint(total)\n}\n\nfunction main() { }",
        "function use()\n{\nprint(Point.made)\nPoint.made = 1\nprint(maybeTotal ?? 0)\nmaybeTotal ??= 1\n}\n\nfunction main() { }", "test \"races\"\n{\nprint(total)\ntotal = 1\n}\n\nfunction main() { }", "function use()\n{\nprint(byKey[\"a\"])\nvar n := total\nif (n > 1) { return }\nlock (total) { lock (names) { total = names.length } }\ntotal = n\n}\n\nfunction main() { }",
        // Awaiting in a place, and tuple assignments, which are one step unless a place awaits.
        "function use()\n{\nmut var local := [1]\nlocal[await spawn work(1)] = total\nprint(local)\n}\n\nfunction main() { }", "function use()\n{\nnames[await spawn work(1)] += \"a\"\n}\n\nfunction main() { }", "function use()\n{\n(names[await spawn work(1)], _) = (\"a\", 1)\n}\n\nfunction main() { }", "function use()\n{\n(total, names[await spawn work(1)]) = (1, \"a\")\n}\n\nfunction main() { }", "function use()\n{\n(total, _) = (await spawn work(1), total)\n}\n\nfunction main() { }",
        "shared class Holder4\n{\nmut items: int[]\nmut total: int\n}\nmut var holders4: Holder4[] = []\nmut var entries4: Map<int, int> = [:]\nmut var spare4: int?[] = [null]\nfunction use()\n{\nentries4[await spawn work(1)] = 1\n}\n\nfunction main() { }", "shared class Holder4\n{\nmut items: int[]\nmut total: int\n}\nmut var holders4: Holder4[] = []\nmut var entries4: Map<int, int> = [:]\nmut var spare4: int?[] = [null]\nfunction use()\n{\nentries4[await spawn work(1)] += 1\n}\n\nfunction main() { }", "shared class Holder4\n{\nmut items: int[]\nmut total: int\n}\nmut var holders4: Holder4[] = []\nmut var entries4: Map<int, int> = [:]\nmut var spare4: int?[] = [null]\nfunction use()\n{\nspare4[await spawn work(1)] ??= 1\n}\n\nfunction main() { }",
        "shared class Holder4\n{\nmut items: int[]\nmut total: int\n}\nmut var holders4: Holder4[] = []\nmut var entries4: Map<int, int> = [:]\nmut var spare4: int?[] = [null]\nfunction use()\n{\nholders4[0].items[await spawn work(1)] = 1\n}\n\nfunction main() { }", "shared class Holder4\n{\nmut items: int[]\nmut total: int\n}\nmut var holders4: Holder4[] = []\nmut var entries4: Map<int, int> = [:]\nmut var spare4: int?[] = [null]\nfunction use()\n{\nholders4[0].total = await spawn work(1)\n}\n\nfunction main() { }", "shared class Holder4\n{\nmut items: int[]\nmut total: int\n}\nmut var holders4: Holder4[] = []\nmut var entries4: Map<int, int> = [:]\nmut var spare4: int?[] = [null]\nfunction use()\n{\nholders4[await spawn work(1)].total += 1\n}\n\nfunction main() { }",
        "mut var low4 := 1\nmut var high4 := 2\nfunction slow4(): int => await spawn work(1)\nfunction step0()\n{\n(low4, high4) = (high4, low4)\n}\nfunction step1()\n{\n(low4, high4) = (high4, low4)\n(low4, high4) = (high4, low4)\n}\nfunction step2()\n{\n(names[0], names[1]) = (names[1], names[0])\n}\nfunction step3()\n{\n(names[low4], low4) = (\"a\", 2)\n}\nfunction step4()\n{\nmut var local := [1]\n(local[await spawn work(1)], low4) = (1, low4 + 1)\nprint(local)\n}\nfunction step5()\n{\nmut var local := [1]\n(local[await spawn work(1)], low4, high4) = (1, high4, low4)\nprint(local)\n}\nfunction step6()\n{\nmut var local := [1]\n(local[await spawn work(1)], _) = (low4, 1)\nprint(local)\n}\nfunction step7()\n{\n(low4, high4) = (await spawn work(1), 2)\n}\nfunction step8()\n{\nif (low4 > 1) { (low4, high4) = (high4, low4) }\n}\nfunction step9()\n{\nmut var local := [1]\n(local[0],\nlocal[low4],\nhigh4) = (low4, 1, 2)\nlow4 = 3\nhigh4 = 4\nprint(local)\n}\nfunction step10()\n{\nlock (low4, high4) { (low4, high4) = (high4, low4) }\n}\nfunction step11()\n{\n(low4, _) = (total + slow4(), 1)\n(names[slow4()], _) = (\"a\", 1)\n}\n\nfunction main() { }",
        // Calls that wait, in values and in places, with the lock and without it.
        "shared class Holder5\n{\nmut items: int[]\nmut total: int\n}\nmut var holders5: Holder5[] = []\nmut var entries5: Map<int, int> = [:]\nmut var spare5: int?[] = [null]\nfunction slow5(): int => await spawn work(1)\nfunction wait0()\n{\nmut var local := [1]\nnames[slow5()] = \"a\"\nprint(local)\n}\nfunction wait1()\n{\nmut var local := [1]\nnames[slow5()] += \"a\"\nprint(local)\n}\nfunction wait2()\n{\nmut var local := [1]\nlocal[slow5()] = total\nprint(local)\n}\nfunction wait3()\n{\nmut var local := [1]\nlocal[slow5()] = 1\nprint(local)\n}\nfunction wait4()\n{\nmut var local := [1]\nentries5[slow5()] = 1\nprint(local)\n}\nfunction wait5()\n{\nmut var local := [1]\nentries5[slow5()] += slow5()\nprint(local)\n}\nfunction wait6()\n{\nmut var local := [1]\nspare5[slow5()] ??= 1\nprint(local)\n}\nfunction wait7()\n{\nmut var local := [1]\nholders5[0].total = slow5()\nprint(local)\n}\nfunction wait8()\n{\nmut var local := [1]\nholders5[slow5()].items[slow5()] = 1\nprint(local)\n}\nfunction wait9()\n{\nmut var local := [1]\n(names[slow5()], _) = (\"a\", 1)\nprint(local)\n}\nfunction wait10()\n{\nmut var local := [1]\n(local[slow5()], _) = (total, 1)\nprint(local)\n}\nfunction wait11()\n{\nmut var local := [1]\n(local[slow5()], total) = (1, 2)\nprint(local)\n}\nfunction wait12()\n{\nmut var local := [1]\n(local[slow5()], _) = (1, 2)\nprint(local)\n}\nfunction wait13()\n{\nmut var local := [1]\n(total, _) = (slow5(), 1)\nprint(local)\n}\nfunction wait14()\n{\nmut var local := [1]\n(total, local[slow5()]) = (slow5(), slow5())\nprint(local)\n}\nfunction wait15()\n{\nmut var local := [1]\n(local[slow5()], local[await spawn work(1)]) = (total, 1)\nprint(local)\n}\nfunction wait16()\n{\nmut var local := [1]\n(local[await spawn work(1)], local[slow5()], total) = (1, 2, 3)\nprint(local)\n}\nfunction wait17()\n{\nmut var local := [1]\n(local[await spawn work(1)], names[slow5()]) = (1, \"a\")\nprint(local)\n}\nfunction wait18()\n{\nmut var local := [1]\nlock (total) { local[slow5()] = total }\nprint(local)\n}\n\nfunction main() { }",
        "struct lower { Upper: int = 1\nfine: int = 2\n_odd: int = 3\ntwo_words: int = 4 }\n\nfunction main() { }", "enum bad_enum\n{\nlowerCase\nFine(Upper: int, ok: int)\nTwo_Words\n}\n\nfunction main() { }", "interface shape2 { Area(): int\nSize: int\nfine(): int }\n\nfunction main() { }",
        "class nodeKind\n{\nmut Value: int\nstatic var Made: int = 1\nGrow(): int => Value\nHalf: int => 1\n}\n\nfunction main() { }", "extension Point\n{\nBigger(): int => 1\n}\nextension int\n{\nstatic Bad: int => 1\n}\n\nfunction main() { }", "function Do_it(BadParam: int, _: int, ok2: int): int\n{\nvar Local := BadParam + ok2\nmut var my_name := Local\nmy_name += 1\nreturn my_name\n}\n\nfunction main() { }",
        "var Global := 3\nmut var other_global := 4\nexport var Exported := 5\nexport var unusedButExported := 6\nvar unusedGlobal := 7\n\nfunction main() { }", "@extern(\"C\")\nfunction strlen(text: u8*): usize\n@extern(\"C\")\nfunction Bad_name(text: u8*): usize\n@extern(\"C\", \"Bad_name2\")\nfunction badName2(text: u8*): usize\n\nfunction main() { }", "function use()\n{\nvar a := 1\nmut var b := 2\nb = 3\nmut var c: int[] = []\nc.push(1)\nvar d := Node(value: 1)\nd.next = null\nvar _ := 3\nvar e := work\n}\n\nfunction main() { }",
        "function use()\n{\nfor (i in 0..<3) { }\nfor (x, i in [1]) { print(x) }\nfor ((k, v) in byKey) { print(k) }\nfor ((_, v) in byKey) { }\nfor (n in Countdown(left: 1)) { }\nfor (n, i in Countdown(left: 1)) { print(i) }\n}\n\nfunction main() { }", "function use()\n{\nvar (a, b) := (1, 2)\nprint(a)\nmut var x := 1\nmut var y := 2\n(x, y) = (y, x)\nmut var z := 1\n(z, _) = (2, 3)\n}\n\nfunction main() { }", "function use()\n{\nswitch (shapes[0])\n{\n.Circle(r) => { }\n.Square(side, name) => print(name)\n_ => { }\n}\nif (shapes[0] is .Circle(r2)) { }\nif (shapes[0] is .Circle(r3) && r3 > 1.0) { }\nvar v := switch (limit)\n{\nn => 1\n}\n}\n\nfunction main() { }",
        "function use()\n{\ntry { risky3() } catch (e: Fault) { }\n}\n\nfunction main() { }", "function use()\n{\nvar f := (n: int) => 1\nvar g := () => limit\nprint([1].map(n => 2))\nprint([1].map(_ => 2))\nvar outside := 3\nvar h := () => outside\nprint(h())\nvar used := 1\nvar k := () => { var used2 := used }\n}\n\nfunction main() { }", "function use()\n{\nfunction inner(a: int, b: int): int => a\nfunction unusedInner() { }\nprint(inner(1, 2))\n}\n\nfunction main() { }",
        "function use()\n{\nunsafe\n{\nmut var n := 1\nvar p := &n\nmut var m := 1\nvar q := &m\n*q = 2\n}\n}\n\nfunction main() { }", "function params(a: int, mut b: int, c: int = 1): int\n{\nb = 2\nreturn 1\n}\nstruct Methods\n{\na: int\nuse(n: int): int => 1\nconstructor(a: int, other: int) { this.a = a }\n}\n\nfunction main() { }", "struct Generic<T>\n{\nvalue: T\nmap2<U>(change: (T) => U): Generic<U> => Generic(value: change(value))\n}\nfunction use(): int => Generic(value: 3).map2(n => 4).value\n\nfunction main() { }",
        "test \"Names\" { var Bad := 1 }\n\nfunction main() { }", "function use(): float => numbers.pi\n\nfunction main() { }", "function main(): string => \"\"",
        "function main(): int => 1", "function main(args: string[]) { }", "function main(args: int[]) { }",
        "function main(a: string[], b: int) { }", "function main<T>() { }", "function main(mut args: string[]) { }",
        "function main(): int? => null", "function main() { risky3() }", "function main() { print(Point.fromJson(\"\"))\nrisky3() }",
        "function main(): void or Fault { risky3() }", "function main()\n{\ntry { risky3() } catch { }\n}", "",
        "struct Holder2\n{\nmain(): int => 1\n}", "function outer()\n{\nfunction main() { }\nmain()\n}",
    ];

    // Generic code used with many types, and types stored as interfaces, without errors.
    public static readonly string[] Generic =
    [
        "struct Wrapped<T> impl Describable\n{\n    inner: T\n    size: int\n    describe(): string => \"wrapped {inner}\"\n}\nclass Counted<T impl Describable> impl Describable\n{\n    items: T[]\n    describe(): string => items.map(item => item.describe()).join(\"+\")\n    size: int => items.length\n    twice(): int => items.length * 3\n}\nfunction tell<T impl Describable>(item: T): string => \"{item.describe()} {item.size} {item.twice()}\"\nfunction use()\n{\n    print(tell(Wrapped(inner: 1, size: 2)) + tell(Wrapped(inner: \"a\", size: 3)))\n    print(tell(Counted(items: [origin])))\n    var all: Describable[] = [Wrapped(inner: 2.5, size: 1), Counted(items: [Wrapped(inner: 1, size: 1)])]\n    print(all.map(item => item.describe()).join(\",\"))\n    print(tell(all[1]))\n}",
        "interface Ranked\n{\n    compareTo(other: int): int => other + rank\n    rank: int\n}\nstruct Rank impl Ranked\n{\n    rank: int\n}\nextension int impl Ranked\n{\n    rank: int => 3\n}\nfunction against<T impl Ranked>(item: T): int => item.compareTo(3)\nfunction use() { print(against(Rank(rank: 1)) + against(4)) }",
        "function nested<T>(items: T[], by: int): string\n{\n    var count := items.length\n    function each(item: T, extra: int = by): string => \"{item} {count} {extra}\"\n    var twice := (item: T) => () => \"{each(item)} {each(item, 2)}\"\n    return items.map(item => twice(item)()).join(\",\")\n}\nfunction use()\n{\n    print(nested([1, 2], 3))\n    print(nested([\"a\"], 4))\n    print(nested([origin], 5))\n}",
        "function same<T impl Comparable<T>>(a: T, b: T): int => a.compareTo(b)\nfunction most<T impl Comparable<T>>(items: T[]): T => items.reduce(items[0], (a, b) => a.compareTo(b) > 0 ? a : b)\nfunction use()\n{\n    print(same(1, 2) + same(\"a\", \"b\") + same('c', 'd') + same(1.5, 2.5) + same(Level.Low, Level.High))\n    print(same(origin, Point(x: 3)))\n    print(most([origin, Point(x: 9)]).x + most([3, 4]))\n}",
        "function told<T impl Describable>(item: T): string => \"{item.describe()} {item.size} {item.twice()}\"\nstruct Plain impl Describable\n{\n    size: int\n    describe(): string => \"plain\"\n}\nclass Held impl Describable\n{\n    mut size: int = 3\n    describe(): string => \"held {size}\"\n    twice(): int => 7\n}\nextension int impl Describable\n{\n    describe(): string => \"int\"\n    size: int => 8\n}\nextension int[] impl Describable\n{\n    describe(): string => \"list\"\n    size: int => length\n}\nfunction use()\n{\n    print(told(origin))\n    print(told(Plain(size: 1)))\n    print(told(Held()))\n    print(told(3))\n    print(told([1, 2]))\n    var all: Describable[] = [origin, Plain(size: 2), Held(), 4, [1]]\n    print(all.map(item => item.twice()).sum())\n    var maybe: Describable? = Plain(size: 5)\n    print(maybe?.describe() ?? \"\")\n}",
        "class Cache<K impl Hashable, V>\n{\n    mut items: Map<K, V> = [:]\n    mut log: string[] = []\n    mut limit2: int = 0\n    constructor(most: int = 5)\n    {\n        limit2 = most\n    }\n    destructor() { print(\"gone {log.length}\") }\n    find(key: K, make: (K) => V): V\n    {\n        var found := items[key]\n        if (found != null) { return found }\n        var made := make(key)\n        items[key] = made\n        log.push(\"{key}\")\n        return made\n    }\n    size: int => items.length\n}\nfunction use()\n{\n    var a: Cache<string, int> = Cache()\n    var b: Cache<int, string[]> = Cache(most: 2)\n    print(a.find(\"x\", key => key.length) + a.size)\n    print(b.find(3, key => [\"{key}\"]))\n    print(b.find(3, key => fillWith(key, \"z\")))\n}",
        "struct Both<A, B>\n{\n    first: A\n    second: B\n    swapped(): Both<B, A> => Both(first: second, second: first)\n    with2<C>(other: C): Both<A, C> => Both(first: first, second: other)\n    label(again: bool): string => again ? swapped().label(false) : \"{first} {second}\"\n    static twin(value: A): Both<A, A> => Both(first: value, second: value)\n}\nfunction use()\n{\n    print(Both(first: 1, second: \"b\").label(true))\n    print(Both(first: 1, second: \"b\").with2(2.5).swapped().second)\n    var t: Both<bool, bool> = .twin(true)\n    print(t.first)\n}",
        "function deepen<T>(value: T, more: bool): string => more ? deepen(\"s\", false) + deepen(1.5, false) : \"{value}\"\nfunction ping<T>(value: T, n: int): int => n == 0 ? 0 : pong((value, n), n)\nfunction pong<T>(value: T, n: int): int => 1\nfunction use()\n{\n    print(deepen(1, true))\n    print(ping(\"a\", 2))\n}",
        "function grow<T>(value: T, times: int): int\n{\n    if (times == 0) { return 0 }\n    return grow([value], times - 1) + 1\n}\nfunction use() { print(grow(1, 3)) }",
        "function left<T>(value: T, n: int): int => n == 0 ? 1 : right((value, 1), n - 1)\nfunction right<T>(value: T, n: int): int => n == 0 ? 1 : left([value], n - 1)\nfunction use() { print(left(1, 3)) }",
        "enum Result2<T, E impl Describable>\n{\n    Good(value: T)\n    Bad(error: E)\n    valueOr(other: T): T\n    {\n        switch (this)\n        {\n            .Good(value) => return value\n            .Bad(error) =>\n            {\n                print(error.describe())\n                return other\n            }\n        }\n    }\n    static good(value: T): Result2<T, E> => .Good(value: value)\n}\nfunction first2<T, E impl Describable>(results: Result2<T, E>[]): T? => switch (results.first)\n{\n    null => null\n    .Good(value) => value\n    .Bad(_) => null\n}\nfunction use()\n{\n    var a: Result2<int, Point> = .good(value: 3)\n    var b: Result2<string, Point> = .Bad(error: origin)\n    print(a.valueOr(1))\n    print(b.valueOr(\"x\"))\n    print(first2([a]) ?? 0)\n}",
        "function tryAll<T>(actions: (() => T or Fault)[]): T[]\n{\n    mut var done: T[] = []\n    for (action, i in actions)\n    {\n        try { done.push(action()) }\n        catch (e: Fault)\n        {\n            if (e is .Broken(code) && code > i) { continue }\n            break\n        }\n        finally { print(i) }\n    }\n    defer print(done.length)\n    lock (total) { total += done.length }\n    return done\n}\nfunction guarded<T>(value: T, check: (T) => bool): T or Fault\n{\n    if (!check(value)) { throw Fault.Missing }\n    return value\n}\nfunction use()\n{\n    var numbers3: (() => int or Fault)[] = [() => risky(1), () => risky(9)]\n    var texts3: (() => string or Fault)[] = [() => guarded(\"a\", text => text.length > 0)]\n    print(tryAll(numbers3))\n    print(tryAll(texts3))\n}",
        "function walk2<T>(items: Map<string, T>, pairs: (int, T)[]): T?\n{\n    mut var last: T? = null\n    for ((key, value), i in items)\n    {\n        last = value\n        print(\"{key}{i}\")\n    }\n    for ((n, value) in pairs) { if (n > 1) { last = value } }\n    mut var (a, b) := (1, last)\n    (a, b) = (a + 1, null)\n    while (a > 1) { a -= 1 }\n    do { a += 1 } while (a < 3)\n    if (last != null) { return last }\n    var chosen := switch (pairs)\n    {\n        many when many.length > 2 => many[0]\n        _ => null\n    }\n    if (chosen is (1, inner)) { return inner }\n    return b\n}\nfunction use()\n{\n    print(walk2([\"a\": 1], [(2, 3)]))\n    print(walk2([\"a\": \"b\"], []))\n}",
        "function shared2<T>(value: T): T\n{\n    unsafe\n    {\n        mut var own := value\n        var p := &own\n        return *p\n    }\n}\nfunction sent<T>(value: T): T\n{\n    var task := spawn shared2(value)\n    return await task\n}\nfunction sized<T>(value: T, given: T[] = [value]): int => given.length\nfunction changed<T>(box: Box<T>, value: T): Box<T> => box with { value: value }\nfunction use()\n{\n    print(sent(1))\n    print(sent(\"a\"))\n    print(sized(1) + sized(\"b\", [\"c\", \"d\"]))\n    print(changed(Box(value: 1), 2).get())\n    print(capture(() => shared2(3)))\n    print(Box<Box<int>>(value: Box(value: 1)).get().get())\n}",
        "interface Stream<T>\n{\n    mut take2(): T?\n    all(): T[] => []\n}\nstruct Ones impl Stream<int>\n{\n    left: int\n    mut take2(): int?\n    {\n        if (left == 0) { return null }\n        left -= 1\n        return 1\n    }\n    all(): int[] => [1, 1]\n}\nfunction drain<T, S impl Stream<T>>(mut stream: S, first: T): T[]\n{\n    mut var found := [first]\n    mut var next := stream.take2()\n    while (next != null)\n    {\n        found.push(next)\n        next = stream.take2()\n    }\n    return found + stream.all()\n}\nfunction loops<I impl Iterator<int>>(items: I): int\n{\n    mut var sum := 0\n    for (item, i in items) { sum += item * i }\n    return sum\n}\nfunction use()\n{\n    mut var ones := Ones(left: 2)\n    print(drain(mut ones, 5))\n    print(loops(Countdown(left: 4)) + loops(Dial()))\n    var kept: Stream<int> = Ones(left: 1)\n    print(kept.all())\n}",
        "class Tree2<T impl Comparable<T>>\n{\n    value: T\n    mut left: Tree2<T>? = null\n    mut right: Tree2<T>? = null\n    insert(item: T)\n    {\n        var side := item < value ? left : right\n        if (side != null)\n        {\n            side.insert(item)\n            return\n        }\n        if (item < value) { left = Tree2(value: item) } else { right = Tree2(value: item) }\n    }\n    each(visit: (T) => void)\n    {\n        left?.each(visit)\n        visit(value)\n        right?.each(visit)\n    }\n}\nfunction use()\n{\n    var numbers2 := Tree2(value: 3)\n    numbers2.insert(1)\n    numbers2.each(n => print(n))\n    var points := Tree2(value: origin)\n    points.insert(Point(x: 0))\n    points.each(p => print(p.x))\n}",
    ];

    // Whole programs that use rare parts of the language, for the code they become.
    // As deep as the parser allows, and one deeper.
    private static string Suffixed(string suffix, int count) => "var a: int" + string.Concat(Enumerable.Repeat(suffix, count)) + " = []";
    private static string Branches(int count) => "function use(a: int)\n{\n" + string.Join(" else ", Enumerable.Repeat("if (a == 1) { }", count)) + "\n}";
    public static readonly string[] Deep = [Suffixed("[]", 256), Suffixed("[]", 257), Suffixed("?*", 129), Suffixed("[2]", 300), Branches(257), Branches(258)];

    public static readonly string[] Emitted =
    [
        "var most: float = 0xFFFF_FFFF_FFFF_FFFF_FFFF\nvar least: f32 = -340282356779733661637539395458142568447\nfunction kind(value: float): string => switch (value)\n{\n    18446744073709551617 => \"one\"\n    " +
            "100000000000000000000000..=200000000000000000000000 => \"many\"\n    _ => \"none\"\n}\nfunction main()\n{\n    var single: f32 = 0x8_0000_0800_0000_0001\n    print(\"{most} {least} {single} {kind(36893488147419107329)}\")\n}\n",
        "import std.json\nstruct Entry\n{\n    point: (int, string)\n    corners: float[2]\n    tags: Set<string>\n    scores: Map<string, int?>\n    letter: char = 'x'\n    small: i8\n    wide: u64 = 5\n    narrow: f32?\n    names: string[] = [\"a\"]\n    size: Size\n    flag: bool\n}\nenum Size\n{\n    Small\n    Large\n}\nenum Event\n{\n    Start\n    Move(by: (int, int), how: string?)\n    Stop(size: Size)\n}\nfunction main()\n{\n    try\n    {\n        var entry := Entry.fromJson(\"[]\")\n        print(entry.toJson())\n        var event := Event.fromJson(\"\\{\\\"case\\\":\\\"Start\\\"\\}\")\n        print(\"{event} {event.toJson()}\")\n        print(\"done\")\n    }\n    catch (error: json.JsonError) { print(error.message) }\n}",
        "struct Named\n{\n    name: string\n}\ninterface Shown\n{\n    name: string\n}\nextension Named impl Shown { }\nfunction names(): string[2] => [\"a\" + \"b\", \"c\"]\nfunction nested(): Named[2] => [Named(name: \"x\"), Named(name: \"y\" + \"z\")]\nfunction main()\n{\n    print(names()[1])\n    print(nested()[0].name)\n    mut var grid: string[2][2] = [[\"a\", \"b\"], [\"c\", \"d\"]]\n    grid[1][0] += \"e\"\n    grid[0] = names()\n    print(grid)\n    var some: i32? = 5\n    var wide: int? = some\n    var lists: i32[]? = [1, 2]\n    var floats := lists?.length\n    print(\"{wide} {floats}\")\n    var fixed: int[3] = [1, 2, 3]\n    print(fixed as f32[3])\n}",
        "function half(value: float): f32 => (-value) as f32\nfunction same(value: f32): f32 => (-(value as float)) as f32\nfunction every(a: i8, b: u8, c: i16, d: u32, e: i64, f: u64, g: f32, h: f64)\n{\n    print(b as i8)\n    print(a as u8)\n    print(c as i8)\n    print(d as i32)\n    print(e as u64)\n    print(f as i64)\n    print(f as u8)\n    print(e as u32)\n    print(g as i8)\n    print(g as u64)\n    print(h as i64)\n    print(h as u64)\n    print(h as u32)\n    print(h as i16)\n    print(g as i64)\n    print(h as f32)\n    print(a as f64)\n    print(f as f32)\n    print((a << 2) + (a >> b))\n    print((d << e) | (d >> 3) ^ (d & 7))\n    print(f << d)\n    print(~a)\n    print(a &+ 1)\n    print(e &- 1)\n    print(f &* 3)\n    print(e / 3 + e % 7)\n    print(f / 3 + f % 7)\n    print(g % 2 + g / 3)\n    print(-e)\n    print(-g)\n    print(+h)\n    print(a.abs() + 1)\n    print(g.abs() + 1)\n    print(f.abs())\n    print(c.min(3).max(1))\n    print(g.min(3).max(1))\n}\nfunction main()\n{\n    every(1, 2, 3, 4, 5, 6, 7, 8)\n    print(half(2.5) + same(1.5))\n}",
        "function twice(value: int): int => value * 2\nstruct Cell\n{\n    count: int\n    name: string\n}\nclass Board\n{\n    mut cells: int[] = [1, 2]\n    mut total: int = 0\n}\nfunction sums(values: int[], others: float[], limit: int): float\n{\n    mut var result := values\n    mut var scaled := others\n    mut var fixed: int[4] = [0, 0, 0, 0]\n    mut var sum := 0.0\n    for (i in 0..<limit)\n    {\n        result[i] = values[i] > 2 ? values[i] - 1 : -values[limit - 1 - i]\n        fixed[i % 4] = result[i]\n        if (scaled[i] > 1) { continue }\n        scaled[i] += 1\n        sum += scaled[i] * (values.length as float)\n    }\n    for (i in 0..=limit - 1) { result[i + 0] = result[(i + limit) - limit] }\n    for (i, n in 0..<limit)\n    {\n        result[i] = twice(result[i]) + n\n        if (result.isEmpty) { return sum }\n    }\n    mut var j := 0\n    while (j < limit)\n    {\n        result[j] = result[j] + fixed[j % 4]\n        j += 1\n    }\n    do { j -= 1 } while (j > 0 && result[j] > 0)\n    for (i in 0..<limit)\n    {\n        for (k in 0..<2) { result[i] += k }\n    }\n    return sum\n}\nfunction cells(mut items: Cell[], board: Board)\n{\n    for (i in 0..<items.length) { items[i].count += 1 }\n    for (i in 0..<board.cells.length) { board.cells[i] = i }\n    for (i in 0..<items.length) { board.total += items[i].count }\n}\nfunction main()\n{\n    print(sums([1, 2, 3, 4], [1.0, 2, 3, 4], 4))\n    mut var items := [Cell(count: 1, name: \"a\")]\n    cells(mut items, Board())\n    print(items)\n}",
        "@layout(\"C\")\nstruct Five\n{\n    a: f32\n    b: f32\n    c: f32\n    d: f32\n    e: f32\n}\n@layout(\"C\")\nstruct Pair\n{\n    a: float\n    b: float\n}\n@layout(\"C\")\nstruct Mixed\n{\n    a: f32\n    b: i32\n    c: float\n}\n@layout(\"C\")\nstruct Bytes\n{\n    a: u8\n    b: u8\n    c: u8\n}\n@layout(\"C\")\nstruct Big\n{\n    a: i64\n    b: i64\n    c: i64\n}\n@layout(\"C\")\nstruct Inner\n{\n    pair: Pair\n    more: f32[2]\n}\n@layout(\"C\")\nstruct One\n{\n    value: i16\n}\n@extern(\"C\")\nfunction five(value: Five): Five\n@extern(\"C\")\nfunction pair(value: Pair, x: float): Pair\n@extern(\"C\")\nfunction mixed(value: Mixed, flag: bool): Mixed\n@extern(\"C\")\nfunction bytes(value: Bytes, small: i8, other: u16): Bytes\n@extern(\"C\")\nfunction big(value: Big, a: Big, b: Pair): Big\n@extern(\"C\")\nfunction inner(value: Inner): Inner\n@extern(\"C\")\nfunction one(value: One): One\n@extern(\"C\")\nfunction many(a: Mixed, b: Mixed, c: Mixed, d: Mixed, e: Mixed, f: Mixed, g: Mixed): u8\n@extern(\"C\")\nfunction nothing(callback: (Pair, i32) => Five, other: (Bytes, Big) => bool)\n@export(\"give_back\")\nfunction giveBack(value: Mixed, flag: bool, text: u8*?): Big => Big(a: value.b, b: 1, c: 2)\n@export(\"small\")\nfunction small(value: One): One => value\n@export(\"silent\")\nfunction silent(value: Pair) { print(value) }\nfunction main()\n{\n    unsafe\n    {\n        print(five(Five(a: 1, b: 2, c: 3, d: 4, e: 5)))\n        print(pair(Pair(a: 1, b: 2), 3))\n        var m := Mixed(a: 1, b: 2, c: 3)\n        print(mixed(m, true))\n        print(bytes(Bytes(a: 1, b: 2, c: 3), -1, 2))\n        print(big(Big(a: 1, b: 2, c: 3), Big(a: 1, b: 2, c: 3), Pair(a: 1, b: 2)))\n        print(inner(Inner(pair: Pair(a: 1, b: 2), more: [1, 2])))\n        print(one(One(value: 1)))\n        print(many(m, m, m, m, m, m, m))\n        nothing((p, n) => Five(a: 1, b: 2, c: 3, d: 4, e: 5), (b, c) => true)\n    }\n}",
        "class Item\n{\n    mut name: string\n    weak mut owner: Item? = null\n    mut parts: string[] = []\n    mut kind: Kind = .Plain\n}\nenum Kind\n{\n    Plain\n    Named(name: string)\n}\nstruct Row\n{\n    names: string[]\n    best: string? = null\n}\nstruct Holder\n{\n    item: Item? = null\n}\nmut var rows: Row[] = []\nmut var index: Map<string, string[]> = [:]\nvar suffix := \"!\"\nfunction next(): int { return 0 }\nfunction change(mut text: string, by: string) { text += by }\nfunction main()\n{\n    rows.push(Row(names: [\"a\"]))\n    rows[0].names[0] += suffix\n    rows[next()].names[next()] += \"b\" + suffix\n    rows[0].best ??= \"first\"\n    mut var held := [Holder()]\n    held[0].item ??= Item(name: \"x\")\n    var first := held[0].item\n    if (first != null)\n    {\n        first.parts.push(\"p\")\n        first.name = \"y\"\n    }\n    var again: string[]? = first?.parts\n    print(again?.length ?? 0)\n    index[\"a\"] = [\"b\"]\n    index[\"a\"] += [\"c\"]\n    var item := Item(name: \"z\")\n    item.owner = held[0].item\n    item.owner ??= item\n    print(item.owner?.name ?? \"none\")\n    change(mut rows[0].names[next()], \"c\")\n    change(mut item.parts[item.parts.length - item.parts.length], \"d\")\n    item.kind = .Named(name: item.name + \"k\")\n    print(item)\n    mut var text := \"a\"\n    text = text + \"b\" + text\n    text += text\n    text = \"c\" + text\n    print(text)\n    mut var (a, b) := (text, rows.length)\n    (a, b) = (a + \"x\", b + 1)\n    print(\"{a}{b}{'c'}{1.5}{true}{item.kind}{3 as u8}\")\n}",
        "enum Fault impl Error\n{\n    Low(by: int)\n    Missing\n}\nstruct Other impl Error\n{\n    message: string\n}\nfunction check(value: int): int or Fault or Other\n{\n    if (value < 0) { throw Fault.Low(by: value) }\n    if (value == 7) { throw Other(message: \"seven\") }\n    return value\n}\nfunction clean(value: int): string\n{\n    mut var log := \"start\"\n    defer print(log)\n    for (i in 0..<3)\n    {\n        try\n        {\n            log += \"{check(value - i)}\"\n            if (i == 1) { continue }\n            if (value == 9) { break }\n            if (value == 8) { return log }\n        }\n        catch (fault: Fault)\n        {\n            log += fault.message\n        }\n        catch (error: Error)\n        {\n            log += error.message\n        }\n        finally\n        {\n            log += \".\"\n        }\n    }\n    return log\n}\nfunction outcome(value: int): string => switch (capture(() => check(value)))\n{\n    .Success(given) => \"{given}\"\n    .Failure(error) => error.message\n}\nfunction pick(value: int, name: string?): string\n{\n    switch (value)\n    {\n        0 or 1 => return \"low\"\n        5 => { }\n        _ => return \"other\"\n    }\n    switch (name)\n    {\n        null => return \"none\"\n        \"x\" => return \"ex\"\n        text when text.length > 3 => return text\n        _ => { }\n    }\n    return switch (value * 2)\n    {\n        0..<3 => \"a\"\n        10..=20 => \"b\"\n        _ => \"c\"\n    }\n}\nfunction main()\n{\n    print(clean(1) + clean(7) + clean(8) + clean(9))\n    print(outcome(-1) + outcome(1))\n    print(pick(5, \"x\") + pick(5, null) + pick(0, \"abcd\"))\n    print(outcome(7))\n}",
        "struct Key\n{\n    id: int\n    name: string?\n    parts: (bool, char)\n}\nenum Mark\n{\n    None\n    Some(key: Key, list: int[])\n}\nfunction main()\n{\n    mut var seen: Map<Key, Mark> = [Key(id: 1, name: \"a\", parts: (true, 'x')): .None]\n    var key := Key(id: 2, name: null, parts: (false, 'y'))\n    seen[key] = .Some(key: key, list: [1, 2])\n    print(seen[key] == .Some(key: key, list: [1, 2]))\n    mut var marks: Set<Mark> = [.None, .Some(key: key, list: [])]\n    marks.add(.None)\n    print(marks.contains(.None))\n    print(marks.remove(.None))\n    print([1, 2] == [1, 2] && [\"a\": 1] != [\"a\": 2])\n    print(seen.keys.sortBy(item => item.id, descending: true))\n    print(seen.values.length + seen.length)\n    print([3, 1, 2].sorted().reversed())\n    print([\"b\", \"a\"].sorted())\n    print([2.5, 1.5].sorted().first ?? 0)\n    print([3 as u8, 1].sorted())\n    var small: Set<int> = [1, 2, 3]\n    print(small.union([4]).intersection([2, 4]).difference([4]))\n    print([[1], [2, 3]].flatten().sum())\n    print([1, 2, 3].find(n => n > 1) ?? 0)\n    print([1, 2, 3].findIndex(n => n > 1) ?? 0)\n    print([\"a\", \"b\"].indexOf(\"b\") ?? 0)\n    print([1, 2, 3][1..<3] + [1, 2, 3].slice(1) + [1, 2, 3].slice(0, to: 1))\n    print([1, 2].any(n => n > 1) && [1, 2].all(n => n > 1) || [\"a\"].contains(\"a\"))\n    print([1, 2].count(n => n > 1) + ([1, 2].min() ?? 0) + ([1, 2].max() ?? 0))\n    print([\"a\", \"b\"].map(text => text + \"c\").filter(text => text != \"ac\").reduce(\"\", (a, b) => a + b))\n    mut var list := [\"a\", \"b\", \"c\"]\n    list.insert(1, \"z\")\n    print(list.pop() ?? \"none\")\n    print(list.removeAt(0))\n    list.append([\"q\"])\n    print(list.last ?? \"none\")\n    list.clear()\n    print(list.isEmpty)\n    mut var ages: Map<string, int> = [\"a\": 1]\n    print(ages.remove(\"a\") ?? 0)\n    print(ages.containsKey(\"a\"))\n    ages.clear()\n    print(\"{ages} {ages.isEmpty} {small.isEmpty}\")\n    print((1..=3).toList())\n}",
        "mut var counter := 0\nmut var texts: string[] = [\"a\"]\nshared class Safe2\n{\n    mut count: int = 0\n    raise(by: int = counter): int\n    {\n        count += by\n        return count\n    }\n}\nfunction work(value: int, text: string = texts[0]): string\n{\n    counter += value\n    texts.push(text + \"{value}\")\n    while (counter < 3) { counter += 1 }\n    for (text2 in texts) { print(text2) }\n    switch (counter)\n    {\n        3 when texts.length > 1 => print(\"three\")\n        _ => print(\"more\")\n    }\n    var (a, b) := (counter, texts.length)\n    lock (counter) { counter = a + b }\n    if (texts.isEmpty) { return \"\" }\n    return texts[0]\n}\nfunction failing(): int { throw Missing2() }\nstruct Missing2 impl Error\n{\n    message: string => \"missing\"\n}\nfunction main()\n{\n    var safe := Safe2()\n    var first := spawn work(1)\n    var second := spawn work(2, text: \"x\")\n    var third := spawn safe.raise()\n    var fourth := spawn safe.raise(by: 2)\n    var action := (n: int) => print(n)\n    var fifth := spawn action(3)\n    print(await first + await second)\n    print(await third + await fourth)\n    await fifth\n    try\n    {\n        print(await spawn failing())\n    }\n    catch (error: Error)\n    {\n        print(error.message)\n    }\n    (counter, texts[0]) = (counter + 1, \"z\")\n    print(counter)\n}",
        "import std.math\nimport std.json\nstruct Named\n{\n    name: string\n    parts: string[]\n}\ninterface Shown\n{\n    name: string\n}\nextension Named impl Shown { }\nstruct Broken impl Error\n{\n    reason: string\n    message: string => \"broken: {reason}\"\n    toString(): string => \"Broken!\"\n}\nstruct Odd impl Error\n{\n    code: int\n    toString(): string => \"odd {code}\"\n}\nstruct Lists\n{\n    byName: Map<string, string[]>\n    pairs: (int, int)[]\n}\nfunction twice(value: int): int => value * 2\nfunction make(): int[] => [4, 5]\nfunction fail(which: bool)\n{\n    if (which) { throw Broken(reason: \"x\") }\n    throw Odd(code: 3)\n}\nfunction scan(values: int[], roots: float[], limit: int, start: i32, flag: bool): int\n{\n    mut var list := values\n    mut var sum := 0\n    mut var shift: i32 = 0\n    mut var real := 0.0\n    for (i, n in 0..<limit) { sum += list[n] + list[n + 0] - i }\n    for (i in 0..<limit) { sum += list[i + (start as int)] }\n    for (i in 0..<limit)\n    {\n        shift = 0\n        sum += list[i + (shift as int)]\n    }\n    for (i in 0..<limit) { real += math.sqrt(roots[i]) + math.floor(roots[limit - 1 - i]) }\n    for (i in 0..<limit) { list[i] = flag ? twice(list[i]) : 0 }\n    for (i in 0..<limit) { list[i] = flag ? 1 : twice(list[i]) }\n    for (i in 0..<limit) { list[i] += make()[i % 2] }\n    for (i in 0..<limit) { list[i] += twice(i) }\n    for (i in 0..<limit)\n    {\n        var other := list\n        list[i] = other.length\n    }\n    for (i in 0..<limit)\n    {\n        if (flag) { sum += list[i - start as int] } else { sum -= list[i] }\n    }\n    list[0] += make()[1]\n    list[make().length - 2] = make()[0]\n    return sum + (real as int)\n}\nfunction main()\n{\n    var maybe: Named? = Named(name: \"a\" + \"b\", parts: [\"c\"])\n    mut var shown: Shown? = null\n    if (maybe != null) { shown = maybe }\n    print(shown?.name ?? \"none\")\n    for (which in [true, false])\n    {\n        try\n        {\n            fail(which)\n        }\n        catch (error: Error)\n        {\n            print(\"{error} {error.message}\")\n        }\n    }\n    var error: Error = Broken(reason: \"y\")\n    assertThrows(error, () => fail(true))\n    assertThrows(Odd(code: 3), () => fail(false))\n    print(Lists.fromJson(\"\\{\\\"byName\\\":\\{\\\"a\\\":[\\\"b\\\",\\\"c\\\"]\\},\\\"pairs\\\":[[1,2]]\\}\").toJson())\n    print(scan([1, 2, 3], [1.0, 4, 9], 3, 0, true))\n}\ntest \"caf\u00e9 and \\\"quotes\\\"\"\n{\n    assertEqual(twice(2), 4)\n    assert(scan([1], [1.0], 1, 0, false) > 0, \"small\")\n}",
    ];

    public static IEnumerable<(string Name, (string Key, string Text)[] Modules)> ForCode() =>
        ForCopies().Concat(Emitted.Select((text, index) => ($"written program {index}", new[] { ("main", text) }))).Concat(
        [
            ("written program with exports", [("main", "import other\n@export(\"start\")\nfunction start(): i32 => other.next(1)\nfunction unused(): int => other.unused()\n" +
                "@export(\"ready\")\nmut var ready: i32 = 0\nfunction main()\n{\n    ready = other.limit\n    print(start())\n    print(ready)\n    print(other.sizes().length)\n}\n"),
                ("other", "@export(\"limit\")\nexport var limit: i32 = 9\nexport mut var calls := 0\nexport function next(value: i32): i32\n{\n    calls += 1\n    return value + limit\n}\n" +
                "export function unused(): int => 1\nexport function sizes(): int[] => [1, 2].map(value => value + calls)\n")]),
            ("written program without an entry", [("library", "export var name := \"library\"\nexport function shout(text: string): string => text.toUpper() + helper()\nfunction helper(): string => \"!\"\n")]),
        ]);

    // Manifests, right and wrong.
    public static readonly string[] Manifests =
    [
        "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n",
        "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n[dependencies]\ntools = { path = \"../tools\" }\n",
        "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n[dependencies]\nz = { path = \"../tools\" }\na.path = \"../chooser/../tools\"\n[dependencies.models]\npath = \"../tools\"\n",
        "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n[native]\nlibraries = [\"m\", \"raylib\", \"m\"]\nlibrary-paths = [\"a\", \"b/../c\"]\n[native.windows]\nlibraries = [\"gdi32\"]\nsubsystem = \"windows\"\nc-runtime = \"dynamic\"\n[native.macos]\nframeworks = [\"Cocoa\", \"Open GL\"]\n[native.linux]\nlibraries = [\"GL\",\n  \"X11\", # more\n]\n[dependencies]\ntools = { path = \"../tools\" }\n",
        "# A comment\n\"package\" = { name = 'app', version = \"1.2.3-beta.1+build.5\", \"edition\" = \"20\\u00326\" } # more\n",
        "package.name = \"a-b_c\"\npackage.version = \"0.0.0\"\npackage.edition = \"2026\"\nother = [1, 2.5, true, 1979-05-27, 0x1F]\ntext = \"\"\"\nmany\nlines\"\"\"\n[[things]]\na = 1\n[[things]]\na = 2\n[things.inner]\nb = 1\n",
        "",
        "[package]\nname = \"app\"\n",
        "[package]\nname = \"app\"\nversion = \"1.0\"\nedition = \"2026\"\n",
        "[package]\nname = \"app\"\nversion = \"1.0.0-\"\nedition = \"2026\"\n",
        "[package]\nname = \"1app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n",
        "[package]\nname = 5\nversion = \"0.1.0\"\nedition = \"2026\"\n",
        "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2025\"\n",
        "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = 2026\n",
        "package = 1\n",
        "[package\n",
        "a = \n",
        "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\nname = \"again\"\n",
        "x = \"open\n",
        "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n[dependencies]\nstd = { path = \"../tools\" }\n",
        "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n[dependencies]\na-b = { path = \"../tools\" }\n",
        "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n[dependencies]\ntools = \"../tools\"\n",
        "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n[dependencies]\ntools = { path = \"\" }\n",
        "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n[dependencies]\ntools = { path = \"../tools\", tag = \"x\" }\n",
        "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n[dependencies]\ntools = { path = 1 }\n",
        "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n[dependencies]\ntools = { path = \"../gone\" }\n",
        "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n[dependencies]\ntools = { path = \"../empty\" }\n",
        "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n[dependencies]\ntools = { path = \"../odd\" }\n",
        "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n[dependencies]\ntools = { path = \"../chooser\" }\n",
        "dependencies = 1\n[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n",
        "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n[dependencies]\nx = { git = \"\" }\n",
        "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n[dependencies]\nx = { git = 1 }\n",
        "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n[dependencies]\nx = { git = \"--upload\" }\n",
        "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n[dependencies]\nx = { git = \"u\", tag = \"a\", rev = \"b\" }\n",
        "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n[dependencies]\nx = { git = \"u\", depth = 1 }\n",
        "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n[dependencies]\nx = { git = \"u\", branch = \"a b\" }\n",
        "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n[dependencies]\nx = { git = \"u\", tag = \"-x\" }\n",
        "native = 1\n[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n",
        "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n[native]\nlibrary = [\"x\"]\n",
        "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n[native]\nframeworks = [\"x\"]\n",
        "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n[native.linux]\nsubsystem = \"console\"\n",
        "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n[native.macos]\nx = 1\n",
        "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n[native.windows]\nx = 1\n",
        "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n[native]\nlibraries = \"x\"\n",
        "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n[native]\nlibraries = [1]\n",
        "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n[native]\nlibraries = [\"-lx\"]\n",
        "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n[native]\nlibrary-paths = [\"\"]\n",
        "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n[native.macos]\nframeworks = [\"-x\"]\n",
        "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n[native.windows]\nsubsystem = \"gui\"\n",
        "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n[native.windows]\nc-runtime = 1\n",
        "[package]\nname = \"app\"\nversion = \"0.1.0\"\nedition = \"2026\"\n[native]\nwindows = 1\n",
    ];

    public static IEnumerable<(string Name, (string Key, string Text)[] Modules)> ForCopies()
    {
        (string, string)[] Modules(string added) => [("main", Declarations + added), ("other", Other), ("tools", Tools)];
        yield return ("written right bodies", Modules(string.Concat(Right.Concat(MoreRight).Select((body, index) => $"\n\nfunction body{index}()\n{{\n{body}\n}}")) + "\n\nfunction main() { }\n"));
        // The error is in the module that the function is from.
        yield return ("written endless type in another module",
            [("main", "import { grow } from deep\n\nfunction main() { print(grow(1, 3)) }\n"), ("deep", "export function grow<T>(value: T, times: int): int => times == 0 ? 0 : grow([value], times - 1) + 1\n")]);
        foreach (var (text, index) in Generic.Select((text, index) => (text, index))) { yield return ($"written generic code {index}", Modules("\n\n" + text + "\n\nfunction main() { }\n")); }
        foreach (var (text, index) in TaskFieldTests.CopiedPrograms.Concat(TaskSendTests.Programs).Concat(TaskLambdaTests.CopiedPrograms).Select((text, index) => (text, index))) { yield return ($"written copy with tasks {index}", [("main", text)]); }
    }

    public static IEnumerable<(string Name, (string Key, string Text)[] Modules)> ForChecks()
    {
        (string, string)[] Modules(string added) => [("main", Declarations + added), ("other", Other), ("tools", Tools)];
        yield return ("written right bodies", Modules(string.Concat(Right.Concat(MoreRight).Select((body, index) => $"\n\nfunction body{index}()\n{{\n{body}\n}}")) + "\n\nfunction main() { }\n"));
        foreach (var (text, index) in Whole.Select((text, index) => (text, index))) { yield return ($"written whole program {index}", Modules("\n\n" + text + "\n")); }
        foreach (var (text, index) in TaskErrorTests.Programs.Concat(TaskFieldTests.Programs).Concat(TaskLambdaTests.Programs).Select((text, index) => (text, index))) { yield return ($"written task program {index}", [("main", text)]); }
        string[] keys = ["Upper", "two_words", "with2", "2first", "deep.Part", "deep._part", "deep.part_2"];
        foreach (var key in keys) { yield return ($"written module name {key}", [("main", $"import {(key.Any(char.IsAsciiLetterUpper) || !char.IsAsciiLetter(key[0]) ? "tools" : key)} as named\nfunction main() {{ print(3.squared()) }}\n"), (key, Tools), ("tools", Tools)]); }
        // Errors in a module other than the first.
        string[] faulty = ["export function held(): Task<int> => spawn work2(1)\nfunction work2(n: int): int => n", "export function made(): int => kept(() => throw Bad.Thing)\nfunction kept(f: () => int): int\n{\nvar g := f\nreturn g()\n}\nenum Bad impl Error { Thing }",
            "export function over(): int or Good => throw Bad.Thing\nenum Bad impl Error { Thing }\nenum Good impl Error { Thing }", "export function main(a: int) { }", "export function main() { throw Bad.Thing }\nenum Bad impl Error { Thing }", "export function quiet()\n{\ntry { print(1) } catch (e: Bad) { print(e.message) }\n}\nenum Bad impl Error { Thing }",
            "export function late() { defer toss() }\nfunction toss() { throw Bad.Thing }\nenum Bad impl Error { Thing }", "mut var list := [1]\nexport function lend() { take(mut list[0]) }\nfunction take(mut n: int)\n{\nlist.push(n)\nn = 1\n}", "mut var sum := 1\nexport function race()\n{\nprint(sum)\nsum = 2\nvar unused := 3\n}\nfunction Bad_name() { }"];
        foreach (var (text, index) in faulty.Select((text, index) => (text, index)))
        { yield return ($"written second module {index}", [("main", "import second\n" + (text.Contains("function main") ? "" : "function main() { }\n")), ("second", text + "\n")]); }
        yield return ("written two mains", [("main", "function main() { }\n"), ("second", "export function main() { }\n")]);
        yield return ("written imports", [("main", "import other\nimport tools as t\nimport { outside } from other2\nimport { inside2, outside2 } from other2\nimport std.fs\nimport std.json\nfunction main() { print(outside2()) }\n"), ("other", Tools), ("tools", Tools), ("other2", "export function outside() { }\nexport function inside2() { }\nexport function outside2(): int => 1\n")]);
    }

    public static IEnumerable<(string Name, (string Key, string Text)[] Modules)> Written()
    {
        string Function(string body, int index) => $"\n\nfunction body{index}()\n{{\n{body}\n}}";
        (string, string)[] Modules(string added) => [("main", Declarations + added), ("other", Other), ("tools", Tools)];
        yield return ("written right bodies", Modules(string.Concat(Right.Concat(MoreRight).Select(Function))));
        // Each in a program of its own could hide what one error does to the next; together they can't.
        foreach (var (group, index) in Wrong.Chunk(25).Select((group, index) => (group, index)))
        { yield return ($"written wrong bodies {index}", Modules(string.Concat(group.Select(Function)))); }
        foreach (var (text, index) in WrongDeclarations.Select((text, index) => (text, index))) { yield return ($"written wrong declarations {index}", Modules("\n\n" + text + "\n")); }
    }
}
