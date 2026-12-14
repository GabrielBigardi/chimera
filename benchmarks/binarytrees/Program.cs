var maxDepth = 18;
Console.WriteLine($"stretch tree of depth {maxDepth + 1} check: {Node.Check(Node.Make(maxDepth + 1))}");
var longLived = Node.Make(maxDepth);
for (var depth = 4; depth <= maxDepth; depth += 2)
{
    var iterations = 1 << (maxDepth - depth + 4);
    long total = 0;
    for (var i = 0; i < iterations; i++) { total += Node.Check(Node.Make(depth)); }
    Console.WriteLine($"{iterations} trees of depth {depth} check: {total}");
}
Console.WriteLine($"long lived tree of depth {maxDepth} check: {Node.Check(longLived)}");

sealed class Node
{
    public Node? Left, Right;
    public static Node Make(int depth) => depth == 0 ? new Node() : new Node { Left = Make(depth - 1), Right = Make(depth - 1) };
    public static long Check(Node tree) => tree.Left is null ? 1 : 1 + Check(tree.Left) + Check(tree.Right!);
}
