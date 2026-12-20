// Portions adapted from Unity.CharacterController Samples (LedgeGrabState.cs).
// Copyright (c) 2022 Unity Technologies ApS.
// Licensed under the Unity Companion License for Unity-dependent projects.
// Full license and original notices: UnityCharacterControllerSamples-LICENSE.md
// https://unity.com/legal/licenses/unity-companion-license
// Source: https://github.com/Unity-Technologies/CharacterControllerSamples/blob/08b0dc9289faf7456c042b39efbf2a9087295411/Platformer/Assets/Scripts/Character/States/LedgeGrabState.cs
// Adapted for UnityEngine.CharacterController, Animator, and Input System.
// The animation timing, Rigidbody handling, and return to locomotion are custom project code.

using UnityEngine;
using UnityEngine.InputSystem;

// Detects ledges and controls the player while hanging or climbing.
// Normal movement and camera control remain in CustomThirdPersonController.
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
    [SerializeField, Range(0f, 0.9f)] private float climbMoveStart = 0.35f;
    [SerializeField, Range(0.1f, 1f)] private float climbMoveEnd = 0.85f;
    [SerializeField, Min(0.01f)] private float grabTransitionDuration = 0.3f;
    [SerializeField, Min(0f)] private float climbAnimationFade = 0.28f;
    [SerializeField, Min(0f)] private float exitAnimationFade = 0.25f;
    [SerializeField, Min(0f)] private float dropRegrabCooldown = 0.5f;

    [Header("Debug")]
    [SerializeField] private bool showDebugRays = true;

    private CharacterController controller;
    private Animator animator;
    private Rigidbody body;
    private bool bodyWasKinematic;
    private bool bodyLocked;
    private ClimbState state;
    private Vector3 hangPosition;
    private Vector3 standPosition;
    private Quaternion ledgeRotation;
    private float climbTimer;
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

    // Called by the player controller before movement and gravity each frame.
    // True means climbing owns movement for this frame.
    public bool Tick()
    {
        DroppedThisFrame = false;
        if (!isActiveAndEnabled)
            return false;

        ledgeGrabBlockTimer = Mathf.Max(0f, ledgeGrabBlockTimer - Time.deltaTime);

        if (state == ClimbState.Grabbing || state == ClimbState.Hanging)
        {
            // Cancel the grab or hang before processing climb input.
            if (Keyboard.current != null && Keyboard.current.cKey.wasPressedThisFrame)
            {
                DropFromLedge();
                return true;
            }

            if (state == ClimbState.Grabbing)
            {
                // Remember an early climb input, but finish reaching the ledge first.
                if (Keyboard.current != null && Keyboard.current.spaceKey.wasPressedThisFrame)
                    climbRequested = true;

                UpdateGrab();
                return true;
            }

            // Adapted from OnStatePhysicsUpdate: re-evaluate the ledge and stick to it.
            if (!CanGrabLedge())
            {
                DropFromLedge();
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

        // Grab only while airborne. Ordinary walking and running are unaffected.
        if (!controller.isGrounded && ledgeGrabBlockTimer <= 0f && CanGrabLedge())
        {
            BeginHang();
            return true;
        }

        return false;
    }

    #region Adapted from Unity CharacterControllerSamples LedgeGrabState

    // Source: CanGrabLedge(...) (lines 209-252). The ECS sample also prevents
    // grabbing while rising. This project allows grabbing on either airborne phase.
    private bool CanGrabLedge()
    {
        return LedgeDetection(transform.position, transform.rotation);
    }

    // Source: LedgeDetection(...) (lines 254-472).
    // The detection sequence is ported from the sample's KinematicCharacterUtilities
    // to the GameObject CharacterController and UnityEngine.Physics.
    private bool LedgeDetection(Vector3 atCharacterTranslation, Quaternion atCharacterRotation)
    {
        const float ledgeProbingToleranceOffset = 0.04f;

        if (climbableLayers.value == 0)
            return false;

        Vector3 currentCharacterForward = atCharacterRotation * Vector3.forward;
        Vector3 currentCharacterRight = atCharacterRotation * Vector3.right;

        // Original step: cast the character collider forward against the ledge wall.
        // Preserve the previous root-to-wall detection reach despite using a capsule.
        float forwardDepthOfLedgeDetectionPoint = Mathf.Max(0.05f, wallCheckDistance - controller.radius);
        Vector3 wallDebugOrigin = atCharacterTranslation + atCharacterRotation * controller.center;
        DrawRay(wallDebugOrigin, currentCharacterForward * wallCheckDistance, Color.yellow);

        bool forwardHitDetected = CastCharacterCapsule(
            atCharacterTranslation, atCharacterRotation, currentCharacterForward,
            forwardDepthOfLedgeDetectionPoint, climbableLayers, out RaycastHit forwardHit);

        if (!forwardHitDetected)
            return false;

        // Original step: cancel if the current capsule position is obstructed.
        if (!HasRoomAt(atCharacterTranslation, atCharacterRotation))
            return false;

        // Custom restriction: the demo only allows near-vertical climbable walls.
        if (Mathf.Abs(forwardHit.normal.y) > 0.25f)
            return false;

        Vector3 outward = Vector3.ProjectOnPlane(forwardHit.normal, Vector3.up).normalized;
        if (Vector3.Dot(currentCharacterForward, -outward) < 0.5f)
            return false;

        // Original step: raycast down at the world-space ledge detection point.
        // Modification: use the detected wall face and our configurable height range.
        Vector3 worldSpaceLedgeDetectionPoint = forwardHit.point - outward * ledgeInset;
        worldSpaceLedgeDetectionPoint.y = atCharacterTranslation.y + minLedgeHeight;

        float surfaceProbingHeight = Mathf.Max(0f, maxLedgeHeight - minLedgeHeight);
        Vector3 startPointOfSurfaceDetectionRaycast = worldSpaceLedgeDetectionPoint +
            Vector3.up * (surfaceProbingHeight + ledgeProbingToleranceOffset);
        float surfaceRaycastLength = surfaceProbingHeight + 2f * ledgeProbingToleranceOffset;

        bool surfaceRaycastHitDetected = RaycastLedgeSurface(
            startPointOfSurfaceDetectionRaycast, surfaceRaycastLength, out RaycastHit surfaceRaycastHit);

        // Original step: if the center ray misses, try the right and then the left.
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

        // Original step: reject dynamic surfaces. This demo also uses static ledges.
        if (surfaceRaycastHit.rigidbody != null && !surfaceRaycastHit.rigidbody.isKinematic)
            return false;

        float ledgeHeight = surfaceRaycastHit.point.y - atCharacterTranslation.y;
        if (ledgeHeight < minLedgeHeight || ledgeHeight > maxLedgeHeight ||
            Vector3.Angle(surfaceRaycastHit.normal, Vector3.up) > maxTopAngle)
            return false;

        // Adapted wall alignment: project the surface hit back to the wall plane.
        // This also preserves the lateral position of a successful side probe.
        Vector3 edge = surfaceRaycastHit.point -
            outward * Vector3.Dot(surfaceRaycastHit.point - forwardHit.point, outward);
        Quaternion facing = Quaternion.LookRotation(-outward, Vector3.up);

        // Custom addition: verify the platform extends far enough behind the edge.
        float inset = Mathf.Max(landingInset, controller.radius + 0.1f);
        Vector3 landingOrigin = edge - outward * inset + Vector3.up * 0.3f;
        DrawRay(landingOrigin, Vector3.down * 0.6f, Color.magenta);
        if (!Physics.Raycast(landingOrigin, Vector3.down, out RaycastHit landing,
            0.6f, climbableLayers, QueryTriggerInteraction.Ignore) ||
            Mathf.Abs(landing.point.y - edge.y) > 0.1f ||
            Vector3.Angle(landing.normal, Vector3.up) > maxTopAngle ||
            (landing.rigidbody != null && !landing.rigidbody.isKinematic))
            return false;

        // Original step: cast the standing capsule down from above the ledge to
        // find the standing translation, checking for obstructions and support.
        float obstructionHeight = Mathf.Max(0.05f, ledgeSurfaceObstructionProbingHeight);
        Vector3 startPointOfSurfaceObstructionDetectionCast = landing.point +
            Vector3.up * obstructionHeight;

        bool isObstructedAtSurface = !HasRoomAt(startPointOfSurfaceObstructionDetectionCast, facing);
        if (isObstructedAtSurface)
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

        // Equivalent of the original sample's IsGroundedOnHit.
        bool wouldBeGroundedOnLedgeSurfaceHit =
            Vector3.Angle(surfaceHit.normal, Vector3.up) <= Mathf.Min(controller.slopeLimit, maxTopAngle);

        if (!wouldBeGroundedOnLedgeSurfaceHit)
            return false;

        Vector3 characterTranslationAtLedgeSurface =
            startPointOfSurfaceObstructionDetectionCast - Vector3.up * surfaceHit.distance;

        // Custom offsets for the project's Mixamo hanging and climbing animations.
        Vector3 hang = edge + outward * (controller.radius + hangWallGap)
            - Vector3.up * hangHeightOffset;
        Vector3 stand = characterTranslationAtLedgeSurface + Vector3.up * landingHeightOffset;

        if (!HasRoomAt(hang, facing) || !HasRoomAt(stand, facing))
            return false;

        LedgePoint = edge;
        LedgeNormal = outward;
        hangPosition = hang;
        standPosition = stand;
        ledgeRotation = facing;
        return true;
    }

    // Replaces the sample's RaycastClosestCollisions for GameObject physics.
    private bool RaycastLedgeSurface(Vector3 origin, float length, out RaycastHit hit)
    {
        DrawRay(origin, Vector3.down * length, Color.cyan);
        return Physics.Raycast(origin, Vector3.down, out hit, length,
            climbableLayers, QueryTriggerInteraction.Ignore) && hit.distance > 0f;
    }

    // Replaces KinematicCharacterUtilities.CastColliderClosestCollisions.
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

    // Replaces the sample's overlap/distance query.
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
        // The project uses an upright, unit-scale CharacterController.
        Vector3 center = root + rotation * controller.center;
        float halfSegment = Mathf.Max(0f, controller.height * 0.5f - controller.radius);
        // A small skin tolerance prevents casts from starting exactly on the wall.
        radius = Mathf.Max(0.01f, controller.radius - 0.01f);
        top = center + Vector3.up * halfSegment;
        bottom = center - Vector3.up * halfSegment;
    }

    private bool IsOwnCollider(Collider hit)
    {
        return hit.transform == transform || hit.transform.IsChildOf(transform);
    }

    #endregion

    #region Custom project animation and movement integration

    private void BeginHang()
    {
        // The prefab has a Rigidbody as well as the CharacterController.
        // Temporarily prevent Rigidbody gravity/physics from moving the player.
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

        // Smooth both character translation and rotation rather than snapping to the wall.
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
        state = ClimbState.Climbing;
        climbTimer = 0f;
        climbRequested = false;
        animator.CrossFadeInFixedTime("climb", climbAnimationFade, 0, 0f);
    }

    private void UpdateClimb()
    {
        climbTimer += Time.deltaTime;
        AnimatorStateInfo info = animator.GetCurrentAnimatorStateInfo(0);

        // Wait until the hang-to-climb transition has entered the climb state.
        if (!info.IsName("climb"))
        {
            if (climbTimer > 3f)
            {
                Cancel();
                animator.CrossFadeInFixedTime("Locomotion", exitAnimationFade, 0, 0f);
            }
            return;
        }

        float normalized = Mathf.Clamp01(info.normalizedTime);
        float moveEnd = Mathf.Max(climbMoveStart + 0.01f, climbMoveEnd);
        float t = Mathf.InverseLerp(climbMoveStart, moveEnd, normalized);

        // Lift the capsule first, then move it forward over the ledge.
        // Root motion remains disabled, just as in normal locomotion.
        Vector3 raised = new Vector3(hangPosition.x, standPosition.y, hangPosition.z);
        Vector3 position = t < 0.5f
            ? Vector3.Lerp(hangPosition, raised, Mathf.SmoothStep(0f, 1f, t * 2f))
            : Vector3.Lerp(raised, standPosition, Mathf.SmoothStep(0f, 1f, (t - 0.5f) * 2f));

        SetPose(position, ledgeRotation);

        if (normalized >= 0.98f)
        {
            SetPose(standPosition, ledgeRotation);
            Cancel();
            animator.CrossFadeInFixedTime("Locomotion", exitAnimationFade, 0, 0f);
        }
    }

    private void SetPose(Vector3 position, Quaternion rotation)
    {
        // Bypass the wall only for the controlled hang/climb motion.
        bool wasEnabled = controller.enabled;
        controller.enabled = false;
        transform.SetPositionAndRotation(position, rotation);
        controller.enabled = wasEnabled;
    }

    // Adapted from LedgeGrabState's ledge grab block counter: briefly disable
    // ledge grabbing after releasing, so the airborne character can fall clear.
    private void DropFromLedge()
    {
        Cancel();
        ledgeGrabBlockTimer = dropRegrabCooldown;
        DroppedThisFrame = true;
        animator.CrossFadeInFixedTime("fall", exitAnimationFade, 0, 0f);
    }

    public void Cancel()
    {
        state = ClimbState.None;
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
    }

    #endregion

    private void DrawRay(Vector3 origin, Vector3 direction, Color color)
    {
        if (showDebugRays)
            Debug.DrawRay(origin, direction, color);
    }
}
