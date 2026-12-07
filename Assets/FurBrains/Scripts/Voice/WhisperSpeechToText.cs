using System.Reflection;
using System.Threading.Tasks;
using UnityEngine;
using Whisper;
using Whisper.Native;

namespace FurBrains
{
    /// <summary>
    /// Turns recorded speech into text on the phone, using whisper.unity (OpenAI's Whisper model run by whisper.cpp).
    /// The audio never leaves the device.
    /// </summary>
    /// <remarks>
    /// One of the two <see cref="SpeechRecognizer"/> kinds (the other is <see cref="SherpaSpeechToText"/>). It wraps the
    /// package's <c>WhisperManager</c> component (on the scene's FurBrains Game object, which loads the model file from
    /// StreamingAssets when the game starts). Whisper can't work on audio as it arrives, so <see cref="Feed"/> does
    /// nothing and recognition starts at <see cref="End"/> with the whole recording.
    ///
    /// Recognition takes a moment, so it runs in the background and the conversation checks <see cref="isDone"/> every
    /// frame, the same polling style as the game's timers. Whisper's <c>GetTextAsync</c> returns a <c>Task</c>, which
    /// is .NET's handle to work finishing later (much like a C++ <c>std::future</c>); we only ever ask whether it has
    /// finished and read its result, never <c>await</c> it.
    /// </remarks>
    public class WhisperSpeechToText : SpeechRecognizer
    {
        readonly WhisperManager m_Whisper;
        readonly int m_Threads;
        readonly int m_MaxTokens;
        readonly int m_MinAudioCtx;
        readonly float m_AudioCtxMargin;
        Task<WhisperResult> m_Task; // the recognition in progress; null when idle

        // Whisper's encoder works in 20 ms steps: 50 per second, 1500 = its full 30 s window.
        const int k_AudioCtxPerSecond = 50;
        const int k_MaxAudioCtx = 1500;
        bool m_SettingsApplied;     // our settings have been applied to Whisper's settings object

        // whisper.unity keeps its recognition settings in a private field of WhisperManager (a WhisperParams object),
        // which in turn keeps whisper.cpp's raw settings in a private struct field. Reflection looks members up by name
        // at runtime, like reaching past "private" with a cast in C++. Looked up once for the whole class.
        const BindingFlags k_Private = BindingFlags.Instance | BindingFlags.NonPublic;
        static readonly FieldInfo s_ParamsField = typeof(WhisperManager).GetField("_params", k_Private);
        static readonly FieldInfo s_NativeField = typeof(WhisperParams).GetField("_param", k_Private);
        static readonly FieldInfo s_TemperatureIncField = typeof(WhisperNativeParams).GetField("temperature_inc", k_Private);
        static readonly FieldInfo s_MaxTokensField = typeof(WhisperNativeParams).GetField("max_tokens", k_Private);

        /// <param name="whisper">The scene's WhisperManager (null if there isn't one).</param>
        /// <param name="threads">How many processor threads Whisper may use. Fewer than the default 4 avoids its
        /// threads waiting on each other while AR and rendering are also using the phone's cores.</param>
        /// <param name="maxTokens">The most text pieces (roughly syllables or short words) one recognition may produce.
        /// Caps the rare runaway "testing testing testing…" loop on short clips.</param>
        /// <param name="minAudioCtx">Smallest audio window (in 20 ms steps) used for a short recording. Below 256
        /// (≈5 s) the tiny model starts repeating itself.</param>
        /// <param name="audioCtxMargin">Seconds added to the recording's length when sizing the window, so the
        /// end of the speech is never cut off.</param>
        public WhisperSpeechToText(WhisperManager whisper, int threads, int maxTokens, int minAudioCtx, float audioCtxMargin)
        {
            m_Whisper = whisper;
            m_Threads = Mathf.Max(1, threads);
            m_MaxTokens = Mathf.Max(8, maxTokens);
            m_MinAudioCtx = Mathf.Clamp(minAudioCtx, 64, k_MaxAudioCtx);
            m_AudioCtxMargin = Mathf.Max(0f, audioCtxMargin);
        }

        /// <summary>The audio window used for the last recognition, for the timing log.</summary>
        public int lastAudioCtx { get; private set; }

        /// <summary>False when there's no WhisperManager in the scene.</summary>
        public override bool isAvailable => m_Whisper != null;

        /// <summary>
        /// True when the model is loaded, or still loading (recognition then waits for it). False if loading failed,
        /// usually because WhisperManager's Model Path doesn't match a file in StreamingAssets.
        /// </summary>
        public override bool isReady => m_Whisper != null && (m_Whisper.IsLoaded || m_Whisper.IsLoading);

        public override string notReadyReason =>
            $"the Whisper speech model didn't load. Check WhisperManager's Model Path (\"{(m_Whisper != null ? m_Whisper.ModelPath : "")}\") " +
            "matches a file in Assets/StreamingAssets";

        public override string description =>
            $"Whisper {(m_Whisper != null ? System.IO.Path.GetFileName(m_Whisper.ModelPath) : "")}, audio ctx {lastAudioCtx}";

        /// <summary>True when the last recognition has finished (or none was started).</summary>
        public override bool isDone => m_Task == null || m_Task.IsCompleted;

        /// <summary>Starts recognising the whole recording.</summary>
        public override void End(float[] samples, int frequency, int channels)
        {
            ApplySettings();
            if (m_Whisper != null)
            {
                // Size Whisper's audio window to this recording: the encoder's work grows with the window, not with
                // what was said, so a short clip shouldn't pay for a long window. audioCtx is a public WhisperManager
                // field that it re-reads before every recognition.
                var seconds = samples.Length / (float)(frequency * Mathf.Max(1, channels));
                m_Whisper.audioCtx = AudioCtxFor(seconds);
                lastAudioCtx = m_Whisper.audioCtx;
            }
            m_Task = m_Whisper != null ? m_Whisper.GetTextAsync(samples, frequency, channels) : null;
        }

        /// <summary>
        /// The audio window for a recording of <paramref name="seconds"/>: (length + margin) × 50 steps per second,
        /// rounded up to a multiple of 64, never below the minimum (the tiny model repeats itself below 256) or above
        /// Whisper's full 30 s (1500).
        /// </summary>
        int AudioCtxFor(float seconds)
        {
            var steps = Mathf.CeilToInt((seconds + m_AudioCtxMargin) * k_AudioCtxPerSecond);
            var rounded = (steps + 63) / 64 * 64; // integer round-up to the next multiple of 64
            return Mathf.Clamp(rounded, m_MinAudioCtx, k_MaxAudioCtx);
        }

        /// <summary>
        /// Applies speed settings that whisper.unity doesn't show in the Inspector:
        /// <list type="bullet">
        /// <item><b>Threads</b> (whisper.cpp defaults to 4).</item>
        /// <item><b>No retries</b> (<c>temperature_inc</c> = 0): when Whisper isn't confident in a result it normally
        /// tries again up to 5 more times with more randomness, several candidates each. On the Galaxy S7 that turned
        /// a 3 s recognition into 14–40 s. One attempt is plenty for a child's short sentence.</item>
        /// <item><b>Max tokens</b>: stops a runaway repeating result early (what usually triggers those retries).</item>
        /// </list>
        /// The settings object only exists once the model has loaded, so this runs before each recognition until it has
        /// worked once; whisper.unity only refreshes the Inspector settings, never these.
        /// </summary>
        void ApplySettings()
        {
            if (m_SettingsApplied || m_Whisper == null || !m_Whisper.IsLoaded)
                return;
            m_SettingsApplied = true;

            // If a whisper.unity update renames a field, carry on with its defaults rather than failing.
            if (!(s_ParamsField?.GetValue(m_Whisper) is WhisperParams settings))
            {
                Debug.LogWarning("[FurBrains] Couldn't reach Whisper's settings (whisper.unity has changed?); using its defaults.");
                return;
            }
            settings.ThreadsCount = m_Threads; // a public setter, once we have the object

            if (s_NativeField != null && s_TemperatureIncField != null && s_MaxTokensField != null)
            {
                // The raw settings are a struct (a value type): GetValue hands back a boxed copy, we change the copy,
                // then put it back. Like copying a C++ struct out, editing it and assigning it back.
                var native = s_NativeField.GetValue(settings);
                s_TemperatureIncField.SetValue(native, 0f);
                s_MaxTokensField.SetValue(native, m_MaxTokens);
                s_NativeField.SetValue(settings, native);
                Debug.Log($"[FurBrains] Whisper set to {m_Threads} threads, no retries, at most {m_MaxTokens} tokens.");
            }
            else
            {
                Debug.LogWarning($"[FurBrains] Whisper set to {m_Threads} threads; couldn't turn off its retries " +
                                 "(whisper.unity has changed?).");
            }
        }

        /// <summary>
        /// The recognised text, trimmed, once <see cref="isDone"/>. Empty if nothing was understood or recognition
        /// failed (e.g. the model file is missing, or the phone isn't 64-bit: whisper.unity is ARM64-only on Android).
        /// </summary>
        public override string result
        {
            get
            {
                if (m_Task == null || !m_Task.IsCompleted)
                    return "";
                if (m_Task.IsFaulted)
                {
                    Debug.LogWarning($"[FurBrains] Speech recognition failed: {m_Task.Exception?.GetBaseException().Message}");
                    return "";
                }
                // GetTextAsync gives null when it failed or the model isn't loaded.
                var text = m_Task.Result != null ? m_Task.Result.Result : null;
                return string.IsNullOrWhiteSpace(text) ? "" : CleanUp(text);
            }
        }

        // Whisper marks non-speech with tags like "[BLANK_AUDIO]" or "(wind blowing)"; treat those as nothing heard.
        static string CleanUp(string text)
        {
            text = text.Trim();
            if ((text.StartsWith("[") && text.EndsWith("]")) || (text.StartsWith("(") && text.EndsWith(")")))
                return "";
            return text;
        }
    }
}
