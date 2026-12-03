/// Copyright (c)  2026  Xiaomi Corporation (authors: Fangjun Kuang)

using System.Runtime.InteropServices;

namespace SherpaOnnx
{
    [StructLayout(LayoutKind.Sequential)]
    public struct OfflineCtcFstDecoderConfig
    {
        /// <summary>The settings with their defaults (C# 9 stand-in for the original parameterless constructor).</summary>
        public static OfflineCtcFstDecoderConfig Create() => new OfflineCtcFstDecoderConfig(true);

        OfflineCtcFstDecoderConfig(bool withDefaults)
        {
            Graph = "";
            MaxActive = 3000;
        }

        [MarshalAs(UnmanagedType.LPStr)]
        public string Graph;

        /// <summary>
        /// Decoder max-active setting. 0 means 3000.
        /// </summary>
        public int MaxActive;
    }
}
