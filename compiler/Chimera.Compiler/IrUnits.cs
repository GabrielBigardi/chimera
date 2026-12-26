namespace Chimera.Compiler;

// Splits a release build into units, which LLVM optimizes and compiles in parallel, and which a rebuild
// takes from the cache when their code is the same. A unit is one of the program's modules, or part of
// a large one. A program that fits in one unit stays whole.
//
// What optimizing the whole program at once does across modules still happens. A unit has copies of the
// small functions and constants of others that its code uses, for LLVM to inline: `available_externally`
// ones, which it doesn't compile again. Code that nothing reaches is in no unit, and the small functions
// that only one unit uses are private to it, so LLVM drops them once they're inlined everywhere. Larger
// ones stay visible in the program: LLVM inlines a private function with a single caller however large it
// is, and runs out of registers in the huge functions that makes.
internal static partial class IrPartitioner
{
    // How many characters of code a unit has before the next one starts. A function is never split.
    private const int UnitSize = 1_000_000;
    // How many lines of code a function has at most to be copied for inlining or made private.
    // LLVM inlines functions of up to about 45 instructions, which are several times as many before it has
    // optimized them.
    private const int SmallLines = 600;
    // How many characters a line of such a function has at most on average, and how many a constant has.
    private const int SmallLine = 60;
    private const int SmallConstant = 400;

    private static List<Unit> Divide(Code code, int size, HashSet<string> shared)
    {
        var used = FindUsed(code, shared);
        var units = new List<Unit>();
        if (code.Definitions.Values.Where(definition => used.Contains(definition.Name)).Sum(definition => (long)definition.Piece.Text.Length) <= size)
        {
            var whole = new Unit(UnitName(""));
            foreach (var owner in code.Owners)
            {
                whole.Globals.AddRange(code.GlobalsOf(owner).Where(definition => used.Contains(definition.Name)));
                whole.Functions.AddRange(code.FunctionsOf(owner).Where(definition => used.Contains(definition.Name)));
            }
            units.Add(whole);
        }
        else
        {
            foreach (var owner in code.Owners)
            {
                var unit = new Unit(UnitName(owner));
                unit.Globals.AddRange(code.GlobalsOf(owner).Where(definition => used.Contains(definition.Name)));
                var (length, part) = (0, 1);
                foreach (var function in code.FunctionsOf(owner).Where(definition => used.Contains(definition.Name)))
                {
                    if (length >= size)
                    {
                        units.Add(unit);
                        unit = new Unit($"{UnitName(owner)}.{++part}");
                        length = 0;
                    }
                    unit.Functions.Add(function);
                    length += function.Piece.Text.Length;
                }
                if (unit.Globals.Count + unit.Functions.Count > 0) { units.Add(unit); }
            }
        }
        foreach (var unit in units) { FindImports(code, unit, shared); }
        return units;
    }

    // The names reached from the program's entry and what C can use. A library without either keeps
    // everything, and all of it visible.
    private static HashSet<string> FindUsed(Code code, HashSet<string> shared)
    {
        var hasEntry = code.Owners.Contains(NativeEmitter.ProgramOwner);
        var used = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<Definition>();
        void Add(Definition definition) { if (used.Add(definition.Name)) { queue.Enqueue(definition); } }
        foreach (var definition in code.Definitions.Values.Where(definition => definition.Piece.Owner is not null && (!hasEntry || definition.Visible)))
        {
            shared.Add(definition.Name);
            Add(definition);
        }
        while (queue.TryDequeue(out var definition))
        {
            foreach (var name in definition.Uses) { if (code.Definitions.TryGetValue(name, out var other)) { Add(other); } }
        }
        return used;
    }

    // Finds the small functions and constants of others that a unit's code uses, those that these use in
    // turn, and what else it shares with other units.
    private static void FindImports(Code code, Unit unit, HashSet<string> shared)
    {
        shared.UnionWith(unit.Functions.Where(function => !IsSmall(function)).Select(function => function.Name));
        var own = unit.Globals.Concat(unit.Functions).Select(definition => definition.Name).ToHashSet(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<Definition>(unit.Globals.Concat(unit.Functions));
        while (queue.TryDequeue(out var definition))
        {
            foreach (var name in definition.Uses)
            {
                if (own.Contains(name) || !code.Definitions.TryGetValue(name, out var used) || !seen.Add(name)) { continue; }
                if (used.Piece.Owner is null) { queue.Enqueue(used); continue; }
                shared.Add(name);
                if (!used.Visible && IsSmall(used)) { unit.Imported.Add(used); queue.Enqueue(used); }
            }
        }
    }

    private static bool IsSmall(Definition definition)
    {
        var text = definition.Piece.Text;
        return definition.Function
            ? text.Length < SmallLines * SmallLine && text.AsSpan().Count('\n') < SmallLines
            : text.Length < SmallConstant && text.Contains(" = constant ", StringComparison.Ordinal);
    }
}
