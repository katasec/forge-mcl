using System.Globalization;
using ForgeMission.Core.Experts;
using ForgeMission.Core.Runtime;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace ForgeMission.Core.Adapters;

public class OnnxExpertRunner : IExpertRunner
{
    public async Task<StepEnvelope> RunAsync(
        ExpertDefinition expert,
        Dictionary<string, object> context,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var features = ReadFeatures(expert, context);
        using var sessionOptions = new SessionOptions();
        using var runOptions = new RunOptions();
        using var registration = ct.Register(() =>
        {
            sessionOptions.SetLoadCancellationFlag(true);
            runOptions.Terminate = true;
        });
        float score;
        try
        {
            score = await Task.Run(() => Infer(expert, features, sessionOptions, runOptions), CancellationToken.None);
        }
        catch (OnnxRuntimeException) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
        ct.ThrowIfCancellationRequested();

        var threshold  = float.Parse(expert.Threshold, CultureInfo.InvariantCulture);
        var exceeded   = score > threshold;
        // Only gate the pipeline when role:judge is explicitly set.
        // Without it, the score is written to the context bag for when() routing and the step always passes.
        var status = exceeded && expert.IsJudge ? StepEnvelope.Fail : StepEnvelope.Pass;
        var reason = exceeded && expert.IsJudge
            ? string.Create(CultureInfo.InvariantCulture, $"Anomaly score {score:F4} exceeds threshold {threshold}")
            : null;

        return new StepEnvelope(score.ToString("F4", CultureInfo.InvariantCulture), status, reason)
        {
            StructuredValues = (expert.OutputKeys ?? []).ToDictionary(field => field.Key,
                field => (expert.InputKeys ?? []).Any(input => input.Key == field.Key)
                    ? context[field.Key]
                    : (object)(double)score, StringComparer.Ordinal),
        };
    }

    private static float[] ReadFeatures(ExpertDefinition expert, Dictionary<string, object> context)
    {
        var inputs = expert.InputKeys ?? [];
        var features = new float[inputs.Count];
        for (var i = 0; i < inputs.Count; i++)
        {
            var key = inputs[i].Key;
            if (!context.TryGetValue(key, out var raw))
                throw new InvalidOperationException($"ONNX feature '{key}' not found in context. Ensure a prior step writes it.");
            features[i] = Convert.ToSingle(raw, CultureInfo.InvariantCulture);
        }
        return features;
    }

    private static float Infer(ExpertDefinition expert, float[] features, SessionOptions options, RunOptions runOptions)
    {
        var tensor = new DenseTensor<float>(features, [1, features.Length]);
        var inputs = new List<NamedOnnxValue> { NamedOnnxValue.CreateFromTensor("input", tensor) };
        var path = Path.IsPathRooted(expert.Model) ? expert.Model
            : Path.GetFullPath(Path.Combine(expert.ExpertDirectory, expert.Model));
        using var session = new InferenceSession(path, options);
        using var results = session.Run(inputs, session.OutputNames, runOptions);
        var probabilities = results.FirstOrDefault(r => r.Name == "probabilities") ?? results.Last();
        var scores = probabilities.AsEnumerable<float>().ToArray();
        return scores.Length >= 2 ? scores[1] : scores[0];
    }


}
