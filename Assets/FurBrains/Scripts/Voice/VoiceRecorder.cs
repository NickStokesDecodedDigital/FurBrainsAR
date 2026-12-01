using UnityEngine;

namespace FurBrains
{
    /// <summary>
    /// Records the player's voice from the phone's microphone, Siri-style: <see cref="Begin"/> when the record button
    /// is tapped, <see cref="End"/> when it's tapped again (or once the time limit is reached).
    /// </summary>
    /// <remarks>
    /// A plain C# class, not a component: FurBrainConversation owns one (<c>new VoiceRecorder()</c>), like a C++
    /// member object. Unity's <c>Microphone</c> records into an AudioClip in memory; <see cref="End"/> copies the
    /// recorded part out as raw samples and throws the clip away. Nothing is ever written to disk or sent anywhere:
    /// child privacy.
    /// </remarks>
    public class VoiceRecorder
    {
        // Speech recognisers work at 16 kHz, so record at that rate: less data, nothing to convert.
        const int k_Frequency = 16000;

        AudioClip m_Clip; // the clip being recorded into; null when not recording

        /// <summary>True while recording.</summary>
        public bool isRecording => m_Clip != null;

        /// <summary>True when the time limit has been reached (the microphone stopped by itself).</summary>
        public bool isFull => m_Clip != null && !Microphone.IsRecording(null);

        /// <summary>Starts recording from the default microphone. False if there's no microphone.</summary>
        public bool Begin(int maxSeconds)
        {
            if (m_Clip != null || Microphone.devices.Length == 0)
                return false;
            // null = the default microphone; loop: false = stop when the clip is full instead of overwriting.
            m_Clip = Microphone.Start(null, false, Mathf.Max(1, maxSeconds), k_Frequency);
            return m_Clip != null;
        }

        /// <summary>
        /// Stops recording and returns what was recorded as samples (-1..1), or null if nothing was. Also gives the
        /// sample rate and channel count, which the speech recogniser needs.
        /// </summary>
        public float[] End(out int frequency, out int channels)
        {
            frequency = 0;
            channels = 0;
            if (m_Clip == null)
                return null;

            // Only the part recorded so far: the clip is as long as the time limit. If the limit was reached, the
            // microphone has already stopped and the whole clip is used.
            var length = Microphone.IsRecording(null) ? Microphone.GetPosition(null) : m_Clip.samples;
            Microphone.End(null);

            frequency = m_Clip.frequency;
            channels = m_Clip.channels;
            float[] samples = null;
            if (length > 0)
            {
                samples = new float[length * channels];
                m_Clip.GetData(samples, 0); // fills the array from the start of the clip
            }

            // The clip was created at runtime, so we destroy it ourselves (like delete for something we new'ed).
            Object.Destroy(m_Clip);
            m_Clip = null;
            return samples;
        }
    }
}
