"""Export PP-DocLayoutV4 (transformers port) to ONNX.

Graph: pixel_values [1,3,800,800] float32 in [0,1] ->
  logits [1,300,25], pred_boxes [1,300,10], relative_order_logits [1,300,300],
  successor_order_logits [1,300,300], warp_params [1,5]
Reading-order decode stays outside the graph (graph algorithm, ported to C#).
"""
import sys, time
import torch
from transformers import PPDocLayoutV4ForObjectDetection

src, out = sys.argv[1], sys.argv[2]
dynamo = len(sys.argv) > 3 and sys.argv[3] == "dynamo"
opset = 17


class Wrapper(torch.nn.Module):
    def __init__(self, m):
        super().__init__()
        self.m = m

    def forward(self, pixel_values):
        o = self.m(pixel_values=pixel_values)
        return o.logits, o.pred_boxes, o.relative_order_logits, o.successor_order_logits, o.warp_params


model = PPDocLayoutV4ForObjectDetection.from_pretrained(src).eval()
w = Wrapper(model).eval()
x = torch.rand(1, 3, 800, 800)
names = ["logits", "pred_boxes", "relative_order_logits", "successor_order_logits", "warp_params"]
t = time.time()
with torch.no_grad():
    if dynamo:
        torch.onnx.export(w, (x,), out, input_names=["pixel_values"], output_names=names,
                          opset_version=18, dynamo=True, external_data=False)
    else:
        torch.onnx.export(w, (x,), out, input_names=["pixel_values"], output_names=names,
                          opset_version=opset, dynamo=False, do_constant_folding=True)
print(f"exported {out} in {time.time()-t:.1f}s (dynamo={dynamo})")
