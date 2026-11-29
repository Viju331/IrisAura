# Presentation-Attack Evaluation Protocol (Phase 7)

Status: **draft for independent review** (BLUEPRINT §10 Phase 7 acceptance: an independent reviewer must sign off on
the methodology and on how results are interpreted). Until then every result is research-only, and no IrisAura
feature uses presentation-attack scores for any decision (ADR 0013).

Vocabulary from ISO/IEC 30107-3. IrisAura is **not** tested or certified to that standard; we only borrow its
terms so results are unambiguous.

| Term | Meaning here |
|---|---|
| Bona fide presentation | A live, consenting participant in front of the camera |
| PAI species (attack instrument) | One kind of attack: print, replay on a phone, replay on a monitor, mask, virtual camera, synthetic video |
| APCER | Attacks of one species wrongly accepted as bona fide ÷ attacks of that species. Reported **per species**; the headline is the worst species |
| BPCER | Bona fide presentations wrongly rejected ÷ bona fide presentations |
| BPCER20 / BPCER10 | BPCER at the lowest threshold where the worst-species APCER ≤ 5 % / 10 % |
| Not processed | The detector found no usable face. Counted per class and reported; left out of the rates |

## 1. Consent and data handling

- Every participant signs a written consent form for this evaluation before capture: purpose, what is recorded,
  retention, who can access it, and withdrawal. Attack instruments made from a participant's face (prints,
  replays) need the same consent.
- Data lives outside the repository (`tests/datasets/` is git-ignored), on an encrypted volume that only named
  evaluators can access. Folder names use participant codes (P01, P02, …), never names.
- Reports hold **aggregates only**: no images, crops, embeddings or per-participant scores.
- Each dataset has a manifest (date, participants by code, camera, conditions, instruments, consent reference) kept
  with the data.
- Retention: delete the dataset when the evaluation ends or when consent is withdrawn; record the deletion.

## 2. Capture

Layout read by `IrisAura.Tools face pad-bench`:

```
DATASET\
  <camera>\                       e.g. hp-truevision-hd-04F2-B6F1
    <condition>\                  e.g. office-500lux, dim-50lux, backlit
      bona-fide\                  frame folders (≥ 15 consecutive frames, ≈ 1 s) or single images
      attack-print\               A4 laser and inkjet prints, matte and glossy, flat and curved
      attack-replay-phone\        video and still on at least two phone screens
      attack-replay-monitor\      laptop/monitor at two distances
      attack-mask\                where lawful and practical (paper cut-out, 3-D mask)
      attack-virtual-camera\      injected stream through a virtual camera driver (lab machine only)
      attack-synthetic\           generated or face-swapped video, where lawful
```

- Declare each camera (model, VID:PID, resolution, frame rate) and each condition (light level measured in lux,
  direction, background) in the manifest.
- Use the same capture settings for bona fide and attack folders of a condition.
- Split participants into **development** and **held-out** sets before looking at any score. Thresholds are chosen
  on development data only and reported on held-out data (BLUEPRINT §7.4: calibrate per model version, evaluate on
  held-out attack instruments). Keep at least one instrument out of development entirely to test generalisation.
- Minimum counts before a rate is reported without a warning: 100 presentations per class and condition
  (`PadEvaluation.MinimumPerClass`). Smaller sets are smoke tests.

## 3. Signals evaluated

Each signal is reported separately; none is combined or turned into a decision in Phase 7.

| Signal | Source | Score (higher = more bona fide) | Notes |
|---|---|---|---|
| `minifasnet` | MiniFASNetV2 (2.7× crop) + V1SE (4.0× crop), averaged bona-fide probability | 0–1 | Candidate models (BLUEPRINT §13); trained with a different face detector than YuNet, so crops differ slightly from training |
| `texture` | Share of spectral energy in the strongest high-frequency peak of the aligned crop | −peak share | Screen moiré and halftone prints; very sensitive to camera, focus and distance |
| `motion` | Non-rigidity of the 5 landmarks over a frame folder | residual in eye distances | A flat photo moves as a plane; needs frame folders |

## 4. Running

```powershell
IrisAura.Tools face pad-bench --dataset D:\datasets\pad-2026-12 --out pad-dev.json             # development set
IrisAura.Tools face pad-bench --dataset D:\datasets\pad-2026-12-heldout --threshold 0.62 --out pad-heldout.json
```

The tool records the model files, the threshold (marked "uncalibrated" when defaulted), counts per class, not-processed
counts, and per camera × condition: APCER per species, worst-species APCER, BPCER, BPCER20 and BPCER10. Keep the
JSON, the tool version (git commit) and the manifest together.

## 5. Interpreting results

- Results describe that dataset, camera and condition. Do not generalise to other cameras, lighting or people.
- Report every species, including the ones that do badly. Never quote a single overall APCER.
- Small samples: say so (the report warns). A 0 % APCER from 20 attacks is not evidence of security.
- Do not write "spoof-proof", "secure liveness", "certified" or a FAR-style claim anywhere (CLAUDE.md).
- If the held-out results are not convincing, the feature stays research-only and is not used for sign-in
  (BLUEPRINT Phase 7 acceptance). With outcome (B) from Phase 0B there is no sign-in use in any case (ADR 0011).

## 6. Review

| Item | Reviewer | Date | Result |
|---|---|---|---|
| Protocol (this document) | — independent reviewer to be named by the owner | | ⏳ |
| First held-out report | | | ⏳ |
