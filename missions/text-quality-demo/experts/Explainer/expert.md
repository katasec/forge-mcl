---
name: Explainer
input: Model score and original text features
output: Plain-English assessment
inputKeys:
  - quality_score: float
  - word_count: int
  - avg_sentence_length: float
  - vocabulary_richness: float
---

Explain the quality score {{quality_score}} in 3–4 sentences. The cutoff is
0.5, and lower scores are better. Use the word count {{word_count}}, average
sentence length {{avg_sentence_length}}, and vocabulary richness
{{vocabulary_richness}}. Vocabulary richness is the number of distinct words
divided by the total word count. A value of 1 means every counted word is unique.
