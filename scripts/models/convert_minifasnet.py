"""Convert the official MiniFASNet weights to ONNX for IrisAura Face Lab (Phase 7, research only).

Source: https://github.com/minivision-ai/Silent-Face-Anti-Spoofing at commit
b6d5f04ad78778917853b25c778acef6d5626d15 (Apache-2.0, Copyright 2020 Minivision). See scripts/models/README.md.

usage:  python -I convert_minifasnet.py <checkout-of-that-commit> <output-folder>

- Refuses weights whose SHA-256 differs from the reviewed files.
- Loads the weights with torch.load(weights_only=True): no pickled code runs.
- Adds a softmax so the ONNX output 'prob' is [attack-type-0, bona-fide, attack-type-2] like the reference predictor.
- Checks ONNX Runtime against PyTorch on a fixed random input and prints the output SHA-256 for models/SHA256SUMS.
"""
import collections
import hashlib
import importlib.util
import os
import sys

import numpy as np
import torch
import torch.nn.functional as F

REVIEWED = {
    "2.7_80x80_MiniFASNetV2.pth": "a5eb02e1843f19b5386b953cc4c9f011c3f985d0ee2bb9819eea9a142099bec0",
    "4_0_0_80x80_MiniFASNetV1SE.pth": "84ee1d37d96894d5e82de5a57df044ef80a58be2b218b5ed7cdfd875ec2f5990",
}
JOBS = [
    ("2.7_80x80_MiniFASNetV2.pth", "MiniFASNetV2", "minifasnet_v2_2.7_80x80.onnx"),
    ("4_0_0_80x80_MiniFASNetV1SE.pth", "MiniFASNetV1SE", "minifasnet_v1se_4.0_80x80.onnx"),
]


def sha256(path):
    with open(path, "rb") as f:
        return hashlib.sha256(f.read()).hexdigest()


def main(src, out):
    import onnxruntime as ort

    spec = importlib.util.spec_from_file_location("MiniFASNet", os.path.join(src, "src", "model_lib", "MiniFASNet.py"))
    lib = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(lib)
    os.makedirs(out, exist_ok=True)
    for pth, ctor, name in JOBS:
        weights = os.path.join(src, "resources", "anti_spoof_models", pth)
        if sha256(weights) != REVIEWED[pth]:
            sys.exit(f"{pth}: SHA-256 differs from the reviewed file; refusing to convert")
        state = torch.load(weights, map_location="cpu", weights_only=True)
        state = collections.OrderedDict((k[7:] if k.startswith("module.") else k, v) for k, v in state.items())
        model = getattr(lib, ctor)(conv6_kernel=((80 + 15) // 16, (80 + 15) // 16))
        model.load_state_dict(state)
        model.eval()

        class WithSoftmax(torch.nn.Module):
            def __init__(self, inner):
                super().__init__()
                self.inner = inner

            def forward(self, x):
                return F.softmax(self.inner(x), dim=1)

        wrapped = WithSoftmax(model).eval()
        x = torch.from_numpy(np.random.RandomState(1).uniform(0, 255, (1, 3, 80, 80)).astype(np.float32))
        path = os.path.join(out, name)
        torch.onnx.export(wrapped, x, path, input_names=["input"], output_names=["prob"], opset_version=13,
                          do_constant_folding=True, dynamo=False)
        with torch.no_grad():
            reference = wrapped(x).numpy()
        got = ort.InferenceSession(path, providers=["CPUExecutionProvider"]).run(None, {"input": x.numpy()})[0]
        difference = float(np.abs(reference - got).max())
        if difference > 1e-4:
            sys.exit(f"{name}: ONNX Runtime differs from PyTorch by {difference}")
        print(f"{sha256(path)} *{name}    (max |torch - onnx| = {difference:.2e})")
    print(f"torch {torch.__version__}, onnxruntime {ort.__version__}")


if __name__ == "__main__":
    if len(sys.argv) != 3:
        sys.exit(__doc__)
    main(sys.argv[1], sys.argv[2])
