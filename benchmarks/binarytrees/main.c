#include <stdio.h>
#include <stdlib.h>

typedef struct node { struct node *left, *right; } node;

static node *make(int depth)
{
    node *result = malloc(sizeof *result);
    result->left = depth == 0 ? NULL : make(depth - 1);
    result->right = depth == 0 ? NULL : make(depth - 1);
    return result;
}

static long check(const node *tree) { return tree->left ? 1 + check(tree->left) + check(tree->right) : 1; }

static void release(node *tree)
{
    if (tree->left) { release(tree->left); release(tree->right); }
    free(tree);
}

int main(void)
{
    int maxDepth = 18;
    node *stretch = make(maxDepth + 1);
    printf("stretch tree of depth %d check: %ld\n", maxDepth + 1, check(stretch));
    release(stretch);
    node *longLived = make(maxDepth);
    for (int depth = 4; depth <= maxDepth; depth += 2)
    {
        long iterations = 1L << (maxDepth - depth + 4), total = 0;
        for (long i = 0; i < iterations; i++) { node *tree = make(depth); total += check(tree); release(tree); }
        printf("%ld trees of depth %d check: %ld\n", iterations, depth, total);
    }
    printf("long lived tree of depth %d check: %ld\n", maxDepth, check(longLived));
    release(longLived);
    return 0;
}
