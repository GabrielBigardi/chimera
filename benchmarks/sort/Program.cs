ulong seed = 7;
var numbers = new List<long>();
for (var i = 0; i < 3_000_000; i++) { seed = seed * 6364136223846793005UL + 1442695040888963407UL; numbers.Add((long)(seed >> 33)); }
var sorted = new List<long>(numbers);
sorted.Sort();
long checksum = 0;
for (var i = 0; i < sorted.Count; i += 1000) { checksum += sorted[i]; }
Console.WriteLine($"{sorted.Count} sorted, checksum {checksum}");
