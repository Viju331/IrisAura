# Hardware Matrix

What was tested on which device (BLUEPRINT §3.6, §10, §11.2). One row per device × Windows build ×
test context. A single successful device is not proof for a device class. Do not record serial
numbers, user names or any biometric data.

## Target minimum matrix (BLUEPRINT §11.2)

| Class | Needed | Have? | Device |
|---|---|---|---|
| Windows Hello IR laptop with ESS | 1 | ⏳ | |
| Windows Hello IR laptop without ESS | 1 | ⏳ | |
| RGB-only laptop (Intel) | 1 | ⏳ | |
| RGB-only laptop (AMD) | 1 | ✅ user session | DEV-01 (HP Laptop 15s-gr0xxx) |
| External USB webcam | 1 | ⏳ | |
| Snapdragon ARM64 laptop | 1 | ⏳ | |

## Devices

| ID | Model | CPU / Arch | Windows edition + build | Role |
|---|---|---|---|---|
| DEV-01 | HP Laptop 15s-gr0xxx (developer workstation) | AMD x64 | Windows 11 Home Single Language 26H2, build 26300.10075 | Build machine; Phase 0B user-session camera tests. **Never** a credential-provider or LocalSystem/pre-logon test device. |

## Camera results (Phase 0B)

| Date | Device | Windows build | Camera (VID:PID) | Driver | Kinds (RGB/IR/Depth) | Hello / ESS | Context (user / elevated / LocalSystem / locked / pre-logon) | Frames received? | Notes / evidence |
|---|---|---|---|---|---|---|---|---|---|
| 2026-11-26 | DEV-01 | 26300.10075 | HP TrueVision HD Camera (04F2:B6F1), front, built in | 10.0.26100.10068 | RGB only | Hello PIN only; no face sensor; ESS not configured | user, unlocked | ✅ exclusive 82 / shared 89 frames in 3 s (YUY2 640×360) | `docs/evidence/phase-0b/DEV-01-user.json` |
| 2026-11-26 | DEV-01 | 26300.10075 | same | same | RGB | same | user, camera held exclusively by another process | ⚠ exclusive: opens, 0 frames · ✅ shared 87 frames | `DEV-01-camera-in-use.json` |
| | DEV-01 | | same | | | | elevated · locked · after resume | ⏳ owner checks | PHASE_0B_CAMERA_REPORT.md |
| | test device | | | | | | LocalSystem / Session 0 · pre-logon | ⏳ not on DEV-01 | ADR 0011 |

## Face Lab results (Phase 6)

| Date | Device | Test | Result | Notes / evidence |
|---|---|---|---|---|
| 2026-11-29 | DEV-01 | Template key in TPM (`IrisAura.Tools face vault-check`) | ✅ hardware-backed; round trip and crypto-shred pass | `docs/evidence/phase-6/vault-check-2026-11-29.txt` |
| 2026-11-29 | DEV-01 | Model load + hash check; CPU latency on synthetic input (`face models --time`, 2 threads) | ✅ YuNet 640×360 ≈ 7.5 ms; SFace ≈ 64–75 ms | `docs/evidence/phase-6/face-models-2026-11-29.txt`; synthetic input, machine under load from other apps |
| | DEV-01 | Live enrolment / check with a consenting user (HP TrueVision HD, indoor light) | ⏳ owner (KI-056) | |
| | — | Benchmark on a consented dataset (`face bench`) per declared camera/lighting | ⏳ no dataset (KI-055) | |

## Island results (Phases 1–5)

| Date | Device | Windows build | DPI / monitors | Test | Result | Notes / evidence |
|---|---|---|---|---|---|---|
| 2026-11-24 | DEV-01 | 26300 | 1 × 1920×1080 @ 100 %, taskbar bottom | Phase 1 self-test (Release, JIT) | 31 pass / 10 fail / 2 inconclusive | Fails: startup 802 ms (target 800), 1–4 dropped frames per transition. Machine load 14–27 % from other apps. `docs/evidence/phase-1-selftest-2026-11-24.json` |
| 2026-11-24 | DEV-01 | 26300 | same | Focus theft (automated) | Pass | Foreground unchanged across 9 transitions |
| 2026-11-24 | DEV-01 | 26300 | same | Click-through (WindowFromPoint) | Pass | Alpha-0 pixels pass clicks without `WS_EX_TRANSPARENT`; shadow pixels need the toggle |
| 2026-11-24 | DEV-01 | 26300 | same | Full screen (borderless covering window) | Pass (run 1), inconclusive later | Later runs: Windows withheld foreground from the probe window |
| 2026-11-24 | DEV-01 | 26300 | same | Phase 2 self-test (activity engine) | 38 pass / 12 fail / 2 inconclusive | All engine checks pass (arbiter, transient restore, swap, tray, quiet mode, provider isolation/restart). Fails: performance only. `docs/evidence/phase-2-selftest-2026-11-24.json` |
| 2026-11-25 | DEV-01 | 26300 | same | Phase 3 media: Media Player, Edge, Chrome (test tone) | Pass (per-app gaps documented) | `docs/evidence/phase-3-probe-*.json`; Chrome uses `Chrome.<hash>` session id |
| 2026-11-25 | DEV-01 | 26300 | same | Island CPU with real Chrome media + live waveform | 1.45–1.52 % | After caching icon/artwork (was 3.4–9.3 %); WS 120–127 MB |
| 2026-11-25 | DEV-01 | 26300 | same | Phase 3 self-test | 39 pass / 11 fail / 2 inconclusive | Fails: startup, dropped frames. `docs/evidence/phase-3-selftest-2026-11-25.json` |
| 2026-11-25 | DEV-01 | 26300 | same | Phase 4 system probe (`--system-probe --nudge-volume --nudge-brightness --probe-mic`) | Pass (see notes) | Battery present; WMI brightness HUD 66 ms; volume HUD 211 ms, restored; mic seen in 0.37 s, release 0.26 s (via capture-session notifications; the consent store recorded nothing, KI-028); download sequences simulated in a temp folder. `docs/evidence/phase-4-system-probe-2026-11-25.json` |
| 2026-11-25 | DEV-01 | 26300 | same | Live Island: timer restored from file after restart, last-10 s, "Timer done" banner; volume HUD; mic dot appears and clears | Pass | Screenshots inspected (not committed: they show the desktop) |
| 2026-11-25 | DEV-01 | 26300 | same | Bluetooth battery property on paired devices (PnP, `{104EA319…} 2`) | Present: 30 % and 90 % | Live connect announcement: owner check (KI-029) |
| 2026-11-25 | DEV-01 | 26300 | same | Idle CPU with all system providers running (3 × 20 s, from outside, two runs) | 0.04–0.18 % | Machine load 15–18 %; privacy provider off: 0.08–0.22 % (no measurable cost) |
| 2026-11-25 | DEV-01 | 26300 | same | Phase 4 self-test | 44 pass / 11 fail / 2 inconclusive | Idle CPU with all providers 0.156 %; fails: startup 807 ms, 1–2 dropped frames per transition (KI-011/012). `docs/evidence/phase-4-selftest-2026-11-25.json` |
| 2026-11-25 | DEV-01 | 26300 | same | Phase 4B self-test with `--test-camera` | 62 pass / 13 fail / 2 inconclusive | Panel opens from idle, window 740×290 centred, shrinks back; camera off by default; mirror live in 0.8 s, released (exclusive open afterwards); panel-open CPU 0.82 %; fails: startup 967 ms, 1 dropped frame per transition (KI-011/012). `docs/evidence/phase-4b-selftest-2026-11-25.json` |
| 2026-11-25 | DEV-01 | 26300 | same | Built-in camera (camera mirror, SharedReadOnly) | Pass | Frames at ≤ 15 fps 320×240; nothing stored |
| 2026-11-25 | DEV-01 | 26300 | same | Phase 5 SDK end-to-end (`scripts/sdk-e2e.ps1`): development-signed Island, real CLI | 10/10 pass | Pinned thumbprint accepted; default check refuses dev-signed (0x800B0109) and unsigned builds; other app cannot end; `file:` link refused. `docs/evidence/phase-5-sdk-e2e-2026-11-25.json` |
| 2026-11-25 | DEV-01 | 26300 | same | Sample app against the live Island | Pass | "Sample Deploy · 30%" shown, updates to Done |
| 2026-11-26 | DEV-01 | 26300 | same | Release 1 MSI install 1.0.0 → upgrade 1.0.1 (Island running) → uninstall (`scripts/test-install.ps1`) | 29/29 pass | No reboot; Restart Manager restarted the Island; installed first start 1314 ms. `docs/evidence/release-1-install-test-2026-11-26.json` |
| | | | 2+ monitors, mixed DPI | Placement, display change, follow cursor | ⏳ | Owner hardware needed (KI-013) |

## Notifications (ADR 0015)

| Date | Device | Windows | Result |
|---|---|---|---|
| 2026-11-30 | DEV-01 (HP laptop, AMD, RGB camera) | 11 26H2 build 26300 | Sparse identity registered per user; access *Allowed*; `NotificationChanged` fires (1 event / 1 test toast); warm read 11–14 ms CPU; live banner shown; drawer opened; nothing logged ([evidence](evidence/release-1.2/)) |
