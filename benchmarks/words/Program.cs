ulong seed = 42;
var counts = new Dictionary<string, int>();
for (var i = 0; i < 1_000_000; i++)
{
    seed = seed * 6364136223846793005UL + 1442695040888963407UL;
    var word = $"word{(seed >> 33) % 5000}";
    counts[word] = counts.GetValueOrDefault(word) + 1;
}
var best = ""; var most = 0;
foreach (var (word, count) in counts)
{
    if (count > most || count == most && string.CompareOrdinal(word, best) < 0) { best = word; most = count; }
}
Console.WriteLine($"{counts.Count} words, the most common is {best} ({most} times)");
