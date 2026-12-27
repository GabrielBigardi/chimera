# What these pages share

Declarations of every kind, which the programs of the pages here use. A `chimera whole` block doesn't have them.

```chimera shared
import other
import std.c
import std.env
import std.fs
import std.math as numbers
import std.time
import tools
import { Vault, Safe } from other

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

function risky3(): void or Fault
{
    throw Fault.Missing
}

function stop(): never
{
    panic("stop")
}

function swap(mut a: int, mut b: int)
{
    (a, b) = (b, a)
}

function bump(mut point: Point)
{
    point.x += 1
}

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

function changeAll<T>(mut items: T[], value: T)
{
    items.push(value)
}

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

function wipe(mut stamp: Stamp)
{
    stamp.clear()
}

function takeTree(tree: Tree<int>)
{ }

extension Level
{
    static adder: (int) => int => n => n + 1
}

...
```

```chimera file other.chi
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
```

```chimera file tools.chi
export extension int
{
    squared(): int => this * this
}
```
