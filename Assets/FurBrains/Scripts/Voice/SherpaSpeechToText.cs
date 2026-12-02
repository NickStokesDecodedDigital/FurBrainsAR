using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using SherpaOnnx;
using UnityEngine;
using UnityEngine.Networking;

namespace FurBrains
{
    /// <summary>
    /// Turns the child's speech into text on the phone with sherpa-onnx and a small streaming Zipformer model. Unlike
    /// Whisper it works on the audio <b>while the child is still talking</b>, so when they tap stop only the last
    /// moment is left to recognise.
    /// </summary>
    /// <remarks>
    /// <b>How streaming works here:</b> the conversation calls <see cref="Feed"/> every frame with the newest
    /// microphone samples. They're queued, and <see cref="Update"/> hands them to sherpa's stream
    /// (<c>AcceptWaveform</c>) and runs the model on whatever is ready (<c>Decode</c>) on a background task, so the AR
    /// frame rate isn't held up. Samples are only handed over while no decode is running (sherpa's stream isn't safe to
    /// use from two threads at once), like keeping a C++ object to one thread at a time without a mutex. At
    /// <see cref="End"/> the stream is told no more audio is coming (<c>InputFinished</c>), the last bit is decoded,
    /// and the text is read.
    ///
    /// <b>Loaded once per app run:</b> the model (~44 MB) and the recogniser live in <c>static</c> fields shared by
    /// every summon, like the Android voice engine. On Android, StreamingAssets stay packed inside the app, but sherpa
    /// needs real files, so the first run copies the model into the app's data folder (once; a marker file remembers
    /// it). In the Editor it reads straight from StreamingAssets. Creating the recogniser takes a moment, so it also
    /// runs on a background task.
    ///
    /// The model was trained on adult read speech and answers in capitals without punctuation ("WHAT IS YOUR
    /// FAVOURITE FOOD"); <see cref="result"/> turns that into "What is your favourite food".
    /// </remarks>
    public class SherpaSpeechToText : SpeechRecognizer
    {
        static readonly string[] k_Files =
            { "encoder-epoch-99-avg-1.int8.onnx", "decoder-epoch-99-avg-1.int8.onnx", "joiner-epoch-99-avg-1.int8.onnx", "tokens.txt" };
        const int k_ModelSampleRate = 16000;

        enum Load { NotStarted, Copying, Loading, Ready, Failed }

        // Shared by every instance for the whole app run (see remarks).
        static Load s_Load = Load.NotStarted;
        static string s_LoadError = "";
        static string s_ModelDir;          // folder sherpa reads the model files from
        static int s_CopyIndex;            // next file to copy out of the app package (Android)
        static UnityWebRequest s_Copy;     // the copy in progress
        static Task<OnlineRecognizer> s_LoadTask;
        static OnlineRecognizer s_Recognizer;

        readonly string m_ModelFolder;     // e.g. "Sherpa/streaming-zipformer-en-20M", inside StreamingAssets
        readonly int m_Threads;
        readonly string m_DataPath;        // Application.persistentDataPath, read on the main thread

        // One recording.
        bool m_Active;                     // a recording is in progress or being finished
        bool m_Ended;                      // End (or Cancel) has been called: no more audio is coming
        bool m_Discard;                    // cancelled: finish quietly, keep no text
        bool m_InputFinished;              // sherpa has been told no more audio is coming
        bool m_Done = true;
        OnlineStream m_Stream;
        Task m_DecodeTask;
        int m_Frequency = k_ModelSampleRate;
        readonly List<float> m_Pending = new(); // samples waiting to be handed to the stream
        string m_Text = "";

        /// <param name="modelFolder">The model's folder inside StreamingAssets.</param>
        /// <param name="threads">Processor threads sherpa may use (1–2 leaves cores for AR, as with Whisper).</param>
        public SherpaSpeechToText(string modelFolder, int threads)
        {
            m_ModelFolder = modelFolder;
            m_Threads = Mathf.Max(1, threads);
            m_DataPath = Application.persistentDataPath;
            StartLoading(); // as early as possible, so the model is ready by the time the child talks
        }

        public override bool isAvailable => s_Load != Load.Failed;

        public override bool isReady => s_Load != Load.Failed;

        public override string notReadyReason => $"sherpa-onnx couldn't load its model: {s_LoadError}";

        public override string description => "sherpa-onnx streaming Zipformer";

        public override bool wantsLiveSamples => true;

        public override bool isDone => m_Done;

        public override string result => m_Discard ? "" : m_Text;

        public override void Begin()
        {
            m_Active = true;
            m_Ended = m_Discard = m_InputFinished = m_Done = false;
            m_Pending.Clear();
            m_Text = "";
            // The stream is created in Update once the recogniser is ready (it may still be loading on the first turn;
            // the audio waits in m_Pending meanwhile).
        }

        public override void Feed(float[] samples, int frequency)
        {
            if (!m_Active || m_Ended || samples == null)
                return;
            m_Frequency = frequency;
            m_Pending.AddRange(samples);
        }

        public override void End(float[] allSamples, int frequency, int channels)
        {
            // The conversation has already fed every sample through Feed, so the whole recording isn't needed here.
            if (m_Active)
                m_Ended = true;
        }

        /// <summary>Drops this recording: whatever is running finishes quietly and its text is thrown away.</summary>
        public override void Cancel()
        {
            if (!m_Active)
                return;
            m_Ended = true;
            m_Discard = true;
            m_Pending.Clear();
        }

        public override void Update()
        {
            UpdateLoading();
            if (!m_Active)
                return;

            if (s_Load == Load.Failed)
            {
                FinishRecording("");
                return;
            }
            if (m_Discard && m_Stream == null)
            {
                FinishRecording(""); // cancelled before sherpa ever saw the audio: nothing to wait for
                return;
            }
            if (s_Load != Load.Ready)
                return; // still copying or loading: the audio waits in m_Pending

            m_Stream ??= s_Recognizer.CreateStream();

            // Only touch the stream while no decode is running on the background task.
            if (m_DecodeTask != null && !m_DecodeTask.IsCompleted)
                return;
            if (m_DecodeTask != null && m_DecodeTask.IsFaulted)
            {
                Debug.LogWarning($"[FurBrains] sherpa-onnx decoding failed: {m_DecodeTask.Exception?.GetBaseException().Message}");
                FinishRecording("");
                return;
            }

            if (m_Pending.Count > 0 && !m_Discard)
            {
                m_Stream.AcceptWaveform(m_Frequency, m_Pending.ToArray());
                m_Pending.Clear();
            }
            if (m_Ended && !m_InputFinished)
            {
                m_Stream.InputFinished(); // decode everything that's left, including the tail
                m_InputFinished = true;
            }

            if (!m_Discard && s_Recognizer.IsReady(m_Stream))
            {
                // Enough audio for the model to work on: decode on a background task. Local copies, because the
                // task's code mustn't read fields that the main thread might change meanwhile.
                var recognizer = s_Recognizer;
                var stream = m_Stream;
                m_DecodeTask = Task.Run(() =>
                {
                    while (recognizer.IsReady(stream))
                        recognizer.Decode(stream);
                });
            }
            else if (m_InputFinished)
            {
                // Everything has been decoded: read the text.
                FinishRecording(m_Discard ? "" : CleanUp(s_Recognizer.GetResult(m_Stream).Text));
            }
        }

        void FinishRecording(string text)
        {
            m_Text = text;
            m_Stream?.Dispose();
            m_Stream = null;
            m_DecodeTask = null;
            m_Active = false;
            m_Done = true;
        }

        // ---------- Loading (once per app run) ----------

        void StartLoading()
        {
            if (s_Load != Load.NotStarted)
                return;
#if UNITY_ANDROID && !UNITY_EDITOR
            // Copy the model out of the app package unless an earlier run already did (the marker names the folder,
            // so a different model is copied again).
            s_ModelDir = Path.Combine(m_DataPath, m_ModelFolder);
            var marker = Path.Combine(s_ModelDir, "copied.txt");
            if (File.Exists(marker))
            {
                StartCreatingRecognizer();
                return;
            }
            Directory.CreateDirectory(s_ModelDir);
            s_CopyIndex = 0;
            s_Load = Load.Copying;
#else
            s_ModelDir = Path.Combine(Application.streamingAssetsPath, m_ModelFolder);
            StartCreatingRecognizer();
#endif
        }

        void UpdateLoading()
        {
            switch (s_Load)
            {
                case Load.Copying:
                    if (s_Copy == null)
                    {
                        if (s_CopyIndex >= k_Files.Length)
                        {
                            File.WriteAllText(Path.Combine(s_ModelDir, "copied.txt"), m_ModelFolder);
                            StartCreatingRecognizer();
                            break;
                        }
                        // On Android this path is inside the app package; UnityWebRequest can read it.
                        var source = Path.Combine(Application.streamingAssetsPath, m_ModelFolder, k_Files[s_CopyIndex]);
                        s_Copy = UnityWebRequest.Get(source);
                        s_Copy.SendWebRequest();
                    }
                    else if (s_Copy.isDone)
                    {
                        if (s_Copy.result == UnityWebRequest.Result.Success)
                        {
                            File.WriteAllBytes(Path.Combine(s_ModelDir, k_Files[s_CopyIndex]), s_Copy.downloadHandler.data);
                            s_CopyIndex++;
                        }
                        else
                        {
                            Fail($"couldn't copy {k_Files[s_CopyIndex]} out of the app ({s_Copy.error})");
                        }
                        s_Copy.Dispose();
                        s_Copy = null;
                    }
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
                        Debug.Log($"[FurBrains] sherpa-onnx ready ({m_ModelFolder}, {m_Threads} thread(s)).");
                    }
                    s_LoadTask = null;
                    break;
            }
        }

        void StartCreatingRecognizer()
        {
            // The C# wrapper doesn't report a failed load (it would crash later), so check the files first.
            foreach (var file in k_Files)
            {
                if (!File.Exists(Path.Combine(s_ModelDir, file)))
                {
                    Fail($"model file missing: {Path.Combine(s_ModelDir, file)}");
                    return;
                }
            }

            var config = OnlineRecognizerConfig.Create(); // never "new": in C# 9 that gives empty settings
            config.FeatConfig.SampleRate = k_ModelSampleRate;
            config.FeatConfig.FeatureDim = 80;
            config.ModelConfig.Transducer.Encoder = Path.Combine(s_ModelDir, k_Files[0]);
            config.ModelConfig.Transducer.Decoder = Path.Combine(s_ModelDir, k_Files[1]);
            config.ModelConfig.Transducer.Joiner = Path.Combine(s_ModelDir, k_Files[2]);
            config.ModelConfig.Tokens = Path.Combine(s_ModelDir, k_Files[3]);
            config.ModelConfig.NumThreads = m_Threads;
            config.ModelConfig.Provider = "cpu";
            config.DecodingMethod = "greedy_search";
            config.EnableEndpoint = 0; // tap-to-talk decides when the child has finished

            s_Load = Load.Loading;
            s_LoadTask = Task.Run(() => new OnlineRecognizer(config)); // loading the model takes a moment
        }

        static void Fail(string reason)
        {
            s_Load = Load.Failed;
            s_LoadError = reason;
            Debug.LogWarning($"[FurBrains] sherpa-onnx isn't available: {reason}");
        }

        // ---------- Text ----------

        /// <summary>"WHAT IS YOUR FAVOURITE FOOD" → "What is your favourite food" ("I", "I'm" kept capital).</summary>
        static string CleanUp(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return "";
            var words = text.Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            for (var i = 0; i < words.Length; i++)
            {
                if (words[i] == "i" || words[i].StartsWith("i'"))
                    words[i] = "I" + words[i].Substring(1);
            }
            var joined = string.Join(" ", words);
            return char.ToUpperInvariant(joined[0]) + joined.Substring(1);
        }
    }
}
