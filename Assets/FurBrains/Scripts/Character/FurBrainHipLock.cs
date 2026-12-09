using UnityEngine;

namespace FurBrains
{
    /// <summary>
    /// Keeps the FurBrain's hips over the same spot on the ground whatever clip is playing, so switching clips never
    /// makes her jump forward or back. Up/down (hops, sitting) and every rotation still come from the animation.
    /// </summary>
    /// <remarks>
    /// Why: the new Ziara's clips came from different export rounds. Idle, Walk and Run (Unreal "Ziara_v8") hold the
    /// hips about 12 cm away from where Hop, Jump, Sit (and the model's rest pose) have them, so going from Idle to Hop
    /// looked like a jump forward. Unity's root motion settings can't help: no clip <i>travels</i>, they just stand in
    /// different places.
    ///
    /// Runs in LateUpdate, after the Animator has posed the skeleton (like FurBrainLookAt), and before FurBrainLookAt
    /// (lower execution order runs first) so the head tilt is measured from where the head really ends up.
    /// </remarks>
    [DefaultExecutionOrder(-10)]
    public class FurBrainHipLock : MonoBehaviour
    {
        [SerializeField]
        [Tooltip("The hips bone held over its rest-pose spot (\"root_x\" on the new Ziara). If the character has no " +
                 "bone with this name, this component does nothing.")]
        string m_BoneName = "root_x";

        Transform m_Hips;
        Vector3 m_RestLocalPosition; // the hips' rest-pose position, in its parent bone's space

        void Awake()
        {
            foreach (var t in GetComponentsInChildren<Transform>(true))
            {
                if (t.name == m_BoneName)
                {
                    m_Hips = t;
                    break;
                }
            }

            // Before any animation has played, the skeleton is in its rest pose: remember where the hips are.
            if (m_Hips != null)
                m_RestLocalPosition = m_Hips.localPosition;
        }

        void LateUpdate()
        {
            if (m_Hips == null || m_Hips.parent == null)
                return;

            // Work in world space, because the bones' own axes are Unreal's (Z up), not Unity's (Y up).
            var parent = m_Hips.parent;
            var restWorld = parent.TransformPoint(m_RestLocalPosition);
            var offset = m_Hips.position - restWorld;

            // Keep only the up/down part of the clip's offset (the pet's up, so it works on a tilted surface too).
            var up = transform.up;
            m_Hips.position = restWorld + Vector3.Project(offset, up);
        }
    }
}
