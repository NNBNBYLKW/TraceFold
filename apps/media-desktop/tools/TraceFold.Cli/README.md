# TraceFold read-only CLI

This tool sends one explicit JSON protocol request to the currently enabled
TraceFold desktop Host over its local current-user named pipe. It does not
start, discover, or fall back to another Host and does not open a database.

Status: the targeted C# suite last passed 57/57 cases. Memory and same-process
pipe tests cover all four methods. An actual Release CLI external child against
an owned synthetic current-user pipe verified `processingJobs.get` Found with
the expected bounded facts and no private sentinels; the earlier owned import
roundtrip separately observed one-row and zero-row success. An isolated real desktop
positive exists for `context.get` and `softwareImports.recent`. Arbitrary
`search.query` on a real Host remains the user-facing item; the earlier helper
only queried two fixed words. Real Console Ctrl+C behavior and the desktop GUI
remain NotRun.

## Syntax

Pass the non-secret request object as one JSON argument. The 43-character
credential is read only from standard input and must end at EOF, optionally
after LF or CRLF.

```text
TraceFold.Cli.exe --request "<request-json-without-token>"
```

`context.get` request:

```json
{
  "version": 1,
  "requestId": "11111111-1111-1111-1111-111111111111",
  "method": "context.get",
  "instanceId": "22222222-2222-2222-2222-222222222222",
  "sessionId": "33333333-3333-3333-3333-333333333333",
  "spaceId": "44444444-4444-4444-4444-444444444444"
}
```

`search.query` additionally accepts `query` (zero to 256 UTF-16 code units)
and optional `limit` (1 to 100). The Host defaults an omitted limit to 20 and
returns its projection limit and truncation state in the protocol response.

`softwareImports.recent` accepts no `query` and only optional `limit` (1 to
20). Its success response contains stable import-result rows in four states
(`CommittedConfirmed`, `NonTerminal`, `Blocked`, `Unconfirmed`) plus
`hasMore`, `projectionLimit`, and `projectionTruncated`. Rows can include the
import operation ID, stable package/navigable-asset IDs, timestamps, stable
issue/error codes, and the currently registered software display name. They
never include source paths, SQL, raw exception text, or the credential.

`processingJobs.get` accepts exactly one nonempty `jobId` and no `query` or
`limit`:

```json
{
  "version": 1,
  "requestId": "11111111-1111-1111-1111-111111111111",
  "method": "processingJobs.get",
  "instanceId": "22222222-2222-2222-2222-222222222222",
  "sessionId": "33333333-3333-3333-3333-333333333333",
  "spaceId": "44444444-4444-4444-4444-444444444444",
  "jobId": "83afc0de-1111-4222-8333-abcdef123456"
}
```

The success response has status `Found` or `NotFound`. A found row exposes only
the same JobId, trusted state enum, nullable attempt, and nullable progress from
0 through 100. It cannot enumerate tasks and never returns internal step/error/
issue text, media names, paths, timestamps, output details, or raw exceptions.
The CLI rejects a found response whose JobId differs from the requested ID.

For backward compatibility, an old v1 client may send explicit
`"query":null,"limit":null` with `context.get`; the current Host accepts those
null members while still rejecting non-null business fields. Legacy
`context.get`, `search.query`, and error responses omit
`softwareImports` and `processingJob`, so strict old v1 readers continue to receive their exact
payload shape. `context.get` continues to advertise exactly `context.get` and
`search.query`; both newer methods are explicit extensions, not changes to
that fixed two-item capability array. A current process creates a new
short-lived grant when enabled; an old process token is not reused after
restart to gain this method.

Do not place `token` in argv, a path, an environment variable, a file, or a
log. The CLI injects the stdin credential only into the bounded wire request.
It rejects a credential echoed anywhere in a response. If the actual output
write/flush completes, standard output contains exactly one protocol JSON
response and no exception text. A failed or partial output can leave no JSON
or an incomplete JSON object; the CLI does not attempt a second response.

The optional human helper uses `ReadOnlyConnectionInfo.ps1` to parse the
single-line connection JSON copied by the user. The parser requires the exact
known field set, rejects duplicate/unknown/missing fields, validates the
instance-derived endpoint and exact two-capability order, checks the
43-character token format and expiry, and never includes the token in
`ToString()`. The helper receives it through masked interactive input and
passes only the token on the CLI child's stdin.

## Interactive keyword search

The package entry `Launch-ReadOnlyKeywordSearch.cmd` opens
`Invoke-ReadOnlySearch.ps1` with PowerShell 7. It validates the package
manifest, parser, CLI, and required dependencies before displaying the masked
connection prompt. The user pastes the one-line connection information once,
then enters any keyword repeatedly in the same terminal. Enter `:q` to finish.
Normal double-click uses `limit=20`. The optional
`Launch-ReadOnlyKeywordSearch.cmd -Limit N` accepts integers from 1 through 100
for this run. Values outside that range, fractions, and non-numeric values fail
with `p4.limit_range` before the connection prompt is read.

Each submission creates a fresh non-secret `search.query` request ID. The
connection token is never placed in argv, the request JSON, an environment
variable, a path, a result file, or a log; it is written only to the CLI
child's standard input. The helper does not read the clipboard or discover a
Host.

The terminal summary reports the five group counts, readable display names and
IDs, empty results, partial group failures, truncation/has-more state, and
stable errors such as `interop.revoked`. Query output remains in the current
terminal and is not persisted. The helper treats partial or truncated results
as incomplete and exits nonzero if any query reached one of those states. It
also prints the local per-group projection limit separately. A group
`hasMore=true` means the Host search itself observed additional matches, but
the protocol exposes neither their total nor a paging cursor. Raising the local
`limit` to 100 cannot exceed a Host search service configured with its default
20-result internal limit and must not be interpreted as paging.

`-VerifyOnly` and `-PrepareOnly` validate the complete package layout without
reading the console or contacting a Host. `-SelfTest` is the only mode that may
select a different CLI directory; it starts that CLI as a real external child
against an owned synthetic current-user pipe and covers hit, empty, Chinese
text, partial, truncation, revocation, requested `limit` in the wire request,
fresh request IDs, and credential absence from argv/output.

Exit codes are `0` for a successful context/search/import response, `1` for a
validated protocol error response, and `2` for a local CLI, credential,
transport, timeout, or response-safety failure.

The CLI resolves `tracefold-read-v1-<instanceId:N>` from the request instance
ID and uses a current-user-only asynchronous Windows named pipe. It follows
the Application `InteropWireCodec` and `InteropToken` limits and never rewrites
the Host's search groups, recent-import rows, error state, original
`HasMore`, or projection fields.

## Phase budgets

Budgets apply to their named phases; they are not an additive whole-process
deadline:

- stdin token: 10 seconds from `InteropToken`;
- pipe connect: 3 seconds from `InteropProtocol`;
- request write plus response read: one 10-second transport budget, including
  the connect sub-budget;
- each final JSON stdout write/flush attempt: one independent 2-second CLI
  output budget, linked to caller cancellation.

On an error path, the output budget starts even if the caller token is already
cancelled, so the CLI may still try to emit one stable JSON error. On a success
path it is linked to caller cancellation.

The output token is passed through the actual pending `WriteAsync` and
`FlushAsync` operations and the CLI awaits those same task completions. If a
cooperative write/flush observes the bounded token and terminates, the CLI
returns `2`. Reaching the timer alone does not prove an OS write that ignores
the token has reached a terminal state. The passing memory cases, including
the blocked-write/flush definitions, do not prove real Console standard-output
timing, disconnection, or Ctrl+C behavior.
