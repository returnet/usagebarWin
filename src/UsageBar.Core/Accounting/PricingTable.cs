using System;
using System.Collections.Generic;

namespace UsageBar.Core.Accounting
{
    public sealed class ModelPrice
    {
        public double Input;
        public double Write5m;
        public double Write1h;
        public double Read;
        public double Output;
        public bool HasLongTier;
        public long LongThreshold;
        public double LongInput;
        public double LongWrite5m;
        public double LongWrite1h;
        public double LongRead;
        public double LongOutput;

        public ModelPrice(double input, double write5m, double write1h, double read, double output)
        {
            Input = input;
            Write5m = write5m;
            Write1h = write1h;
            Read = read;
            Output = output;
        }

        public ModelPrice(
            double input, double write5m, double write1h, double read, double output,
            long longThreshold,
            double longInput, double longWrite5m, double longWrite1h, double longRead, double longOutput)
            : this(input, write5m, write1h, read, output)
        {
            HasLongTier = true;
            LongThreshold = longThreshold;
            LongInput = longInput;
            LongWrite5m = longWrite5m;
            LongWrite1h = longWrite1h;
            LongRead = longRead;
            LongOutput = longOutput;
        }

        public double CalculateMicroUsd(long n0, long n1, long n2, long n3, long n4)
        {
            long prompt = n0 + n1 + n2 + n3;
            if (HasLongTier && prompt > LongThreshold)
            {
                return n0 * LongInput + n1 * LongWrite5m + n2 * LongWrite1h + n3 * LongRead + n4 * LongOutput;
            }
            return n0 * Input + n1 * Write5m + n2 * Write1h + n3 * Read + n4 * Output;
        }
    }

    public static class PricingTable
    {
        // Standard USD per million tokens as of 2026-12-25 (matching upstream UsageFetch.applescript)
        private static readonly Dictionary<string, ModelPrice> Prices = new Dictionary<string, ModelPrice>(StringComparer.Ordinal)
        {
            { "claude-opus-5-6", new ModelPrice(4, 5, 8, 0.20, 20) },
            { "claude-opus-5-5", new ModelPrice(4, 5, 8, 0.20, 20) },
            { "claude-sonnet-5-6", new ModelPrice(2, 2.5, 4, 0.10, 10) },
            { "claude-sonnet-5-5", new ModelPrice(2, 2.5, 4, 0.10, 10) },
            { "claude-fable-5-2", new ModelPrice(8, 10, 16, 0.20, 40) },
            { "claude-haiku-5-5", new ModelPrice(0.10, 0.125, 0.20, 0.01, 0.50, 100000, 0.50, 0.625, 1, 0.05, 2.50) },
            { "gpt-6.3-astra", new ModelPrice(8, 0, 0, 0.40, 40, 272000, 16, 0, 0, 0.80, 60) },
            { "gpt-6.2-astra", new ModelPrice(8, 0, 0, 0.40, 40, 272000, 16, 0, 0, 0.80, 60) },
            { "gpt-6.2-sol", new ModelPrice(2, 0, 0, 0.10, 10, 272000, 4, 0, 0, 0.20, 15) },
            { "gpt-6.1-terra", new ModelPrice(1, 0, 0, 0.05, 5, 272000, 2, 0, 0, 0.10, 7.5) },
            { "gemini-4-neon", new ModelPrice(3, 0, 0, 0.15, 15) },
            { "gemini-4-carbon", new ModelPrice(4, 0, 0, 0.20, 20) },
            { "gemini-4-hydrogen", new ModelPrice(1.5, 0, 0, 0.075, 7.5) },
            { "gemini-helium", new ModelPrice(1.5, 0, 0, 0.075, 7.5) },
            { "gemini-4-helium", new ModelPrice(1.5, 0, 0, 0.075, 7.5) },
            { "gpt-6-luna", new ModelPrice(0.10, 0, 0, 0.01, 0.50, 272000, 0.20, 0, 0, 0.02, 0.75) }
        };

        public static bool Contains(string model)
        {
            if (string.IsNullOrEmpty(model)) return false;
            return Prices.ContainsKey(model);
        }

        public static ModelPrice Get(string model)
        {
            if (string.IsNullOrEmpty(model)) return null;
            ModelPrice p;
            return Prices.TryGetValue(model, out p) ? p : null;
        }
    }
}
