# IrisAura — Handover

State of the project on 2026-11-29, for the owner and whoever continues the work (BLUEPRINT §10 Phase 10). Evidence
for every line is in [PROGRESS.md](PROGRESS.md); open items are in [KNOWN_ISSUES.md](KNOWN_ISSUES.md).

## Phases

| Phase | Result | Evidence |
|---|---|---|
| 0A Repository, build, brand | ✅ | ADR 0001–0003 |
| 0B Pre-logon camera feasibility | **Outcome (B)**: capture in the user session only; custom sign-in track stopped | ADR 0011, PHASE_0B_CAMERA_REPORT.md |
| 0C Credential provider spike | Not needed (stopped by 0B) | ADR 0011 |
| 1–5 Island shell, engine, media, providers, panel, SDK | ✅ built and tested; performance budgets missed on a busy machine | ADR 0004–0009 |
| Release 1 Island MSI, signing, update verification | ✅ development-signed; production signing pending | ADR 0010 |
| 6 Face Lab (in session) | ✅ built and unit-tested; never run with a real face | ADR 0012 |
| 7 Presentation-attack research | 🔨 signals, metrics, harness, protocol; MiniFASNet not converted; no dataset; no reviewer | ADR 0013, PAD_PROTOCOL.md |
| 8 Custom sign-in | **Not started — gate failed** (0B outcome B). Must not be started without new devices, a disposable setup and a new ADR | ADR 0011 |
| 9 Production hardening (Island) | ✅ crash handling, diagnostics, rollback, checklists; install test of 1.1.0 pending | ADR 0014, RELEASE_CHECKLIST.md |
| 10 Release and handover | ✅ documents (this one, PRODUCT, ADMIN_GUIDE, SUPPORT_RUNBOOK, PRIVACY, RECOVERY, ISLAND_SDK, SECURITY) | — |
| Release 1.2 Notifications, notification panel, glass look | ✅ built, unit-tested, live-tested with test toasts on DEV-01; hand checks pending (KI-068) | ADR 0015 |

## Documents for each audience

| Reader | Start with |
|---|---|
| Client / product owner | [PRODUCT.md](PRODUCT.md), this file |
| IT administrator | [ADMIN_GUIDE.md](ADMIN_GUIDE.md), [PRIVACY.md](PRIVACY.md) |
| Support | [SUPPORT_RUNBOOK.md](SUPPORT_RUNBOOK.md), [RECOVERY.md](RECOVERY.md) |
| App developers | [ISLAND_SDK.md](ISLAND_SDK.md) |
| Engineers | [BLUEPRINT.md](BLUEPRINT.md), [DECISIONS/](DECISIONS/), [RELEASE_CHECKLIST.md](RELEASE_CHECKLIST.md), CLAUDE.md |
| Security reviewer | [THREAT_MODEL.md](THREAT_MODEL.md), [SECURITY_REVIEW.md](SECURITY_REVIEW.md), [PAD_PROTOCOL.md](PAD_PROTOCOL.md) |

## Owner actions before a public release

| # | Action | Unblocks |
|---|---|---|
| 1 | Run `./scripts/test-install.ps1 -Old 1.1.0 -New 1.2.0` (approve each UAC prompt) and the manual steps in RELEASE_CHECKLIST §3; step 6 checks that a full uninstall removes your Island data but not Face Lab's (your Island files are restored afterwards) | Phase 9 acceptance (KI-064, KI-065), ADR 0016 |
| 1c | Quick controls by hand (KI-078): the right-edge tab, Wi-Fi / Bluetooth / hotspot switches, brightness and volume sliders, each button's Windows page | ADR 0018 |
| 1b | Side island and connections by hand (KI-074–KI-076): a video call (camera + mic pulse), Wi-Fi and Ethernet, mobile hotspot with a phone connected, Bluetooth earbuds/headphones (icon + battery ring), a wired headset, pointer at the right screen edge | ADR 0017 |
| 1a | Notifications by hand (KI-068): install 1.2.0, *Settings → Notifications → Turn on*, accept Windows' prompt, get a real message (Teams, WhatsApp, Outlook…), open the panel (Ctrl+Alt+Shift+N), click / dismiss / clear, try *Hide content*, untick an app, try Do not disturb + "keep showing" | Release 1.2 acceptance |
| 2 | Buy a production code-signing certificate (hardware token / HSM) and choose an RFC 3161 timestamp server | Release (KI-039, KI-040) |
| 3 | Pay the WiX Open Source Maintenance Fee | Licensing (KI-047) |
| 4 | Legal review: Windows SDK projection redistribution, model training-data provenance, privacy notice for your markets (DPDP/GDPR) | KI-046, KI-054, PRIVACY.md |
| 5 | Name an incident-response contact and an independent security reviewer | SECURITY.md, SUPPORT_RUNBOOK §5, SDK gate (KI-041) |
| 6 | Install the latest .NET 10 servicing SDK and rebuild | KI-016, KI-044 |
| 7 | Test on more hardware: multi-monitor/mixed DPI, ARM64 (Snapdragon), external webcam, IR camera | KI-013, KI-048, KI-053 |
| 8 | Hand checks listed in KNOWN_ISSUES (hotkeys in other apps, media players, Bluetooth connect, plug-in banners, drag and drop, camera during a call) | KI-008, KI-020, KI-021, KI-029, KI-033, KI-037, KI-038 |
| 9 | Decide on client licensing (below) | §12.6 |
| 10 | Calendar events in the panel: package identity now exists; approve adding the Appointments API and its consent | KI-035 |
| 11 | Decide whether to host updates (an HTTPS manifest fetch is the only network call the design allows) | KI-043 |

Face Lab only (research, not for release): run it once with your consent (KI-056); convert MiniFASNet
(`scripts/models/README.md`, KI-060); collect consented datasets per PAD_PROTOCOL.md (KI-055, KI-063).

## Decision needed: client licensing (§12.6)

The blueprint describes an offline-verified signed licence file (customer, device limit, expiry) where an expired
licence disables only the SDK and new Face enrolments, never anything that affects signing in. It is **not built**,
because it changes what users get and needs choices only the owner can make:

- Is IrisAura Island sold per device, per organisation, or free? Is there a trial?
- What happens without a licence: everything works (recommended for a first release), or the SDK is off?
- Signature algorithm: the blueprint says Ed25519, which .NET does not include; it needs a package (for example
  NSec or BouncyCastle) that requires approval — or ECDSA P-256 with the built-in Windows key store, as the update
  manifest already uses (no new package).

Whatever is chosen, the rules stay: verified offline, never on any sign-in path, never blocking a user from their own
PC (BLUEPRINT §10 Phase 10).

## Rules that must survive the handover

CLAUDE.md lists them. The most important: never register a credential provider on a primary machine; never log or
upload face data, passwords or notification content; no network calls, telemetry or crash uploads without explicit
approval; Island projects never reference Face projects; no Apple names or trade dress; no accuracy or
spoof-resistance claims without consented, reviewed evidence.
