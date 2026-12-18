# Text Quality Demo

An LLM extracts numeric features from text, an ONNX model scores them, and a
second LLM explains the result.

```fsharp
mission TextQuality(text) = {
    FeatureExtractor
    -> QualityScorer
    -> Explainer
}
```

`FeatureExtractor` emits `word_count`, `avg_sentence_length`, and
`vocabulary_richness` as JSON. Forge validates those fields at the handoff.
`QualityScorer` reads the features in its `inputKeys` order and publishes
`quality_score` and the original features for `Explainer`.

## The ONNX model

The model is a scikit-learn logistic regression exported to ONNX format. It takes the
three float features as a `[1, 3]` tensor and outputs a probability between 0 and 1,
where higher means lower text quality.

The model is checked in and listed as a package asset in `forge.toml`. The script below regenerates it.

### Generate the model

```bash
pip install scikit-learn skl2onnx
python generate_model.py
```

This writes `models/quality-scorer.onnx` into the mission directory and prints a
sanity-check showing the score for a high-quality and a low-quality synthetic sample.

The training data in `generate_model.py` is intentionally simple — 8 high-quality
rows and 8 low-quality rows with clear separation so the logistic regression
generalises cleanly. The point is to demonstrate the pipeline, not to ship a
production scoring model. Swap in any ONNX model that accepts a `[1, 3]` float32
tensor named `input` and emits a single float score.

## Run

From an existing Forge project, with the mission files in its workspace:

```bash
forge validate mission.mcl
forge run mission.mcl "The quick brown fox jumps over the lazy dog." --verbose
```
