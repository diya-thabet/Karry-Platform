---
title: "Developer tutorial: tools, CI and operations files"
area: architecture
tags: [tutorial, ci, github-actions, tools, deploy, observability]
source: ".github/workflows, tools, deploy on main (2026-12-11)"
status: draft
last_updated: 2026-12-11
---

# Tools, CI and operations files

> [Docs index](../README.md) › [09-docs](README.md)

## What runs when

```mermaid
flowchart LR
    pr["Pull request"] --> ci["ci.yml"]
    pr --> dc["docs.yml: links and anchors"]
    night["Every night"] --> n["nightly.yml"]
```

## Checks on a pull request (`ci.yml`)

| Check | Red usually means | Run it yourself |
|---|---|---|
| `tooling` | a workflow, script, generated file or translation is out of date | see below |
| `backend` | format, build, test, coverage or API file | [backend testing](backend/testing.md) |
| `architecture` | a project border is broken, or the module template is | [solution layout](backend/solution-layout.md) |
| `tenant-isolation` | a company could reach another, or a new endpoint is not covered | [tenancy](backend/tenancy.md) |
| `authorization` | a public or any-member endpoint is not reviewed | [permissions](backend/permissions.md) |
| `openapi-diff` | a breaking API change | [API contract](backend/api-contract.md) |
| `frontend` | lint, types, tests, catalogs, generated client, accessibility | [frontend testing](frontend/testing.md) |
| `local-stack` | the Docker services or the browser tests | [run locally](backend/run-locally.md) |
| `security` | a security scanner finding | [security testing](../05-quality/security-testing.md) |

## Inside the `tooling` check

| Step | Checks | Fix with |
|---|---|---|
| actionlint | the workflow files | correct the YAML |
| `tools/ci` unit tests | the CI scripts | `python3 -m unittest discover -s tools/ci -p 'test_*.py'` |
| `tools/ci/threat_traceability.py` | threats are linked to tests | the script's message |
| `tools/i18n/nko_from_latin.py --check` | the N'Ko catalog matches the Latin one | run it without `--check` |
| `deploy/observability/dashboards/generate.py --check` | dashboards match their code | run `generate.py` |
| `deploy/keycloak/generate_realm.py --check` | the sign-in realm matches its code | run `generate_realm.py` |

Some generated files are never edited by hand: the dashboards, the Keycloak realm, `nqo.json`, the API client.

## Nightly runs (`nightly.yml`)

| Job | Looks for |
|---|---|
| dependency audit | known vulnerabilities |
| stability | tests that fail only sometimes (run twice) |
| mutation | weak tests: code is changed on purpose and a test should fail |
| load | speed under load (k6) |
| offline | long offline use of the tablet |

## Folders of tools and operations

```mermaid
flowchart TB
    t["tools"] --> t1["ci: gates and merge guard"]
    t --> t2["docs: link checker"]
    t --> t3["e2e: run browser tests"]
    t --> t4["i18n: N'Ko generator"]
    t --> t5["new-module.sh and templates"]
    t --> t6["demo and ledger-verifier"]
    d["deploy"] --> d1["docker: local services"]
    d --> d2["database: roles and RLS exceptions"]
    d --> d3["keycloak: realm and login theme"]
    d --> d4["observability: dashboards and alerts"]
```

**An alert fired?** The rules are in `deploy/observability/alerts/karry-alerts.yaml` (with their tests beside them). The alert name usually points to a module, for example `KarrySyncGapOpen` (sync) or `KarryCountersignLagHigh` (signing).

Merging follows the project rules in the [engineering guidelines](../00-llm/llm_guidelines.md).
