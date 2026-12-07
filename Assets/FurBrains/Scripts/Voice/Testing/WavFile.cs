using System;
using System.IO;
using System.Text;

namespace FurBrains
{
    /// <summary>
    /// Reads a .wav file from anywhere on disk into mono samples (-1..1). Unity only loads audio that's inside the
    /// project (or through UnityWebRequest), and the speech test clips deliberately live outside it, so this reads
    /// the file format directly. Used by <see cref="SpeechTestRunner"/>.
    /// </summary>
    /// <remarks>
    /// A WAV file is a RIFF file: a 12-byte header ("RIFF", size, "WAVE") followed by chunks, each a 4-letter id, a
    /// 4-byte length and that many bytes. The "fmt " chunk says how the samples are stored, the "data" chunk holds
    /// them. Other chunks (e.g. "LIST" with metadata) are skipped. Supports 16-bit and 24-bit whole-number samples and
    /// 32-bit floating-point samples, which covers nearly every speech corpus and recording app.
    /// </remarks>
    public static class WavFile
    {
        const int k_FormatPcm = 1;
        const int k_FormatFloat = 3;
        const int k_FormatExtensible = 0xFFFE; // the real format is stored further on in the chunk

        /// <summary>Reads <paramref name="path"/>. On failure returns false with the reason in <paramref name="error"/>.</summary>
        public static bool TryRead(string path, out float[] samples, out int frequency, out string error)
        {
            samples = null;
            frequency = 0;
            error = "";
            try
            {
                // "using" closes the file at the end of the block, like a C++ object going out of scope.
                using var reader = new BinaryReader(File.OpenRead(path));
                if (ReadId(reader) != "RIFF")
                    return Fail("not a RIFF file", out error);
                reader.ReadInt32(); // size of the rest of the file
                if (ReadId(reader) != "WAVE")
                    return Fail("not a WAVE file", out error);

                int format = 0, channels = 0, bits = 0;
                while (reader.BaseStream.Position + 8 <= reader.BaseStream.Length)
                {
                    var id = ReadId(reader);
                    var size = reader.ReadInt32();
                    var next = reader.BaseStream.Position + size + (size & 1); // chunks are padded to an even length

                    if (id == "fmt ")
                    {
                        format = reader.ReadInt16();
                        channels = reader.ReadInt16();
                        frequency = reader.ReadInt32();
                        reader.ReadInt32(); // bytes per second
                        reader.ReadInt16(); // bytes per sample frame
                        bits = reader.ReadInt16();
                        if (format == k_FormatExtensible && size >= 26)
                        {
                            reader.ReadInt16(); // extra size
                            reader.ReadInt16(); // valid bits
                            reader.ReadInt32(); // speaker positions
                            format = reader.ReadInt16(); // first two bytes of the format's GUID
                        }
                    }
                    else if (id == "data")
                    {
                        if (channels <= 0 || bits == 0)
                            return Fail("the data comes before the format description", out error);
                        var bytes = reader.ReadBytes(size);
                        samples = ToMono(Decode(bytes, format, bits), channels);
                        if (samples == null)
                            return Fail($"unsupported sample format ({format}, {bits}-bit)", out error);
                        return true;
                    }
                    reader.BaseStream.Position = next;
                }
                return Fail("no audio data found", out error);
            }
            catch (Exception e)
            {
                return Fail(e.Message, out error);
            }
        }

        static string ReadId(BinaryReader reader) => Encoding.ASCII.GetString(reader.ReadBytes(4));

        static bool Fail(string reason, out string error)
        {
            error = reason;
            return false;
        }

        // Bytes → floats in -1..1, all channels still interleaved (left, right, left, right...).
        static float[] Decode(byte[] bytes, int format, int bits)
        {
            if (format == k_FormatPcm && bits == 16)
            {
                var result = new float[bytes.Length / 2];
                for (var i = 0; i < result.Length; i++)
                    result[i] = BitConverter.ToInt16(bytes, i * 2) / 32768f;
                return result;
            }
            if (format == k_FormatPcm && bits == 24)
            {
                var result = new float[bytes.Length / 3];
                for (var i = 0; i < result.Length; i++)
                {
                    // Three bytes, lowest first; shifting into the top of an int keeps the sign, like in C++.
                    var value = (bytes[i * 3] << 8) | (bytes[i * 3 + 1] << 16) | (bytes[i * 3 + 2] << 24);
                    result[i] = value / 2147483648f;
                }
                return result;
            }
            if (format == k_FormatFloat && bits == 32)
            {
                var result = new float[bytes.Length / 4];
                Buffer.BlockCopy(bytes, 0, result, 0, result.Length * 4); // a straight memcpy
                return result;
            }
            return null;
        }

        static float[] ToMono(float[] samples, int channels)
        {
            if (samples == null || channels <= 1)
                return samples;
            var mono = new float[samples.Length / channels];
            for (var i = 0; i < mono.Length; i++)
            {
                var sum = 0f;
                for (var c = 0; c < channels; c++)
                    sum += samples[i * channels + c];
                mono[i] = sum / channels;
            }
            return mono;
        }
    }
}
