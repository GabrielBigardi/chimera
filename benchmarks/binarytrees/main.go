package main

import "fmt"

type node struct{ left, right *node }

func make2(depth int) *node {
	if depth == 0 {
		return &node{}
	}
	return &node{make2(depth - 1), make2(depth - 1)}
}

func check(tree *node) int {
	if tree.left != nil {
		return 1 + check(tree.left) + check(tree.right)
	}
	return 1
}

func main() {
	maxDepth := 18
	fmt.Printf("stretch tree of depth %d check: %d\n", maxDepth+1, check(make2(maxDepth+1)))
	longLived := make2(maxDepth)
	for depth := 4; depth <= maxDepth; depth += 2 {
		iterations := 1 << (maxDepth - depth + 4)
		total := 0
		for i := 0; i < iterations; i++ {
			total += check(make2(depth))
		}
		fmt.Printf("%d trees of depth %d check: %d\n", iterations, depth, total)
	}
	fmt.Printf("long lived tree of depth %d check: %d\n", maxDepth, check(longLived))
}
