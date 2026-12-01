# Idle CPU: IrisAura Island and face service (DEV-01, 2026-12-01)

Method: `Process.TotalProcessorTime` (whole process and per thread), sampled before and after an idle window, with the
Island idle (no media, drawer closed, no banner). The owner was using the PC at the same time, so the cursor was not
guaranteed to be still. These are small samples, not lab measurements.

| Build | Window | Island process CPU | UI thread | Note |
|---|---|---|---|---|
| Installed 1.2.0 (before) | 30 s | 188 ms (0.63 % of one core) | 109 ms (3.6 ms/s) | cursor checked 10×/s when far away |
| New build (after) | 30 s | 219 ms (0.73 %) | n/a | first sample, 15 s after start (includes start-up work) |
| New build (after) | 45 s | 281 ms (0.63 %) | 78 ms (1.7 ms/s) | cursor checked 4×/s once still |

Face service (`IrisAura.Face.SignIn`, LocalSystem): 0 ms CPU in 30 s idle, 29 MB, 8 threads. The camera is opened
only during a sign-in check, and since KI-085 only after a key press on the lock screen.

Findings:
- The cursor-poll change halves the Island's UI-thread time while idle.
- The rest (about 0.4 % of one core) is spread over background and render threads; no single timer stands out without a
  sampling profiler (WPR needs elevation; not run).
- Not measured here: the lock and display-off pause, because the PC cannot be locked during the session. It stops both
  window timers, so the Island's UI thread does no periodic work while locked or with the display off.
