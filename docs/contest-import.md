# Import problems into a contest

Import problems from a ZIP into an existing contest. One ZIP can contain new and existing problems. Each problem is saved in a separate transaction. See [import permissions](access-control.md#10-jury-administration-and-service-accounts).

Include an optional UTF-8 `statement.md` beside `problem.json`, using the [Markdown statement format](problem-statements.md).

## Prepare the ZIP

Put one directory per problem at the root of the ZIP. A single-contest [export](contest-export.md) is also accepted with its `abbr` directory and `contest.json`. If present, the contest ID in `contest.json` must match the selected contest.

```text
problem01/
  problem.json
  statement.md
  validator.cpp
  tests/
    input001.txt
    output001.txt
    input002.txt
    output002.txt
  solutions/
    reference.cpp
    reference.py
```

Problem parameters, Markdown statements, tests, `validator.cpp`, and files under `solutions/` are used. Other exported files can remain in the ZIP. Write `problem.json` in UTF-8.

```json
{
  "id": 417,
  "number": 1,
  "name": "Sum",
  "timeLimit": 1,
  "slowTimeLimit": 2,
  "memoryLimit": 256,
  "checkerId": 4,
  "isActive": true,
  "openTestCount": 1,
  "scores": { "1": 0, "2": 100 }
}
```

- Include `id` to update that problem in the selected contest. An unknown ID or an ID from another contest is an error. Omit `id` to create a problem and let the database assign its ID.
- `number` is a nonnegative integer. Duplicate numbers produce a warning without blocking import; full and simplified exports require unique numbers. New problems require a number and an effective name. A valid Markdown title supplies the name and takes precedence over JSON, including on updates that retain the saved Markdown. Supplied JSON names are compared after trimming outer whitespace, with case and punctuation significant; mismatches are warnings. Omitted problem parameters keep their current values.
- `timeLimit` and `slowTimeLimit` are in seconds. `memoryLimit` is in MiB. `checkerId` must refer to a supported checker. New problems default to 1 second, the regular time limit for `slowTimeLimit`, 256 MiB, checker 4, and `isActive: true`.

## Import tests

Unless `testsComplete` is `false`, a nonempty `tests/` replaces the complete test set. A missing or empty directory preserves stored tests; an explicit `openTestCount` can change their open flags. New problems without tests are created inactive. Only inactive problems can have an empty test set.

With `testsComplete: false`, supplied pairs must match stored tests by number, input and output, ignoring line-ending differences. A mismatch blocks that problem. The complete stored test set is retained; `openTestCount` is independent of the supplied subset. Partial archives cannot create problems.

Each test has an `inputN.txt` and an `outputN.txt` with the same test number. Use numbers from 1 through 999. Leading zeros and gaps are allowed. Reject duplicate test numbers and missing partners. Replacement-set metadata must refer to supplied tests.

Replacement input and output are normalized before validation, solution runs, and saving. Line endings use CRLF by default; LF can be specified for the whole import. An optional `testNormalization` object in `problem.json` configures each problem:

```json
"testNormalization": {
  "lineEndings": "crlf",
  "finalNewline": true,
  "trimFinalEmptyLines": true,
  "trimTrailingSpaces": true,
  "collapseSpaces": true,
  "removeTabs": false
}
```

All Boolean options default to `false`. `lineEndings` accepts `crlf` or `lf` and overrides the import-wide choice; omission uses that choice. Without `testNormalization`, only line endings change. Single-contest import normalizes replacement test sets only.

- `removeTabs` deletes all tab bytes, including between words or numbers.
- `trimTrailingSpaces` removes ordinary spaces at every line end; `collapseSpaces` reduces consecutive ordinary spaces to one, including at line starts.
- `trimFinalEmptyLines` removes extra empty lines at the file end, retaining one final newline. Lines containing spaces become empty only if `trimTrailingSpaces` is also enabled.
- `finalNewline` adds a missing final newline, including to an empty file.

CRLF, LF and CR define line boundaries before cleanup. Cleanup preserves these boundaries except for trimming final empty lines; the result uses the selected line endings. Other bytes are preserved.

Changing the line-ending choice discards validation and solution results for supplied tests. The validator retains its platform's line-ending requirements.

- `openTestCount` opens the first N tests in test-number order and closes the rest. It must be between 0 and the resulting number of tests; active problems require at least 1. If omitted, retained tests keep their open flags; a replacement set uses the previous open count, or 1 for a new problem.
- `scores` maps test numbers to nonnegative scores. An omitted score is unset. Use an explicit `0` for a zero-point test.
- `inactiveTests` lists disabled test numbers. Other tests are active.
- `testComments` maps test numbers to comments.

`openTests` is not supported. Use `openTestCount` with open tests first in test-number order.

## Validation and saving

Validators and solutions run only on explicit request. Preparing an import, changing its settings and saving do not start runs. New or changed archive solutions are selected for saving by default and can be excluded individually.

- Compilers for solutions and validators must be active database records. Each run requires an available Runner matching the compiler; unavailable compilers produce an error.
- If supplied, `validator.cpp` checks test inputs using a selected C++ compiler; `testlib.h` is available. Failure on an active test or an unavailable Runner blocks saving; failure on an inactive test is a warning. A missing validator or compilation failure is a warning.
- Selected files from `solutions/` run on active tests using the resulting checker, time limits, and selected compiler. Results are informational.
- Retained reference solutions require current results when tests or judging parameters change; new references require current results on the effective active tests. Verdicts need not be accepted, but each solution must produce a result. Matching filenames replace a reference when its code or compiler differs; the previous submission and history are retained. A supplied validator checks the effective tests; a saved validator is checked when tests change.
- Within one import, completed results are reused while their inputs remain unchanged. Changing a time limit invalidates runs using that limit; changing line-ending normalization invalidates results for supplied tests. Failed Runner requests are retried; a forced run bypasses reuse.
- For an existing problem, the validator can be saved separately after compilation and a complete check against the stored test inputs. Rejected tests require confirmation; archive tests, parameters, and other solutions are not saved. Replacing a validator retains the previous submission and history. Normal problem import still rejects validation failures on active tests.

An omitted statement, validator or solution set preserves stored data. An empty or invalid supplied Markdown statement is an error for that problem, with source-line diagnostics. Missing statements are allowed in drafts. Statement-only updates retain tests, submissions, references and checking history.

An existing problem with identical resulting parameters, statement and tests, and no selected new references or validator to save, is a no-op: it does not replace tests or add checking history.

An updated problem keeps its ID and submissions. Concurrent changes to the stored problem invalidate the prepared import. Problems absent from the ZIP are kept.

Rejudging and publishing a replacement test ZIP are separate operations.

## Bulk material import

Use one directory per existing contest with its `contest.json`. Contests, problems and participants are matched by database ID. The import updates contest names, descriptions, Markdown statements, problem names from statement titles, saved standings, and participant names, statuses and roster names.

Missing files or fields preserve saved data. Empty text files clear descriptions or statements, or delete saved standings; empty participant lists delete nobody. Roster members match by position; their count and any supplied account bindings must match the saved roster.

Bulk material import updates open test flags from problem manifests matched by ID. `openTests` specifies the complete list of open test numbers and takes precedence over `openTestCount`; otherwise, the count rules above apply. Listed numbers must exist and must not repeat. Active problems require at least one open test. Omitting both fields preserves flags. Invalid settings block that contest.

Explicit positive `timeLimit`, `slowTimeLimit` and `memoryLimit` values update limits; omitted values are retained. Supplied test pairs update the exact input/output bytes only for tests that are open after applying the manifest. Tests are matched by number and must already exist; missing pairs and duplicate or unknown numbers block that contest. Omitted tests, test IDs, activity, scores, comments and judging history are retained.

An optional positive `checkerId` selects an existing supported checker; omission retains the current checker. Invalid or unsupported IDs block that contest.

An explicit `testNormalization` applies to all resulting inputs and outputs of that problem, including closed and inactive tests, even when no test files are supplied. Bulk normalization defaults to CRLF when `lineEndings` is omitted.

Each contest is saved atomically; concurrent changes invalidate its preview. Import does not rejudge submissions or change saved statement PDFs and test ZIPs.

## Test format check

The read-only check includes hidden contests, inactive problems, and closed and inactive tests. It compares each input and output with CRLF normalization and all cleanup options enabled, and groups findings by contest, problem, input/output and issue. Bytes outside `0x20`–`0x7E`, CR and LF are also reported, without decoding or changing their encoding. Findings may be intentional test content.
