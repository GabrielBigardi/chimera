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

The pages in [`messages`](messages) have a heading for each message that `chi` gives, and the programs that get it.
Those that were written to compare `chi` with its first version, in C#, have the answers of that one.

Most programs on a page share something. A `chimera shared` block is code that goes around the programs of its section,
which take the place of its `...` line. One before the first section goes around those of the whole page, and around what
a section shares. A program with a `main` of its own doesn't get what its section shares,
and one without any gets an empty one. What all pages of a folder share is in its `shared.md`.

- A `chimera each` block has a program in each paragraph.
- A `chimera in main` block does too, and each is what `main` does.
- A `chimera whole` block is a program that shares nothing.
- A `chimera file other.chi` block is another file of the programs after it in its section, or of the whole page when it's
  before the first section. Its mistakes are marked in it.
- A mistake in the shared code is marked in the program that has it, with `// shared error`. Warnings there don't matter.
