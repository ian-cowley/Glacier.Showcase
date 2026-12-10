namespace Glacier.NeuralZip.Demo;

using System;
using Glacier.Bundle.Budgeting;

/// <summary>
/// Result of compressing and decompressing a payload via a neural predictor + <c>Glacier.Codec</c> Range Coder.
/// </summary>
public readonly record struct NeuralCompressionResult(
    string ModelName,
    int RawBytes,
    int CompressedBytes,
    double TheoreticalSurprisalBits,
    double EncodeMs,
    double DecodeMs,
    bool BitExactMatch);

/// <summary>
/// Clean plug-in contract for wiring <c>Glacier.Inference</c> neural next-token prediction
/// into Demo 1 (Lossless Compression Arena) and Demos 2-3 (Neural Surprisal Scorer).
/// </summary>
public interface INeuralCompressorPlugin
{
    /// <summary>Human-readable label (e.g., "Qwen2.5-0.5B + RangeCoder").</summary>
    string DisplayName { get; }

    /// <summary>Optional neural <see cref="ITokenSurprisalScorer"/> to plug into <c>Glacier.Bundle</c> / <c>Glacier.MemEx</c>.</summary>
    ITokenSurprisalScorer? SurprisalScorer { get; }

    /// <summary>
    /// Compresses <paramref name="utf8Payload"/> using deterministic quantized CDFs + <c>RangeEncoder</c>,
    /// decompresses via <c>RangeDecoder</c>, and returns round-trip metrics.
    /// </summary>
    NeuralCompressionResult RunRoundTrip(ReadOnlySpan<byte> utf8Payload);
}
