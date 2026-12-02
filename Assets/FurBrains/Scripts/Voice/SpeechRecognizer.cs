namespace FurBrains
{
    /// <summary>
    /// Base class for anything that turns the child's recorded speech into text. Abstract, like a C++ class with pure
    /// virtual functions: <see cref="WhisperSpeechToText"/> and <see cref="SherpaSpeechToText"/> are the two kinds,
    /// and FurBrainConversation only talks to this base type, so the recogniser can be swapped in the Inspector.
    /// </summary>
    /// <remarks>
    /// One recording, in calls from FurBrainConversation:
    /// <list type="number">
    /// <item><see cref="Begin"/> when recording starts.</item>
    /// <item><see cref="Feed"/> with the newest microphone samples every frame while recording, and
    /// <see cref="Update"/> every frame (a streaming recogniser works on the audio as it arrives; Whisper ignores
    /// both).</item>
    /// <item><see cref="End"/> at the stop tap, with the whole recording (Whisper starts here).</item>
    /// <item>Then <see cref="Update"/> each frame until <see cref="isDone"/>, and read <see cref="result"/>.</item>
    /// </list>
    /// A plain C# class, not a component: the conversation owns one (<c>new …</c>), like a C++ member object.
    /// </remarks>
    public abstract class SpeechRecognizer
    {
        /// <summary>False when it can't work at all (e.g. no WhisperManager, or the native library is missing).</summary>
        public abstract bool isAvailable { get; }

        /// <summary>True when its model is loaded or still loading; false if loading failed.</summary>
        public abstract bool isReady { get; }

        /// <summary>True when the last recognition has finished (or none was started).</summary>
        public abstract bool isDone { get; }

        /// <summary>The recognised text once <see cref="isDone"/>; empty if nothing was understood.</summary>
        public abstract string result { get; }

        /// <summary>
        /// True if it wants <see cref="Feed"/> calls while recording (a streaming recogniser). False (Whisper) means the
        /// microphone isn't read during recording at all, only once at the end, exactly as before streaming existed.
        /// </summary>
        public virtual bool wantsLiveSamples => false;

        /// <summary>A short note for the timing log (e.g. "Whisper, audio ctx 256").</summary>
        public virtual string description => GetType().Name;

        /// <summary>Why it isn't ready, for the warning shown when the talk button is tapped.</summary>
        public virtual string notReadyReason => "the speech model didn't load";

        /// <summary>Recording has started.</summary>
        public virtual void Begin() { }

        /// <summary>New microphone samples (mono, -1..1) recorded since the last call.</summary>
        public virtual void Feed(float[] samples, int frequency) { }

        /// <summary>Called every frame while recording or recognising, to move background work along.</summary>
        public virtual void Update() { }

        /// <summary>Recording has stopped; <paramref name="allSamples"/> is the whole recording.</summary>
        public abstract void End(float[] allSamples, int frequency, int channels);

        /// <summary>
        /// The conversation was cancelled: drop this recording. Work already running may finish in the background, but
        /// its text is thrown away; <see cref="isDone"/> turns true once nothing is running any more.
        /// </summary>
        public virtual void Cancel() { }
    }
}
