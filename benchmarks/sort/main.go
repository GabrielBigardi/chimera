package main

import (
	"fmt"
	"slices"
)

func main() {
	seed := uint64(7)
	numbers := make([]int64, 0)
	for i := 0; i < 3000000; i++ {
		seed = seed*6364136223846793005 + 1442695040888963407
		numbers = append(numbers, int64(seed>>33))
	}
	sorted := slices.Clone(numbers)
	slices.Sort(sorted)
	checksum := int64(0)
	for i := 0; i < len(sorted); i += 1000 {
		checksum += sorted[i]
	}
	fmt.Printf("%d sorted, checksum %d\n", len(sorted), checksum)
}
