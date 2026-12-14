package main

import (
	"fmt"
	"strconv"
)

func main() {
	seed := uint64(42)
	counts := map[string]int{}
	for i := 0; i < 1000000; i++ {
		seed = seed*6364136223846793005 + 1442695040888963407
		counts["word"+strconv.FormatUint((seed>>33)%5000, 10)]++
	}
	best, most := "", 0
	for word, count := range counts {
		if count > most || count == most && word < best {
			best, most = word, count
		}
	}
	fmt.Printf("%d words, the most common is %s (%d times)\n", len(counts), best, most)
}
