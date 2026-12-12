# Building the documentation

This site is generated with [docfx](https://dotnet.github.io/docfx/) from two sources:

| Source | Where | Becomes |
| --- | --- | --- |
| XML documentation comments | `src/**/*.cs` | the [API reference](../api/index.md) |
| Markdown | `docs/articles`, `docs/wiki`, `docs/namespaces` | the guide, the codec pages and the namespace overviews |

## Build and preview

```bash
./make.sh docs          # or: make docs, ./make.ps1 docs
```

The site is written to `docs/_site`. To preview it with live reload:

```bash
./make.sh docs --serve
```

Then open <http://localhost:8080>.

## Writing documentation comments

Every public type and member must have a documentation comment: the libraries build with `GenerateDocumentationFile`, and CI treats a
missing comment (CS1591) as an error. Conventions:

- Start with a `<summary>` in the present tense: *"Decodes…", "True when…"*.
- Describe every parameter (`<param>`), the result (`<returns>`) and each exception the member really throws (`<exception>`).
- Interface implementations use `<inheritdoc />`.
- Main entry points carry an `<example>` with a `<code language="csharp">` block.

## The wiki

The codec pages in `docs/wiki` are also published as the GitHub wiki. After changing them, run:

```bash
scripts/publish-wiki.sh
```

It copies the pages into a clone of the wiki repository, rewrites the links for GitHub (`Page.md` → `Page`) and builds `_Sidebar.md`
from `docs/wiki/toc.yml`; it shows the diff and asks before pushing. GitHub creates the wiki repository only when its first page is
saved in the web interface, so do that once before the first run.
