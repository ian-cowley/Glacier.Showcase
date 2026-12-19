namespace Glacier.NeuralZip.Demo;

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using Glacier.Bundle.Budgeting;
using Glacier.Codec.Compression.Entropy;
using Glacier.Codec.Hashing.Blake3;
using Glacier.Inference.Compression;
using Glacier.Inference.Engine;
using Glacier.Inference.Hardware;

/// <summary>
/// Live neural compressor plug-in backed by <c>Glacier.Inference</c> (<see cref="InferenceSession"/> +
/// <see cref="NeuralProbabilityProvider"/>) and <c>Glacier.Codec</c>'s 56-bit carry-safe
/// <see cref="RangeEncoder"/> / <see cref="RangeDecoder"/>.
/// Executes end-to-end lossless neural compression and decompression with BLAKE3 verification.
/// </summary>
public sealed class QwenNeuralCompressorPlugin : INeuralCompressorPlugin, IDisposable
{
    private static ReadOnlySpan<byte> Magic => "GNZP"u8;
    private const int HeaderBytes = 12;

    private readonly InferenceSession _session;
    private readonly NeuralProbabilityProvider _provider;
    private readonly uint[] _cdfBuffer;
    private readonly NeuralSurprisalScorerAdapter _surprisalAdapter;
    private bool _disposed;

    public QwenNeuralCompressorPlugin(string modelPath, int maxSeqLen = 2048)
    {
        ModelPath = modelPath;
        ModelName = Path.GetFileNameWithoutExtension(modelPath);
        _session = new InferenceSession(modelPath, maxSeqLen: maxSeqLen, engine: InferenceEngineType.Auto);

        PrecisionBits = DeterministicCdfQuantizer.ComputeRecommendedPrecisionBits(_session.VocabSize);
        var adaptOpts = new OnlineAdaptationOptions
        {
            EnableTemperatureCalibration = true,
            EnableCacheMixing = false
        };

        _provider = new NeuralProbabilityProvider(_session, PrecisionBits, adaptOpts, autoResetOnMaxSeqLen: true);
        _cdfBuffer = new uint[_session.VocabSize + 1];
        var scorerProvider = new NeuralProbabilityProvider(_session, PrecisionBits, OnlineAdaptationOptions.Disabled, autoResetOnMaxSeqLen: true);
        _surprisalAdapter = new NeuralSurprisalScorerAdapter(_session, scorerProvider);
    }

    public string ModelPath { get; }
    public string ModelName { get; }
    public int PrecisionBits { get; }
    public int VocabSize => _session.VocabSize;
    public string ActiveBackend => _session.ActiveBackend;
    public string ActiveDevice => _session.ActiveDevice;

    public string DisplayName => $"NeuralZip ({ModelName[..Math.Min(ModelName.Length, 10)]})";
    public ITokenSurprisalScorer? SurprisalScorer => _surprisalAdapter;

    /// <summary>
    /// Compresses <paramref name="utf8Payload"/> into a self-contained GNZP binary stream
    /// (12-byte header + fixed-point range-coded neural token bitstream).
    /// </summary>
    public byte[] Compress(ReadOnlySpan<byte> utf8Payload, out double theoreticalSurprisalBits, out int tokenCount)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        string text = Encoding.UTF8.GetString(utf8Payload);
        int[] tokens = text.Length == 0 ? Array.Empty<int>() : _session.Tokenizer.Encode(text);
        tokenCount = tokens.Length;

        bool useBos = _session.Tokenizer.BosTokenId >= 0;
        byte[] output = new byte[HeaderBytes + Math.Max(64, tokens.Length * 4 + 64)];
        Magic.CopyTo(output.AsSpan(0, 4));
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(4, 4), tokens.Length);
        output[8] = (byte)PrecisionBits;
        output[9] = useBos ? (byte)1 : (byte)0;
        output[10] = 0;
        output[11] = 0;

        var encoder = new RangeEncoder(output.AsSpan(HeaderBytes));
        _provider.Reset(useBosToken: useBos);

        double totalExactBits = 0.0;
        for (int t = 0; t < tokens.Length; t++)
        {
            int tok = tokens[t];
            totalExactBits += _provider.ComputeExactSurprisalBits(tok);
            _provider.ComputeNextCdf(_cdfBuffer);
            encoder.Encode(tok, _cdfBuffer, PrecisionBits);

            if (t + 1 < tokens.Length)
            {
                _provider.Advance(tok);
            }
        }

        encoder.Flush();
        theoreticalSurprisalBits = totalExactBits;
        return output.AsSpan(0, HeaderBytes + encoder.BytesWritten).ToArray();
    }

    /// <summary>
    /// Decompresses a GNZP binary stream back into exact UTF-8 bytes using token-by-token
    /// <see cref="RangeDecoder"/> decoding driven by the identical deterministic neural CDF stream.
    /// </summary>
    public byte[] Decompress(ReadOnlySpan<byte> compressed)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (compressed.Length < HeaderBytes || !compressed.Slice(0, 4).SequenceEqual(Magic))
            throw new InvalidDataException("Invalid GNZP header.");

        const int MaxGnzpTokens = 16 * 1024 * 1024;
        int tokenCount = BinaryPrimitives.ReadInt32LittleEndian(compressed.Slice(4, 4));
        if (tokenCount < 0 || tokenCount > MaxGnzpTokens)
            throw new InvalidDataException($"Invalid GNZP tokenCount: {tokenCount} (allowed 0..{MaxGnzpTokens}).");
        int precisionBits = compressed[8];
        bool useBos = (compressed[9] & 1) != 0;
        if (precisionBits != PrecisionBits)
            throw new InvalidDataException($"GNZP precision mismatch: stream={precisionBits}, provider={PrecisionBits}.");

        var decoder = new RangeDecoder(compressed.Slice(HeaderBytes));
        _provider.Reset(useBosToken: useBos);

        int initialCap = Math.Min(checked(tokenCount * 4), 16 * 1024 * 1024);
        using var ms = new MemoryStream(initialCap);
        for (int t = 0; t < tokenCount; t++)
        {
            _provider.ComputeNextCdf(_cdfBuffer);
            int tok = decoder.Decode(_cdfBuffer, precisionBits);
            byte[] pieceBytes = _session.Tokenizer.GetTokenBytes(tok);
            if (pieceBytes.Length > 0)
            {
                ms.Write(pieceBytes, 0, pieceBytes.Length);
            }

            if (t + 1 < tokenCount)
            {
                _provider.Advance(tok);
            }
        }

        return ms.ToArray();
    }

    public NeuralCompressionResult RunRoundTrip(ReadOnlySpan<byte> utf8Payload)
    {
        byte[] origHash = new byte[32];
        Blake3Hasher.Hash(utf8Payload, origHash);

        var sw = Stopwatch.StartNew();
        byte[] compressed = Compress(utf8Payload, out double theoreticalBits, out _);
        sw.Stop();
        double encMs = sw.Elapsed.TotalMilliseconds;

        sw.Restart();
        byte[] decompressed = Decompress(compressed);
        sw.Stop();
        double decMs = sw.Elapsed.TotalMilliseconds;

        byte[] decHash = new byte[32];
        Blake3Hasher.Hash(decompressed, decHash);
        bool bitExact = decompressed.Length == utf8Payload.Length && origHash.AsSpan().SequenceEqual(decHash);

        return new NeuralCompressionResult(
            ModelName,
            utf8Payload.Length,
            compressed.Length,
            theoreticalBits,
            encMs,
            decMs,
            bitExact);
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _session.Dispose();
            _disposed = true;
        }
    }
}

/// <summary>
/// Adapts <c>Glacier.Inference</c>'s <see cref="NeuralProbabilityProvider"/> to <c>Glacier.Bundle</c>'s
/// <see cref="ITokenSurprisalScorer"/> so <c>CompactionStrategy.EntropyPrune</c> can run with real LLM surprisal.
/// </summary>
public sealed class NeuralSurprisalScorerAdapter : ITokenSurprisalScorer
{
    private readonly InferenceSession _session;
    private readonly NeuralProbabilityProvider _provider;
    private string? _cachedText;
    private string? _cachedContext;
    private IReadOnlyList<ScoredTextSpan>? _cachedSpans;

    public NeuralSurprisalScorerAdapter(InferenceSession session, NeuralProbabilityProvider provider)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
    }

    public double ScoreSurprisalBits(ReadOnlySpan<char> text, ReadOnlySpan<char> context = default)
    {
        if (text.IsEmpty)
            return 0.0;

        bool useBos = _session.Tokenizer.BosTokenId >= 0;
        _provider.Reset(useBosToken: useBos);

        if (!context.IsEmpty)
        {
            int[] ctxTokens = _session.Tokenizer.Encode(context.ToString());
            for (int i = 0; i < ctxTokens.Length; i++)
            {
                _provider.Advance(ctxTokens[i]);
            }
        }

        int[] textTokens = _session.Tokenizer.Encode(text.ToString());
        double totalBits = 0.0;
        for (int i = 0; i < textTokens.Length; i++)
        {
            int tok = textTokens[i];
            totalBits += _provider.ComputeExactSurprisalBits(tok);
            if (i + 1 < textTokens.Length)
            {
                _provider.Advance(tok);
            }
        }
        return totalBits;
    }

    public IReadOnlyList<ScoredTextSpan> ScoreSpans(string text, ReadOnlySpan<char> context = default)
    {
        if (string.IsNullOrEmpty(text))
            return Array.Empty<ScoredTextSpan>();

        string ctxKey = context.IsEmpty ? string.Empty : context.ToString();
        if (_cachedSpans is not null &&
            string.Equals(_cachedText, text, StringComparison.Ordinal) &&
            string.Equals(_cachedContext, ctxKey, StringComparison.Ordinal))
        {
            return _cachedSpans;
        }

        // Segment into non-empty lines excluding trailing CR/LF (matching AdaptiveMarkovSurprisalScorer)
        var lineRanges = new List<(int Start, int Length)>();
        int pos = 0;
        while (pos < text.Length)
        {
            int nl = text.IndexOf('\n', pos);
            int lineEnd = nl < 0 ? text.Length : nl;
            int trimEnd = lineEnd;
            while (trimEnd > pos && (text[trimEnd - 1] == '\r' || text[trimEnd - 1] == ' ' || text[trimEnd - 1] == '\t'))
            {
                trimEnd--;
            }

            int len = trimEnd - pos;
            if (len > 0)
            {
                lineRanges.Add((pos, len));
            }
            pos = nl < 0 ? text.Length : nl + 1;
        }

        // Single causal neural pass across context + lines.
        bool useBos = _session.Tokenizer.BosTokenId >= 0;
        _provider.Reset(useBosToken: useBos);

        if (!context.IsEmpty)
        {
            int[] ctxTokens = _session.Tokenizer.Encode(ctxKey);
            for (int i = 0; i < ctxTokens.Length; i++)
            {
                _provider.Advance(ctxTokens[i]);
            }
        }

        int nlTok = _session.Tokenizer.TryGetTokenId("\n", out int resolvedNl) ? resolvedNl : -1;
        var segments = new string[lineRanges.Count];
        var rawBits = new double[lineRanges.Count];
        var minBitsByLine = new Dictionary<string, double>(StringComparer.Ordinal);

        for (int idx = 0; idx < lineRanges.Count; idx++)
        {
            var (start, len) = lineRanges[idx];
            string segment = text.Substring(start, len);
            segments[idx] = segment;
            int[] tokens = _session.Tokenizer.Encode(segment);

            double bits = 0.0;
            for (int t = 0; t < tokens.Length; t++)
            {
                int tok = tokens[t];
                bits += _provider.ComputeExactSurprisalBits(tok);
                _provider.Advance(tok);
            }

            if (nlTok >= 0 && idx + 1 < lineRanges.Count)
            {
                _provider.Advance(nlTok);
            }

            rawBits[idx] = bits;
            if (!minBitsByLine.TryGetValue(segment, out double existingMin) || bits < existingMin)
            {
                minBitsByLine[segment] = bits;
            }
        }

        // Eliminate cold-start bias on repeated boilerplate lines (equivalent to bidirectional
        // conditioning for repeated spans without paying for a second GPU forward pass).
        var scored = new List<ScoredTextSpan>(lineRanges.Count);
        for (int idx = 0; idx < lineRanges.Count; idx++)
        {
            var (start, len) = lineRanges[idx];
            double bits = minBitsByLine[segments[idx]];
            double bpc = len > 0 ? bits / len : 0.0;
            scored.Add(new ScoredTextSpan(start, len, bits, bpc));
        }

        _cachedText = text;
        _cachedContext = ctxKey;
        _cachedSpans = scored;
        return scored;
    }
}
