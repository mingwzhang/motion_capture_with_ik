using UnityEngine;
using UnityEngine.InputSystem;

// Detects ledges and controls the player while hanging or climbing.
// Normal movement and camera control remain in CustomThirdPersonController.
[RequireComponent(typeof(CharacterController), typeof(Animator))]
public class LedgeClimb : MonoBehaviour
{
    private enum ClimbState { None, Hanging, Climbing }

    [Header("Ledge Detection")]
    [SerializeField] private LayerMask climbableLayers;
    [SerializeField] private float wallCheckHeight = 1.1f;
    [SerializeField] private float wallCheckDistance = 0.9f;
    [SerializeField] private float minLedgeHeight = 1.3f;
    [SerializeField] private float maxLedgeHeight = 2.2f;
    [SerializeField] private float ledgeInset = 0.08f;
    [SerializeField] private float maxTopAngle = 20f;

    [Header("Hanging and Climbing")]
    [SerializeField] private float hangHeightOffset = 1.75f;
    [SerializeField] private float hangWallGap = 0.12f;
    [SerializeField] private float landingInset = 0.45f;
    [SerializeField] private float landingHeightOffset = 0.03f;
    [SerializeField, Range(0f, 0.9f)] private float climbMoveStart = 0.35f;
    [SerializeField, Range(0.1f, 1f)] private float climbMoveEnd = 0.85f;
    [SerializeField] private float animationFade = 0.12f;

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

    public bool IsActive => state != ClimbState.None;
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
        if (!isActiveAndEnabled)
            return false;

        if (state == ClimbState.Hanging)
        {
            if (Keyboard.current != null && Keyboard.current.spaceKey.wasPressedThisFrame)
            {
                state = ClimbState.Climbing;
                climbTimer = 0f;
                animator.CrossFadeInFixedTime("climb", animationFade, 0, 0f);
            }
            return true;
        }

        if (state == ClimbState.Climbing)
        {
            UpdateClimb();
            return true;
        }

        // Grab only while airborne. Ordinary walking and running are unaffected.
        if (!controller.isGrounded && TryFindLedge())
        {
            BeginHang();
            return true;
        }

        return false;
    }

    private bool TryFindLedge()
    {
        if (climbableLayers.value == 0)
            return false;

        Vector3 root = transform.position;
        Vector3 forward = transform.forward;
        Vector3 wallOrigin = root + Vector3.up * wallCheckHeight;

        DrawRay(wallOrigin, forward * wallCheckDistance, Color.yellow);
        if (!Physics.Raycast(wallOrigin, forward, out RaycastHit wall,
            wallCheckDistance, climbableLayers, QueryTriggerInteraction.Ignore))
            return false;

        // Ignore floors and ramps: only grab roughly vertical walls.
        if (Mathf.Abs(wall.normal.y) > 0.25f)
            return false;

        Vector3 outward = Vector3.ProjectOnPlane(wall.normal, Vector3.up).normalized;
        if (Vector3.Dot(forward, -outward) < 0.5f)
            return false;

        // Cast downward just inside the wall to find its upper edge.
        Vector3 edgeOrigin = wall.point - outward * ledgeInset;
        edgeOrigin.y = root.y + maxLedgeHeight + 0.2f;
        float topCheckDistance = maxLedgeHeight - minLedgeHeight + 0.4f;

        DrawRay(edgeOrigin, Vector3.down * topCheckDistance, Color.cyan);
        if (!Physics.Raycast(edgeOrigin, Vector3.down, out RaycastHit top,
            topCheckDistance, climbableLayers, QueryTriggerInteraction.Ignore))
            return false;

        float ledgeHeight = top.point.y - root.y;
        if (ledgeHeight < minLedgeHeight || ledgeHeight > maxLedgeHeight ||
            Vector3.Angle(top.normal, Vector3.up) > maxTopAngle)
            return false;

        Vector3 edge = new Vector3(wall.point.x, top.point.y, wall.point.z);
        Quaternion facing = Quaternion.LookRotation(-outward, Vector3.up);

        // Verify that the platform extends far enough to stand on.
        float inset = Mathf.Max(landingInset, controller.radius + 0.1f);
        Vector3 landingOrigin = edge - outward * inset + Vector3.up * 0.3f;
        DrawRay(landingOrigin, Vector3.down * 0.6f, Color.magenta);
        if (!Physics.Raycast(landingOrigin, Vector3.down, out RaycastHit landing,
            0.6f, climbableLayers, QueryTriggerInteraction.Ignore) ||
            Mathf.Abs(landing.point.y - edge.y) > 0.1f ||
            Vector3.Angle(landing.normal, Vector3.up) > maxTopAngle)
            return false;

        Vector3 hang = edge + outward * (controller.radius + hangWallGap)
            - Vector3.up * hangHeightOffset;
        Vector3 stand = landing.point + Vector3.up * landingHeightOffset;

        if (!HasRoomAt(hang, facing) || !HasRoomAt(stand, facing))
            return false;

        LedgePoint = edge;
        LedgeNormal = outward;
        hangPosition = hang;
        standPosition = stand;
        ledgeRotation = facing;
        return true;
    }

    // Check the full player capsule, ignoring the player's own colliders.
    private bool HasRoomAt(Vector3 root, Quaternion rotation)
    {
        Vector3 center = root + rotation * controller.center;
        float radius = Mathf.Max(0.01f, controller.radius - 0.01f);
        float halfSegment = Mathf.Max(0f, controller.height * 0.5f - controller.radius);
        Collider[] overlaps = Physics.OverlapCapsule(
            center + Vector3.up * halfSegment,
            center - Vector3.up * halfSegment,
            radius, ~0, QueryTriggerInteraction.Ignore);

        foreach (Collider hit in overlaps)
        {
            if (hit.transform != transform && !hit.transform.IsChildOf(transform))
                return false;
        }
        return true;
    }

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

        state = ClimbState.Hanging;
        SetPose(hangPosition, ledgeRotation);
        animator.SetFloat("Speed", 0f);
        animator.CrossFadeInFixedTime("climb_hang", animationFade, 0, 0f);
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
                animator.CrossFadeInFixedTime("Locomotion", animationFade, 0, 0f);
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
            animator.CrossFadeInFixedTime("Locomotion", animationFade, 0, 0f);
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

    public void Cancel()
    {
        state = ClimbState.None;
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

    private void DrawRay(Vector3 origin, Vector3 direction, Color color)
    {
        if (showDebugRays)
            Debug.DrawRay(origin, direction, color);
    }
}
