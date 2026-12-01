using UnityEngine;

namespace FurBrains
{
    /// <summary>
    /// A stand-in voice for testing: ignores the text and always gives the same recorded clip. Used in the Editor,
    /// where Android's text-to-speech isn't available, so the whole conversation can still be tried on the PC.
    /// </summary>
    public class TestClipTextToSpeech : TextToSpeech
    {
        [SerializeField]
        [Tooltip("The clip said for every reply (e.g. a Piper test line from Audio/Voice/Test).")]
        AudioClip m_Clip;

        public override void Begin(string text)
        {
            Debug.Log($"[FurBrains] Test voice (would say): \"{text}\"", this);
        }

        public override bool isDone => true; // the clip is ready straight away

        public override AudioClip clip => m_Clip;

        /// <summary>The clip said for every reply (the pet builder sets a default).</summary>
        public AudioClip testClip { get => m_Clip; set => m_Clip = value; }
    }
}
