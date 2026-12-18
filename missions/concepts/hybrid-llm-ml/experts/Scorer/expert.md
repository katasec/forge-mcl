---
name: Scorer
input: Numeric quality signal features (specificity_score, completeness_score, risk_signal)
output: Communication quality score and original signals
kind: onnx
model: ../../models/quality-signal-scorer.onnx
threshold: 0.5
inputKeys:
  - specificity_score: float
  - completeness_score: float
  - risk_signal: float
outputKeys:
  - communication_quality: float
  - specificity_score: float
  - completeness_score: float
  - risk_signal: float
---
