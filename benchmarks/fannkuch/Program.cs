const int N = 10;
var permutation = new int[N]; var count = new int[N]; var flipped = new int[N];
for (var i = 0; i < N; i++) { permutation[i] = i; count[i] = i; flipped[i] = i; }
int maxFlips = 0, checksum = 0, sign = 1;
while (true)
{
    if (permutation[0] != 0)
    {
        Array.Copy(permutation, flipped, N);
        var flips = 0;
        for (var first = flipped[0]; first != 0; first = flipped[0])
        {
            for (int low = 0, high = first; low < high; low++, high--) { (flipped[low], flipped[high]) = (flipped[high], flipped[low]); }
            flips++;
        }
        maxFlips = Math.Max(maxFlips, flips);
        checksum += sign * flips;
    }
    if (sign == 1) { (permutation[0], permutation[1]) = (permutation[1], permutation[0]); sign = -1; }
    else
    {
        (permutation[1], permutation[2]) = (permutation[2], permutation[1]); sign = 1;
        var r = 2;
        for (; r < N; r++)
        {
            if (count[r] != 0) { break; }
            count[r] = r;
            var first = permutation[0];
            for (var i = 0; i < r; i++) { permutation[i] = permutation[i + 1]; }
            permutation[r] = first;
        }
        if (r == N) { Console.WriteLine($"{checksum}\nPfannkuchen({N}) = {maxFlips}"); return; }
        count[r]--;
    }
}
