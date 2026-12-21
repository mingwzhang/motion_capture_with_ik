// Notices for the OpenKCC-derived portion of the existing foot-probe approach.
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

// Climb-specific IK integration for the existing LedgeClimb and IdleFootIK.
// Unity's official humanoid IK example and API:
// https://docs.unity3d.com/6000.0/Documentation/Manual/InverseKinematics.html
// https://docs.unity3d.com/6000.0/Documentation/ScriptReference/MonoBehaviour.OnAnimatorIK.html
// https://docs.unity3d.com/6000.0/Documentation/ScriptReference/Animator.SetIKPosition.html
// https://docs.unity3d.com/6000.0/Documentation/ScriptReference/Animator.SetIKRotation.html
// Foot surface probing follows the project's existing OpenKCC-based IdleFootIK
// approach (raycast, contact normal, ankle offset), adapted for walls and tops.
// OpenKCC: https://github.com/nicholas-maltbie/OpenKCC
// The automatic wrist projection, cached grip spacing, and phase weights are custom.
// Body height correction follows the existing IdleFootIK use of animator.bodyPosition:
// https://docs.unity3d.com/6000.0/Documentation/ScriptReference/Animator-bodyPosition.html

using UnityEngine;

[RequireComponent(typeof(Animator), typeof(LedgeClimb))]
public class ClimbIK : MonoBehaviour
{
    [Header("Hand IK")]
    [SerializeField] private bool useHandIK = true;
    [SerializeField, Range(0f, 1f)] private float handPositionWeight = 1f;
    [SerializeField, Range(0f, 1f)] private float handRotationWeight = 0f;
    [Tooltip("Distance inward from the ledge edge. Negative values move the wrist outside the edge; the surface ray still probes the top.")]
    [SerializeField, Range(-0.20f, 0.25f)] private float handGripInset = 0.04f;
    [Tooltip("Wrist clearance above the detected surface.")]
    [SerializeField, Range(0f, 0.20f)] private float handHeightOffset = 0.04f;
    [SerializeField, Min(0.10f)] private float maxHandHalfWidth = 0.50f;

    [Header("Foot IK")]
    [Tooltip("Optional: place the animated feet against the vertical wall while hanging.")]
    [SerializeField] private bool useWallFootIK = false;
    [SerializeField] private bool usePlatformFootIK = true;
    [SerializeField, Range(0f, 1f)] private float footPositionWeight = 1f;
    [SerializeField, Range(0f, 1f)] private float footRotationWeight = 0f;
    [SerializeField, Range(0f, 0.3f)] private float wallFootOffset = 0.12f;
    [Tooltip("Use the same ankle height as IdleFootIK when that component exists.")]
    [SerializeField, Range(0f, 0.3f)] private float platformFootOffset = 0.12f;

    [Header("Body Alignment")]
    [Tooltip("Lower the animated body when the hands or feet are floating above their real contacts, before solving the limb IK.")]
    [SerializeField] private bool alignBodyToContacts = true;
    [Tooltip("Maximum downward correction in world-space metres. Zero disables body correction.")]
    [SerializeField, Range(0f, 2f)] private float maxBodyDrop = 1.5f;

    [Header("Surface probing")]
    [SerializeField] private LayerMask contactLayers = ~0;
    [SerializeField, Min(0.05f)] private float probeDistance = 0.5f;
    [SerializeField, Min(0.1f)] private float blendSpeed = 8f;

    [Header("Debug")]
    [SerializeField] private bool showTargets = true;
    [SerializeField] private bool showFootProbes = true;

    private Animator animator;
    private LedgeClimb climb;
    private IdleFootIK locomotionIK;

    // Automatically resolved from the Humanoid Avatar; no target GameObjects.
    private Transform leftHand, rightHand, leftFoot, rightFoot;
    private float leftHandWeight, rightHandWeight, leftFootWeight, rightFootWeight;
    private bool leftGripLocked, rightGripLocked, wasActive;
    private float leftGripLateral, rightGripLateral;
    private Vector3 previousLedgePoint;
    private Vector3 leftGripPosition, rightGripPosition;
    private Vector3 leftFootPosition, rightFootPosition;
    private bool leftGripValid, rightGripValid, leftFootValid, rightFootValid;
    private float bodyOffset;
    private float exitBodyOffset;
    private bool exitingClimb;

    private struct Contact
    {
        public bool valid;
        public Vector3 position;
        public Vector3 normal;
        public Vector3 animatedPosition;
        public float weight;
        public float supportWeight;
        public float supportError;
    }

    // IdleFootIK uses this property to avoid overwriting the climbing foot goals.
    public bool OwnsFeet => isActiveAndEnabled && climb != null && climb.IsActive;

    private void Awake()
    {
        animator = GetComponent<Animator>();
        climb = GetComponent<LedgeClimb>();
        locomotionIK = GetComponent<IdleFootIK>();

        if (!animator.isHuman)
        {
            Debug.LogWarning("ClimbIK requires a Humanoid Avatar.", this);
            return;
        }

        // Same humanoid bone lookup method used in the existing IdleFootIK.
        leftHand = animator.GetBoneTransform(HumanBodyBones.LeftHand);
        rightHand = animator.GetBoneTransform(HumanBodyBones.RightHand);
        leftFoot = animator.GetBoneTransform(HumanBodyBones.LeftFoot);
        rightFoot = animator.GetBoneTransform(HumanBodyBones.RightFoot);

        if (leftHand == null || rightHand == null || leftFoot == null || rightFoot == null)
            Debug.LogWarning("ClimbIK could not resolve one or more humanoid limb bones. Check the Avatar mapping.", this);
    }

    private void OnAnimatorIK(int layerIndex)
    {
        if (layerIndex != 0 || animator == null || !animator.isHuman || climb == null)
            return;

        if (!climb.IsActive)
        {
            // IdleFootIK owns the foot goals after leaving the climb.
            ClearGoal(AvatarIKGoal.LeftHand);
            ClearGoal(AvatarIKGoal.RightHand);
            // Fade the last body correction during the climb-to-idle crossfade
            // instead of abruptly lifting the mesh at the first idle frame.
            if (wasActive && animator.IsInTransition(0) &&
                animator.GetCurrentAnimatorStateInfo(0).IsName("climb") &&
                animator.GetNextAnimatorStateInfo(0).IsName("Locomotion"))
            {
                if (!exitingClimb)
                {
                    exitingClimb = true;
                    exitBodyOffset = bodyOffset;
                }
                float fade = 1f - Mathf.Clamp01(animator.GetAnimatorTransitionInfo(0).normalizedTime);
                if (locomotionIK == null || locomotionIK.IKEnabled)
                    animator.bodyPosition += Vector3.up * (exitBodyOffset * fade);
                leftGripValid = rightGripValid = leftFootValid = rightFootValid = false;
                return;
            }
            ResetClimbData();
            return;
        }

        Vector3 outward = Vector3.ProjectOnPlane(climb.LedgeNormal, Vector3.up).normalized;
        if (outward.sqrMagnitude < 0.001f)
        {
            ClearAllGoals();
            return;
        }

        Vector3 edge = climb.LedgePoint;
        Vector3 right = Vector3.Cross(Vector3.up, -outward).normalized;
        if (!wasActive || (edge - previousLedgePoint).sqrMagnitude > 0.0001f)
        {
            ResetClimbData();
            previousLedgePoint = edge;
            wasActive = true;
        }

        AnimatorStateInfo state = animator.GetCurrentAnimatorStateInfo(0);
        bool climbing = state.IsName("climb");
        bool stableHang = state.IsName("climb_hang") && !animator.IsInTransition(0);
        float blend = climbing ? 1f : 0f;

        if (!climbing && animator.IsInTransition(0))
        {
            AnimatorStateInfo next = animator.GetNextAnimatorStateInfo(0);
            if (next.IsName("climb"))
            {
                state = next;
                climbing = true;
                blend = Mathf.Clamp01(animator.GetAnimatorTransitionInfo(0).normalizedTime);
            }
        }

        // During the grab, positions follow the animated wrists. Once the
        // hang pose is reached, lock the measured lateral grip location.
        // This keeps the wrists fixed while the root rises or moves forward.
        bool lockGrip = stableHang || climbing;
        float t = climbing ? Mathf.Clamp01(state.normalizedTime) : 0f;
        bool ikEnabled = locomotionIK == null || locomotionIK.IKEnabled;

        // Fixed, smooth contact phases for the existing climb clip.
        // No editable curve assets or manually assigned targets are required.
        float grip = 1f - FadeBetween(t, 0.65f, 0.85f);
        float handWeight = useHandIK && ikEnabled ? handPositionWeight *
            Mathf.Lerp(1f, grip, blend) : 0f;
        float wall = useWallFootIK && ikEnabled ? Mathf.Lerp(1f,
            1f - FadeBetween(t, 0.20f, 0.45f), blend) : 0f;
        float top = usePlatformFootIK && climbing && ikEnabled ?
            FadeBetween(t, 0.65f, 0.90f) * blend : 0f;

        // First detect every contact from the evaluated animation. Do not
        // set the IK weights yet: the body may currently be out of reach.
        Contact lh = FindHand(AvatarIKGoal.LeftHand, leftHand, true, edge, outward,
            right, lockGrip, handWeight, ref leftGripLocked, ref leftGripLateral);
        Contact rh = FindHand(AvatarIKGoal.RightHand, rightHand, false, edge, outward,
            right, lockGrip, handWeight, ref rightGripLocked, ref rightGripLateral);
        Contact lf = FindFoot(AvatarIKGoal.LeftFoot, leftFoot, edge, outward, wall, top);
        Contact rf = FindFoot(AvatarIKGoal.RightFoot, rightFoot, edge, outward, wall, top);

        // Like the existing idle-foot IK hip adjustment, align the animated
        // body in world space before solving the four limb endpoints.
        // The root transform, camera and disabled walking capsule are untouched.
        AlignBody(lh, rh, lf, rf, lockGrip, ikEnabled);

        ApplyContact(AvatarIKGoal.LeftHand, lh, handRotationWeight, ref leftHandWeight);
        ApplyContact(AvatarIKGoal.RightHand, rh, handRotationWeight, ref rightHandWeight);
        ApplyContact(AvatarIKGoal.LeftFoot, lf, footRotationWeight, ref leftFootWeight);
        ApplyContact(AvatarIKGoal.RightFoot, rf, footRotationWeight, ref rightFootWeight);

        leftGripPosition = lh.position; leftGripValid = lh.valid;
        rightGripPosition = rh.position; rightGripValid = rh.valid;
        leftFootPosition = lf.position; leftFootValid = lf.valid;
        rightFootPosition = rf.position; rightFootValid = rf.valid;
    }

    private static float FadeBetween(float time, float start, float end)
    {
        return Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(start, end, time));
    }

    private Contact FindHand(AvatarIKGoal goal, Transform hand, bool left,
        Vector3 edge, Vector3 outward, Vector3 right, bool lockGrip,
        float requested, ref bool locked, ref float lateral)
    {
        if (hand == null)
            return default;

        // Read the frame's humanoid IK goal before the solver is applied.
        Vector3 animated = animator.GetIKPosition(goal);

        if (!locked)
        {
            float x = Vector3.Dot(animated - edge, right);
            lateral = left ? Mathf.Clamp(x, -maxHandHalfWidth, -0.04f)
                : Mathf.Clamp(x, 0.04f, maxHandHalfWidth);
        }

        float sampleInset = Mathf.Max(0.04f, handGripInset);
        RaycastHit hit = default;
        bool valid = false;

        for (int i = 0; i < 4; i++)
        {
            float sampleX = lateral * (1f - 0.20f * i);
            Vector3 sample = edge + right * sampleX - outward * sampleInset;
            if (TrySurface(sample, Vector3.up, out hit) &&
                Mathf.Abs(hit.point.y - edge.y) <= 0.25f)
            {
                lateral = sampleX;
                valid = true;
                break;
            }
            if (locked) break;
        }

        if (!valid)
            return default;

        if (lockGrip)
            locked = true;

        Vector3 target = hit.point + outward * (sampleInset - handGripInset) +
            hit.normal * handHeightOffset;
        if (showTargets)
            Debug.DrawLine(animated, target, Color.green);

        return new Contact
        {
            valid = true,
            position = target,
            normal = hit.normal,
            animatedPosition = animated,
            weight = requested,
            supportWeight = requested,
            supportError = target.y - animated.y
        };
    }

    private Contact FindFoot(AvatarIKGoal goal, Transform foot, Vector3 edge,
        Vector3 outward, float wallWeight, float topWeight)
    {
        if (foot == null)
            return default;

        Vector3 animated = animator.GetIKPosition(goal);
        RaycastHit wallHit = default, topHit = default;
        bool wallFound = wallWeight > 0.001f &&
            TrySurface(animated, outward, out wallHit);

        // Cast at the known platform HEIGHT instead of from a floating ankle.
        // This still uses the mocap foot's own X/Z, and rejects other levels.
        Vector3 topProbe = new Vector3(animated.x, edge.y, animated.z);
        bool topFound = topWeight > 0.001f &&
            TrySurface(topProbe, Vector3.up, out topHit) &&
            Mathf.Abs(topHit.point.y - edge.y) <= 0.25f;

        if (!wallFound && !topFound)
            return default;

        float ankleHeight = locomotionIK != null ?
            locomotionIK.footGroundedHeight : platformFootOffset;
        Vector3 wallTarget = wallHit.point + wallHit.normal * wallFootOffset;
        Vector3 topTarget = topHit.point + topHit.normal * ankleHeight;
        float w = wallFound ? wallWeight : 0f;
        float g = topFound ? topWeight : 0f;
        float mix = g / (w + g);

        Vector3 target = wallFound && topFound ? Vector3.Lerp(wallTarget, topTarget, mix)
            : (wallFound ? wallTarget : topTarget);
        Vector3 normal = wallFound && topFound ?
            Vector3.Slerp(wallHit.normal, topHit.normal, mix).normalized :
            (wallFound ? wallHit.normal : topHit.normal);

        return new Contact
        {
            valid = true,
            position = target,
            normal = normal,
            animatedPosition = animated,
            weight = Mathf.Clamp01(w + g) * footPositionWeight,
            // Only horizontal platform contact contributes to body height.
            supportWeight = g * footPositionWeight,
            supportError = topFound ? topTarget.y - animated.y : 0f
        };
    }

    private void AlignBody(Contact lh, Contact rh, Contact lf, Contact rf,
        bool gripping, bool ikEnabled)
    {
        if (!alignBodyToContacts || !ikEnabled || maxBodyDrop <= 0f)
        {
            bodyOffset = 0f;
            return;
        }

        float handError = 0f, handStrength = 0f, handSum = 0f;
        if (gripping)
        {
            if (lh.valid && lh.supportWeight > 0f)
            {
                handError += lh.supportError * lh.supportWeight;
                handSum += lh.supportWeight;
                handStrength = Mathf.Max(handStrength, lh.supportWeight);
            }
            if (rh.valid && rh.supportWeight > 0f)
            {
                handError += rh.supportError * rh.supportWeight;
                handSum += rh.supportWeight;
                handStrength = Mathf.Max(handStrength, rh.supportWeight);
            }
        }
        if (handSum > 0f)
            handError /= handSum;

        // Use the closest planted ankle, not the lifted foot in a step.
        // This avoids lowering the character merely because one leg is lifted.
        float footError = 0f, footStrength = 0f;
        if (lf.valid && lf.supportWeight > 0f)
        {
            footError = lf.supportError;
            footStrength = lf.supportWeight;
        }
        if (rf.valid && rf.supportWeight > 0f)
        {
            footError = footStrength > 0f ?
                Mathf.Max(footError, rf.supportError) : rf.supportError;
            footStrength = Mathf.Max(footStrength, rf.supportWeight);
        }

        float total = handStrength + footStrength;
        float targetDrop = 0f;
        if (total > 0.001f)
        {
            float correction = (Mathf.Min(0f, handError) * handStrength +
                Mathf.Min(0f, footError) * footStrength) / total;
            targetDrop = Mathf.Clamp(correction * Mathf.Clamp01(total), -maxBodyDrop, 0f);
        }

        // Use the existing blend speed for smooth correction; no extra curve.
        bodyOffset = Mathf.MoveTowards(bodyOffset, targetDrop, blendSpeed * Time.deltaTime);
        animator.bodyPosition += Vector3.up * bodyOffset;

        if (showTargets)
            Debug.DrawRay(animator.bodyPosition - Vector3.up * bodyOffset,
                Vector3.up * bodyOffset, Color.magenta);
    }

    private void ApplyContact(AvatarIKGoal goal, Contact contact,
        float rotationWeight, ref float weight)
    {
        if (!contact.valid || contact.weight <= 0f)
        {
            weight = 0f;
            ClearGoal(goal);
            return;
        }

        // Keep valid surface contacts active. Unity's humanoid solver handles
        // limb reach; do not fade the entire IK goal away just because the
        // character was floating above the target before body alignment.
        weight = Mathf.MoveTowards(weight, contact.weight, blendSpeed * Time.deltaTime);
        ApplyGoal(goal, contact.position, contact.normal, weight, rotationWeight);
    }

    // Adapted from the existing OpenKCC-based IdleFootIK ground raycast:
    // query the actual surface, reject unsuitable normals, and offset the
    // wrist/ankle from the surface by its authored clearance.
    private bool TrySurface(Vector3 around, Vector3 normal, out RaycastHit best)
    {
        Vector3 origin = around + normal * probeDistance;
        Vector3 direction = -normal;
        float distance = probeDistance * 2f;
        RaycastHit[] hits = Physics.RaycastAll(origin, direction, distance,
            contactLayers, QueryTriggerInteraction.Ignore);

        best = default;
        float nearest = float.PositiveInfinity;
        foreach (RaycastHit hit in hits)
        {
            if (hit.collider == null || hit.transform == transform ||
                hit.transform.IsChildOf(transform) ||
                Vector3.Dot(hit.normal, normal) < 0.65f ||
                hit.distance >= nearest)
                continue;

            nearest = hit.distance;
            best = hit;
        }

        if (showFootProbes)
            Debug.DrawLine(origin, best.collider != null ? best.point :
                origin + direction * distance, best.collider != null ? Color.green : Color.red);
        return best.collider != null;
    }

    // Based on Unity's official humanoid IK example: write the world-space
    // goal and influence in OnAnimatorIK. Preserve mocap rotation by default.
    private void ApplyGoal(AvatarIKGoal goal, Vector3 target, Vector3 normal,
        float weight, float rotationWeight)
    {
        Quaternion animatedRotation = animator.GetIKRotation(goal);
        Quaternion alignedRotation = Quaternion.FromToRotation(
            animatedRotation * Vector3.up, normal) * animatedRotation;
        animator.SetIKPositionWeight(goal, weight);
        animator.SetIKRotationWeight(goal, weight * rotationWeight);
        animator.SetIKPosition(goal, target);
        animator.SetIKRotation(goal, alignedRotation);
    }

    private void ClearGoal(AvatarIKGoal goal)
    {
        animator.SetIKPositionWeight(goal, 0f);
        animator.SetIKRotationWeight(goal, 0f);
    }

    private void ClearAllGoals()
    {
        ClearGoal(AvatarIKGoal.LeftHand);
        ClearGoal(AvatarIKGoal.RightHand);
        ClearGoal(AvatarIKGoal.LeftFoot);
        ClearGoal(AvatarIKGoal.RightFoot);
        leftHandWeight = rightHandWeight = leftFootWeight = rightFootWeight = 0f;
    }

    private void ResetClimbData()
    {
        wasActive = leftGripLocked = rightGripLocked = false;
        leftGripValid = rightGripValid = leftFootValid = rightFootValid = false;
        leftHandWeight = rightHandWeight = leftFootWeight = rightFootWeight = 0f;
        bodyOffset = exitBodyOffset = 0f;
        exitingClimb = false;
    }

    private void OnDisable()
    {
        ResetClimbData();
    }

    private void OnDrawGizmos()
    {
        if (!showTargets || !Application.isPlaying || !OwnsFeet)
            return;

        DrawContact(leftGripPosition, leftGripValid, Color.green);
        DrawContact(rightGripPosition, rightGripValid, Color.green);
        DrawContact(leftFootPosition, leftFootValid, Color.cyan);
        DrawContact(rightFootPosition, rightFootValid, Color.cyan);
    }

    private static void DrawContact(Vector3 position, bool valid, Color color)
    {
        if (!valid) return;
        Gizmos.color = color;
        Gizmos.DrawWireSphere(position, 0.045f);
    }
}
