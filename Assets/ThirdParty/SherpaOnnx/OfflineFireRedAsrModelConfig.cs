/// Copyright (c)  2025  Xiaomi Corporation (authors: Fangjun Kuang)

using System.Runtime.InteropServices;

namespace SherpaOnnx
{
    [StructLayout(LayoutKind.Sequential)]
    public struct OfflineFireRedAsrModelConfig
    {
        /// <summary>The settings with their defaults (C# 9 stand-in for the original parameterless constructor).</summary>
        public static OfflineFireRedAsrModelConfig Create() => new OfflineFireRedAsrModelConfig(true);

        OfflineFireRedAsrModelConfig(bool withDefaults)
        {
            Encoder = "";
            Decoder = "";
        }
        [MarshalAs(UnmanagedType.LPStr)]
        public string Encoder;

        [MarshalAs(UnmanagedType.LPStr)]
        public string Decoder;
    }
}
