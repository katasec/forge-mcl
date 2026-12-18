---
name: SentimentAnalyser
kind: llm
input: A piece of text to analyse
output: Sentiment verdict and supporting evidence
outputKeys:
  - reasoning: string
  - sentiment: string
  - score: float
  - signals: array
---

Analyse {{text}}. Return one JSON object with a 2–3 sentence reasoning
summary, sentiment (positive, negative, or neutral), score (0.0–1.0, with 0.5
neutral), and signals (an array of the words or phrases that drove the verdict).
