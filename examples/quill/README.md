# Quill

A static site generator written in Chimera: it turns a folder of Markdown files into a website,
with a page per file, navigation, a list of each page's sections, highlighted Chimera code, and
a check that every link leads somewhere.

```powershell
chi run -- build ../../docs -o site      # writes the site into site/
chi run -- check ../../docs              # reports links that lead nowhere
chi run -- serve ../../docs              # serves it at http://localhost:8000
```

`serve` builds each page again when it's asked for, so edits show when the browser reloads. Run
without a command, Quill builds a small sample site, shows what came out, and removes it again,
which is what the test suite checks.

## What it does

- Every `.md` file becomes an `.html` file at the same place, and `README.md` or `index.md`
  becomes `index.html`. Other files, such as images, are copied as they are.
- Links between Markdown files are rewritten to the HTML pages, and `check` reports links to
  files that aren't in the site and to sections a page doesn't have.
- The home page's links decide the navigation's order, so a hand-written index, such as
  [`docs/README.md`](../../docs/README.md), also lays out the site.
- Pages are single HTML files with their style inside, light or dark as the reader's system
  prefers.

## How it's built

| Module | |
|---|---|
| [`markdown`](src/markdown.chi) | a Markdown parser: headings with ids, paragraphs, emphasis, code spans and fenced code, links, images, quotes, nested lists, GitHub tables and rules, written as HTML |
| [`highlight`](src/highlight.chi) | colors for Chimera code: keywords, types, strings with interpolation, comments, numbers and attributes |
| [`site`](src/site.chi) | reading a folder, building pages, navigation, link rewriting and checking |
| [`layout`](src/layout.chi) | the HTML page around the content, with its style |
| [`main`](src/main.chi) | the commands, the preview server and the sample |

Quill was written to try Chimera on a larger program than the other examples, and the rough
edges it found were fixed in the language and its library: calling a function stored in a field,
several `_` parameters, `from` as a name, character classes, ranges as lists, `findIndex`,
`flatten`, and readable messages for the standard library's errors.
