using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using SherpaOnnx;
using UnityEngine;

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
    /// <b>Loaded once per app run:</b> each model folder's recogniser lives in a <c>static</c> dictionary shared by
    /// every summon, like the Android voice engine (one entry per folder, so the speech test runner can compare the
    /// small and large Zipformer in one Play session). On Android the model is first copied out of the app package
    /// (<see cref="ModelFolderCopy"/>, once). Creating the recogniser takes a moment, so it runs on a background task.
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

        // One loaded model (plain data, like a C++ struct). Shared by every instance using the same folder for the whole
        // app run (see remarks).
        class LoadedModel
        {
            public Load load = Load.NotStarted;
            public string loadError = "";
            public ModelFolderCopy files;          // gets the model files out of the app package (Android)
            public Task<OnlineRecognizer> loadTask;
            public OnlineRecognizer recognizer;
            public bool beamSearch;                // the decoding it was created with (the first instance's settings:
            public int beamWidth;                  // changing them later needs an app restart)
        }

        static readonly Dictionary<string, LoadedModel> s_Models = new(); // key: model folder

        readonly LoadedModel m_Model;      // this instance's entry in s_Models

        readonly string m_ModelFolder;     // e.g. "Sherpa/zipformer-en-20M", inside StreamingAssets
        readonly int m_Threads;
        readonly float m_TailPadding;      // seconds of silence added after the recording
        readonly bool m_BeamSearch;        // modified_beam_search instead of greedy_search
        readonly int m_BeamWidth;          // guesses kept at once by the beam search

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
        int m_FedSamples;                  // samples received this recording (testing aid: should match its length)
        float m_BacklogAtTap;              // seconds of audio not yet handed to sherpa at the stop tap (testing aid)

        /// <param name="modelFolder">The model's folder inside StreamingAssets.</param>
        /// <param name="threads">Processor threads sherpa may use (1–2 leaves cores for AR, as with Whisper).</param>
        /// <param name="tailPadding">Seconds of silence added after the recording, so the last word is recognised.</param>
        /// <param name="beamSearch">True: modified beam search (keeps several guesses), false: greedy search (one).</param>
        /// <param name="beamWidth">How many guesses the beam search keeps at once.</param>
        public SherpaSpeechToText(string modelFolder, int threads, float tailPadding, bool beamSearch, int beamWidth)
        {
            m_ModelFolder = modelFolder;
            m_Threads = Mathf.Max(1, threads);
            m_TailPadding = Mathf.Max(0f, tailPadding);
            m_BeamSearch = beamSearch;
            m_BeamWidth = Mathf.Max(1, beamWidth);
            if (!s_Models.TryGetValue(modelFolder, out m_Model))
            {
                m_Model = new LoadedModel();
                s_Models[modelFolder] = m_Model;
            }
            StartLoading(); // as early as possible, so the model is ready by the time the child talks
        }

        public override bool isAvailable => m_Model.load != Load.Failed;

        public override bool isReady => m_Model.load != Load.Failed;

        public override string notReadyReason => $"sherpa-onnx couldn't load its model: {m_Model.loadError}";

        public override string description =>
            $"sherpa-onnx {System.IO.Path.GetFileName(m_ModelFolder)}, {(m_Model.beamSearch ? $"beam search {m_Model.beamWidth}" : "greedy search")}, tail {m_TailPadding:0.##} s, " +
            $"fed {m_FedSamples / (float)m_Frequency:0.00} s, behind {m_BacklogAtTap:0.00} s at the tap";

        public override bool wantsLiveSamples => true;

        public override bool isDone => m_Done;

        public override string result => m_Discard ? "" : m_Text;

        public override void Begin()
        {
            m_Active = true;
            m_Ended = m_Discard = m_InputFinished = m_Done = false;
            m_Pending.Clear();
            m_FedSamples = 0;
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
            m_FedSamples += samples.Length;
        }

        public override void End(float[] allSamples, int frequency, int channels)
        {
            // The conversation has already fed every sample through Feed, so the whole recording isn't needed here.
            if (!m_Active)
                return;
            m_Ended = true;
            // Testing aid: audio still queued because decoding hasn't kept up with the child talking. If this grows,
            // the phone is decoding slower than real time and the wait after the tap grows with it.
            m_BacklogAtTap = m_Pending.Count / (float)m_Frequency;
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

            if (m_Model.load == Load.Failed)
            {
                FinishRecording("");
                return;
            }
            if (m_Discard && m_Stream == null)
            {
                FinishRecording(""); // cancelled before sherpa ever saw the audio: nothing to wait for
                return;
            }
            if (m_Model.load != Load.Ready)
                return; // still copying or loading: the audio waits in m_Pending

            m_Stream ??= m_Model.recognizer.CreateStream();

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
                // Tail padding: a moment of silence after the last word. The streaming model only commits a word once
                // it has heard a little audio after it, so without this the last word (or a whole short phrase) can
                // be dropped. sherpa-onnx's own examples do the same. Sent at the recording's own sample rate:
                // sherpa-onnx stops the whole program (exit) if a stream's rate changes partway through.
                if (!m_Discard && m_TailPadding > 0f)
                    m_Stream.AcceptWaveform(m_Frequency, new float[Mathf.RoundToInt(m_TailPadding * m_Frequency)]);
                m_Stream.InputFinished(); // decode everything that's left, including the tail
                m_InputFinished = true;
            }

            if (!m_Discard && m_Model.recognizer.IsReady(m_Stream))
            {
                // Enough audio for the model to work on: decode on a background task. Local copies, because the
                // task's code mustn't read fields that the main thread might change meanwhile.
                var recognizer = m_Model.recognizer;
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
                FinishRecording(m_Discard ? "" : CleanUp(m_Model.recognizer.GetResult(m_Stream).Text));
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
            if (m_Model.load != Load.NotStarted)
                return;
            m_Model.files = new ModelFolderCopy(m_ModelFolder, k_Files);
            m_Model.load = Load.Copying;
        }

        void UpdateLoading()
        {
            switch (m_Model.load)
            {
                case Load.Copying:
                    m_Model.files.Update();
                    if (!m_Model.files.isDone)
                        break;
                    if (m_Model.files.failed)
                        Fail(m_Model.files.error);
                    else
                        StartCreatingRecognizer();
                    break;

                case Load.Loading:
                    if (!m_Model.loadTask.IsCompleted)
                        break;
                    if (m_Model.loadTask.IsFaulted)
                    {
                        Fail(m_Model.loadTask.Exception?.GetBaseException().Message);
                    }
                    else
                    {
                        m_Model.recognizer = m_Model.loadTask.Result;
                        m_Model.load = Load.Ready;
                        Debug.Log($"[FurBrains] sherpa-onnx ready ({m_ModelFolder}, {m_Threads} thread(s), " +
                                  $"{(m_Model.beamSearch ? $"beam search {m_Model.beamWidth}" : "greedy search")}).");
                    }
                    m_Model.loadTask = null;
                    break;
            }
        }

        void StartCreatingRecognizer()
        {
            var config = OnlineRecognizerConfig.Create(); // never "new": in C# 9 that gives empty settings
            config.FeatConfig.SampleRate = k_ModelSampleRate;
            config.FeatConfig.FeatureDim = 80;
            config.ModelConfig.Transducer.Encoder = m_Model.files.PathOf(k_Files[0]);
            config.ModelConfig.Transducer.Decoder = m_Model.files.PathOf(k_Files[1]);
            config.ModelConfig.Transducer.Joiner = m_Model.files.PathOf(k_Files[2]);
            config.ModelConfig.Tokens = m_Model.files.PathOf(k_Files[3]);
            config.ModelConfig.NumThreads = m_Threads;
            config.ModelConfig.Provider = "cpu";
            // Greedy search picks the single most likely word piece at each step. Modified beam search keeps the
            // best few running guesses (MaxActivePaths) and picks the best whole sentence at the end, so an unclear
            // first word can be corrected by what follows. A little slower, usually more accurate.
            config.DecodingMethod = m_BeamSearch ? "modified_beam_search" : "greedy_search";
            config.MaxActivePaths = m_BeamWidth;
            config.EnableEndpoint = 0; // tap-to-talk decides when the child has finished
            m_Model.beamSearch = m_BeamSearch;
            m_Model.beamWidth = m_BeamWidth;

            m_Model.load = Load.Loading;
            m_Model.loadTask = Task.Run(() => new OnlineRecognizer(config)); // loading the model takes a moment
        }

        void Fail(string reason)
        {
            m_Model.load = Load.Failed;
            m_Model.loadError = reason;
            Debug.LogWarning($"[FurBrains] sherpa-onnx isn't available ({m_ModelFolder}): {reason}");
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
