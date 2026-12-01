using System.IO;
using UnityEngine;
using UnityEngine.Networking;

namespace FurBrains
{
    /// <summary>
    /// A voice using Android's built-in text-to-speech: free, offline, adds nothing to the app's size. It sounds like
    /// the phone's generic voice (raised a little with <c>Pitch</c>), not Ziara: a stand-in until the official voice.
    /// </summary>
    /// <remarks>
    /// Steps, one per stage of <see cref="Update"/> (polled every frame, no callbacks):
    /// <list type="number">
    /// <item>The Java helper <c>Assets/Plugins/Android/FurBrainsTts.java</c> asks Android to write the speech to a
    /// WAV file in the app's cache folder.</item>
    /// <item>Once Android says the file is done, Unity loads it as an AudioClip (<c>UnityWebRequest</c> can read local
    /// files through a file:// address).</item>
    /// <item>The file is deleted; the clip is kept until the next reply (we made it, so we destroy it).</item>
    /// </list>
    /// <b>One speech engine per play session:</b> this component lives on the pet, which is destroyed and re-created
    /// whenever the FurBrain is deleted or moved. The connection to Android's speech engine is kept in <c>static</c>
    /// fields instead (one copy shared by every instance, like a C++ static member), so it survives re-summoning and
    /// is only created once per app run. Right after it's ready it makes one throwaway clip (the <b>warm-up</b>):
    /// Android loads the voice on its first request, which took ~3.8 s on a Galaxy S7, so the child's first reply
    /// doesn't pay for it. Pitch and speed stay per component, so each character can still sound different.
    ///
    /// C# talks to Java through <c>AndroidJavaObject</c>: <c>Call</c> runs a Java method by name, a bit like calling
    /// through a function table looked up by string. Only works on an Android phone; in the Editor
    /// <see cref="isAvailable"/> is false (FurBrainConversation uses its Editor voice there instead).
    /// </remarks>
    public class AndroidTextToSpeech : TextToSpeech
    {
        [SerializeField, Range(0.5f, 2f)]
        [Tooltip("Voice pitch: 1 = the phone's normal voice, higher sounds younger.")]
        float m_Pitch = 1.4f;

        [SerializeField, Range(0.5f, 2f)]
        [Tooltip("Speaking speed: 1 = normal. A little slower is easier for young children to follow.")]
        float m_SpeechRate = 0.9f;

        [SerializeField, Min(1f)]
        [Tooltip("Give up on a reply if making its voice takes longer than this many seconds (waiting for the speech " +
                 "engine to start, writing and loading the file), so the FurBrain is never stuck waiting.")]
        float m_Timeout = 8f;

        // The Java helper's state numbers (FurBrainsTts.java).
        const int k_EngineReady = 1;
        const int k_EngineFailed = -1;
        const int k_FileDone = 2;
        const int k_FileFailed = -1;

        // WaitingForEngine: a reply arrived before Android's speech engine was ready (still starting, or still busy
        // with the warm-up), so wait for it rather than giving up.
        enum Stage { WaitingForEngine, Writing, Loading, Done }

        enum WarmUp { NotStarted, Running, Finished }

        // Shared by every instance for the whole app run (see remarks).
        static AndroidJavaObject s_Tts;   // the Java FurBrainsTts object; null where Android TTS isn't available
        static string s_ReplyPath = "";   // the WAV file a reply is written to
        static string s_WarmUpPath = "";  // the throwaway warm-up WAV
        static WarmUp s_WarmUp = WarmUp.NotStarted;
        static bool s_LoggedVoice;        // the engine and voice in use have been logged once

        Stage m_Stage = Stage.Done;
        string m_PendingText;    // the text to speak once the engine is ready
        float m_Deadline;        // real time at which the current reply is given up
        UnityWebRequest m_Request;
        AudioClip m_Clip;

        /// <summary>True on an Android phone once the Java helper has been created.</summary>
        public bool isAvailable => s_Tts != null;

        public override bool isDone => m_Stage == Stage.Done;

        public override AudioClip clip => m_Clip;

        void Awake()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (s_Tts != null)
                return; // already created by an earlier summon this session: reuse it (already warm)
            try
            {
                // Any Context will do: the helper uses the application context. The current activity is the usual
                // source; inside the Flutter parent app it may be missing, so fall back to the application itself.
                AndroidJavaObject context;
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                    context = player.GetStatic<AndroidJavaObject>("currentActivity");
                if (context == null)
                    using (var thread = new AndroidJavaClass("android.app.ActivityThread"))
                        context = thread.CallStatic<AndroidJavaObject>("currentApplication");
                s_Tts = new AndroidJavaObject("com.furbrains.tts.FurBrainsTts", context);
                s_ReplyPath = Path.Combine(Application.temporaryCachePath, "furbrains_reply.wav");
                s_WarmUpPath = Path.Combine(Application.temporaryCachePath, "furbrains_warmup.wav");
            }
            catch (System.Exception e)
            {
                Debug.LogWarning($"[FurBrains] Android text-to-speech isn't available: {e.Message}", this);
                s_Tts = null;
            }
#endif
        }

        public override void Begin(string text)
        {
            FreeClip();
            if (s_Tts == null)
            {
                Debug.LogWarning("[FurBrains] Android text-to-speech isn't available, so the reply can't be spoken.", this);
                m_Stage = Stage.Done;
                return;
            }
            m_PendingText = text;
            m_Deadline = Time.realtimeSinceStartup + m_Timeout;
            m_Stage = Stage.WaitingForEngine; // Update starts writing as soon as the engine is ready (often at once)
        }

        void Update()
        {
            if (s_Tts == null)
                return;

            var engine = s_Tts.Call<int>("getEngineState");
            if (engine == k_EngineReady && !s_LoggedVoice)
            {
                s_LoggedVoice = true;
                Debug.Log($"[FurBrains] Android text-to-speech ready: {s_Tts.Call<string>("getDescription")}", this);
            }
            UpdateWarmUp(engine);

            // Never wait forever (e.g. Android never reports the file as finished).
            if (m_Stage != Stage.Done && Time.realtimeSinceStartup >= m_Deadline)
            {
                Debug.LogWarning($"[FurBrains] Android text-to-speech gave up after {m_Timeout:0} s ({m_Stage}).", this);
                m_Request?.Dispose();
                m_Request = null;
                m_Stage = Stage.Done;
                return;
            }

            switch (m_Stage)
            {
                case Stage.WaitingForEngine:
                    if (engine == k_EngineFailed)
                    {
                        Debug.LogWarning("[FurBrains] Android's speech engine couldn't start.", this);
                        m_Stage = Stage.Done;
                    }
                    else if (engine == k_EngineReady && s_WarmUp != WarmUp.Running)
                    {
                        var started = s_Tts.Call<bool>("speakToFile", m_PendingText, s_ReplyPath, m_Pitch, m_SpeechRate);
                        if (!started)
                            Debug.LogWarning("[FurBrains] Android text-to-speech refused the reply.", this);
                        m_Stage = started ? Stage.Writing : Stage.Done;
                    }
                    break;

                case Stage.Writing:
                    var state = s_Tts.Call<int>("getFileState");
                    if (state == k_FileFailed)
                    {
                        Debug.LogWarning("[FurBrains] Android text-to-speech couldn't write the reply.", this);
                        m_Stage = Stage.Done;
                    }
                    else if (state == k_FileDone)
                    {
                        m_Request = UnityWebRequestMultimedia.GetAudioClip("file://" + s_ReplyPath, AudioType.WAV);
                        m_Request.SendWebRequest();
                        m_Stage = Stage.Loading;
                    }
                    break;

                case Stage.Loading:
                    if (!m_Request.isDone)
                        break;
                    if (m_Request.result == UnityWebRequest.Result.Success)
                        m_Clip = DownloadHandlerAudioClip.GetContent(m_Request);
                    else
                        Debug.LogWarning($"[FurBrains] Couldn't load the spoken reply: {m_Request.error}", this);
                    m_Request.Dispose();
                    m_Request = null;
                    TryDeleteFile(s_ReplyPath);
                    m_Stage = Stage.Done;
                    break;
            }
        }

        /// <summary>
        /// Once per app run: as soon as the engine is ready and no reply is being made, write a tiny throwaway clip so
        /// Android loads the voice now rather than on the child's first reply. Nothing is played or loaded into Unity.
        /// </summary>
        void UpdateWarmUp(int engine)
        {
            if (s_WarmUp == WarmUp.NotStarted && engine == k_EngineReady && m_Stage == Stage.Done)
            {
                var started = s_Tts.Call<bool>("speakToFile", "Hi.", s_WarmUpPath, m_Pitch, m_SpeechRate);
                s_WarmUp = started ? WarmUp.Running : WarmUp.Finished;
            }
            else if (s_WarmUp == WarmUp.Running)
            {
                var state = s_Tts.Call<int>("getFileState");
                if (state == k_FileDone || state == k_FileFailed)
                {
                    s_WarmUp = WarmUp.Finished;
                    TryDeleteFile(s_WarmUpPath);
                }
            }
        }

        void FreeClip()
        {
            if (m_Clip != null)
            {
                Destroy(m_Clip); // made at runtime, so ours to free
                m_Clip = null;
            }
        }

        static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch (IOException) { } // not worth stopping for: it's overwritten next time
        }

        // The shared speech engine is deliberately NOT shut down here: the next summon reuses it. Android frees it when
        // the app's process ends.
        void OnDestroy()
        {
            FreeClip();
            m_Request?.Dispose();
        }

        // Testing aid on the phone: right-click the component header (needs a way to see the Inspector, so mostly
        // useful through FurBrainConversation's own test instead).
        [ContextMenu("Test: Make a clip of \"Hello! I'm Ziara.\"")]
        void TestBegin() => Begin("Hello! I'm Ziara.");
    }
}
