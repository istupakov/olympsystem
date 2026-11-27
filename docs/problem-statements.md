# Markdown problem statements

## Authoring a problem

Place one UTF-8 file named `statement.md` beside `problem.json`. Each document contains one language, including its title. Russian is supported. Markdown, including embedded image data, is limited to 10 MiB in UTF-8.

```markdown
# Двоичная строка

Дана строка $s$ длины $n$, состоящая из символов `0` и `1`.
Определите, встречается ли в ней хотя бы одна единица.

## Формат входных данных

В единственной строке записана строка $s$, где $1 \le n \le 10^5$.

## Формат выходных данных

Выведите `YES`, если в строке есть хотя бы одна единица, и `NO` иначе.
```

Use one plain-text level-one heading for the title, followed by the description and the two level-two headings shown above, in order. Optional `## Пояснения к примерам` and `## Примечание` sections follow, in that order. The title contains only the name. The contest supplies the number, time and memory limits and public test examples. The statement title takes precedence over the JSON name.

## Text and mathematics

Use paragraphs, ordered and unordered lists, emphasis, strong emphasis, inline literals and fenced blocks of literal text. Separate paragraphs with a blank line. Use ordinary Russian punctuation in prose. Embedded HTML is not supported.

In prose, recognized straight quotation marks become English typographic quotes, `<<text>>` becomes «text», `...` becomes …, and `--`/`---` become en/em dashes. Unrecognized straight quotes or `<<`/`>>` produce source-line diagnostics; use explicit typographic quotes such as «…», “…” or ‘…’ instead. A straight apostrophe is allowed between letters or digits. Code, mathematics and the saved Markdown retain their original characters.

Enclose variables and whole mathematical expressions in dollar signs, including single variables in running text. Use `$a_{i+1}$` for subscripts, `$10^{18}$` for powers, `$n \times m$` for dimensions, `$\min(a,b)$` for named functions and `$50\,000$` for a grouped number. For display mathematics put `$$` on separate lines around the expression. The supported notation includes comparisons, fractions, roots, sums, delimiters and cases. Common Unicode signs such as ≤, ≥, ≠, × and … have their mathematical equivalents inside formulas. Cyrillic is supported only inside `\text{…}`. Unsupported constructs produce source-line diagnostics during import.

## Tables

Use pipe tables with a header and a separator row. Column separators `---` or `:---`, `:---:` and `---:` select left, center and right alignment. Cells support text, emphasis, strong emphasis, inline literals and inline mathematics. Merged cells, images and block content inside cells are not supported.

Keep tables narrow enough for the printed page. PDF export sizes columns to their content without automatic line wrapping.

## Images

Use `![Description](image.png)` with a plain-text description and an optional title. Place PNG/JPEG files in the problem directory or its subdirectories. Parent paths and external URLs are not supported. Each image is limited to 5 MiB, 10,000 pixels per side and 25 million pixels in total.

## Literal values in Russian prose

Enclose the exact value in Markdown backticks. The renderer supplies the surrounding quotation marks and sets the value in monospace.

| Markdown source | Appearance in the statement |
| --- | --- |
| `` `0` `` | ‘`0`’ |
| `` `#` `` | ‘`#`’ |
| `` `YES` `` | «`YES`» |
| `` `-1 3` `` | «`-1 3`» |

A single character takes single quotation marks. Two or more take guillemets. Preserve the characters inside the literal, including any quote that belongs to the value. Use `$-1$` for a mathematical quantity and backticks for an exact output token. Fenced blocks and public test examples preserve literal lines without added quotation marks.

## Printable statements

See [TeX archive format and compilation](contest-export.md#printable-statements).
