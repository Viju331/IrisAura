# Model conversion (Phase 7, research only)

MiniFASNet is published only as PyTorch weights. Face Lab needs ONNX, so the owner converts the reviewed files once
and commits the result with its hash and licence record. The conversion was prepared and tested up to the export
step on 2026-11-29; the export itself has **not been run yet** (KNOWN_ISSUES KI-060), so no MiniFASNet model is in
`models/` and Face Lab shows "model not installed".

## Steps (≈ 10 minutes, ≈ 250 MB of downloads, nothing installed system-wide)

```powershell
# 1. Isolated folders: source (untrusted download) and a Python environment, outside the repository.
#    Keep the path short: pip fails on long Windows paths (onnx ships deep folders).
$work = 'C:\fas'; New-Item -ItemType Directory -Force "$work\src" | Out-Null
git clone https://github.com/minivision-ai/Silent-Face-Anti-Spoofing "$work\src"
git -C "$work\src" checkout b6d5f04ad78778917853b25c778acef6d5626d15

# 2. Build-time tools only (not redistributed), pinned:
python -m venv "$work\venv"
& "$work\venv\Scripts\python.exe" -m pip install --index-url https://download.pytorch.org/whl/cpu torch==2.5.1
& "$work\venv\Scripts\python.exe" -m pip install onnx==1.17.0 onnxruntime==1.20.1 "numpy<2.2"

# 3. Convert (checks the source hashes, compares ONNX Runtime with PyTorch, prints the output hashes):
& "$work\venv\Scripts\python.exe" -I scripts\models\convert_minifasnet.py "$work\src" "$work\out"
```

Then:

1. Copy `minifasnet_v2_2.7_80x80.onnx` and `minifasnet_v1se_4.0_80x80.onnx` into `models/`.
2. Add the two printed lines to `models/SHA256SUMS`.
3. Add each output hash to `models/LICENSES/MiniFASNet.txt` (the build refuses a model whose hash no licence record
   names).
4. Run `./scripts/build.ps1`; `IrisAura.Tools face models` should list both with input `input: Float[1,3,80,80]` and
   output `prob: Float[1,3]`.

## Reviewed source

| File | SHA-256 |
|---|---|
| `resources/anti_spoof_models/2.7_80x80_MiniFASNetV2.pth` | `a5eb02e1843f19b5386b953cc4c9f011c3f985d0ee2bb9819eea9a142099bec0` |
| `resources/anti_spoof_models/4_0_0_80x80_MiniFASNetV1SE.pth` | `84ee1d37d96894d5e82de5a57df044ef80a58be2b218b5ed7cdfd875ec2f5990` |

Licence: Apache-2.0 for the whole repository (`LICENSE`, "Copyright 2020 Minivision"); no separate file-level licence
for the weights. Training data: the README does not name the datasets. ⚠ VERIFY (KI-054).
