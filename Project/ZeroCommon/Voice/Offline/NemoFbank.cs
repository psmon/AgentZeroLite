namespace Agent.Common.Voice.Offline;

/// <summary>
/// The 128-bin log-mel features Cohere Transcribe 2 was exported with — a C# port of the
/// kaldi-native-fbank configuration in k2-fsa's <c>scripts/cohere_transcribe/v2/test_onnx.py</c> (and sherpa-onnx's
/// <c>offline-recognizer-cohere-transcribe-impl.h</c>): 25 ms frames every 10 ms, no edge snipping (the ends are
/// reflected), pre-emphasis 0.97 per frame, a periodic Hann window, a 512-point FFT, the power spectrum through
/// librosa's Slaney-scale, Slaney-normalised mel filters from 0 to 7600 Hz (kaldi's <c>high_freq = -400</c> is an
/// offset from Nyquist), <c>log(x + 2^-24)</c>, then NeMo's per-feature normalisation (population variance,
/// <c>+1e-5</c> on the deviation). The model only reads what this produces, so a difference here is a difference
/// in every transcript; <c>CohereTranscribeTests</c> holds it to the model's own reference transcripts.
/// </summary>
public static class NemoFbank
{
    public const int SampleRate = 16000;
    public const int NumBins = 128;
    private const int FrameLength = 400;   // 25 ms
    private const int FrameShift = 160;    // 10 ms
    private const int Fft = 512;           // frame length rounded up to a power of two
    private const float PreEmphasis = 0.97f;
    private const float LogEps = 5.9604645e-8f; // FLT_EPSILON / 2 = 2^-24, NeMo's additive guard

    private static readonly float[] Window = BuildWindow();
    private static readonly (int First, float[] Weights)[] MelBanks = BuildMelBanks();

    /// <summary>Frames a clip of <paramref name="samples"/> samples yields (kaldi, snip_edges = false).</summary>
    public static int FrameCount(int samples) => (samples + FrameShift / 2) / FrameShift;

    /// <summary>
    /// Normalised features as the encoder takes them: <c>[bin * frames + frame]</c>, i.e. shape (1, 128, T).
    /// Samples are floats in [-1, 1] at 16 kHz.
    /// </summary>
    public static float[] Compute(ReadOnlySpan<float> samples, out int frames)
    {
        frames = samples.Length == 0 ? 0 : FrameCount(samples.Length);
        var feats = new float[NumBins * frames];
        if (frames == 0) return feats;

        var frame = new float[FrameLength];
        var re = new double[Fft];
        var im = new double[Fft];
        var power = new float[Fft / 2 + 1];

        for (int f = 0; f < frames; f++)
        {
            // FirstSampleOfFrame with snip_edges = false: centre the window on the frame's midpoint.
            int start = f * FrameShift + FrameShift / 2 - FrameLength / 2;
            for (int s = 0; s < FrameLength; s++)
            {
                int i = s + start;
                while (i < 0 || i >= samples.Length)
                    i = i < 0 ? -i - 1 : 2 * samples.Length - 1 - i;
                frame[s] = samples[i];
            }

            for (int s = FrameLength - 1; s > 0; s--) frame[s] -= PreEmphasis * frame[s - 1];
            frame[0] -= PreEmphasis * frame[0];

            for (int s = 0; s < Fft; s++)
            {
                re[s] = s < FrameLength ? frame[s] * Window[s] : 0;
                im[s] = 0;
            }
            FftInPlace(re, im);
            for (int k = 0; k <= Fft / 2; k++) power[k] = (float)(re[k] * re[k] + im[k] * im[k]);

            for (int b = 0; b < NumBins; b++)
            {
                var (first, weights) = MelBanks[b];
                float energy = 0;
                for (int k = 0; k < weights.Length; k++) energy += weights[k] * power[first + k];
                feats[b * frames + f] = MathF.Log(energy + LogEps);
            }
        }

        // NeMo "per_feature" normalisation over the clip.
        for (int b = 0; b < NumBins; b++)
        {
            var row = feats.AsSpan(b * frames, frames);
            double mean = 0;
            foreach (var v in row) mean += v;
            mean /= frames;
            double variance = 0;
            foreach (var v in row) variance += (v - mean) * (v - mean);
            variance /= frames;
            var scale = 1.0 / (Math.Sqrt(variance) + 1e-5);
            for (int i = 0; i < row.Length; i++) row[i] = (float)((row[i] - mean) * scale);
        }
        return feats;
    }

    /// <summary>
    /// sherpa-onnx's silence check for this model (<c>CohereHasSignal</c>): normalised features stay near zero for
    /// digital silence (max |x| ≈ 0.09) and exceed 4 for anything with content, whatever the level.
    /// </summary>
    public static bool HasSignal(ReadOnlySpan<float> features)
    {
        foreach (var v in features)
            if (MathF.Abs(v) > 1f) return true;
        return false;
    }

    private static float[] BuildWindow()
    {
        // kaldi-native-fbank's "hann" is the periodic one (torch.hann_window's default).
        var w = new float[FrameLength];
        double a = 2 * Math.PI / FrameLength;
        for (int i = 0; i < FrameLength; i++) w[i] = (float)(0.5 - 0.5 * Math.Cos(a * i));
        return w;
    }

    private static float MelSlaney(float hz)
        => hz <= 1000 ? hz * 3 / 200.0f : 15 + MathF.Log(hz / 1000) * 14.545078505785561f;

    private static float InverseMelSlaney(float mel)
        => mel <= 15 ? 200.0f / 3 * mel : 1000 * MathF.Exp((mel - 15) * 0.06875177742094911f);

    /// <summary>kaldi-native-fbank's <c>InitLibrosaMelBanks</c> (Slaney scale, Slaney norm, 257 FFT bins).</summary>
    private static (int, float[])[] BuildMelBanks()
    {
        const float lowFreq = 0f;
        const float highFreq = SampleRate / 2f - 400f;
        const int fftBins = Fft / 2;
        float binWidth = (float)SampleRate / Fft;
        float melLow = MelSlaney(lowFreq), melHigh = MelSlaney(highFreq);
        float delta = (melHigh - melLow) / (NumBins + 1);

        var banks = new (int, float[])[NumBins];
        var weights = new float[fftBins + 1];
        for (int bin = 0; bin < NumBins; bin++)
        {
            float left = InverseMelSlaney(melLow + bin * delta);
            float centre = InverseMelSlaney(melLow + (bin + 1) * delta);
            float right = InverseMelSlaney(melLow + (bin + 2) * delta);
            int first = -1, last = -1;
            for (int i = 0; i <= fftBins; i++)
            {
                float hz = binWidth * i;
                weights[i] = 0;
                if (hz > left && hz < right)
                {
                    float w = hz <= centre ? (hz - left) / (centre - left) : (right - hz) / (right - centre);
                    weights[i] = w * (2 / (right - left));
                    if (first == -1) first = i;
                    last = i;
                }
            }
            banks[bin] = first == -1 ? (0, []) : (first, weights[first..(last + 1)]);
        }
        return banks;
    }

    private static void FftInPlace(double[] re, double[] im)
    {
        int n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }
        for (int len = 2; len <= n; len <<= 1)
        {
            double angle = -2 * Math.PI / len;
            double wRe = Math.Cos(angle), wIm = Math.Sin(angle);
            for (int i = 0; i < n; i += len)
            {
                double cRe = 1, cIm = 0;
                for (int k = 0; k < len / 2; k++)
                {
                    int a = i + k, b = a + len / 2;
                    double tRe = re[b] * cRe - im[b] * cIm;
                    double tIm = re[b] * cIm + im[b] * cRe;
                    re[b] = re[a] - tRe; im[b] = im[a] - tIm;
                    re[a] += tRe; im[a] += tIm;
                    double nRe = cRe * wRe - cIm * wIm;
                    cIm = cRe * wIm + cIm * wRe;
                    cRe = nRe;
                }
            }
        }
    }
}
