/// Copyright (c)  2023  Xiaomi Corporation (authors: Fangjun Kuang)
/// Copyright (c)  2023 by manyeyes
/// Copyright (c)  2024.5 by 东风破

using System.Runtime.InteropServices;

namespace SherpaOnnx
{

    [StructLayout(LayoutKind.Sequential)]
    public struct OnlineModelConfig
    {
        /// <summary>The settings with their defaults (C# 9 stand-in for the original parameterless constructor).</summary>
        public static OnlineModelConfig Create() => new OnlineModelConfig(true);

        OnlineModelConfig(bool withDefaults)
        {
            Transducer = OnlineTransducerModelConfig.Create();
            Paraformer = OnlineParaformerModelConfig.Create();
            Zipformer2Ctc = OnlineZipformer2CtcModelConfig.Create();
            Tokens = "";
            NumThreads = 1;
            Provider = "cpu";
            Debug = 0;
            ModelType = "";
            ModelingUnit = "cjkchar";
            BpeVocab = "";
            TokensBuf = "";
            TokensBufSize = 0;
            NemoCtc = OnlineNemoCtcModelConfig.Create();
            ToneCtc = OnlineToneCtcModelConfig.Create();
        }

        public OnlineTransducerModelConfig Transducer;
        public OnlineParaformerModelConfig Paraformer;
        public OnlineZipformer2CtcModelConfig Zipformer2Ctc;

        [MarshalAs(UnmanagedType.LPStr)]
        public string Tokens;

        /// Number of threads used to run the neural network model
        public int NumThreads;

        [MarshalAs(UnmanagedType.LPStr)]
        public string Provider;

        /// true to print debug information of the model
        public int Debug;

        [MarshalAs(UnmanagedType.LPStr)]
        public string ModelType;

        [MarshalAs(UnmanagedType.LPStr)]
        public string ModelingUnit;

        [MarshalAs(UnmanagedType.LPStr)]
        public string BpeVocab;

        [MarshalAs(UnmanagedType.LPStr)]
        public string TokensBuf;

        public int TokensBufSize;

        public OnlineNemoCtcModelConfig NemoCtc;

        public OnlineToneCtcModelConfig ToneCtc;
    }

}
