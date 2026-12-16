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

    public bool TryGetWeights(float idleThreshold, out float leftWeight, out float rightWeight)
    {
        leftWeight = 0f;
        rightWeight = 0f;

        if (!isActiveAndEnabled || controller == null || !controller.isGrounded)
            return false;

        if (!animator.GetCurrentAnimatorStateInfo(0).IsName("Locomotion") || animator.IsInTransition(0) || animator.GetFloat("Speed") <= idleThreshold)
            return false;

        // Read IK weights directly from the animation curves.
        leftWeight = Mathf.Clamp01(animator.GetFloat("LeftFootIKWeight"));
        rightWeight = Mathf.Clamp01(animator.GetFloat("RightFootIKWeight"));

        return true;
    }
}