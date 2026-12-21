// Copyright (C) 2023 Nicholas Maltbie
//
// Permission is hereby granted, free of charge, to any person obtaining a copy of this software and
// associated documentation files (the "Software"), to deal in the Software without restriction,
// including without limitation the rights to use, copy, modify, merge, publish, distribute,
// sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is
// furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING
// BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND
// NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY
// CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE,
// ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
// SOFTWARE.

using UnityEngine;

// Idle foot placement adapted from OpenKCC.
// https://github.com/nicholas-maltbie/OpenKCC

[RequireComponent(typeof(Animator))]
public class IdleFootIK : MonoBehaviour
{
    #region Original OpenKCC Code

    // Source: Foot.cs
    public enum Foot
    {
        Unspecified,
        LeftFoot,
        RightFoot,
    }

    // Source: HumanoidFootIK.cs
    private Animator animator;
    private float hipOffsetSpeed;
    private float hipOffset;

    [Header("Ground Detection")]
    public LayerMask feetCollisionDetection = -1;
    public float groundCheckDist = 1.5f;
    public float footGroundedHeight = 0.12f;

    [Header("Hip Adjustment")]
    public float maxHipFootDistance = 0.85f;
    public float maxHipOffset = 0.45f;
    public float hipSmoothTime = 0.35f;
    public bool IKEnabled { get; set; } = true;

    private LocomotionFootIK locomotionFootIK;
    private ClimbIK climbIK;

    [Header("Raycast Visualization")]
    [SerializeField] private bool showRaycasts = true;
    private LineRenderer leftRay;
    private LineRenderer rightRay;

    private Transform GetFootTransform(Foot foot)
    {
        HumanBodyBones footBone = foot == Foot.LeftFoot ? HumanBodyBones.LeftFoot : HumanBodyBones.RightFoot;
        return animator.GetBoneTransform(footBone);
    }

    private bool GetFootGroundedTransform(Foot foot, out Vector3 groundedPos, out Quaternion rotation, out Vector3 groundNormal, out GameObject floor, out Vector3 footForward)
    {
        HumanBodyBones kneeBone = foot == Foot.LeftFoot ? HumanBodyBones.LeftLowerLeg : HumanBodyBones.RightLowerLeg;
        Transform kneeTransform = animator.GetBoneTransform(kneeBone);
        Transform footTransform = GetFootTransform(foot);
        Transform hipTransform = animator.GetBoneTransform(HumanBodyBones.Hips);

        var heightOffset = Vector3.Project(kneeTransform.position - footTransform.position, Vector3.up);
        bool grounded = GetFootGroundedInfo(footTransform.position + heightOffset, out groundedPos, out groundNormal, out floor);
        footForward = Vector3.ProjectOnPlane(hipTransform.forward, groundNormal);
        rotation = Quaternion.LookRotation(footForward, groundNormal);

        LineRenderer line = foot == Foot.LeftFoot ? leftRay : rightRay;
        Vector3 rayOrigin = footTransform.position + heightOffset;

        line.enabled = showRaycasts && IKEnabled;
        line.SetPosition(0, rayOrigin);
        line.SetPosition(1, grounded ? groundedPos : rayOrigin + Vector3.down * groundCheckDist);
        line.startColor = grounded ? Color.green : Color.red;
        line.endColor = line.startColor;

        return grounded;

    }

    #endregion


    #region Modified OpenKCC Code

    public void Awake()
    {
        animator = GetComponent<Animator>();

        // Custom addition: Reference the existing CharacterController.
        controller = GetComponentInParent<CharacterController>();

        locomotionFootIK = GetComponent<LocomotionFootIK>();
        climbIK = GetComponent<ClimbIK>();
        leftRay = CreateRayLine("Left Foot Ray");
        rightRay = CreateRayLine("Right Foot Ray");
    }

    public void OnAnimatorIK(int layerIndex)
    {
        if (layerIndex != 0)
            return;

        leftRay.enabled = false;
        rightRay.enabled = false;

        // Custom addition: ClimbIK owns both foot goals while ledge climbing.
        // Do not overwrite them or offset the pelvis in this callback.
        if (climbIK != null && climbIK.OwnsFeet)
        {
            ikWeight = 0f;
            hipOffset = 0f;
            hipOffsetSpeed = 0f;
            leftOffset = 0f;
            rightOffset = 0f;
            return;
        }

        // Toggle all foot IK and hip adjustment.
        if (!IKEnabled)
        {
            ikWeight = 0f;
            hipOffset = 0f;
            hipOffsetSpeed = 0f;
            leftOffset = 0f;
            rightOffset = 0f;

            ResetFootIK(AvatarIKGoal.LeftFoot);
            ResetFootIK(AvatarIKGoal.RightFoot);
            return;
        }

        // Walking and running IK.
        if (locomotionFootIK != null && locomotionFootIK.TryGetWeights(idleThreshold, out float leftWeight, out float rightWeight))
        {
            ikWeight = 0f;

            leftOffset = UpdateFootIKState(Foot.LeftFoot, leftWeight, false);
            rightOffset = UpdateFootIKState(Foot.RightFoot, rightWeight, false);

            // Curve-weighted hip adjustment.
            float locomotionHipOffset = Mathf.Clamp(Mathf.Min(leftOffset * leftWeight, rightOffset * rightWeight), -maxHipOffset, 0f);
            hipOffset = Mathf.SmoothDamp(hipOffset, locomotionHipOffset, ref hipOffsetSpeed, hipSmoothTime, Mathf.Infinity, Time.deltaTime);

            animator.bodyPosition += Vector3.up * hipOffset;
            return;
        }

        // Existing idle IK.
        float targetWeight = IsIdling() ? 1f : 0f;
        ikWeight = Mathf.MoveTowards(ikWeight, targetWeight, ikBlendSpeed * Time.deltaTime);

        if (ikWeight <= 0f)
        {
            hipOffset = 0f;
            hipOffsetSpeed = 0f;

            ResetFootIK(AvatarIKGoal.LeftFoot);
            ResetFootIK(AvatarIKGoal.RightFoot);
            return;
        }

        UpdateFootTargets();

        float targetHipOffset = Mathf.Clamp(GetTargetHipOffset(), -maxHipOffset, 0);
        hipOffset = Mathf.SmoothDamp(hipOffset, targetHipOffset, ref hipOffsetSpeed, hipSmoothTime, Mathf.Infinity, Time.deltaTime);

        animator.bodyPosition += Vector3.up * hipOffset * ikWeight;
    }

    // Modified: Removed stride and foot state management.
    private void UpdateFootTargets()
    {
        leftOffset = UpdateFootIKState(Foot.LeftFoot, ikWeight);
        rightOffset = UpdateFootIKState(Foot.RightFoot, ikWeight);
    }

    // Modified: Removed FootTarget dependency and overlap correction.
    private float UpdateFootIKState(Foot foot, float weight, bool applyRotation = true)
    {
        AvatarIKGoal goal = foot == Foot.LeftFoot ? AvatarIKGoal.LeftFoot : AvatarIKGoal.RightFoot;

        if (weight <= 0f)
        {
            ResetFootIK(goal);
            return 0f;
        }

        if (GetFootGroundedTransform(foot, out Vector3 groundedPos, out Quaternion rotation, out Vector3 groundNormal, out GameObject floor, out Vector3 footForward))
        {
            // Adapted from OpenKCC's FootTarget.FootIKTargetPos().
            Vector3 targetFootPosition = groundedPos + groundNormal * footGroundedHeight;

            animator.SetIKPosition(goal, targetFootPosition);
            animator.SetIKRotation(goal, rotation);
            animator.SetIKPositionWeight(goal, weight);
            animator.SetIKRotationWeight(goal, applyRotation ? weight : 0f);

            return GetVerticalOffsetByFoot(foot, targetFootPosition);
        }

        ResetFootIK(goal);
        return 0f;
    }

    private bool GetFootGroundedInfo(Vector3 sourcePos, out Vector3 groundedPos, out Vector3 groundNormal, out GameObject floor)
    {
        // Modified: Replace OpenKCC's raycast helper with Physics.Raycast.
        bool grounded = Physics.Raycast(sourcePos, Vector3.down, out RaycastHit hitInfo, groundCheckDist, feetCollisionDetection, QueryTriggerInteraction.Ignore);

        // Custom addition: Reject steep surfaces.
        if (grounded && Vector3.Angle(hitInfo.normal, Vector3.up) > maxGroundAngle)
            grounded = false;

        // Original OpenKCC code.
        groundedPos = grounded ? hitInfo.point : Vector3.zero;
        groundNormal = grounded ? hitInfo.normal : Vector3.up;
        floor = grounded ? hitInfo.collider?.gameObject : null;

        // Custom addition: Visualize raycasts and surface normals.
        Debug.DrawRay(sourcePos, Vector3.down * groundCheckDist, Color.yellow);

        if (grounded)
            Debug.DrawRay(groundedPos, groundNormal * 0.3f, Color.green);

        return grounded;
    }

    // Modified: Use stored foot offsets.
    public float GetTargetHipOffset()
    {
        return Mathf.Min(leftOffset, rightOffset);
    }

    // Modified: Removed FootTarget dependency.
    private float GetVerticalOffsetByFoot(Foot foot, Vector3 targetFootPosition)
    {
        Transform hipTransform = animator.GetBoneTransform(HumanBodyBones.Hips);

        float dist = Vector3.Project(hipTransform.position - targetFootPosition, Vector3.up).magnitude;

        return Mathf.Clamp(maxHipFootDistance - dist, -maxHipFootDistance, 0);
    }

    private LineRenderer CreateRayLine(string lineName)
    {
        GameObject rayObject = new GameObject(lineName);
        rayObject.transform.SetParent(transform);

        LineRenderer line = rayObject.AddComponent<LineRenderer>();
        line.material = new Material(Shader.Find("Sprites/Default"));
        line.positionCount = 2;
        line.startWidth = 0.015f;
        line.endWidth = 0.015f;
        line.useWorldSpace = true;
        line.enabled = false;

        return line;
    }

    #endregion


    #region Custom Implementation

    [Header("Idle IK")]
    [SerializeField] private float idleThreshold = 0.001f;
    [SerializeField] private float ikBlendSpeed = 5f;
    [SerializeField] private float maxGroundAngle = 60f;

    private CharacterController controller;
    private float ikWeight;
    private float leftOffset;
    private float rightOffset;

    // Detect idle animation within the Locomotion blend tree.
    private bool IsIdling()
    {
        AnimatorStateInfo state = animator.GetCurrentAnimatorStateInfo(0);

        bool isIdle = state.IsName("Locomotion") &&
                      !animator.IsInTransition(0) &&
                      animator.GetFloat("Speed") <= idleThreshold;

        if (controller == null || !controller.isGrounded)
            return false;

        Vector3 velocity = controller.velocity;
        velocity.y = 0f;

        return isIdle && velocity.magnitude <= 0.05f;
    }

    // Disable IK and restore the original animation.
    private void ResetFootIK(AvatarIKGoal goal)
    {
        animator.SetIKPositionWeight(goal, 0f);
        animator.SetIKRotationWeight(goal, 0f);
    }

    #endregion
}