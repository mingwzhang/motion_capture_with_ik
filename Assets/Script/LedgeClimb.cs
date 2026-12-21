// Portions adapted from Unity CharacterController Samples (LedgeGrabState.cs).
// Copyright (c) 2022 Unity Technologies ApS.
// Unity Companion License: https://unity.com/legal/licenses/unity-companion-license
// Full license and original notices: UnityCharacterControllerSamples-LICENSE.md
// Source: https://github.com/Unity-Technologies/CharacterControllerSamples/blob/08b0dc9289faf7456c042b39efbf2a9087295411/Platformer/Assets/Scripts/Character/States/LedgeGrabState.cs
//
// Unity root motion API:
// https://docs.unity3d.com/6000.0/Documentation/ScriptReference/MonoBehaviour.OnAnimatorMove.html
// https://docs.unity3d.com/6000.0/Documentation/ScriptReference/Animator-deltaPosition.html
// https://docs.unity3d.com/6000.0/Documentation/ScriptReference/Animator.MatchTarget.html
//
// Project code: grab/climb transitions, collision suspension, root motion,
// landing alignment, inspector references and gizmos.

using UnityEngine;
using UnityEngine.InputSystem;

[RequireComponent(typeof(CharacterController), typeof(Animator))]
public class LedgeClimb : MonoBehaviour
{
    private enum ClimbState { None, Grabbing, Hanging, Climbing }

    [Header("Ledge Detection")]
    [SerializeField] private LayerMask climbableLayers;
    [SerializeField] private float wallCheckDistance = 0.9f;
    [SerializeField] private float minLedgeHeight = 1.3f;
    [SerializeField] private float maxLedgeHeight = 2.2f;
    [SerializeField] private float ledgeInset = 0.08f;
    [SerializeField] private float ledgeSideProbingLength = 0.2f;
    [SerializeField] private float ledgeSurfaceObstructionProbingHeight = 0.35f;
    [SerializeField] private float maxTopAngle = 20f;

    [Header("Hanging and Climbing")]
    [SerializeField] private float hangHeightOffset = 1.75f;
    [SerializeField] private float hangWallGap = 0.12f;
    [SerializeField] private float landingInset = 0.45f;
    [SerializeField] private float landingHeightOffset = 0.03f;
    [SerializeField, Min(0.01f)] private float grabTransitionDuration = 0.3f;
    [SerializeField, Min(0f)] private float climbAnimationFade = 0.28f;
    [SerializeField, Min(0f)] private float exitAnimationFade = 0.5f;
    [SerializeField, Min(0f)] private float dropRegrabCooldown = 0.5f;

    [Header("Climb Root Motion")]
    [Tooltip("Match root motion to the standing target.")]
    [SerializeField] private bool matchLandingTarget = true;
    [Tooltip("Landing alignment start (0-1).")]
    [SerializeField, Range(0f, 0.95f)] private float landingMatchStart = 0.45f;
    [Tooltip("Landing alignment end (0-1).")]
    [SerializeField, Range(0.05f, 1f)] private float landingMatchEnd = 0.98f;
    [Tooltip("Log climb displacement and landing error.")]
    [SerializeField] private bool logClimbRootMotion = true;

    [Header("Visual References")]
    [Tooltip("Child marker between the palms. Adjust Y/Z; keep X centered.")]
    [SerializeField] private Transform hangReference;
    [Tooltip("Child of HangReference; forward offset sets landing depth.")]
    [SerializeField] private Transform standReference;

    [Header("Debug")]
    [SerializeField] private bool showDebugRays = true;
    [SerializeField] private bool showReferenceGizmos = true;
    [SerializeField] private bool showTargetCapsules = true;

    private CharacterController controller;
    private Animator animator;
    private Rigidbody body;
    private bool bodyWasKinematic;
    private bool bodyLocked;
    private bool controllerWasEnabled;
    private bool controllerLocked;
    private Collider grabbedWall;
    private Collider grabbedSurface;
    private bool hasValidStandingPosition;
    private ClimbState state;
    private Vector3 hangPosition;
    private Vector3 standPosition;
    private Quaternion ledgeRotation;
    private float climbTimer;
    private bool originalApplyRootMotion;
    private bool rootMotionInitialized;
    private bool climbMotionSeen;
    private bool climbMotionFinished;
    private bool landingMatchRequested;
    private Vector3 climbRootDisplacement;
    private float climbRootTravel;
    private float lastClimbNormalizedTime;
    private float grabTimer;
    private Vector3 grabStartPosition;
    private Quaternion grabStartRotation;
    private bool climbRequested;
    private float ledgeGrabBlockTimer;

    public bool IsActive => state != ClimbState.None;
    public bool DroppedThisFrame { get; private set; }
    public Vector3 LedgePoint { get; private set; }
    public Vector3 LedgeNormal { get; private set; }

    private void Awake()
    {
        controller = GetComponent<CharacterController>();
        animator = GetComponent<Animator>();
        body = GetComponent<Rigidbody>();
    }

    private void Start()
    {
        // Runs after PlayerController.Awake sets root motion off.
        InitializeRootMotion();
    }

    private void OnEnable()
    {
        if (rootMotionInitialized)
            InitializeRootMotion();
    }

    private void InitializeRootMotion()
    {
        if (animator == null)
            return;

        originalApplyRootMotion = animator.applyRootMotion;
        rootMotionInitialized = true;
        EnsureRootMotionEnabled();
    }

    private void EnsureRootMotionEnabled()
    {
        // Changing this flag reinitializes the Animator.
        if (animator != null && !animator.applyRootMotion)
            animator.applyRootMotion = true;
    }

    // Returns true when climbing owns movement.
    public bool Tick()
    {
        DroppedThisFrame = false;
        if (!isActiveAndEnabled)
            return false;

        ledgeGrabBlockTimer = Mathf.Max(0f, ledgeGrabBlockTimer - Time.deltaTime);

        if (state == ClimbState.Grabbing || state == ClimbState.Hanging)
        {
            if (Keyboard.current != null && Keyboard.current.cKey.wasPressedThisFrame)
            {
                DropFromLedge();
                return true;
            }

            // Keep the acquired ledge while hanging.
            if (!RefreshGrabbedLedge())
            {
                DropFromLedge();
                return true;
            }

            if (state == ClimbState.Grabbing)
            {
                if (Keyboard.current != null && Keyboard.current.spaceKey.wasPressedThisFrame)
                    climbRequested = true;

                UpdateGrab();
                return true;
            }

            if ((transform.position - hangPosition).sqrMagnitude > 0.000001f ||
                Quaternion.Angle(transform.rotation, ledgeRotation) > 0.1f)
                SetPose(hangPosition, ledgeRotation);

            if (Keyboard.current != null && Keyboard.current.spaceKey.wasPressedThisFrame)
                BeginClimb();
            return true;
        }

        if (state == ClimbState.Climbing)
        {
            UpdateClimb();
            return true;
        }

        if (!controller.isGrounded && ledgeGrabBlockTimer <= 0f && CanGrabLedge())
        {
            BeginHang();
            return true;
        }

        return false;
    }

    #region Ledge detection (adapted from Unity sample)

    // Adapted from CanGrabLedge (lines 209-252).
    private bool CanGrabLedge()
    {
        return LedgeDetection(transform.position, transform.rotation);
    }

    // Adapted from LedgeDetection (lines 254-472), using GameObject physics.
    private bool LedgeDetection(Vector3 atCharacterTranslation, Quaternion atCharacterRotation)
    {
        const float ledgeProbingToleranceOffset = 0.04f;

        if (climbableLayers.value == 0)
            return false;

        Vector3 currentCharacterForward = atCharacterRotation * Vector3.forward;
        Vector3 currentCharacterRight = atCharacterRotation * Vector3.right;

        float forwardDepthOfLedgeDetectionPoint = Mathf.Max(0.05f, wallCheckDistance - controller.radius);
        Vector3 wallDebugOrigin = atCharacterTranslation + atCharacterRotation * controller.center;
        DrawRay(wallDebugOrigin, currentCharacterForward * wallCheckDistance, Color.yellow);

        bool forwardHitDetected = CastCharacterCapsule(
            atCharacterTranslation, atCharacterRotation, currentCharacterForward,
            forwardDepthOfLedgeDetectionPoint, climbableLayers, out RaycastHit forwardHit);

        if (!forwardHitDetected)
            return false;

        if (!HasRoomAt(atCharacterTranslation, atCharacterRotation))
            return false;

        // Project restriction: near-vertical walls only.
        if (Mathf.Abs(forwardHit.normal.y) > 0.25f)
            return false;

        Vector3 outward = Vector3.ProjectOnPlane(forwardHit.normal, Vector3.up).normalized;
        if (Vector3.Dot(currentCharacterForward, -outward) < 0.5f)
            return false;

        Vector3 worldSpaceLedgeDetectionPoint = forwardHit.point - outward * ledgeInset;
        worldSpaceLedgeDetectionPoint.y = atCharacterTranslation.y + minLedgeHeight;

        float surfaceProbingHeight = Mathf.Max(0f, maxLedgeHeight - minLedgeHeight);
        Vector3 startPointOfSurfaceDetectionRaycast = worldSpaceLedgeDetectionPoint +
            Vector3.up * (surfaceProbingHeight + ledgeProbingToleranceOffset);
        float surfaceRaycastLength = surfaceProbingHeight + 2f * ledgeProbingToleranceOffset;

        bool surfaceRaycastHitDetected = RaycastLedgeSurface(
            startPointOfSurfaceDetectionRaycast, surfaceRaycastLength, out RaycastHit surfaceRaycastHit);

        // Try either side if the center misses.
        if (!surfaceRaycastHitDetected)
        {
            Vector3 rightStartPointOfSurfaceDetectionRaycast =
                startPointOfSurfaceDetectionRaycast + currentCharacterRight * ledgeSideProbingLength;
            surfaceRaycastHitDetected = RaycastLedgeSurface(
                rightStartPointOfSurfaceDetectionRaycast, surfaceRaycastLength, out surfaceRaycastHit);
        }

        if (!surfaceRaycastHitDetected)
        {
            Vector3 leftStartPointOfSurfaceDetectionRaycast =
                startPointOfSurfaceDetectionRaycast - currentCharacterRight * ledgeSideProbingLength;
            surfaceRaycastHitDetected = RaycastLedgeSurface(
                leftStartPointOfSurfaceDetectionRaycast, surfaceRaycastLength, out surfaceRaycastHit);
        }

        if (!surfaceRaycastHitDetected)
            return false;

        if (surfaceRaycastHit.rigidbody != null && !surfaceRaycastHit.rigidbody.isKinematic)
            return false;

        float ledgeHeight = surfaceRaycastHit.point.y - atCharacterTranslation.y;
        if (ledgeHeight < minLedgeHeight || ledgeHeight > maxLedgeHeight ||
            Vector3.Angle(surfaceRaycastHit.normal, Vector3.up) > maxTopAngle)
            return false;

        // Project the top hit onto the wall plane.
        Vector3 edge = surfaceRaycastHit.point -
            outward * Vector3.Dot(surfaceRaycastHit.point - forwardHit.point, outward);
        Quaternion facing = Quaternion.LookRotation(-outward, Vector3.up);

        LedgePoint = edge;
        LedgeNormal = outward;
        ledgeRotation = facing;
        grabbedWall = forwardHit.collider;
        grabbedSurface = surfaceRaycastHit.collider;
        hangPosition = edge - facing * GetHangLocalOffset();

        // Project addition: blocked landings do not prevent hanging.
        hasValidStandingPosition = TryFindStandingPosition(edge, outward, facing, out standPosition);
        return true;
    }

    // Adapted standing-surface checks, with a separate landing probe.
    private bool TryFindStandingPosition(Vector3 edge, Vector3 outward,
        Quaternion facing, out Vector3 standingPosition)
    {
        const float ledgeProbingToleranceOffset = 0.04f;
        float inset = Mathf.Max(GetLandingInset(), controller.radius + 0.1f);
        standingPosition = edge - outward * inset + Vector3.up * landingHeightOffset;

        // Check that the platform extends behind the edge.
        Vector3 landingOrigin = edge - outward * inset + Vector3.up * 0.3f;
        DrawRay(landingOrigin, Vector3.down * 0.6f, Color.magenta);
        if (!Physics.Raycast(landingOrigin, Vector3.down, out RaycastHit landing,
            0.6f, climbableLayers, QueryTriggerInteraction.Ignore) ||
            Mathf.Abs(landing.point.y - edge.y) > 0.1f ||
            Vector3.Angle(landing.normal, Vector3.up) > maxTopAngle ||
            (landing.rigidbody != null && !landing.rigidbody.isKinematic))
            return false;

        standingPosition = landing.point + Vector3.up * landingHeightOffset;

        float obstructionHeight = Mathf.Max(0.05f, ledgeSurfaceObstructionProbingHeight);
        Vector3 startPointOfSurfaceObstructionDetectionCast = landing.point +
            Vector3.up * obstructionHeight;

        if (!HasRoomAt(startPointOfSurfaceObstructionDetectionCast, facing))
            return false;

        DrawRay(startPointOfSurfaceObstructionDetectionCast,
            Vector3.down * (obstructionHeight + ledgeProbingToleranceOffset), Color.green);

        if (!CastCharacterCapsule(startPointOfSurfaceObstructionDetectionCast,
            facing, Vector3.down, obstructionHeight + ledgeProbingToleranceOffset, ~0,
            out RaycastHit surfaceHit))
            return false;

        if (surfaceHit.distance <= 0f ||
            Mathf.Abs(surfaceHit.point.y - landing.point.y) > 0.1f)
            return false;

        // Equivalent to the sample IsGroundedOnHit.
        bool wouldBeGroundedOnLedgeSurfaceHit =
            Vector3.Angle(surfaceHit.normal, Vector3.up) <= Mathf.Min(controller.slopeLimit, maxTopAngle);

        if (!wouldBeGroundedOnLedgeSurfaceHit)
            return false;

        Vector3 characterTranslationAtLedgeSurface =
            startPointOfSurfaceObstructionDetectionCast - Vector3.up * surfaceHit.distance;

        standingPosition = characterTranslationAtLedgeSurface + Vector3.up * landingHeightOffset;
        return HasRoomAt(standingPosition, facing);
    }

    // GameObject equivalent of RaycastClosestCollisions.
    private bool RaycastLedgeSurface(Vector3 origin, float length, out RaycastHit hit)
    {
        DrawRay(origin, Vector3.down * length, Color.cyan);
        return Physics.Raycast(origin, Vector3.down, out hit, length,
            climbableLayers, QueryTriggerInteraction.Ignore) && hit.distance > 0f;
    }

    // GameObject equivalent of CastColliderClosestCollisions.
    private bool CastCharacterCapsule(Vector3 root, Quaternion rotation, Vector3 direction,
        float distance, LayerMask mask, out RaycastHit closestHit)
    {
        GetCapsule(root, rotation, out Vector3 top, out Vector3 bottom, out float radius);
        RaycastHit[] hits = Physics.CapsuleCastAll(top, bottom, radius, direction,
            distance, mask, QueryTriggerInteraction.Ignore);
        closestHit = default;
        float closestDistance = float.PositiveInfinity;

        foreach (RaycastHit hit in hits)
        {
            if (hit.collider == null || IsOwnCollider(hit.collider))
                continue;

            if (hit.distance < closestDistance)
            {
                closestHit = hit;
                closestDistance = hit.distance;
            }
        }

        return closestHit.collider != null;
    }

    private bool HasRoomAt(Vector3 root, Quaternion rotation)
    {
        GetCapsule(root, rotation, out Vector3 top, out Vector3 bottom, out float radius);
        Collider[] overlaps = Physics.OverlapCapsule(
            top, bottom, radius, ~0, QueryTriggerInteraction.Ignore);

        foreach (Collider hit in overlaps)
        {
            if (!IsOwnCollider(hit))
                return false;
        }
        return true;
    }

    private void GetCapsule(Vector3 root, Quaternion rotation,
        out Vector3 top, out Vector3 bottom, out float radius)
    {
        Vector3 center = root + rotation * controller.center;
        float halfSegment = Mathf.Max(0f, controller.height * 0.5f - controller.radius);
        // Leave a small tolerance for surface contact.
        radius = Mathf.Max(0.01f, controller.radius - 0.01f);
        top = center + Vector3.up * halfSegment;
        bottom = center - Vector3.up * halfSegment;
    }

    private bool IsOwnCollider(Collider hit)
    {
        return hit.transform == transform || hit.transform.IsChildOf(transform);
    }

    #endregion

    #region Project movement and animation

    private bool RefreshGrabbedLedge()
    {
        if (grabbedWall == null || grabbedSurface == null ||
            !grabbedWall.enabled || !grabbedSurface.enabled ||
            !grabbedWall.gameObject.activeInHierarchy || !grabbedSurface.gameObject.activeInHierarchy)
            return false;

        hangPosition = LedgePoint - ledgeRotation * GetHangLocalOffset();
        hasValidStandingPosition = TryFindStandingPosition(
            LedgePoint, LedgeNormal, ledgeRotation, out standPosition);

        return true;
    }

    private void BeginHang()
    {
        EnsureRootMotionEnabled();

        // Disable walking collisions for the hanging and climbing poses.
        controllerWasEnabled = controller.enabled;
        controller.enabled = false;
        controllerLocked = true;

        if (body != null)
        {
            bodyWasKinematic = body.isKinematic;
            if (!bodyWasKinematic)
            {
                body.linearVelocity = Vector3.zero;
                body.angularVelocity = Vector3.zero;
                body.isKinematic = true;
            }
            bodyLocked = true;
        }

        state = ClimbState.Grabbing;
        grabTimer = 0f;
        grabStartPosition = transform.position;
        grabStartRotation = transform.rotation;
        climbRequested = false;

        animator.SetFloat("Speed", 0f);
        animator.CrossFadeInFixedTime("climb_hang", grabTransitionDuration, 0, 0f);
    }

    private void UpdateGrab()
    {
        grabTimer += Time.deltaTime;
        float t = Mathf.Clamp01(grabTimer / Mathf.Max(0.01f, grabTransitionDuration));
        float eased = Mathf.SmoothStep(0f, 1f, t);

        SetPose(Vector3.Lerp(grabStartPosition, hangPosition, eased),
            Quaternion.Slerp(grabStartRotation, ledgeRotation, eased));

        if (t >= 1f)
        {
            state = ClimbState.Hanging;
            if (climbRequested)
                BeginClimb();
        }
    }

    private void BeginClimb()
    {
        climbRequested = false;

        if (!hasValidStandingPosition)
        {
            Debug.LogWarning("Cannot climb: the standing target is blocked. Adjust StandReference or clear the landing.");
            return;
        }

        state = ClimbState.Climbing;
        climbTimer = 0f;
        climbMotionSeen = false;
        climbMotionFinished = false;
        landingMatchRequested = false;
        climbRootDisplacement = Vector3.zero;
        climbRootTravel = 0f;
        lastClimbNormalizedTime = 0f;

        EnsureRootMotionEnabled();

        animator.CrossFadeInFixedTime("climb", climbAnimationFade, 0, 0f);
    }

    private void UpdateClimb()
    {
        if (climbMotionFinished)
        {
            FinishClimb();
            return;
        }

        climbTimer += Time.deltaTime;
        AnimatorStateInfo info = animator.GetCurrentAnimatorStateInfo(0);

        if (!info.IsName("climb"))
        {
            if (animator.IsInTransition(0) &&
                animator.GetNextAnimatorStateInfo(0).IsName("climb"))
                return;

            if (climbMotionSeen && lastClimbNormalizedTime >= 0.95f)
            {
                FinishClimb();
                return;
            }

            if (climbMotionSeen || climbTimer > 3f)
                DropFromLedge();
            return;
        }

        // Unity MatchTarget aligns the clip with the landing point.
        if (matchLandingTarget && !landingMatchRequested &&
            !animator.IsInTransition(0) && !animator.isMatchingTarget)
        {
            float end = Mathf.Clamp(landingMatchEnd, 0.05f, 1f);
            float start = Mathf.Max(Mathf.Min(landingMatchStart, end - 0.01f),
                info.normalizedTime + 0.01f);

            if (start < end)
            {
                animator.MatchTarget(standPosition, ledgeRotation, AvatarTarget.Root,
                    new MatchTargetWeightMask(Vector3.one, 0f), start, end, false);
                landingMatchRequested = true;
            }
        }
    }

    // Adapted from Unity OnAnimatorMove example; ignore non-climb root motion.
    private void OnAnimatorMove()
    {
        if (!isActiveAndEnabled || state != ClimbState.Climbing ||
            animator == null || controller == null || climbMotionFinished)
            return;

        AnimatorStateInfo info = animator.GetCurrentAnimatorStateInfo(0);
        bool currentClimb = info.IsName("climb");
        if (!currentClimb)
        {
            if (!animator.IsInTransition(0))
                return;

            info = animator.GetNextAnimatorStateInfo(0);
            if (!info.IsName("climb"))
                return;
        }

        // Preserve the clip displacement, including backward movement.
        Vector3 delta = animator.deltaPosition;
        climbRootDisplacement += delta;
        climbRootTravel += delta.magnitude;
        SetPose(transform.position + delta, ledgeRotation);

        climbMotionSeen = true;
        lastClimbNormalizedTime = info.normalizedTime;

        if (currentClimb && info.normalizedTime >= 1f)
            climbMotionFinished = true;
    }

    private void FinishClimb()
    {
        if (!HasRoomAt(standPosition, ledgeRotation))
        {
            DropFromLedge();
            return;
        }

        float landingError = Vector3.Distance(transform.position, standPosition);
        if (logClimbRootMotion)
        {
            Debug.Log($"Climb root motion: displacement {climbRootDisplacement:F3}; " +
                $"distance traveled {climbRootTravel:F3} m; landing correction {landingError:F3} m.", this);
        }

        if (climbRootTravel < 0.02f)
            Debug.LogWarning("The climb supplied almost no root motion. Check Root Transform Position (Y) and (XZ) Bake Into Pose settings on the source clip.", this);
        else if (landingError > 0.15f)
            Debug.LogWarning("Climb root motion finished away from the standing target. The final safety alignment may be visible. Check the clip's root motion and Match Landing Target.", this);

        // Restore the controller at the validated landing.
        SetPose(standPosition, ledgeRotation);
        Cancel();
        animator.CrossFadeInFixedTime("Locomotion", exitAnimationFade, 0, 0f);
    }

    private void SetPose(Vector3 position, Quaternion rotation)
    {
        bool wasEnabled = controller.enabled;
        controller.enabled = false;
        transform.SetPositionAndRotation(position, rotation);
        controller.enabled = wasEnabled;
    }

    // Adapted from the sample ledge regrab cooldown.
    private void DropFromLedge()
    {
        if (controllerLocked && controller != null)
            MoveOutsideWallForRelease();

        Cancel();
        ledgeGrabBlockTimer = dropRegrabCooldown;
        DroppedThisFrame = true;
        animator.CrossFadeInFixedTime("fall", exitAnimationFade, 0, 0f);
    }

    private void MoveOutsideWallForRelease()
    {
        Vector3 root = transform.position;
        Quaternion rotation = transform.rotation;
        Vector3 outward = LedgeNormal;
        float minimumDistance = controller.radius + Mathf.Max(controller.skinWidth, 0.03f);
        Vector3 center = root + rotation * controller.center;
        float currentDistance = Vector3.Dot(center - LedgePoint, outward);

        if (currentDistance < minimumDistance)
            root += outward * (minimumDistance - currentDistance);

        for (int i = 0; i < 6; i++)
        {
            if (HasRoomAt(root, rotation))
            {
                SetPose(root, rotation);
                return;
            }
            root += outward * 0.15f;
        }

        // Fall back to the pre-grab position.
        SetPose(grabStartPosition, grabStartRotation);
    }

    public void Cancel()
    {
        if (landingMatchRequested && animator != null && animator.isMatchingTarget)
            animator.InterruptMatchTarget(false);

        landingMatchRequested = false;
        climbMotionSeen = false;
        climbMotionFinished = false;
        state = ClimbState.None;
        grabbedWall = null;
        grabbedSurface = null;
        hasValidStandingPosition = false;

        if (controller != null && controllerLocked)
        {
            controller.enabled = controllerWasEnabled;
            controllerLocked = false;
        }

        climbRequested = false;
        grabTimer = 0f;
        ledgeGrabBlockTimer = 0f;
        DroppedThisFrame = false;
        if (body != null && bodyLocked)
        {
            body.isKinematic = bodyWasKinematic;
            bodyLocked = false;
        }
    }

    private void OnDisable()
    {
        Cancel();
        if (rootMotionInitialized && animator != null &&
            animator.applyRootMotion != originalApplyRootMotion)
            animator.applyRootMotion = originalApplyRootMotion;
    }

    #endregion

    #region Project references and gizmos

    private bool IsValidReference(Transform reference)
    {
        return reference != null && reference != transform && reference.IsChildOf(transform);
    }

    private Vector3 GetHangLocalOffset()
    {
        if (IsValidReference(hangReference))
        {
            Vector3 offset = transform.InverseTransformPoint(hangReference.position);
            // Keep the grip centered on the player.
            return new Vector3(0f, offset.y, offset.z);
        }

        return new Vector3(0f, hangHeightOffset, controller.radius + hangWallGap);
    }

    private float GetLandingInset()
    {
        if (IsValidReference(hangReference) && IsValidReference(standReference))
        {
            Vector3 hangLocal = transform.InverseTransformPoint(hangReference.position);
            Vector3 standLocal = transform.InverseTransformPoint(standReference.position);
            // Landing depth relative to the hanging reference.
            return standLocal.z - hangLocal.z;
        }

        return landingInset;
    }

    private void OnDrawGizmos()
    {
        if (!showReferenceGizmos)
            return;

        if (IsValidReference(hangReference))
        {
            Gizmos.color = Color.green;
            Gizmos.DrawSphere(hangReference.position, 0.05f);
            Gizmos.DrawLine(transform.position, hangReference.position);
        }

        if (IsValidReference(standReference))
        {
            Gizmos.color = Color.cyan;
            Gizmos.DrawSphere(standReference.position, 0.05f);

            if (IsValidReference(hangReference))
                Gizmos.DrawLine(hangReference.position, standReference.position);
        }

        CharacterController character = controller != null
            ? controller : GetComponent<CharacterController>();
        if (character != null)
        {
            Vector3 detectionOrigin = transform.TransformPoint(character.center);
            Vector3 wallProbeEnd = detectionOrigin + transform.forward * wallCheckDistance;
            Gizmos.color = Color.yellow;
            Gizmos.DrawLine(detectionOrigin, wallProbeEnd);

            Vector3 rangeBase = transform.position + transform.forward * wallCheckDistance;
            Vector3 rangeMin = rangeBase + Vector3.up * minLedgeHeight;
            Vector3 rangeMax = rangeBase + Vector3.up * maxLedgeHeight;
            Gizmos.DrawLine(rangeMin, rangeMax);
            Gizmos.DrawWireSphere(rangeMin, 0.035f);
            Gizmos.DrawWireSphere(rangeMax, 0.035f);
        }

        if (!Application.isPlaying || !IsActive)
            return;

        Gizmos.color = Color.yellow;
        Gizmos.DrawWireSphere(LedgePoint, 0.08f);
        if (IsValidReference(hangReference))
            Gizmos.DrawLine(hangReference.position, LedgePoint);

        Color landingColor = hasValidStandingPosition ? Color.cyan : Color.red;
        Gizmos.color = landingColor;
        Gizmos.DrawWireSphere(standPosition, 0.08f);
        Gizmos.DrawLine(LedgePoint, standPosition);

        if (state == ClimbState.Climbing)
        {
            Gizmos.color = Color.white;
            Gizmos.DrawLine(transform.position, standPosition);
        }

        if (showTargetCapsules && controller != null)
        {
            DrawCapsulePreview(hangPosition, ledgeRotation, Color.green);
            DrawCapsulePreview(standPosition, ledgeRotation, landingColor);
        }
    }

    private void DrawCapsulePreview(Vector3 root, Quaternion rotation, Color color)
    {
        GetCapsule(root, rotation, out Vector3 top, out Vector3 bottom, out float radius);
        Gizmos.color = color;
        Gizmos.DrawWireSphere(top, radius);
        Gizmos.DrawWireSphere(bottom, radius);

        Vector3 right = rotation * Vector3.right * radius;
        Vector3 forward = rotation * Vector3.forward * radius;
        Gizmos.DrawLine(top + right, bottom + right);
        Gizmos.DrawLine(top - right, bottom - right);
        Gizmos.DrawLine(top + forward, bottom + forward);
        Gizmos.DrawLine(top - forward, bottom - forward);
    }

    #endregion

    private void DrawRay(Vector3 origin, Vector3 direction, Color color)
    {
        if (showDebugRays)
            Debug.DrawRay(origin, direction, color);
    }
}
