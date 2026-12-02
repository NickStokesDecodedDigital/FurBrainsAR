using UnityEngine;
using UnityEngine.UI;

namespace FurBrains
{
    /// <summary>
    /// The talk button: tap to start recording, tap again to stop (FurBrainConversation.ToggleRecording). Shows the
    /// conversation's state by colour: normal when ready, red while recording, grey (and not tappable) while Ziara is
    /// thinking or talking, a menu is open, or a minigame is running.
    /// </summary>
    /// <remarks>
    /// Like the rest of the HUD, it reads the state every frame rather than being told about changes. It hooks itself
    /// up to its Button in code, so there's nothing to set in the Button's On Click list. Put it on a button inside the
    /// scene's Main menu, which is already hidden while no FurBrain is summoned and during minigames.
    /// </remarks>
    [RequireComponent(typeof(Button))]
    public class RecordButton : MonoBehaviour
    {
        [SerializeField]
        [Tooltip("Used to find the summoned FurBrain, whose FurBrainConversation this button drives. " +
                 "Found in the scene automatically if left empty.")]
        FurBrainSummoner m_Summoner;

        [SerializeField]
        [Tooltip("The Image to tint. The button's own background Image if left empty.")]
        Image m_Tint;

        [SerializeField]
        [Tooltip("Colour when ready to listen.")]
        Color m_ReadyColor = Color.white;

        [SerializeField]
        [Tooltip("Colour while recording.")]
        Color m_RecordingColor = new(0.95f, 0.3f, 0.3f);

        [SerializeField]
        [Tooltip("Colour while Ziara is thinking or talking (the button can't be pressed then).")]
        Color m_BusyColor = new(0.6f, 0.6f, 0.6f);

        [SerializeField, Min(0f)]
        [Tooltip("A second click within this many seconds is ignored. Stops one tap counting twice (in the Editor the " +
                 "mouse can also arrive as a simulated touch) and a child's accidental double tap.")]
        float m_ClickCooldown = 0.3f;

        Button m_Button;
        float m_NextClickTime; // Time.unscaledTime from which a click counts again

        void Awake()
        {
            m_Button = GetComponent<Button>();
            if (m_Tint == null) m_Tint = m_Button.image;
            if (m_Summoner == null) m_Summoner = FindAnyObjectByType<FurBrainSummoner>();
        }

        // The conversation lives on the summoned FurBrain (spawned at runtime), so look it up when needed.
        FurBrainConversation Conversation()
        {
            if (m_Summoner == null || m_Summoner.summoned == null)
                return null;
            return m_Summoner.summoned.GetComponent<FurBrainConversation>();
        }

        void OnEnable() => m_Button.onClick.AddListener(OnClicked);

        void OnDisable() => m_Button.onClick.RemoveListener(OnClicked);

        void OnClicked()
        {
            if (Time.unscaledTime < m_NextClickTime)
            {
                Debug.Log("[FurBrains] Talk button: ignored a second click straight after the first.", this);
                return;
            }
            m_NextClickTime = Time.unscaledTime + m_ClickCooldown;

            var conversation = Conversation();
            if (conversation != null)
                conversation.ToggleRecording();
        }

        void Update()
        {
            var conversation = Conversation();
            var state = conversation != null ? conversation.state : FurBrainConversation.State.Idle;
            // Tappable while recording (to stop) or when a new recording can start (not while a menu is open, a game
            // is running, or a cancelled recognition is still finishing).
            var recording = state == FurBrainConversation.State.Recording;
            var canTap = conversation != null && (recording || conversation.canRecord);
            if (m_Button.interactable != canTap)
                m_Button.interactable = canTap;

            if (m_Tint != null)
                m_Tint.color = recording ? m_RecordingColor : canTap ? m_ReadyColor : m_BusyColor;
        }
    }
}
