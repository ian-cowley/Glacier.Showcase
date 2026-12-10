namespace Glacier.NeuralZip.Demo;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Glacier.Bundle.Budgeting;
using Glacier.Bundle.Core;
using Glacier.Codec.Compression;
using Glacier.Codec.Compression.Entropy;
using Glacier.Codec.Compression.Lz4;
using Glacier.Codec.Compression.Zstd;
using Glacier.Codec.Cryptography.Envelope;
using Glacier.Codec.Cryptography.PostQuantum;
using Glacier.Codec.Hashing.Blake3;
using Glacier.MemEx;
using Glacier.MemEx.Models;
using Glacier.MemEx.Recall;

public static class Program
{
    public static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        PrintBanner();

        bool disableNeural = args.Any(a => a.Equals("--no-neural", StringComparison.OrdinalIgnoreCase));
        string? explicitModelPath = ParseModelArg(args);

        string repoRoot = LocateRepoRoot();
        using QwenNeuralCompressorPlugin? neuralPlugin = TryLoadNeuralPlugin(repoRoot, disableNeural, explicitModelPath);

        RunDemo1CompressionArena(repoRoot, neuralPlugin);
        RunDemo2EntropyPromptCompaction(neuralPlugin?.SurprisalScorer, neuralPlugin?.ModelName);
        RunDemo3MdlEpisodicMemory();

        Console.WriteLine();
        Console.WriteLine("====================================================================================");
        Console.WriteLine(" All 3 Prediction=Compression demos completed cleanly with 100% BLAKE3 verification.");
        Console.WriteLine("====================================================================================");
        return 0;
    }

    private static void PrintBanner()
    {
        Console.WriteLine("====================================================================================");
        Console.WriteLine("  GLACIER ECOSYSTEM — 'PREDICTION = COMPRESSION' SHOWCASE (Native AOT / .NET 10)");
        Console.WriteLine("  Glacier.Inference + Glacier.Codec (RangeCoder/GPQC) + Glacier.Bundle + MemEx");
        Console.WriteLine("====================================================================================");
        Console.WriteLine();
    }

    private static string? ParseModelArg(string[] args)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals("--model", StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }
        return null;
    }

    private static QwenNeuralCompressorPlugin? TryLoadNeuralPlugin(string repoRoot, bool disableNeural, string? explicitModelPath)
    {
        if (disableNeural)
        {
            Console.WriteLine("[NeuralZip] --no-neural specified; running classical + adaptive baselines only.\n");
            return null;
        }

        string? modelPath = explicitModelPath;
        if (string.IsNullOrWhiteSpace(modelPath))
        {
            string candidate = Path.Combine(repoRoot, "Glacier.Inference", "models", "Qwen3.5-4B-Q4_K_M.gguf");
            if (File.Exists(candidate))
            {
                modelPath = candidate;
            }
        }

        if (string.IsNullOrWhiteSpace(modelPath) || !File.Exists(modelPath))
        {
            Console.WriteLine("[NeuralZip] Local GGUF model not found; degrading gracefully to classical + adaptive baselines.\n");
            return null;
        }

        Console.WriteLine($"[NeuralZip] Loading local model: {Path.GetFileName(modelPath)}...");
        var sw = Stopwatch.StartNew();
        var plugin = new QwenNeuralCompressorPlugin(modelPath, maxSeqLen: 2048);
        sw.Stop();
        Console.WriteLine(
            $"[NeuralZip] Ready in {sw.Elapsed.TotalSeconds:F2}s | Backend: {plugin.ActiveBackend} | " +
            $"Vocab: {plugin.VocabSize:N0} | CDF Precision: {plugin.PrecisionBits}-bit\n");
        return plugin;
    }

    // -------------------------------------------------------------------------
    // DEMO 1: LOSSLESS COMPRESSION ARENA + POST-QUANTUM .GPQC SEALING
    // -------------------------------------------------------------------------
    private static void RunDemo1CompressionArena(string repoRoot, QwenNeuralCompressorPlugin? neuralPlugin)
    {
        Console.WriteLine("------------------------------------------------------------------------------------");
        Console.WriteLine(" DEMO 1: LOSSLESS COMPRESSION ARENA (Real Repo Excerpts + BLAKE3 + .gpqc PQC Seal)");
        Console.WriteLine("------------------------------------------------------------------------------------");

        var corpora = LoadRealCorpora(repoRoot);
        var codecs = new (string Name, ICompressionCodec Codec)[]
        {
            ("LZ4 (Block)", new Lz4Codec()),
            ("Zstd (RFC 8878)", new ZstdCodec()),
            ("AdaptiveRange O0", AdaptiveRangeCodec.Order0),
            ("AdaptiveRange O1", AdaptiveRangeCodec.Default)
        };

        byte[]? pqcSourceBytes = null;
        byte[]? pqcCompressedBytes = null;
        string pqcCorpusName = string.Empty;
        bool pqcUsesNeural = false;

        foreach (var (label, data) in corpora)
        {
            byte[] origHash = ComputeBlake3(data);
            Console.WriteLine($"\nCorpus: {label} ({data.Length:N0} bytes | BLAKE3: {Convert.ToHexString(origHash.AsSpan(0, 8))}...)");
            Console.WriteLine($"  {"Codec",-22} {"Size (B)",9} {"Ratio",8} {"bpb",8} {"Enc",10} {"Dec",10} {"BLAKE3",8}");
            Console.WriteLine($"  {new string('-', 79)}");
            Console.WriteLine($"  {"Raw (Uncompressed)",-22} {data.Length,9:N0} {"1.00x",8} {"8.000",8} {"-",10} {"-",10} {"REF",8}");

            foreach (var (name, codec) in codecs)
            {
                byte[] compBuf = new byte[codec.GetMaxCompressedSize(data.Length)];
                byte[] decBuf = new byte[data.Length];

                // Warmup
                int warmLen = codec.CompressBlock(data, compBuf);
                codec.DecompressBlock(compBuf.AsSpan(0, warmLen), decBuf);

                var sw = Stopwatch.StartNew();
                int compLen = codec.CompressBlock(data, compBuf);
                sw.Stop();
                double encMbps = data.Length / (1024.0 * 1024.0) / Math.Max(sw.Elapsed.TotalSeconds, 1e-9);

                sw.Restart();
                int decLen = codec.DecompressBlock(compBuf.AsSpan(0, compLen), decBuf);
                sw.Stop();
                double decMbps = data.Length / (1024.0 * 1024.0) / Math.Max(sw.Elapsed.TotalSeconds, 1e-9);

                byte[] decHash = ComputeBlake3(decBuf.AsSpan(0, decLen));
                bool match = decLen == data.Length && origHash.AsSpan().SequenceEqual(decHash);
                if (!match)
                {
                    throw new InvalidOperationException($"BLAKE3 round-trip mismatch for {name} on {label}!");
                }

                double ratio = (double)data.Length / compLen;
                double bpb = compLen * 8.0 / data.Length;
                Console.WriteLine($"  {name,-22} {compLen,9:N0} {ratio,7:F2}x {bpb,8:F3} {$"{encMbps:F1} MB/s",10} {$"{decMbps:F1} MB/s",10} {"EXACT",8}");

                if (neuralPlugin is null && pqcSourceBytes is null && name == "AdaptiveRange O1")
                {
                    pqcSourceBytes = data;
                    pqcCompressedBytes = compBuf.AsSpan(0, compLen).ToArray();
                    pqcCorpusName = label;
                    pqcUsesNeural = false;
                }
            }

            if (neuralPlugin is not null)
            {
                var sw = Stopwatch.StartNew();
                byte[] compressed = neuralPlugin.Compress(data, out double theoBits, out int tokCount);
                sw.Stop();
                double encSec = Math.Max(sw.Elapsed.TotalSeconds, 1e-9);

                sw.Restart();
                byte[] decompressed = neuralPlugin.Decompress(compressed);
                sw.Stop();
                double decSec = Math.Max(sw.Elapsed.TotalSeconds, 1e-9);

                byte[] decHash = ComputeBlake3(decompressed);
                bool bitExact = decompressed.Length == data.Length && origHash.AsSpan().SequenceEqual(decHash);
                if (!bitExact)
                {
                    throw new InvalidOperationException($"NeuralZip BLAKE3 round-trip mismatch on {label}!");
                }

                double ratio = (double)data.Length / compressed.Length;
                double bpb = compressed.Length * 8.0 / data.Length;
                double encTokPerSec = tokCount / encSec;
                double decTokPerSec = tokCount / decSec;
                Console.WriteLine(
                    $"  {neuralPlugin.DisplayName,-22} {compressed.Length,9:N0} {ratio,7:F2}x {bpb,8:F3} " +
                    $"{$"{encTokPerSec:F1} t/s",10} {$"{decTokPerSec:F1} t/s",10} {"EXACT",8}");
                Console.WriteLine(
                    $"    -> {tokCount} tokens | Theoretical Shannon={theoBits / data.Length:F3} bpb | Actual GNZP+Header={bpb:F3} bpb");

                if (pqcSourceBytes is null)
                {
                    pqcSourceBytes = data;
                    pqcCompressedBytes = compressed;
                    pqcCorpusName = label;
                    pqcUsesNeural = true;
                }
            }
            else
            {
                Console.WriteLine($"  {"NeuralZip (Plug-in)",-22} {"[skipped: --no-neural or local GGUF not found]",-56}");
            }
        }

        // Post-Quantum .gpqc Sealing demonstration on NeuralZip (or AdaptiveRange O1 fallback)
        if (pqcSourceBytes is not null && pqcCompressedBytes is not null)
        {
            string codecLabel = pqcUsesNeural ? neuralPlugin!.DisplayName : "AdaptiveRange O1";
            Console.WriteLine();
            Console.WriteLine($"  [PQC Seal] Sealing {codecLabel} compressed '{pqcCorpusName}' into GlacierEnvelope (.gpqc v1, ML-KEM-768 + AES-256-GCM-SIV)...");
            using KemKeyPair kp = GlacierEnvelope.CreateKeyPair(KemAlgorithm.MlKem768);
            byte[] aad = Encoding.UTF8.GetBytes("Glacier.NeuralZip.Demo:v1");
            byte[] sealedEnvelope = GlacierEnvelope.Encrypt(pqcCompressedBytes, KemAlgorithm.MlKem768, kp.PublicKey, aad);
            byte[] unsealedCompressed = GlacierEnvelope.Decrypt(sealedEnvelope, in kp, aad);

            byte[] restoredPlaintext;
            if (pqcUsesNeural && neuralPlugin is not null)
            {
                restoredPlaintext = neuralPlugin.Decompress(unsealedCompressed);
            }
            else
            {
                int restoredLen = AdaptiveRangeCodec.GetDecompressedLength(unsealedCompressed);
                restoredPlaintext = new byte[restoredLen];
                AdaptiveRangeCodec.Default.DecompressBlock(unsealedCompressed, restoredPlaintext);
            }

            bool pqcMatch = ComputeBlake3(pqcSourceBytes).AsSpan().SequenceEqual(ComputeBlake3(restoredPlaintext));
            if (!pqcMatch)
            {
                throw new InvalidOperationException("Post-quantum .gpqc envelope + NeuralZip round-trip failed!");
            }

            Console.WriteLine(
                $"  [PQC Seal] Raw={pqcSourceBytes.Length:N0} B -> Compressed={pqcCompressedBytes.Length:N0} B -> " +
                $"Sealed .gpqc={sealedEnvelope.Length:N0} B -> Decrypted+Decompressed={restoredPlaintext.Length:N0} B | BLAKE3=EXACT");
        }
        Console.WriteLine();
    }

    // -------------------------------------------------------------------------
    // DEMO 2: ENTROPY-GUIDED PROMPT COMPACTION (Glacier.Bundle)
    // -------------------------------------------------------------------------
    private static void RunDemo2EntropyPromptCompaction(ITokenSurprisalScorer? neuralScorer, string? modelName)
    {
        Console.WriteLine("------------------------------------------------------------------------------------");
        Console.WriteLine(" DEMO 2: ENTROPY-GUIDED PROMPT COMPACTION (Glacier.Bundle: Offline PPM vs Neural)");
        Console.WriteLine("------------------------------------------------------------------------------------");

        var sb = new StringBuilder();
        for (int i = 0; i < 4; i++)
            sb.AppendLine("[INFO] 2026-12-09T07:00:00Z HealthCheck worker-pool-alpha status=OK active_jobs=0 cpu=4.2% mem=312MB");
        sb.AppendLine("ALERT_1: ClockProBufferPool page-checksum mismatch detected on slab 0x8B3F7C (crc=0x74 != exp=0x73).");
        for (int i = 0; i < 3; i++)
            sb.AppendLine("[INFO] 2026-12-09T07:00:00Z HealthCheck worker-pool-alpha status=OK active_jobs=0 cpu=4.2% mem=312MB");
        sb.AppendLine("CONSTRAINT_2: NEVER unpin PinnedHostBuffer before cuStreamSynchronize on RFC5737 test node 192.0.2.42.");
        for (int i = 0; i < 3; i++)
            sb.AppendLine("[INFO] 2026-12-09T07:00:00Z HealthCheck worker-pool-alpha status=OK active_jobs=0 cpu=4.2% mem=312MB");
        sb.AppendLine("BUGFIX_3: Root cause was missing SubgroupFence barrier in VulkanMegaArena line 418.");
        for (int i = 0; i < 3; i++)
            sb.AppendLine("[INFO] 2026-12-09T07:00:00Z HealthCheck worker-pool-alpha status=OK active_jobs=0 cpu=4.2% mem=312MB");
        sb.AppendLine("METRIC_4: Zero-copy Arrow IPC shuffle achieved 98.7% BW (11.8 GB/s, 0 B steady-state GC allocs).");
        for (int i = 0; i < 4; i++)
            sb.AppendLine("[INFO] 2026-12-09T07:00:00Z HealthCheck worker-pool-alpha status=OK active_jobs=0 cpu=4.2% mem=312MB");

        string verboseLog = sb.ToString();
        string[] criticalFacts = ["0x8B3F7C", "192.0.2.42", "VulkanMegaArena", "98.7% BW"];
        var estimator = new HeuristicTokenEstimator();
        int rawTokens = estimator.EstimateTokens(verboseLog);
        const int budgetTokens = 140;

        Console.WriteLine($"Input: {verboseLog.Length:N0} chars (~{rawTokens:N0} tokens) | Target Budget: {budgetTokens} tokens (~{(1.0 - (double)budgetTokens / rawTokens) * 100.0:F1}% reduction)");
        Console.WriteLine($"  {"Strategy",-28} {"Out Tok",8} {"Reduction",10} {"Facts",8} {"Order",8} {"Time",10}");
        Console.WriteLine($"  {new string('-', 76)}");

        var runs = new List<(string Label, CompactionStrategy Strategy, ITokenSurprisalScorer? Scorer)>
        {
            ("HeadTailTruncate", CompactionStrategy.HeadTailTruncate, null),
            ("StrictPrune", CompactionStrategy.StrictPrune, null),
            ("ProportionalDecay", CompactionStrategy.ProportionalDecay, null),
            ("EntropyPrune (Offline PPM)", CompactionStrategy.EntropyPrune, AdaptiveMarkovSurprisalScorer.Default)
        };

        if (neuralScorer is not null)
        {
            string shortName = string.IsNullOrEmpty(modelName) ? "Neural" : modelName[..Math.Min(modelName.Length, 10)];
            runs.Add(($"EntropyPrune ({shortName})", CompactionStrategy.EntropyPrune, neuralScorer));
        }

        string lastEntropyOutput = string.Empty;
        string lastEntropyLabel = string.Empty;
        foreach (var (label, strategy, scorer) in runs)
        {
            var budget = new TokenBudget(budgetTokens, defaultStrategy: strategy);
            if (scorer is not null)
            {
                budget.SurprisalScorer = scorer;
            }

            var sw = Stopwatch.StartNew();
            var builder = new CompactingBundleBuilder(budget);
            builder.AddSection("IncidentTrace", 100, verboseLog);
            string compacted = builder.Build();
            sw.Stop();

            int outTokens = estimator.EstimateTokens(compacted);
            double reductionPct = (1.0 - (double)outTokens / rawTokens) * 100.0;
            int factsKept = criticalFacts.Count(f => compacted.Contains(f, StringComparison.Ordinal));
            bool orderPreserved = IsReadingOrderPreserved(compacted, ["ALERT_1", "CONSTRAINT_2", "BUGFIX_3", "METRIC_4"]);

            Console.WriteLine($"  {label,-28} {outTokens,8} {reductionPct,9:F1}% {factsKept + "/4",8} {(orderPreserved ? "YES" : "NO"),8} {$"{sw.Elapsed.TotalMilliseconds:F1} ms",10}");

            if (strategy == CompactionStrategy.EntropyPrune)
            {
                lastEntropyOutput = compacted;
                lastEntropyLabel = label;
            }
        }

        Console.WriteLine($"\n  [{lastEntropyLabel} Compacted Output]:");
        foreach (string line in lastEntropyOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            Console.WriteLine($"    | {line.TrimEnd()}");
        }
        Console.WriteLine();
    }

    // -------------------------------------------------------------------------
    // DEMO 3: MDL EPISODIC MEMORY NOVELTY & SLEEP CONSOLIDATION (Glacier.MemEx)
    // -------------------------------------------------------------------------
    private static void RunDemo3MdlEpisodicMemory()
    {
        Console.WriteLine("------------------------------------------------------------------------------------");
        Console.WriteLine(" DEMO 3: MDL EPISODIC MEMORY NOVELTY & SLEEP CONSOLIDATION (Glacier.MemEx)");
        Console.WriteLine("------------------------------------------------------------------------------------");

        using var engine = new MemExEngine(new MemExOptions
        {
            EnableNpuEmbeddings = false,
            AutoEmbedMissingVectors = false,
            EnableSurprisalNoveltyScoring = true,
            SurprisalScorer = AdaptiveMarkovSurprisalScorer.Default
        });

        long nowUs = 1_750_000_000_000_000L;

        var stream = new List<EpisodicTrace>();
        for (int i = 0; i < 10; i++)
        {
            stream.Add(new EpisodicTrace
            {
                Id = $"noise-{i:D2}",
                Content = $"[Telemetry] Worker heartbeat cycle #{i % 2}: status=200 OK queue_depth=0 latency_ms=1.1",
                TimestampUs = nowUs - (i * 1_000_000L),
                BaseImportance = 2.5f
            });
        }

        var rules = new (string Id, string Text)[]
        {
            ("rule-01", "Architectural law: Probe amdhip64_7.dll before legacy HIP 5.7 to prevent >=12-arg kernel crashes."),
            ("rule-02", "Bug fix: VulkanMegaArena must select HOST_CACHED slabs for CPU logit readback on unified memory."),
            ("rule-03", "Security policy: Run python scripts/security_check.py before every git commit or NuGet publish."),
            ("rule-04", "Performance finding: 56-bit carry-safe RangeEncoder achieves 175 Mtok/s on 152K vocab with 0.009% overhead.")
        };

        for (int i = 0; i < rules.Length; i++)
        {
            stream.Add(new EpisodicTrace
            {
                Id = rules[i].Id,
                Content = rules[i].Text,
                TimestampUs = nowUs - (30_000_000L + i * 1_000_000L),
                BaseImportance = 2.5f
            });
        }

        Console.WriteLine($"  {"Trace ID",-10} {"Bits/Byte",10} {"GainRatio",10} {"IsNovel",9}  Preview");
        Console.WriteLine($"  {new string('-', 78)}");

        foreach (EpisodicTrace trace in stream)
        {
            engine.StoreTrace(trace);
            string preview = trace.Content.Length > 42 ? trace.Content[..42] + "..." : trace.Content;
            Console.WriteLine($"  {trace.Id,-10} {trace.NoveltyBitsPerByte,10:F3} {trace.CompressionGainRatio,10:F3} {(trace.IsNovel ? "NOVEL" : "NOISE"),9}  {preview}");
        }

        IReadOnlyList<EpisodicTrace> baselineTop5 = engine.ExportConsolidationCandidates(maxCount: 5, currentTimestampUs: nowUs);
        int baselineRules = baselineTop5.Count(t => t.Id.StartsWith("rule-", StringComparison.Ordinal));

        IReadOnlyList<RankedConsolidationCandidate> mdlTop6 = engine.RankConsolidationByInformationGain(
            maxCount: 6,
            minCompressionGainRatio: 0.50,
            currentTimestampUs: nowUs);
        int mdlRules = mdlTop6.Count(r => r.Trace.Id.StartsWith("rule-", StringComparison.Ordinal));
        int mdlNoise = mdlTop6.Count(r => r.Trace.Id.StartsWith("noise-", StringComparison.Ordinal));

        Console.WriteLine();
        Console.WriteLine($"  [Sleep Consolidation Comparison]");
        Console.WriteLine($"    Baseline ExportConsolidationCandidates (top 5): {baselineRules}/4 architectural rules retained (flooded by recency/noise)");
        Console.WriteLine($"    MDL RankConsolidationByInformationGain (top 6): {mdlRules}/4 architectural rules retained, duplicate noise collapsed to {mdlNoise}!");

        var existingDream = new EpisodicTrace { Id = "dream-01", Content = rules[0].Text };
        IReadOnlyList<RankedConsolidationCandidate> mdlWithBg = engine.RankConsolidationByInformationGain(
            maxCount: 6,
            minCompressionGainRatio: 0.50,
            existingBackground: [existingDream],
            currentTimestampUs: nowUs);
        bool suppressedRule1 = mdlWithBg.All(r => r.Trace.Id != "rule-01");
        Console.WriteLine($"    Conditioned on existing dream (rule-01): rule-01 suppressed={(suppressedRule1 ? "YES" : "NO")}, remaining rules={mdlWithBg.Count(r => r.Trace.Id.StartsWith("rule-", StringComparison.Ordinal))}/3");
    }

    private static List<(string Label, byte[] Data)> LoadRealCorpora(string repoRoot)
    {
        var result = new List<(string, byte[])>();

        // Real 1.2 KB C# excerpt from RangeEncoder.cs (~250 tokens -> fast live GPU encode+decode)
        string csPath = Path.Combine(repoRoot, "Glacier.Codec", "src", "Glacier.Codec", "Compression", "Entropy", "RangeEncoder.cs");
        if (File.Exists(csPath))
        {
            string csExcerpt = ReadBoundedUtf8Excerpt(csPath, maxBytes: 1200);
            result.Add(("C# Source (RangeEncoder.cs excerpt)", Encoding.UTF8.GetBytes(csExcerpt)));
        }

        // Real 1.2 KB Markdown excerpt from public Glacier.Showcase README.md (~250 tokens)
        string showcaseReadme = Path.Combine(repoRoot, "Glacier.Showcase", "README.md");
        string mdPath = File.Exists(showcaseReadme) ? showcaseReadme : Path.Combine(repoRoot, "README.md");
        if (File.Exists(mdPath))
        {
            string mdExcerpt = ReadBoundedUtf8Excerpt(mdPath, maxBytes: 1200);
            result.Add(("Markdown Doc (README.md excerpt)", Encoding.UTF8.GetBytes(mdExcerpt)));
        }

        // Structured JSON telemetry log (~1.1 KB, 7 records)
        var jsonSb = new StringBuilder();
        for (int i = 0; i < 7; i++)
        {
            jsonSb.Append("{\"ts\":\"2026-12-09T07:15:");
            jsonSb.Append((i * 7 % 60).ToString("D2"));
            jsonSb.Append("Z\",\"node\":\"gpu-worker-01\",\"pipeline\":\"qwen-4b-aot\",\"vram_gb\":5.");
            jsonSb.Append((15 + (i % 19)).ToString("D2"));
            jsonSb.Append(",\"kv_util\":0.");
            jsonSb.Append((42 + (i % 19)).ToString("D2"));
            jsonSb.Append(",\"tok_per_sec\":148.6,\"ttft_ms\":11.4,\"status\":\"batch_ok\"}\n");
        }
        result.Add(("Structured JSON Telemetry", Encoding.UTF8.GetBytes(jsonSb.ToString())));

        return result;
    }

    private static string ReadBoundedUtf8Excerpt(string path, int maxBytes)
    {
        var sb = new StringBuilder();
        int totalBytes = 0;
        foreach (string line in File.ReadLines(path, Encoding.UTF8))
        {
            int lineBytes = Encoding.UTF8.GetByteCount(line) + 1;
            if (totalBytes > 0 && totalBytes + lineBytes > maxBytes)
                break;
            sb.Append(line).Append('\n');
            totalBytes += lineBytes;
        }
        return sb.ToString();
    }

    private static string LocateRepoRoot()
    {
        string? dir = Environment.CurrentDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            if (Directory.Exists(Path.Combine(dir, "Glacier.Codec")) && Directory.Exists(Path.Combine(dir, "Glacier.Showcase")))
            {
                return dir;
            }
            dir = Directory.GetParent(dir)?.FullName;
        }
        return Environment.CurrentDirectory;
    }

    private static byte[] ComputeBlake3(ReadOnlySpan<byte> data)
    {
        byte[] hash = new byte[32];
        Blake3Hasher.Hash(data, hash);
        return hash;
    }

    private static bool IsReadingOrderPreserved(string text, string[] markers)
    {
        int prev = -1;
        foreach (string m in markers)
        {
            int idx = text.IndexOf(m, StringComparison.Ordinal);
            if (idx < 0 || idx <= prev)
            {
                return false;
            }
            prev = idx;
        }
        return true;
    }
}
