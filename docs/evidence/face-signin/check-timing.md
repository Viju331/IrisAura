# Face check start-up timing (DEV-01, 2026-12-02)

`IrisAura.Face.SignIn.exe timing` as the signed-in user: two 6 s checks against a random non-face template (never a
match; nothing stored), the second reusing the camera. Timings only.

| Run | Models | Camera search | Check 1: camera ready | Check 2: camera ready (reused) |
|---|---|---|---|---|
| Models + camera kept, first run of the day (cold camera) | 1180 ms | in check | 3196 ms | 158 ms |
| Same, warm | 468 ms | 207 ms | 551 ms | 164 ms |
| Camera id remembered | 509 ms (with lookup) | 41 ms | 565 ms | 150 ms |

Before KI-089 every check loaded both models after opening the camera, and every try reopened the camera, so each try
waited for camera open + model load (about 1.1 s warm, 4.4 s cold) before the first frame was looked at.
