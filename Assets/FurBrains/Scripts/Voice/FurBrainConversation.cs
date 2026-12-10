using UnityEngine;
using UnityEngine.Audio;
#if UNITY_ANDROID && !UNITY_EDITOR
using UnityEngine.Android;
#endif

namespace FurBrains
{
    /// <summary>
    /// Lets the child talk to the FurBrain: tap the record button, speak, tap again; the speech becomes text on the
    /// phone, the text goes to the FurBrains server through the parent app, and the reply is spoken by the FurBrain
    /// (with lip sync). Lives on the pet root, next to FurBrainSpeech and the pet's voices (the pet builder adds them).
    /// </summary>
    /// <remarks>
    /// <b>On the pet</b> because the voice belongs to the character: each character prefab brings its own
    /// TextToSpeech voices (Ziara's official voice later, a different one for another character). The heavy, shared
    /// parts are shared across summons: the speech recognisers load their models once per app run (statics), and
    /// <c>FlutterBridge</c> stays in the scene and is looked up in Awake (the pet is spawned at runtime, so it can't be
    /// dragged in). The bridge and the record button find this component through
    /// <c>FurBrainSummoner.summoned</c>.
    ///
    /// <b>One conversation turn</b>, as a simple state machine (an enum plus a switch in Update):
    /// <code>
    /// Idle ─tap→ Recording ─tap (or time limit)→ Transcribing ─text→ WaitingForReply ─reply→ Speaking ─done→ Idle
    /// </code>
    /// <list type="bullet">
    /// <item><b>Recording:</b> VoiceRecorder (microphone into memory only); the newest samples are also fed to the
    /// speech recogniser every frame (the streaming Zipformer works on them straight away; Moonshine waits for the
    /// whole clip).</item>
    /// <item><b>Transcribing:</b> a <see cref="SpeechRecognizer"/> (sherpa-onnx's Zipformer or Moonshine, picked by
    /// <c>Recognizer</c>; all on the phone) finishes the text. Nothing understood → the optional
    /// <c>Didn't Catch That</c> line, back to Idle.</item>
    /// <item><b>WaitingForReply:</b> FlutterBridge.Ask sends <c>{"type":"chat","id":…,"text":…}</c>; the parent app
    /// asks the server and calls back FlutterBridge.ChatReply → <see cref="OnReply"/> with the reply's text, emotion
    /// and status. Without a parent app (Editor, plain APK) a
    /// stand-in reply "You said: …" is used, so the whole loop can be tested. Gives up after <c>Reply Timeout</c>.</item>
    /// <item><b>Speaking:</b> the TextToSpeech voice makes a clip, FurBrainSpeech says it; Idle once she's finished.</item>
    /// </list>
    /// Child privacy: the recording only ever exists in memory and is dropped after recognition. Only the recognised
    /// text leaves the game (to the parent app).
    /// </remarks>
    [RequireComponent(typeof(FurBrainSpeech))]
    public class FurBrainConversation : MonoBehaviour
    {
        /// <summary>Where the conversation is up to.</summary>
        public enum State { Idle, Recording, Transcribing, WaitingForReply, Speaking }

        [Header("Voices")]
        [SerializeField]
        [Tooltip("The voice used on the phone (e.g. this pet's Android Text To Speech component).")]
        TextToSpeech m_Voice;

        [SerializeField]
        [Tooltip("The voice used in the Unity Editor, where Android's text-to-speech isn't available " +
                 "(e.g. this pet's Test Clip Text To Speech component).")]
        TextToSpeech m_EditorVoice;

        /// <summary>
        /// Which speech recogniser to use. The numbers are written out because Unity saves enums as numbers in scenes
        /// and prefabs: 1 was Whisper (removed on 2026-12-10), and renumbering the rest would change what existing
        /// prefabs have selected. A saved 1 now falls back to Moonshine.
        /// </summary>
        public enum Recognizer
        {
            /// <summary>sherpa-onnx with a streaming Zipformer: works while the child talks.</summary>
            Sherpa = 0,
            /// <summary>sherpa-onnx with Moonshine tiny: record, then recognise the whole clip.</summary>
            Moonshine = 2,
            /// <summary>sherpa-onnx with the larger streaming Zipformer (Sherpa Large Model Folder).</summary>
            SherpaLarge = 3,
        }

        [Header("Speech to text")]
        [SerializeField]
        [Tooltip("Sherpa: sherpa-onnx streaming Zipformer, recognises while the child talks (needs the model in " +
                 "StreamingAssets/Sherpa). Moonshine: sherpa-onnx with Moonshine tiny, recognises the whole clip after " +
                 "the stop tap. Sherpa Large: the same as Sherpa with the larger Zipformer. Read when the FurBrain is " +
                 "summoned.")]
        Recognizer m_Recognizer = Recognizer.Sherpa;

        [SerializeField]
        [Tooltip("Sherpa: the model's folder inside StreamingAssets.")]
        string m_SherpaModelFolder = "Sherpa/zipformer-en-20M";

        [SerializeField]
        [Tooltip("Sherpa Large: the larger streaming Zipformer's folder inside StreamingAssets. Uses the other Sherpa " +
                 "settings. More accurate, slower and bigger (~70 MB encoder).")]
        string m_SherpaLargeModelFolder = "Sherpa/zipformer-en-2023-06-26";

        [SerializeField, Range(1, 4)]
        [Tooltip("Sherpa: processor threads it may use. 1–2 leaves cores free for AR (more threads wait on each " +
                 "other while AR uses the cores).")]
        int m_SherpaThreads = 2;

        [SerializeField, Range(0f, 1.5f)]
        [Tooltip("Sherpa: seconds of silence added after the recording. The streaming model only settles on a word once " +
                 "it has heard a little after it, so without padding the last word (or a short phrase) can be lost.")]
        float m_SherpaTailPadding = 0.66f;

        [SerializeField]
        [Tooltip("Sherpa: on = modified beam search (keeps several guesses and picks the best sentence, usually more " +
                 "accurate, a little slower); off = greedy search (one guess). Read once per app run.")]
        bool m_SherpaBeamSearch = true;

        [SerializeField, Range(1, 8)]
        [Tooltip("Sherpa beam search: how many guesses it keeps at once. More = slower, rarely better past 4.")]
        int m_SherpaBeamWidth = 4;

        [SerializeField]
        [Tooltip("Moonshine: the model's folder inside StreamingAssets. Uses Sherpa Threads.")]
        string m_MoonshineModelFolder = "Sherpa/moonshine-tiny-en";

        [Header("Timing")]
        [SerializeField, Min(1)]
        [Tooltip("Recording stops by itself after this many seconds.")]
        int m_MaxRecordSeconds = 15;

        [SerializeField, Min(0f)]
        [Tooltip("Recordings shorter than this (seconds) are ignored, e.g. an accidental double tap.")]
        float m_MinRecordSeconds = 0.4f;

        [SerializeField, Min(1f)]
        [Tooltip("Give up waiting for the server's reply after this many seconds.")]
        float m_ReplyTimeout = 20f;

        [Header("Face")]
        [SerializeField]
        [Tooltip("Blend shapes held while she's working out her reply: from the moment the child stops recording until " +
                 "she starts speaking (see FurBrainMood for Ziara's shape names). Empty = no thinking face.")]
        string[] m_ThinkingExpression = { "PP" };

        /// <summary>
        /// One row of the emotion table: the server's emotion name (e.g. "happy") and the blend shapes shown for it
        /// while she says the reply. [Serializable] makes it editable as a row in the Inspector (like a POD struct).
        /// </summary>
        [System.Serializable]
        public class EmotionFace
        {
            [Tooltip("The server's emotion: happy, curious, surprised, thinking, loving, sleepy, sad, confused, cool " +
                     "or neutral.")]
            public string emotion;

            [Tooltip("Blend shapes shown while she says a reply with that emotion (see FurBrainMood).")]
            public string[] shapes;
        }

        [SerializeField]
        [Tooltip("The face she makes while saying a reply, by the reply's emotion. Emotions not listed (or with no " +
                 "shapes) keep her current mood face.")]
        EmotionFace[] m_EmotionFaces =
        {
            new EmotionFace { emotion = "happy", shapes = new[] { "Smile" } },
            new EmotionFace { emotion = "loving", shapes = new[] { "Smile" } },
            new EmotionFace { emotion = "cool", shapes = new[] { "Smile" } },
        };

        [Header("Lines")]
        [SerializeField]
        [Tooltip("Optional line when nothing was understood, e.g. \"Sorry, I didn't catch that.\"")]
        AudioResource m_DidntCatchThat;

        [SerializeField]
        [Tooltip("Optional line when no reply came (timeout or error), e.g. \"Hmm, my brain is sleepy. Try again?\"")]
        AudioResource m_NoReply;

        [SerializeField]
        [Tooltip("Optional line when the server says it's rest time (outside the child's play hours, a break, or out " +
                 "of play time) and sends no words of its own, e.g. a yawn and \"I'm sleepy, let's talk later!\"")]
        AudioResource m_RestTimeLine;

        [SerializeField]
        [Tooltip("Optional line when the server says talking is unavailable (a parent switched AI off, no consent, or " +
                 "the child isn't active) and sends no words of its own, e.g. \"Let's play a game instead!\"")]
        AudioResource m_UnavailableLine;

        [Header("Testing (read only)")]
        [SerializeField]
        [Tooltip("The last thing the speech recogniser heard.")]
        string m_LastHeard;

        [SerializeField]
        [Tooltip("The last reply text.")]
        string m_LastReply;

        readonly VoiceRecorder m_Recorder = new();
        FurBrainSpeech m_Speech;
        FurBrainMood m_Mood;        // owns her face; null on a pet without one (then no thinking face)
        bool m_Thinking;            // the thinking face is being held
        FlutterBridge m_Bridge;
        MinigameRunner m_Runner;    // a game starting cancels the conversation
        UnityEngine.XR.Templates.AR.ARTemplateMenuManager m_MenuManager; // owns the food menu
        SpeechRecognizer m_SpeechToText; // Sherpa or Moonshine, chosen in Awake
        TextToSpeech m_ActiveVoice; // m_Voice on the phone, m_EditorVoice in the Editor
        State m_State = State.Idle;
        float m_ReplyDeadline;      // Time.time at which we stop waiting for a reply
        bool m_ReplySaid;           // in Speaking: the clip has been handed to FurBrainSpeech
        string[] m_ReplyFace;       // in Speaking: the shapes for the reply's emotion, or null
        float m_StageStart;         // real time the current stage began, for the timing logs

        /// <summary>Where the conversation is up to (the record button reads this every frame).</summary>
        public State state => m_State;

        /// <summary>True during any part of a conversation turn (FurBrainComment stays quiet meanwhile).</summary>
        public bool isBusy => m_State != State.Idle;

        /// <summary>
        /// True when a new recording can start: idle, no menu open, no minigame running, and no cancelled recognition
        /// still finishing in the background (a recogniser shouldn't run two at once). The record button greys out otherwise.
        /// </summary>
        public bool canRecord => m_State == State.Idle && m_SpeechToText.isDone && !IsInterrupted();

        /// <summary>The voice used on the phone (the pet builder sets it).</summary>
        public TextToSpeech voice { get => m_Voice; set => m_Voice = value; }

        /// <summary>The voice used in the Editor (the pet builder sets it).</summary>
        public TextToSpeech editorVoice { get => m_EditorVoice; set => m_EditorVoice = value; }

        void Awake()
        {
            m_Speech = GetComponent<FurBrainSpeech>(); // RequireComponent guarantees it's there
            m_Mood = GetComponent<FurBrainMood>();
            // Scene objects: the pet is spawned at runtime, so look them up.
            m_Bridge = FindAnyObjectByType<FlutterBridge>();
            m_Runner = FindAnyObjectByType<MinigameRunner>();
            // Include inactive objects, as PopupMenu does, in case the menu manager's object is switched off.
            m_MenuManager = FindAnyObjectByType<UnityEngine.XR.Templates.AR.ARTemplateMenuManager>(FindObjectsInactive.Include);
            // Polymorphism: the rest of this class only uses the SpeechRecognizer base type, whichever one this is.
            m_SpeechToText = CreateRecognizer(m_Recognizer);
            //m_ActiveVoice = Application.isEditor && m_EditorVoice != null ? m_EditorVoice : m_Voice;

            if (Application.isEditor && m_EditorVoice != null)
            {
                m_ActiveVoice = m_EditorVoice;
            }
            else
            {
                m_ActiveVoice = m_Voice;
            }
        }

        /// <summary>
        /// Makes a speech recogniser of the given kind with this component's Inspector settings. Used in Awake, and by
        /// SpeechTestRunner, which calls it on the pet prefab so test runs use exactly the settings the game uses.
        /// </summary>
        public SpeechRecognizer CreateRecognizer(Recognizer which)
        {
            switch (which)
            {
                case Recognizer.Sherpa:
                case Recognizer.SherpaLarge:
                    return new SherpaSpeechToText(which == Recognizer.SherpaLarge ? m_SherpaLargeModelFolder : m_SherpaModelFolder,
                                                  m_SherpaThreads, m_SherpaTailPadding, m_SherpaBeamSearch, m_SherpaBeamWidth);
                default: // Moonshine, or a value saved before Whisper was removed
                    return new MoonshineSpeechToText(m_MoonshineModelFolder, m_SherpaThreads);
            }
        }

        /// <summary>
        /// The record button: starts recording when idle, stops when recording. Ignored at other times (while she's
        /// thinking or talking).
        /// </summary>
        public void ToggleRecording()
        {
            if (m_State == State.Idle)
                StartRecording();
            else if (m_State == State.Recording)
                FinishRecording();
        }

        void StartRecording()
        {
            if (!canRecord)
                return; // a menu is open, a game is running, or the last recognition is still finishing
            if (!m_SpeechToText.isAvailable || !m_SpeechToText.isReady)
            {
                Debug.LogWarning($"[FurBrains] Speech can't be recognised: {m_SpeechToText.notReadyReason}.", this);
                return;
            }

#if UNITY_ANDROID && !UNITY_EDITOR
            // Android asks the user once. The answer comes later, so this tap only asks; the next tap records.
            if (!Permission.HasUserAuthorizedPermission(Permission.Microphone))
            {
                Permission.RequestUserPermission(Permission.Microphone);
                return;
            }
#endif

            m_Speech.StopSpeaking(); // don't record her own voice
            if (!m_Recorder.Begin(m_MaxRecordSeconds))
            {
                Debug.LogWarning("[FurBrains] No microphone found.", this);
                return;
            }
            m_SpeechToText.Begin();
            m_State = State.Recording;
        }

        // Hands the samples recorded since last time to the recogniser (a streaming one works on them straight away).
        void FeedNewSamples()
        {
            if (!m_SpeechToText.wantsLiveSamples)
                return; // Moonshine: don't touch the microphone until the stop tap
            var samples = m_Recorder.TakeNewSamples();
            if (samples != null)
                m_SpeechToText.Feed(samples, m_Recorder.frequency);
        }

        void FinishRecording()
        {
            FeedNewSamples(); // the last moment before the tap
            var samples = m_Recorder.End(out var frequency, out var channels);
            var seconds = samples != null && frequency > 0 ? samples.Length / (float)(frequency * channels) : 0f;
            LogRecording(samples, frequency, channels, seconds);
            if (seconds < m_MinRecordSeconds)
            {
                m_SpeechToText.Cancel(); // too short to count (e.g. a double tap)
                m_State = State.Idle;
                return;
            }
            m_SpeechToText.End(samples, frequency, channels);
            m_StageStart = Time.realtimeSinceStartup; // time from the stop tap
            m_State = State.Transcribing;
        }

        /// <summary>
        /// Testing aid: logs the recording's length, when speech starts, how long the silence after it lasts before the
        /// stop tap, and its peak level. Silence before and after the speech makes whole-clip recognisers slower.
        /// "Speech" here simply means louder than 2 % of full scale.
        /// </summary>
        void LogRecording(float[] samples, int frequency, int channels, float seconds)
        {
            if (samples == null || samples.Length == 0 || frequency <= 0)
                return;
            const float threshold = 0.02f;
            var first = -1;
            var last = -1;
            var peak = 0f;
            for (var i = 0; i < samples.Length; i++)
            {
                var level = Mathf.Abs(samples[i]);
                if (level > peak)
                    peak = level;
                if (level > threshold)
                {
                    if (first < 0)
                        first = i;
                    last = i;
                }
            }
            var perSecond = (float)(frequency * Mathf.Max(1, channels));
            if (first < 0)
            {
                Debug.Log($"[FurBrains] Recorded {seconds:0.00} s: no speech found (peak {peak:0.000}).", this);
                return;
            }
            Debug.Log($"[FurBrains] Recorded {seconds:0.00} s: speech from {first / perSecond:0.00} s, silent tail " +
                      $"{(samples.Length - 1 - last) / perSecond:0.00} s, peak {peak:0.00}.", this);
        }

        void Update()
        {
            // The recogniser may have background work to move along (loading its model, decoding), so every frame.
            m_SpeechToText.Update();

            // The child opened the food or minigame menu, or a game started (from the menu, Play Again, the parent
            // app…): they've moved on, so drop the conversation rather than have her answer over it.
            if (m_State != State.Idle && IsInterrupted())
                Cancel();

            switch (m_State)
            {
                case State.Recording:
                    FeedNewSamples();
                    if (m_Recorder.isFull)
                        FinishRecording(); // time limit reached
                    break;

                case State.Transcribing:
                    if (m_SpeechToText.isDone)
                        OnHeard(m_SpeechToText.result);
                    break;

                case State.WaitingForReply:
                    if (Time.time >= m_ReplyDeadline)
                    {
                        Debug.LogWarning("[FurBrains] No reply from the parent app in time.", this);
                        EndWithLine(m_NoReply);
                    }
                    break;

                case State.Speaking:
                    UpdateSpeaking();
                    break;
            }

            UpdateThinkingFace();
        }

        /// <summary>
        /// Holds the thinking face while she's working out a reply (recognising, waiting for the server, making the
        /// voice clip) and lets go as soon as she speaks or the turn ends. Checked every frame from the state, so every
        /// way a turn can end (reply, nothing heard, timeout, error) releases it without extra code in each place.
        /// </summary>
        void UpdateThinkingFace()
        {
            var thinking = m_State == State.Transcribing || m_State == State.WaitingForReply ||
                           (m_State == State.Speaking && !m_ReplySaid);
            if (thinking == m_Thinking || m_Mood == null || m_ThinkingExpression == null ||
                m_ThinkingExpression.Length == 0)
                return;
            m_Thinking = thinking;
            if (thinking)
                m_Mood.Hold(m_ThinkingExpression);
            else
                m_Mood.ReleaseHold(m_ThinkingExpression); // only ours: never wipe the food menu's face
        }

        void OnHeard(string text)
        {
            m_LastHeard = text;
            if (string.IsNullOrEmpty(text))
            {
                EndWithLine(m_DidntCatchThat);
                return;
            }

            Debug.Log($"[FurBrains] Heard: \"{text}\" (speech to text took {Elapsed()} after the tap, " +
                      $"{m_SpeechToText.description})", this);
            m_StageStart = Time.realtimeSinceStartup; // now time the reply
            m_State = State.WaitingForReply;
            m_ReplyDeadline = Time.time + m_ReplyTimeout;

            // In the Editor there's never a parent app: the plugin's send only logs there (it doesn't fail), so asking
            // would wait for a reply that can't come. Use the stand-in instead.
            if (!Application.isEditor && FlutterBridge.hasHost && m_Bridge != null && m_Bridge.Ask(text))
                return; // the parent app will call OnReply (through FlutterBridge.Reply)

            // No parent app around (Editor, or an APK built straight from Unity): answer with a stand-in.
            OnReply($"You said: {text}", "happy", "ok");
        }

        /// <summary>
        /// The server's reply (from the parent app, through FlutterBridge.ChatReply). Ignored unless we're waiting for
        /// one. <paramref name="status"/> is "ok" (she answered), "error" (the parent app couldn't get an answer and
        /// sent its own line to say), "rest_time" or "unavailable" (the server won't chat right now).
        /// </summary>
        public void OnReply(string text, string emotion, string status)
        {
            if (m_State != State.WaitingForReply)
                return;
            m_LastReply = text;
            Debug.Log($"[FurBrains] Reply ({status}, {emotion}): \"{text}\" (reply took {Elapsed()})", this);

            // Words to say: say them, whatever the status (for "error" they're the parent app's "say that again?" line,
            // for rest time the server's own way of saying so).
            if (!string.IsNullOrWhiteSpace(text) && m_ActiveVoice != null)
            {
                m_StageStart = Time.realtimeSinceStartup;
                m_ActiveVoice.Begin(text);
                m_ReplySaid = false;
                m_ReplyFace = FaceFor(emotion);
                m_State = State.Speaking;
                return;
            }

            // No words. The talk button stays usable either way: trying again just gets the same gentle answer.
            switch (status)
            {
                case "ok":
                    m_State = State.Idle; // she stays quiet on purpose
                    break;
                case "rest_time":
                    EndWithLine(m_RestTimeLine);
                    break;
                case "unavailable":
                    EndWithLine(m_UnavailableLine);
                    break;
                default: // "error", or something we don't know
                    EndWithLine(m_NoReply);
                    break;
            }
        }

        // The Inspector's shapes for an emotion, or null if it isn't listed (then her mood face stays).
        string[] FaceFor(string emotion)
        {
            if (string.IsNullOrEmpty(emotion) || m_EmotionFaces == null)
                return null;
            foreach (var face in m_EmotionFaces)
            {
                if (face != null && face.emotion == emotion && face.shapes != null && face.shapes.Length > 0)
                    return face.shapes;
            }
            return null;
        }

        /// <summary>The parent app couldn't get a reply (through FlutterBridge.ReplyFailed).</summary>
        public void OnReplyFailed(string reason)
        {
            if (m_State != State.WaitingForReply)
                return;
            Debug.LogWarning($"[FurBrains] The parent app couldn't get a reply: {reason}", this);
            EndWithLine(m_NoReply);
        }

        void UpdateSpeaking()
        {
            if (!m_ReplySaid)
            {
                if (!m_ActiveVoice.isDone)
                    return; // the voice is still making the clip
                var clip = m_ActiveVoice.clip;
                if (clip == null)
                {
                    m_State = State.Idle;
                    return;
                }
                Debug.Log($"[FurBrains] Voice ready (text to speech took {Elapsed()})", this);
                m_Speech.Say(clip);
                m_ReplySaid = true;
                // The reply's emotion on her face for as long as the line lasts (a reaction: it beats any held face).
                if (m_Mood != null && m_ReplyFace != null)
                    m_Mood.React(clip.length, m_ReplyFace);
            }
            else if (!m_Speech.isSpeaking)
            {
                m_State = State.Idle; // she's finished
            }
        }

        // Seconds since the current stage began, as text for the timing logs (e.g. "1.3 s"). Real time, so it's
        // accurate even if the game slowed down.
        string Elapsed() => $"{Time.realtimeSinceStartup - m_StageStart:0.0} s";

        /// <summary>True while the food menu or minigame menu is open, or a minigame is running.</summary>
        bool IsInterrupted() =>
            (m_MenuManager != null && m_MenuManager.isFoodMenuShown) ||
            PopupMenu.anyOpen || // the minigame menu
            (m_Runner != null && m_Runner.isPlaying);

        /// <summary>
        /// Drops the current conversation turn, whatever stage it's at: a recording is stopped and thrown away, a
        /// reply still on its way is ignored when it arrives (the state is no longer WaitingForReply), and if she's
        /// talking she stops. A recognition already running finishes in the background and its result is ignored;
        /// <see cref="canRecord"/> stays false until it has.
        /// </summary>
        public void Cancel()
        {
            if (m_State == State.Idle)
                return;
            Debug.Log($"[FurBrains] Conversation cancelled ({m_State}).", this);
            if (m_Recorder.isRecording)
                m_Recorder.End(out _, out _); // the samples are discarded: nothing was recognised or sent
            if (m_State == State.Recording || m_State == State.Transcribing)
                m_SpeechToText.Cancel(); // its text, if any, is thrown away
            if (m_State == State.Speaking)
                m_Speech.StopSpeaking();
            m_State = State.Idle; // the thinking face is let go in UpdateThinkingFace
        }

        // Says an optional line (if set) and goes back to Idle.
        void EndWithLine(AudioResource line)
        {
            if (line != null)
                m_Speech.Say(line);
            m_State = State.Idle;
        }

        void OnDisable()
        {
            if (m_Recorder.isRecording)
                m_Recorder.End(out _, out _); // don't leave the microphone on (e.g. she's deleted mid-recording)
            m_State = State.Idle;
            UpdateThinkingFace(); // let go of the thinking face too
        }

        // Testing aid (Play mode, on the spawned FurBrain): pretend the child said something, skipping the microphone
        // and recognition.
        [ContextMenu("Test: Pretend I said \"What's your favourite food?\"")]
        void TestPretendHeard()
        {
            if (m_State == State.Idle)
                OnHeard("What's your favourite food?");
        }

        // Testing aids for the server's reply kinds (Play mode, on the spawned FurBrain, while she's idle): skip the
        // microphone and the parent app, and handle a reply as if it had come through FlutterBridge.ChatReply.
        [ContextMenu("Test: Reply ok (happy)")]
        void TestReplyOk() => TestReply("Carrots! Crunchy ones are the best.", "happy", "ok");

        [ContextMenu("Test: Reply ok, quiet on purpose")]
        void TestReplyQuiet() => TestReply("", "neutral", "ok");

        [ContextMenu("Test: Reply rest_time, no words")]
        void TestReplyRest() => TestReply("", "sleepy", "rest_time");

        [ContextMenu("Test: Reply unavailable, no words")]
        void TestReplyUnavailable() => TestReply("", "neutral", "unavailable");

        [ContextMenu("Test: Reply error (the app's line)")]
        void TestReplyError() => TestReply("Oh no, my ears went a bit fuzzy. Can you say that again?", "neutral", "error");

        void TestReply(string text, string emotion, string status)
        {
            if (m_State != State.Idle)
                return;
            m_State = State.WaitingForReply;
            m_ReplyDeadline = Time.time + m_ReplyTimeout;
            m_StageStart = Time.realtimeSinceStartup;
            OnReply(text, emotion, status);
        }
    }
}
