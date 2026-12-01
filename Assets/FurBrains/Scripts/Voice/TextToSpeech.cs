using UnityEngine;

namespace FurBrains
{
    /// <summary>
    /// Base class for anything that turns text into a voice clip for the FurBrain to say. Abstract, like a C++ class
    /// with pure virtual functions: each kind of voice is a subclass (<see cref="AndroidTextToSpeech"/>,
    /// <see cref="TestClipTextToSpeech"/>, and later the official Ziara voice), and FurBrainConversation only talks to
    /// this base type, so voices can be swapped in the Inspector without changing it.
    /// </summary>
    /// <remarks>
    /// The result is an <c>AudioClip</c> rather than sound played straight away, so FurBrainSpeech can play it and
    /// move Ziara's mouth with it (lip sync analyses what plays through Unity's own audio).
    ///
    /// Making a clip can take a moment, so it's two steps: <see cref="Begin"/>, then the caller checks
    /// <see cref="isDone"/> every frame and reads <see cref="clip"/>.
    /// </remarks>
    public abstract class TextToSpeech : MonoBehaviour
    {
        /// <summary>Starts making a clip of <paramref name="text"/> being spoken.</summary>
        public abstract void Begin(string text);

        /// <summary>True once the clip from the last <see cref="Begin"/> is ready (or making it failed).</summary>
        public abstract bool isDone { get; }

        /// <summary>The finished clip, or null if making it failed. Owned by the voice: don't destroy it.</summary>
        public abstract AudioClip clip { get; }
    }
}
