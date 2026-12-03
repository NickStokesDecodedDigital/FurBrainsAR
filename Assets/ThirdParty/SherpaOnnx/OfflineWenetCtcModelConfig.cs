/// Copyright (c)  2025  Xiaomi Corporation (authors: Fangjun Kuang)

using System.Runtime.InteropServices;

namespace SherpaOnnx
{

    [StructLayout(LayoutKind.Sequential)]
    public struct OfflineWenetCtcModelConfig
    {
        /// <summary>The settings with their defaults (C# 9 stand-in for the original parameterless constructor).</summary>
        public static OfflineWenetCtcModelConfig Create() => new OfflineWenetCtcModelConfig(true);

        OfflineWenetCtcModelConfig(bool withDefaults)
        {
            Model = "";
        }
        [MarshalAs(UnmanagedType.LPStr)]
        public string Model;
    }
}
