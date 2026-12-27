# The rules, as tests

Each page here is about one topic, and the programs in it are tests: `chi check` has to find the mistakes that they
mark, on those lines, and no others. [`rules.chi`](../suite/src/rules.chi) reads them;
`./scripts/test.ps1 -Filter rules/` runs them.

A `chimera` block is a program. Its mistakes are in comments, at the end of the line where they are, or below it:

````markdown
```chimera
function main()
{
    var x := 1
    x = 2 // error CHI0002: `x` can't be changed because it was declared with `var`
    // help: declare it as `mut var x := 1` if it needs to change
}
```
````

- A program without an `error` comment has to be right. Its warnings are marked like errors, with `warning`.
- `help` is only checked where it's written, below its error.
- A message that ends in `…` can go on in any way, for one that the section has in full already.

Most programs on a page share something. A `chimera shared` block is code that goes around the programs of its section,
which take the place of its `...` line. One before the first section goes around those of the whole page, and around what
a section shares. A program with a `main` of its own doesn't get what its section shares.

- A `chimera each` block has a program in each paragraph.
- A `chimera whole` block is a program that shares nothing.
- A mistake in the shared code is marked in the program that has it, with `// shared error`. Warnings there don't matter.
