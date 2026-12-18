---
name: QualityScorer
kind: onnx
input: Numeric text features
output: Model score and original text features
model: ../../models/quality-scorer.onnx
threshold: 0.5
inputKeys:
  - word_count: int
  - avg_sentence_length: float
  - vocabulary_richness: float
outputKeys:
  - quality_score: float
  - word_count: int
  - avg_sentence_length: float
  - vocabulary_richness: float
---
