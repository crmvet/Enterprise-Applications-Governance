# The second MCP client check

The MCP endpoint is tested with two official MCP SDK clients over the standard Streamable HTTP transport: the C# SDK
client in the Azure adapter's tests (`adapters/azure/tests/Product.Azure.Tests/McpEndpointTests.cs`), and the
TypeScript SDK client here. Claude Code itself is not run in a check, because it needs a signed-in account.

No test can prove that the endpoint works with every MCP client. Both clients run the handshake, the tool list, whoami,
a read and a resource read; this TypeScript check also saves a draft stamped as an AI client's and is refused a
made-up approve tool.

## What it checks

`check.mjs` is one `node:test` script. It starts a local server itself, the same way a local run of the demo does,
but without the demo director:

- the Release build of `Product.Azure.Server`, in Development, on a free port on 127.0.0.1;
- a fresh SQLite store in a temporary folder, seeded with the fictional demo estate through the server's own `seed`
  command (`adapters/azure/seed/demo-binding.patch.json` and `demo-estate.json`);
- the development identity header `X-Product-Dev-Identity: priya`: Claude Code acting for Priya Castell, a fictional
  demo persona.

Then the TypeScript SDK client connects twice: once with the protocol version the SDK asks for by default, and once
asking for 2025-06-18. Each time it checks:

1. The handshake. The server answers a version the SDK supports: the one asked for when the server supports it, and
   its own otherwise, as the MCP specification says. The client then sends that version on every request.
2. `tools/list` as an AI client. `answer_approval` and `record_change_authorization` (each served only to a person in
   the web app; the change tool's step uses the record endpoint) are not listed, and no tool name starts with
   approve, accept, reject, authorize or activate.
3. `whoami`: the actor kind is `ai-client-for-person`.
4. `find_applications`: Inspection Scheduler is found.
5. `save_intake_draft`: the draft is stamped as an AI client's draft for the person.
6. A refused call: a made-up `approve_decision` tool answers the tool error `not_found`.
7. `resources/list` and `resources/read` of `configuration://in-force`.

The SDK client checks each structured content against its tool's output schema. The check also validates it itself,
as JSON Schema 2020-12 (the draft of the contracts in `mcp/contracts/`), with ajv.

At the end the server is stopped and the temporary folder is deleted. Nothing listens beyond 127.0.0.1, and nothing
needs a sign-in or a tenant.

## Run it

From `src/`, after the Azure adapter is built (`dotnet build Product.Azure.sln -c Release` in `adapters/azure/`):

```
cd tests/mcp-clients
npm ci --ignore-scripts
node --test check.mjs
```

`MCP_CLIENTS_CONFIGURATION` names another build configuration (default `Release`), and `MCP_CLIENTS_SERVER` the path of
another server DLL.

`node tools/ci.mjs` runs it as its `mcp-clients` check, after the `azure` check that builds the server, and
`--skip mcp-clients` leaves it out. The check first runs the package check on this folder
(`node ui/harness/scripts/check-packages.mjs --package tests/mcp-clients`): exact versions, the public npm registry
with sha512 hashes, and every package listed in `THIRD-PARTY.md`, section "Node: tests/mcp-clients only".

## The packages

The official MCP TypeScript SDK (`@modelcontextprotocol/sdk`, MIT) and ajv with ajv-formats (MIT), pinned exactly.
They were installed with `npm install --before=2026-11-13 --ignore-scripts` on 2026-11-27, so every package of the lock
file was at least two weeks old that day. They are test time only: nothing of this folder is in the server, the web
app or any build the product ships.
