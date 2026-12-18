---
name: FeatureExtractor
input: Passage to analyse
output: Numeric text features
outputKeys:
  - word_count: int
  - avg_sentence_length: float
  - vocabulary_richness: float
---

Analyse the passage below.

{{text}}

Return only a raw JSON object without Markdown or code fences. Include
word_count (number of words), avg_sentence_length (words per sentence), and
vocabulary_richness (unique words divided by total words).
