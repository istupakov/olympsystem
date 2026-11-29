# Trial-run API

The API runs supplied source code without creating submissions or saving results.
See [access rules](access-control.md) and [key configuration](deployment.md).

Send `Authorization: Bearer <key>` on every request. Successful responses are JSON.
The API accepts only source code, not saved submission IDs or uploaded
tests. Source must contain 10 to 32768 characters, as in the staff trial run.

## Compilers

`GET /api/compilers` returns active database compilers with a connected matching
Runner that has passed self-tests. Each item contains `id`, `name` and
`sourceExtension`. The list may be empty. A Runner can disconnect after listing.

## Solution runs

`POST /api/problems/{id}/run` accepts:

```json
{
  "compilerId": 1,
  "source": "int main() { return 0; }"
}
```

The run uses all active saved tests in test-number order, including closed tests,
the task's checker and memory limit, and its time limit (the slow limit for
compiler configurations that require it). It checks all tests. Hidden, inactive
and archived tasks are available. Inactive tests are excluded.

The response contains `tests` (test numbers), `timeLimitSeconds`,
`memoryLimitMiB`, and `result` with:

- `statusCode`: the existing judging code (`2` for accepted, `-1` for compilation
  error, `-10` for internal error; negative codes encode the first failing test:
  `-1000-n` for wrong answer, `-2000-n` for time limit, `-3000-n` for runtime error,
  `-4000-n` for presentation error, `-5000-n` for idleness, `-6000-n` for memory).
- `log`: compilation and per-test diagnostics.
- `score` and `testResults`: scoring results when tests have scores;
  `testResults` contains semicolon-separated scores or verdict names, in test order.
- `maxUserTime`, `maxTotalTime`: durations in .NET `TimeSpan` string format;
  `maxMemory`: bytes; `slowestTest`: test number. These may be null.

## Validator runs

`POST /api/problems/{id}/validate` accepts the same request body. The compiler must
be C++; an unsuitable compiler returns an error. `testlib.h` is supplied by Runner.
All active saved test inputs are checked; expected outputs are not used.

The response contains `compiled`, `log`, and `tests`, whose items contain
`number` and `isValid`. Compilation failures and rejected inputs are run results,
not HTTP errors.

## Completion and errors

Each request waits for its result. Disconnecting the HTTP request cancels the run.

HTTP errors: `400` for invalid requests, inactive or
unsuitable compilers or missing active tests; `401` for a missing or incorrect API
key; `404` for an unknown task; `503` for unavailable Runner;
`500` for unexpected server errors. Validation and Runner availability error
details use `application/problem+json`. Other errors may have an HTML or empty
body; clients must check the status code and content type before reading it.
A completed run returns `200`, including compilation errors and failed tests.
