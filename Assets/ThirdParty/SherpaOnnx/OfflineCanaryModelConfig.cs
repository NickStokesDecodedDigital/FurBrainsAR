/// Copyright (c)  2024.5 by 东风破

using System.Runtime.InteropServices;

namespace SherpaOnnx
{
    [StructLayout(LayoutKind.Sequential)]
    public struct OfflineCanaryModelConfig
    {
        /// <summary>The settings with their defaults (C# 9 stand-in for the original parameterless constructor).</summary>
        public static OfflineCanaryModelConfig Create() => new OfflineCanaryModelConfig(true);

        OfflineCanaryModelConfig(bool withDefaults)
        {
            Encoder = "";
            Decoder = "";
            SrcLang = "en";
            TgtLang = "en";
            UsePnc = 1;
        }
        [MarshalAs(UnmanagedType.LPStr)]
        public string Encoder;

        [MarshalAs(UnmanagedType.LPStr)]
        public string Decoder;

        [MarshalAs(UnmanagedType.LPStr)]
        public string SrcLang;

        [MarshalAs(UnmanagedType.LPStr)]
        public string TgtLang;

        public int UsePnc;
    }
}
