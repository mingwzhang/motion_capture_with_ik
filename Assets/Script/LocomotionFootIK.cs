using UnityEngine;

[RequireComponent(typeof(Animator))]
public class LocomotionFootIK : MonoBehaviour
{
    private Animator animator;
    private CharacterController controller;

    private void Awake()
    {
        animator = GetComponent<Animator>();
        controller = GetComponentInParent<CharacterController>();
    }

    // Project-specific contact weights from the locomotion animation.
    public bool TryGetWeights(float idleThreshold, out float leftWeight, out float rightWeight)
    {
        leftWeight = 0f;
        rightWeight = 0f;

        if (!isActiveAndEnabled || controller == null)
            return false;

        if (!animator.GetCurrentAnimatorStateInfo(0).IsName("Locomotion") || animator.IsInTransition(0) || animator.GetFloat("Speed") <= idleThreshold)
            return false;

        leftWeight = Mathf.Clamp01(animator.GetFloat("LeftFootIKWeight"));
        rightWeight = Mathf.Clamp01(animator.GetFloat("RightFootIKWeight"));

        return true;
    }
}
