#include <stdio.h>

int main(void)
{
    enum { n = 10 };
    int permutation[n], count[n], flipped[n];
    for (int i = 0; i < n; i++) { permutation[i] = i; count[i] = i; flipped[i] = i; }
    int maxFlips = 0, checksum = 0, sign = 1;
    for (;;)
    {
        if (permutation[0] != 0)
        {
            for (int i = 0; i < n; i++) { flipped[i] = permutation[i]; }
            int flips = 0;
            for (int first = flipped[0]; first != 0; first = flipped[0])
            {
                for (int low = 0, high = first; low < high; low++, high--) { int swap = flipped[low]; flipped[low] = flipped[high]; flipped[high] = swap; }
                flips++;
            }
            if (flips > maxFlips) { maxFlips = flips; }
            checksum += sign * flips;
        }
        if (sign == 1) { int swap = permutation[0]; permutation[0] = permutation[1]; permutation[1] = swap; sign = -1; }
        else
        {
            int swap = permutation[1]; permutation[1] = permutation[2]; permutation[2] = swap; sign = 1;
            int r = 2;
            for (; r < n; r++)
            {
                if (count[r] != 0) { break; }
                count[r] = r;
                int first = permutation[0];
                for (int i = 0; i < r; i++) { permutation[i] = permutation[i + 1]; }
                permutation[r] = first;
            }
            if (r == n) { printf("%d\nPfannkuchen(%d) = %d\n", checksum, n, maxFlips); return 0; }
            count[r]--;
        }
    }
}
