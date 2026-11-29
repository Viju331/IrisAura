# Models

ONNX models for IrisAura Face Lab (Phase 6+).

| File | Model | Licence | Input → output |
|---|---|---|---|
| `face_detection_yunet_2026may.onnx` | YuNet face detector (dynamic shape) | MIT | BGR 1×3×H×W (H, W multiples of 32) → `cls_*`, `obj_*`, `bbox_*`, `kps_*` at strides 8/16/32 |
| `face_recognition_sface_2021dec.onnx` | SFace (MobileFaceNet) | Apache-2.0 | RGB 1×3×112×112 aligned face → `fc1` 128-d |
| `minifasnet_v2_2.7_80x80.onnx`, `minifasnet_v1se_4.0_80x80.onnx` | MiniFASNet presentation-attack research (optional; **not yet converted**, KI-060) | Apache-2.0 | BGR 0–255 1×3×80×80 crop → `prob` [attack, bona fide, attack] |

`IrisAura.Tools face models` prints the live input/output names and shapes. YuNet and SFace come from opencv_zoo commit
`48b10fa505aeb51fbd127fc60a5c660040e823b7` (ADR 0012); MiniFASNet is converted from the official weights with
`scripts/models/convert_minifasnet.py` (ADR 0013). See `LICENSES/`.

Rules (BLUEPRINT §4, §13):

- Only commercially licensed weights: **YuNet (MIT)**, **SFace (Apache-2.0)**, **MiniFASNetV2/V1SE (Apache-2.0)**,
  MediaPipe Face Landmarker (Apache-2.0). InsightFace `buffalo_*` / `antelopev2` weights are **non-commercial — never add them**.
- Before committing a model, add:
  1. its SHA-256 to `SHA256SUMS` (`<hash> *<file>`, the format of `sha256sum`),
  2. its licence text and source URL to `LICENSES/<model>.txt`,
  3. an entry to `THIRD_PARTY_NOTICES.md`, then run `scripts/generate-dependency-inventory.ps1`.
- `scripts/build.ps1` verifies that every `.onnx` is listed with a matching hash and that a licence record names the
  hash, so a tampered or swapped model fails the build. The app verifies the hash again before it loads a model.
