/// Copyright (c)  2024.5 by 东风破

using System.Runtime.InteropServices;

namespace SherpaOnnx
{

    [StructLayout(LayoutKind.Sequential)]
    public struct OfflineModelConfig
    {
        /// <summary>The settings with their defaults (C# 9 stand-in for the original parameterless constructor).</summary>
        public static OfflineModelConfig Create() => new OfflineModelConfig(true);

        OfflineModelConfig(bool withDefaults)
        {
            Transducer = OfflineTransducerModelConfig.Create();
            Paraformer = OfflineParaformerModelConfig.Create();
            NeMoCtc = OfflineNemoEncDecCtcModelConfig.Create();
            Whisper = OfflineWhisperModelConfig.Create();
            Tdnn = OfflineTdnnModelConfig.Create();
            Tokens = "";
            NumThreads = 1;
            Debug = 0;
            Provider = "cpu";
            ModelType = "";
            ModelingUnit = "cjkchar";
            BpeVocab = "";
            TeleSpeechCtc = "";
            SenseVoice = OfflineSenseVoiceModelConfig.Create();
            Moonshine = OfflineMoonshineModelConfig.Create();
            FireRedAsr = OfflineFireRedAsrModelConfig.Create();
            Dolphin = OfflineDolphinModelConfig.Create();
            ZipformerCtc = OfflineZipformerCtcModelConfig.Create();
            Canary = OfflineCanaryModelConfig.Create();
            WenetCtc = OfflineWenetCtcModelConfig.Create();
            Omnilingual = OfflineOmnilingualAsrCtcModelConfig.Create();
            MedAsr = OfflineMedAsrCtcModelConfig.Create();
            FunAsrNano = OfflineFunAsrNanoModelConfig.Create();
            FireRedAsrCtc = OfflineFireRedAsrCtcModelConfig.Create();
            Qwen3Asr = OfflineQwen3AsrModelConfig.Create();
            CohereTranscribe = OfflineCohereTranscribeModelConfig.Create();
        }
        public OfflineTransducerModelConfig Transducer;
        public OfflineParaformerModelConfig Paraformer;
        public OfflineNemoEncDecCtcModelConfig NeMoCtc;
        public OfflineWhisperModelConfig Whisper;
        public OfflineTdnnModelConfig Tdnn;

        [MarshalAs(UnmanagedType.LPStr)]
        public string Tokens;

        public int NumThreads;

        public int Debug;

        [MarshalAs(UnmanagedType.LPStr)]
        public string Provider;

        [MarshalAs(UnmanagedType.LPStr)]
        public string ModelType;

        [MarshalAs(UnmanagedType.LPStr)]
        public string ModelingUnit;

        [MarshalAs(UnmanagedType.LPStr)]
        public string BpeVocab;

        [MarshalAs(UnmanagedType.LPStr)]
        public string TeleSpeechCtc;

        public OfflineSenseVoiceModelConfig SenseVoice;
        public OfflineMoonshineModelConfig Moonshine;
        public OfflineFireRedAsrModelConfig FireRedAsr;
        public OfflineDolphinModelConfig Dolphin;
        public OfflineZipformerCtcModelConfig ZipformerCtc;
        public OfflineCanaryModelConfig Canary;
        public OfflineWenetCtcModelConfig WenetCtc;
        public OfflineOmnilingualAsrCtcModelConfig Omnilingual;
        public OfflineMedAsrCtcModelConfig MedAsr;
        public OfflineFunAsrNanoModelConfig FunAsrNano;
        public OfflineFireRedAsrCtcModelConfig FireRedAsrCtc;
        public OfflineQwen3AsrModelConfig Qwen3Asr;
        public OfflineCohereTranscribeModelConfig CohereTranscribe;
    }
}
