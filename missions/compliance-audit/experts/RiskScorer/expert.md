---
name: RiskScorer
kind: onnx
model: ../../models/compliance-risk.onnx
threshold: 0.6
input: Numeric compliance control scores
output: Risk score and control scores
inputKeys:
  - encryption_score: float
  - access_score: float
  - logging_score: float
  - patch_score: float
outputKeys:
  - risk_score: float
  - encryption_score: float
  - access_score: float
  - logging_score: float
  - patch_score: float
---
