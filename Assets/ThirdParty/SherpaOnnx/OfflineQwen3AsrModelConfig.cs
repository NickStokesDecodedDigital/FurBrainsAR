/// Copyright (c)  2026  Xiaomi Corporation

using System.Runtime.InteropServices;

namespace SherpaOnnx
{

    [StructLayout(LayoutKind.Sequential)]
    public struct OfflineQwen3AsrModelConfig
    {
        /// <summary>The settings with their defaults (C# 9 stand-in for the original parameterless constructor).</summary>
        public static OfflineQwen3AsrModelConfig Create() => new OfflineQwen3AsrModelConfig(true);

        OfflineQwen3AsrModelConfig(bool withDefaults)
        {
            ConvFrontend = "";
            Encoder = "";
            Decoder = "";
            Tokenizer = "";
            MaxTotalLen = 512;
            MaxNewTokens = 128;
            Temperature = 1e-6F;
            TopP = 0.8F;
            Seed = 42;
            Hotwords = "";
        }

        [MarshalAs(UnmanagedType.LPStr)]
        public string ConvFrontend;

        [MarshalAs(UnmanagedType.LPStr)]
        public string Encoder;

        [MarshalAs(UnmanagedType.LPStr)]
        public string Decoder;

        [MarshalAs(UnmanagedType.LPStr)]
        public string Tokenizer;

        public int MaxTotalLen;
        public int MaxNewTokens;
        public float Temperature;
        public float TopP;
        public int Seed;

        [MarshalAs(UnmanagedType.LPStr)]
        public string Hotwords;
    }
}
