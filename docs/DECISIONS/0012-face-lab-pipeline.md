# 0012 — Face Lab pipeline: YuNet + SFace on ONNX Runtime, no OpenCV, TPM-wrapped template vault

- **Status:** accepted (Phase 6 implementation; thresholds remain experimental)
- **Date:** 2026-11-29
- **Phase:** 6
- **Blueprint sections:** §4, §7.1–§7.6, §10 Phase 6, §12, §13

## Context

Phase 6 needs in-session face detection, alignment, embeddings, enrolment, encrypted templates and a delete workflow
(ADR 0011 limits capture to the user session). BLUEPRINT §4/§13 list YuNet (MIT) and SFace (Apache-2.0) as the
commercially usable models and ONNX Runtime as the inference engine. OpenCV's `FaceDetectorYN`/`FaceRecognizerSF`
wrap exactly these models, but OpenCV for .NET means a large native dependency (OpenCvSharp + native runtime) that
is not in §4 and would need its own licence and supply-chain review.

## Decision

1. **Models.** `face_detection_yunet_2026may.onnx` (dynamic input shape) and `face_recognition_sface_2021dec.onnx`
   from opencv_zoo commit `48b10fa`, with file-level licences recorded in `models/LICENSES/` and hashes in
   `models/SHA256SUMS`. The hash is checked by `scripts/build.ps1` (with a licence record naming the hash) and again
   when the app loads the model; a mismatch refuses to load (`ModelIntegrityException`).
2. **No OpenCV.** ONNX Runtime 1.32.0 (CPU) only. The small amount of image code is our own
   (`IrisAura.Face.Vision.ImageOps`): bilinear resize into BGR planes, inverse-affine warp, greyscale, Laplacian
   variance. YuNet output decoding (strides 8/16/32, `cls × obj` score, box and 5 landmarks) and NMS follow the
   opencv_zoo reference; unit tests run both models on synthetic inputs.
3. **Alignment.** 5-point similarity transform (Umeyama, no reflection) onto the standard 112×112 template, as SFace
   expects. SFace input is RGB; the 128-d output is L2-normalised; comparison is cosine similarity.
4. **Quality gates** before any embedding: one dominant face (a second face ≥ 60 % of its area rejects the frame),
   face width ≥ 112 px, yaw/pitch ≤ 25° (a landmark-geometry **heuristic**, not a pose model), sharpness and
   brightness ranges. All values are starting points, not calibrated.
5. **Enrolment.** Five guided poses × three good frames; each pose's template is the normalised mean; every capture
   must match the earlier ones. Gallery: ≤ 5 anchors, alternates allowed, `Adaptive` reserved and must stay empty
   (§7.5: no adaptive learning before Phase 8). Model id stored with each template so a model change forces
   re-enrolment.
6. **Matching.** Best-template cosine; experimental threshold **0.363** (OpenCV's published SFace sample value) and a
   3-of-5 frame rule. Face Lab labels the result as a self-check, never as authentication.
7. **Template vault.** `%LocalAppData%\IrisAura\Face\gallery.irisaura`: AES-256-GCM with the user SID as associated
   data; the 256-bit data key is wrapped by a per-user RSA-2048 key in the **Microsoft Platform Crypto Provider**
   (TPM), falling back to the software KSP when no TPM is usable (shown in the UI). Folder ACL: the user and SYSTEM.
   **Erase all** deletes the vault, temp files and the wrapping key in both providers (crypto-shred) and the consent
   record, and returns a report of what was removed.
8. **Camera.** `CameraStream` tries exclusive control; if no frame arrives within 1.5 s it reopens in
   SharedReadOnly (KI-051). Frames are processed newest-first on a worker thread and never written.
9. **Benchmarks.** `IrisAura.Tools face bench --dataset DIR` reports genuine/impostor score distributions and
   FMR/FNMR per threshold for a consented dataset. Its output states that it is a dataset-specific measurement,
   not a product accuracy claim.

## Consequences

- One native dependency (ONNX Runtime) instead of two; our image code is small and tested, but it is a second
  implementation to keep correct (any change re-runs the model tests).
- ONNX Runtime adds ≈ 20 MB of native code per architecture to Face Lab; SFace is 38.7 MB. Face Lab is not part of the
  Island MSI (Release 1 dependency rule).
- Accuracy, the threshold and the quality gates are **unmeasured** on real people (KI-055). They must be calibrated
  with `face bench` on consented datasets before any number is quoted.
- The pose estimate is approximate; enrolment prompts rely on the user following them.
- Model training-data provenance is not legally reviewed (KI-054).

## Alternatives considered

| Option | Why not |
|---|---|
| OpenCvSharp (`FaceDetectorYN`, `FaceRecognizerSF`) | Not in §4; large native runtime and extra licence/supply-chain review for a few hundred lines of image code |
| InsightFace `buffalo_*` / `antelopev2` | Non-commercial weights (§13) — never |
| Windows.Media.FaceAnalysis `FaceDetector` | Detection only, no landmarks or embeddings; could serve as a fallback detector later |
| DPAPI for the data key | Not device-bound in the same way and no hardware isolation; TPM-wrapped key preferred, DPAPI-equivalent software KSP as fallback |
| Store raw enrolment images | Not needed for matching; increases harm on breach (§7.6, PRIVACY) |
