# HandlerGuard — Implementation Checklist

Legend: `[x]` done and verified by a real run · `[~]` partly done · `[ ]` not done

## Phase 0 — Environment & architecture
- [x] Inspect OS / SDKs (Ubuntu 24.04, 2 vCPU, 3.8 GB RAM; no .NET and Node 18 preinstalled)
- [x] Install .NET 10.0.405 SDK and Node 22 LTS under `~/opt` (no system changes, no sudo)
- [x] Verify Playwright Chromium + WebGL works headless
- [x] Create `~/projects/HandlerGuard` (separate from Scout project), git init
- [x] Architecture doc and checklist

## Phase 1 — Foundation
- [x] Solution + 4 backend projects, central package management, analyzers, warnings-as-errors
- [x] Health endpoint, SignalR hub, SQLite + EF migration applied at startup, env-based settings (`HANDLERGUARD_` prefix), ProblemDetails error handling
- [x] Vite React TS frontend (strict TS, ESLint, Prettier, Vitest), REST client + SignalR client with reconnect, connection indicator
- [x] Integration tests (health, JSON 404, hub greeting, migration) + frontend hub/health tests
- [x] Verified live: backend serves built frontend; browser shows "Live" and backend health

## Phase 2 — Simulation engine
- [ ] State machine + invalid transition tests
- [ ] Cycle program, devices, telemetry, alarms, events
- [ ] Determinism tests

## Phase 3 — Faults
- [ ] VacuumLeak, AxisDrift, VisionTimeout + normal scenario
- [ ] Inject/clear API and tests per fault

## Phase 4 — 3D digital twin
- [ ] Machine scene, arm, tray, stage, socket, gate, bins, devices
- [ ] Status colouring, camera focus, orbit controls
- [ ] SignalR-driven, screenshot-verified per state

## Phase 5 — Dashboard
- [ ] Telemetry, alarms, operator, charts, connection/loading/empty/error states

## Phase 6 — AI diagnostic agent
- [ ] 8 tools, rule engine, deterministic agent, Semantic Kernel narrative, grounding check
- [ ] Agent progress UI

## Phase 7 — Recovery workflow
- [ ] Proposal / approve / reject / execute / failure handling, allowlist

## Phase 8 — Persistence & audit
- [ ] EF Core entities, history view, restart persistence test

## Phase 9 — Testing & evaluation
- [ ] Backend, frontend, Playwright suites
- [ ] ≥30 scenario evaluation with real recorded results

## Phase 10 — Final QA
- [ ] Clean-start run, console/backend log review

## Phase 11 — Docs & demo
- [ ] README, screenshots, demo script, PowerShell launch scripts
