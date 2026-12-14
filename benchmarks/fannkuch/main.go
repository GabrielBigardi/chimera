package main

import "fmt"

func main() {
	const n = 10
	var permutation, count, flipped [n]int
	for i := 0; i < n; i++ {
		permutation[i], count[i], flipped[i] = i, i, i
	}
	maxFlips, checksum, sign := 0, 0, 1
	for {
		if permutation[0] != 0 {
			flipped = permutation
			flips := 0
			for first := flipped[0]; first != 0; first = flipped[0] {
				for low, high := 0, first; low < high; low, high = low+1, high-1 {
					flipped[low], flipped[high] = flipped[high], flipped[low]
				}
				flips++
			}
			if flips > maxFlips {
				maxFlips = flips
			}
			checksum += sign * flips
		}
		if sign == 1 {
			permutation[0], permutation[1] = permutation[1], permutation[0]
			sign = -1
		} else {
			permutation[1], permutation[2] = permutation[2], permutation[1]
			sign = 1
			r := 2
			for ; r < n; r++ {
				if count[r] != 0 {
					break
				}
				count[r] = r
				first := permutation[0]
				for i := 0; i < r; i++ {
					permutation[i] = permutation[i+1]
				}
				permutation[r] = first
			}
			if r == n {
				fmt.Printf("%d\nPfannkuchen(%d) = %d\n", checksum, n, maxFlips)
				return
			}
			count[r]--
		}
	}
}
