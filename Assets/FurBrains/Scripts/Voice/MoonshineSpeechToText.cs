using System.Threading.Tasks;
using SherpaOnnx;
using UnityEngine;

namespace FurBrains
{
    /// <summary>
    /// Turns the child's speech into text on the phone with sherpa-onnx and the Moonshine tiny English model. Like
    /// Whisper (and unlike the streaming Zipformer) it waits for the whole recording and recognises it in one go, so
    /// every word is heard together with the words around it, including the first one.
    /// </summary>
    /// <remarks>
    /// <b>One recording:</b> nothing happens while the child talks (<see cref="SpeechRecognizer.wantsLiveSamples"/> is
    /// false, as for Whisper). At <see cref="End"/> the whole recording goes to a background task that creates a
    /// sherpa "offline stream" (offline here means "whole clip", not "no internet": everything runs on the phone),
    /// hands it all the samples, decodes and reads the text. <see cref="Update"/> polls that task, like
    /// <see cref="WhisperSpeechToText"/> does.
    ///
    /// <b>Loaded once per app run</b> into <c>static</c> fields, like <see cref="SherpaSpeechToText"/>: the model files
    /// are copied out of the app on Android (<see cref="ModelFolderCopy"/>), then the recogniser is created on a
    /// background task.
    ///
    /// Moonshine answers with capitals and punctuation already ("Testing one."), so the text is only trimmed.
    /// English Moonshine models are MIT-licensed (see LICENSE.txt in the model folder).
    /// </remarks>
    public class MoonshineSpeechToText : SpeechRecognizer
    {
        // Moonshine v2 needs only an encoder and a merged decoder (v1 needed four files).
        static readonly string[] k_Files = { "encoder_model.ort", "decoder_model_merged.ort", "tokens.txt" };
        const int k_ModelSampleRate = 16000;

        enum Load { NotStarted, Copying, Loading, Ready, Failed }

        // Shared by every instance for the whole app run.
        static Load s_Load = Load.NotStarted;
        static string s_LoadError = "";
        static ModelFolderCopy s_Files;
        static Task<OfflineRecognizer> s_LoadTask;
        static OfflineRecognizer s_Recognizer;

        readonly string m_ModelFolder;     // e.g. "Sherpa/moonshine-tiny-en", inside StreamingAssets
        readonly int m_Threads;

        // One recording.
        float[] m_Samples;                 // waiting for the recogniser to finish loading (first turn only)
        int m_Frequency;
        bool m_Discard;                    // cancelled: finish quietly, keep no text
        bool m_Done = true;
        Task<string> m_Task;
        string m_Text = "";
        float m_AudioSeconds;

        /// <param name="modelFolder">The model's folder inside StreamingAssets.</param>
        /// <param name="threads">Processor threads sherpa may use (1–2 leaves cores for AR).</param>
        public MoonshineSpeechToText(string modelFolder, int threads)
        {
            m_ModelFolder = modelFolder;
            m_Threads = Mathf.Max(1, threads);
            StartLoading(); // as early as possible, so the model is ready by the time the child talks
        }

        public override bool isAvailable => s_Load != Load.Failed;

        public override bool isReady => s_Load != Load.Failed;

        public override string notReadyReason => $"Moonshine couldn't load its model: {s_LoadError}";

        public override string description => $"sherpa-onnx Moonshine tiny, {m_AudioSeconds:0.00} s of audio";

        public override bool isDone => m_Done;

        public override string result => m_Discard ? "" : m_Text;

        public override void Begin()
        {
            m_Discard = false;
            m_Text = "";
        }

        public override void End(float[] allSamples, int frequency, int channels)
        {
            m_Discard = false;
            m_Text = "";
            m_Frequency = frequency;
            m_Samples = ToMono(allSamples, channels);
            m_AudioSeconds = m_Samples.Length / (float)Mathf.Max(1, frequency);
            m_Done = false;
            // The decode starts in Update once the recogniser is ready (normally straight away).
        }

        /// <summary>Drops this recording: a decode already running finishes quietly and its text is thrown away.</summary>
        public override void Cancel()
        {
            m_Discard = true;
            m_Samples = null;
            if (m_Task == null)
                m_Done = true;
        }

        public override void Update()
        {
            UpdateLoading();
            if (m_Done)
                return;

            if (m_Task != null)
            {
                if (!m_Task.IsCompleted)
                    return;
                if (m_Task.IsFaulted)
                    Debug.LogWarning($"[FurBrains] Moonshine decoding failed: {m_Task.Exception?.GetBaseException().Message}");
                m_Text = m_Task.IsFaulted || m_Discard ? "" : m_Task.Result.Trim();
                m_Task = null;
                m_Done = true;
                return;
            }

            if (s_Load == Load.Failed)
            {
                m_Samples = null;
                m_Done = true;
                return;
            }
            if (s_Load != Load.Ready || m_Samples == null)
                return;

            // Local copies: the task mustn't read fields the main thread may change meanwhile.
            var recognizer = s_Recognizer;
            var samples = m_Samples;
            var frequency = m_Frequency;
            m_Samples = null;
            m_Task = Task.Run(() =>
            {
                using var stream = recognizer.CreateStream(); // "using": Dispose at the end, like a C++ destructor
                stream.AcceptWaveform(frequency, samples);
                recognizer.Decode(stream);
                return stream.Result.Text;
            });
        }

        static float[] ToMono(float[] samples, int channels)
        {
            if (samples == null)
                return new float[0];
            if (channels <= 1)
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

        // ---------- Loading (once per app run) ----------

        void StartLoading()
        {
            if (s_Load != Load.NotStarted)
                return;
            s_Files = new ModelFolderCopy(m_ModelFolder, k_Files);
            s_Load = Load.Copying;
        }

        void UpdateLoading()
        {
            switch (s_Load)
            {
                case Load.Copying:
                    s_Files.Update();
                    if (!s_Files.isDone)
                        break;
                    if (s_Files.failed)
                        Fail(s_Files.error);
                    else
                        StartCreatingRecognizer();
                    break;

                case Load.Loading:
                    if (!s_LoadTask.IsCompleted)
                        break;
                    if (s_LoadTask.IsFaulted)
                    {
                        Fail(s_LoadTask.Exception?.GetBaseException().Message);
                    }
                    else
                    {
                        s_Recognizer = s_LoadTask.Result;
                        s_Load = Load.Ready;
                        Debug.Log($"[FurBrains] Moonshine ready ({m_ModelFolder}, {m_Threads} thread(s)).");
                    }
                    s_LoadTask = null;
                    break;
            }
        }

        void StartCreatingRecognizer()
        {
            var config = OfflineRecognizerConfig.Create(); // never "new": in C# 9 that gives empty settings
            config.FeatConfig.SampleRate = k_ModelSampleRate;
            config.FeatConfig.FeatureDim = 80;
            config.ModelConfig.Moonshine.Encoder = s_Files.PathOf(k_Files[0]);
            config.ModelConfig.Moonshine.MergedDecoder = s_Files.PathOf(k_Files[1]);
            config.ModelConfig.Tokens = s_Files.PathOf(k_Files[2]);
            config.ModelConfig.NumThreads = m_Threads;
            config.ModelConfig.Provider = "cpu";

            s_Load = Load.Loading;
            s_LoadTask = Task.Run(() => new OfflineRecognizer(config)); // loading the model takes a moment
        }

        static void Fail(string reason)
        {
            s_Load = Load.Failed;
            s_LoadError = reason;
            Debug.LogWarning($"[FurBrains] Moonshine isn't available: {reason}");
        }
    }
}
