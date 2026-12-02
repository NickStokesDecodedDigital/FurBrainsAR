/// Copyright (c)  2023  Xiaomi Corporation (authors: Fangjun Kuang)
/// Copyright (c)  2023 by manyeyes
/// Copyright (c)  2024.5 by 东风破

using System.Runtime.InteropServices;

namespace SherpaOnnx
{
    [StructLayout(LayoutKind.Sequential)]
    public struct OnlineZipformer2CtcModelConfig
    {
        /// <summary>The settings with their defaults (C# 9 stand-in for the original parameterless constructor).</summary>
        public static OnlineZipformer2CtcModelConfig Create() => new OnlineZipformer2CtcModelConfig(true);

        OnlineZipformer2CtcModelConfig(bool withDefaults)
        {
            Model = "";
        }

        [MarshalAs(UnmanagedType.LPStr)]
        public string Model;
    }
}