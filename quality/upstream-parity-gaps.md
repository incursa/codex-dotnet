# Upstream Parity Review

Status: updates found after the latest Python and TypeScript upstream comparison.

## Current Read

- Upstream repo: `/home/runner/work/codex-dotnet/codex-dotnet/.upstream/openai-codex`
- Reviewed baseline commit: `86a54b051c08f34f373c507ae16a91915ab08700`
- Upstream head commit: `f8cc658d4616a071489aa0d2d67a04b57cb20412`
- The Python SDK is the primary source of truth for this comparison.
- The TypeScript SDK is still checked because both SDKs live in the same upstream monorepo.

## Compared Paths

### Python SDK

- Tracked path: `sdk/python`
- Baseline commit: `86a54b051c08f34f373c507ae16a91915ab08700`
- Latest commit range: `86a54b051c08f34f373c507ae16a91915ab08700..f8cc658d4616a071489aa0d2d67a04b57cb20412`
- Commit count: 140
- Changed file count: 28

#### Commit Lines

- e527da4f10 Expose the installed package path in plugin summaries (#70617)
- 69820490a3 Track model list changes and prevent stale cache loads after denial (#70606)
- e8e42f9798 Type-check the Python SDK with `ty` and handle malformed RPC error codes (#70377)
- ad64a55028 Support Pydantic structured output in the Python SDK (#70259)
- d04ee3945c Support the voice backend observer for local Live calls (#69889)
- 37c4a20980 Expose the browser network sandbox bypass policy in config requirements (#69839)
- fe973433d0 Expose image references in turn metadata (#69723)
- 4571277d04 Preserve image paths across environments in thread history (#69103)
- c808e37566 Expose environment URIs for file changes and rename destinations (#69076)
- 4e9173162c Show dismissible gateway organization announcements in the TUI (#68916)
- 03c1097db4 Support custom OTLP resource attributes in Codex config (#68881)
- 8751fb7bf2 Capture the file environment for each agent message (#68845)
- ... (128 more)

#### Changed Files

- sdk/python/BUILD.bazel
- sdk/python/README.md
- sdk/python/docs/api-reference.md
- sdk/python/examples/17_structured_output/async.py
- sdk/python/examples/17_structured_output/sync.py
- sdk/python/examples/README.md
- sdk/python/pyproject.toml
- sdk/python/scripts/update_sdk_artifacts.py
- sdk/python/src/openai_codex/__init__.py
- sdk/python/src/openai_codex/_goal.py
- sdk/python/src/openai_codex/_message_router.py
- sdk/python/src/openai_codex/_output.py
- ... (16 more)

### TypeScript SDK

- Tracked path: `sdk/typescript`
- Baseline commit: `86a54b051c08f34f373c507ae16a91915ab08700`
- Latest commit range: `86a54b051c08f34f373c507ae16a91915ab08700..f8cc658d4616a071489aa0d2d67a04b57cb20412`
- Commit count: 17
- Changed file count: 46

#### Commit Lines

- 52baeae2e1 Add experimental function tools to the TypeScript SDK (#70272)
- be9cc5f43a Switch the TypeScript SDK from `codex exec` to `codex app-server` (#70271)
- 2200e59b48 Add app-server launch and request helpers to the TypeScript SDK (#70270)
- ed0e50581f Add TypeScript SDK adapters for app-server events and goal continuations (#70268)
- c808e37566 Expose environment URIs for file changes and rename destinations (#69076)
- fb14bc4c0c Show live progress for MCP tool calls backed by tasks (#68972)
- c601c90deb Prefer `--effort` in the TypeScript SDK when the CLI supports it (#68690)
- a31737e7b6 Keep resume thread IDs positional in the TypeScript SDK (#68285)
- 3192d64f37 Keep codex exec running across active goal turns (#66928)
- 5a580e67d9 Report more tool and sub-agent activity in `codex exec --json` (#66906)
- 97c6e6c4d2 Make TypeScript SDK declarations independent of the MCP SDK (#66263)
- 42252e2da9 Fix duplicate IDs in exec web search events (#66216)
- ... (5 more)

#### Changed Files

- sdk/typescript/.oxlintrc.json
- sdk/typescript/README.md
- sdk/typescript/eslint.config.js
- sdk/typescript/jest.config.cjs
- sdk/typescript/package.json
- sdk/typescript/samples/basic_streaming.ts
- sdk/typescript/samples/structured_output.ts
- sdk/typescript/samples/structured_output_zod.ts
- sdk/typescript/src/appServer.ts
- sdk/typescript/src/appServerAuth.ts
- sdk/typescript/src/appServerEvents.ts
- sdk/typescript/src/appServerGoals.ts
- ... (34 more)

## Next Steps

- Review the Python SDK diff first.
- Apply the matching .NET changes in `src/Incursa.OpenAI.Codex` and `tests/Incursa.OpenAI.Codex.Tests`.
- Refresh `quality/upstream-parity.json` after the .NET implementation is updated.
- Re-run this review once the local branch has caught up.

