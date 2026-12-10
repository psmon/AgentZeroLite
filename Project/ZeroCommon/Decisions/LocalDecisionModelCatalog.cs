using Agent.Common.Llm;

namespace Agent.Common.Decisions;

/// <summary>How the prompt is wrapped for one model family. A newly adopted decision model with its own recipe adds
/// a member here and a case in <see cref="DecisionPrompt.Render"/>.</summary>
public enum DecisionPromptFamily
{
    /// <summary>Mica's own prompt (<c>akivet/Mica</c> <c>mica/native.py</c>): a &lt;state&gt; block, lettered candidates,
    /// and a yes/no form read at the tokens <c>No</c>/<c>Yes</c>; Qwen 3.5 ChatML, thinking off.</summary>
    Mica,
}

/// <param name="Id">Stable id stored in <c>decision-settings.json</c>.</param>
/// <param name="Temperature">Divides the label logits before the softmax — the model's published calibration
/// constant.</param>
public sealed record LocalDecisionModel(
    string Id,
    string DisplayName,
    string FileName,
    string DownloadUrl,
    long ApproxBytes,
    DecisionPromptFamily Family,
    double Temperature,
    string Licence,
    string Notes);

/// <summary>
/// On-device judgement engines, the open-weight counterpart to Jev. Only adopted models are listed; candidates that
/// were measured and not adopted (JevK5 4B, Gemma 4 E4B as judge), with their recipes and figures, are in
/// <c>harness/knowledge/_shared/ondevice-model-candidates.md</c>. Measurements: <c>Docs/agent-ondevice/README.md</c>.
/// </summary>
public static class LocalDecisionModelCatalog
{
    /// <summary>
    /// Mica v0.5 4B (sky7350/Mica-v0.5-4B, Apache-2.0): Qwen 3.5 4B fine-tuned for System One questions in
    /// "English, Korean, Chinese + more". Its server reads single-token answer labels at the end of the prompt and
    /// softmaxes at T = 1.0 (<c>calibration.json</c>) — the same readout as ours, with its own prompt. IQ4_XS, the
    /// smallest file it ships.
    /// <para>Adopted by measurement (2026-12-11, 38 cases of which 28 Korean, Radeon 8060S): 37/38 (ko 27/28), Brier
    /// 0.04, and at a floor of 0.8 it acted on 36 with no wrong action — Jev's own figure at that floor is 35 / 0.
    /// Its one miss is Korean sarcasm in an approval (0.80).</para>
    /// </summary>
    public static readonly LocalDecisionModel Mica_4B = new(
        Id: "mica-v0.5-4b-IQ4_XS",
        DisplayName: "Mica v0.5 4B  (IQ4_XS, 2.5 GB, decision model, ko/en)",
        FileName: "mica-v0.5-4b-IQ4_XS.gguf",
        DownloadUrl: "https://huggingface.co/sky7350/Mica-v0.5-4B/resolve/main/mica-v0.5-4b-IQ4_XS.gguf",
        ApproxBytes: 2_514_285_088L,
        Family: DecisionPromptFamily.Mica,
        Temperature: 1.0,
        Licence: "Apache-2.0",
        Notes: "Trained for System One questions; Korean listed by its author. Use a confidence floor of 0.8.");

    public static IReadOnlyList<LocalDecisionModel> All { get; } = [Mica_4B];

    public static LocalDecisionModel Default => Mica_4B;

    /// <summary>The model with that id; an unknown id (one no longer offered) is the default.</summary>
    public static LocalDecisionModel FindById(string? id) =>
        All.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase)) ?? Default;

    /// <summary>Where the file is (or will be): the shared models folder every host and profile reads.</summary>
    public static string PathFor(LocalDecisionModel model) =>
        Path.Combine(LlmModelLocator.UserModelsDir, model.FileName);

    public static bool IsAvailable(LocalDecisionModel model)
    {
        var path = PathFor(model);
        return File.Exists(path) && new FileInfo(path).Length > model.ApproxBytes * 9 / 10;
    }
}
