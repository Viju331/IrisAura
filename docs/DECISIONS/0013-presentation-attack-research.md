# 0013 — Presentation-attack research: separate signals, evaluation harness, no decisions

- **Status:** accepted (research only; protocol awaits independent review)
- **Date:** 2026-11-29
- **Phase:** 7
- **Blueprint sections:** §7.4, §7.5, §10 Phase 7, §13

## Context

Phase 7 asks for a reproducible presentation-attack evaluation harness reporting APCER/BPCER by instrument, dataset,
camera and condition, with MiniFASNet as a candidate model and temporal checks (micro-motion, blink, screen
replay). There is no attack dataset yet, DEV-01 has only an RGB camera (no IR, so the T2 checks cannot run), and
Phase 0B's outcome (B) means no sign-in use is planned (ADR 0011).

MiniFASNet is published only as PyTorch weights (Apache-2.0). Converting them needs PyTorch, which is a build-time
tool; the conversion run was not completed in this session (KI-060).

## Decision

1. **Three independent signals**, each reported on its own, none combined or thresholded in product code:
   - `FaceLiveness` (MiniFASNetV2 + V1SE ONNX, the reference crop at 2.7× and 4.0× of the face box, BGR 0–255, softmax
     class 1 = bona fide, averaged). The models are **optional**: a missing or hash-mismatched file means no
     score (fail closed), never an unverified one.
   - `MotionTracker`: landmark jitter and **non-rigidity** (residual after a 2-D similarity fit). A flat print or
     screen moves as one plane; a real head turning does not. This replaces "jitter > 0", which a hand-held
     photo passes.
   - `MoireAnalyzer`: Hann-windowed 2-D FFT of the aligned crop (zero-padded, no resampling, which would add its own
     periodic pattern); the share of energy in the strongest high-frequency peak.
2. **Metrics** in `IrisAura.Face.Core.PadEvaluation` (APCER per species, worst species, BPCER, BPCER at APCER
   5 % / 10 %, per camera × condition, "too few" warnings below 100 per class).
3. **Harness** `IrisAura.Tools face pad-bench`, with the folder layout, consent rules and interpretation rules in
   [PAD_PROTOCOL.md](../PAD_PROTOCOL.md).
4. **Face Lab** shows the raw values under "Spoof signals (research)". They do not affect "Check it's me" and are not
   stored.
5. **Conversion** of MiniFASNet is reproducible: `scripts/models/convert_minifasnet.py` refuses weights that differ
   from the reviewed SHA-256, loads them with `weights_only=True`, and checks ONNX Runtime against PyTorch.

## Not done, by design or blocked

- **Attention / blink** (§7.5): needs eye-openness, which YuNet's 5 points cannot give. It needs a landmark model
  (MediaPipe Face Landmarker, Apache-2.0, §13), which is distributed as TFLite and needs its own conversion and
  licence review (KI-061).
- **IR checks (T2)**: no IR camera available (KI-053, KI-062).
- **Active challenge**: Face Lab already guides head turns during enrolment; no challenge-response is added for
  checks because nothing depends on the result.

## Consequences

- Nothing in IrisAura makes a security decision from these signals; the honest tier stays T3 "convenience demo".
- Thresholds in the harness are labelled uncalibrated; numbers need a consented dataset and an independent review
  of the protocol before anyone interprets them.
- MiniFASNet was trained with a different face detector; YuNet boxes may change its scores. This must be
  measured, not assumed.

## Alternatives considered

| Option | Why not |
|---|---|
| Combine the signals into one "liveness" score | Hides weak signals; no data to fit weights; invites a security claim |
| Third-party ONNX copies of MiniFASNet | Unknown provenance and modifications; we convert from the official weights instead |
| Commercial iBeta-tested PAD SDK | Right choice if certification is needed (§7.4); owner decision and cost |
