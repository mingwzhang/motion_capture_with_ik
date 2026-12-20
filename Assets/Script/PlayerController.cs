
using UnityEngine;
using UnityEngine.InputSystem;
using Unity.Cinemachine;

// Handles player movement, animation and camera controls.

// Unity API references:
// https://docs.unity3d.com/ScriptReference/CharacterController.Move.html
// https://docs.unity3d.com/Packages/com.unity.inputsystem@1.20/manual/index.html
// https://docs.unity3d.com/Packages/com.unity.cinemachine@3.1/manual/index.html

[RequireComponent(typeof(CharacterController))]
public class CustomThirdPersonController : MonoBehaviour
{
    [Header("Movement")]
    [SerializeField] private float walkSpeed = 2f;
    [SerializeField] private float runSpeed = 6f;
    [SerializeField] private float turnSpeed = 10f;
    [SerializeField] private float acceleration = 8f;
    [SerializeField] private float deceleration = 12f;

    [Header("Jump and Gravity")]
    [SerializeField] private float jumpHeight = 1.2f;
    [SerializeField] private float gravity = -15f;
    [SerializeField] private float fallDelay = 0.15f;

    [Header("Camera")]
    [SerializeField] private Transform trackingTarget;
    [SerializeField] private CinemachineThirdPersonFollow cinemachineFollow;
    [SerializeField] private float mouseSensitivity = 0.15f;
    [SerializeField] private float minPitch = -60f;
    [SerializeField] private float maxPitch = 70f;

    [Header("Camera Collision")]
    [SerializeField, Range(0f, 1f)] private float cameraCollisionRadius = 0.12f;
    [SerializeField, Min(0f)] private float cameraDampingIntoCollision = 0.15f;
    [SerializeField, Min(0f)] private float cameraDampingFromCollision = 0.35f;

    [Header("Zoom")]
    [SerializeField] private float zoomSpeed = 0.5f;
    [SerializeField] private float minZoom = 1.5f;
    [SerializeField] private float maxZoom = 7f;

    [Header("Edge Sliding")]
    [SerializeField] private LayerMask groundLayers = -1;
    [SerializeField] private float edgeSlideSpeed = .5f;
    [SerializeField] private float groundProbeTolerance = 0.02f;

    private ControllerColliderHit groundContact;
    private Vector3 edgeSlideDirection;
    private CharacterController controller;
    private Animator animator;
    private Transform mainCamera;

    private float verticalVelocity;
    private float cameraYaw;
    private float cameraPitch;
    private float currentSpeed;
    private Vector3 moveDirection;
    private float fallTimer;
    private string currentAnimation = "Locomotion";
    private static readonly int SpeedHash = Animator.StringToHash("Speed");
    private IdleFootIK footIK;
    private LedgeClimb ledgeClimb;
    private Vector3 initialPosition;
    private Quaternion initialRotation;
    private bool isPaused;
    private void Awake()
    {
        controller = GetComponent<CharacterController>();
        animator = GetComponent<Animator>();

        // Lock and hide the mouse cursor during gameplay.
        Cursor.lockState = CursorLockMode.Locked;
        Cursor.visible = false;

        if (Camera.main != null)
            mainCamera = Camera.main.transform;

        if (trackingTarget != null)
        {
            cameraYaw = trackingTarget.eulerAngles.y;
            cameraPitch = trackingTarget.eulerAngles.x;

            // Convert pitch to a signed angle.
            if (cameraPitch > 180f)
                cameraPitch -= 360f;
        }

        // Movement is handled by the script, not the animation.
        if (animator != null)
            animator.applyRootMotion = false;

        ConfigureCameraCollision();

        footIK = GetComponent<IdleFootIK>();
        ledgeClimb = GetComponent<LedgeClimb>();
        initialPosition = transform.position;
        initialRotation = transform.rotation;
    }

    private void Update()
    {
        if (Keyboard.current != null)
        {
            if (Keyboard.current.escapeKey.wasPressedThisFrame || Keyboard.current.pKey.wasPressedThisFrame)
                TogglePause();

            if (Keyboard.current.iKey.wasPressedThisFrame && footIK != null)
                footIK.IKEnabled = !footIK.IKEnabled;
        }

        if (isPaused)
            return;

        if (Keyboard.current != null && Keyboard.current.rKey.wasPressedThisFrame)
        {
            ResetPosition();
            RotateCamera();
            return;
        }

        // Ledge climbing temporarily owns movement and gravity.
        if (ledgeClimb != null && ledgeClimb.Tick())
        {
            currentSpeed = 0f;
            verticalVelocity = ledgeClimb.DroppedThisFrame ? -2f : 0f;
            fallTimer = ledgeClimb.DroppedThisFrame ? fallDelay : 0f;
            moveDirection = Vector3.zero;
            edgeSlideDirection = Vector3.zero;
            groundContact = null;
            currentAnimation = ledgeClimb.DroppedThisFrame ? "fall" :
                (ledgeClimb.IsActive ? string.Empty : "Locomotion");
            ZoomCamera();
            RotateCamera();
            return;
        }

        Move();
        JumpAndGravity();
        ZoomCamera();
        RotateCamera();
    }
    private void TogglePause()
    {
        isPaused = !isPaused;
        Time.timeScale = isPaused ? 0f : 1f;

        Cursor.lockState = isPaused ? CursorLockMode.None : CursorLockMode.Locked;
        Cursor.visible = isPaused;
    }
    private void ResetPosition()
    {
        if (ledgeClimb != null)
            ledgeClimb.Cancel();

        controller.enabled = false;
        transform.SetPositionAndRotation(initialPosition, initialRotation);
        controller.enabled = true;

        currentSpeed = 0f;
        verticalVelocity = 0f;
        fallTimer = 0f;
        moveDirection = Vector3.zero;
        edgeSlideDirection = Vector3.zero;
        groundContact = null;

        currentAnimation = "Locomotion";
        animator.SetFloat(SpeedHash, 0f);
        animator.Play("Locomotion", 0, 0f);
    }
    private void Move()
    {
        Vector2 input = Vector2.zero;

        if (Keyboard.current != null)
        {
            if (Keyboard.current.wKey.isPressed) input.y += 1f;
            if (Keyboard.current.sKey.isPressed) input.y -= 1f;
            if (Keyboard.current.aKey.isPressed) input.x -= 1f;
            if (Keyboard.current.dKey.isPressed) input.x += 1f;
        }

        input = Vector2.ClampMagnitude(input, 1f);

        bool moving = input.sqrMagnitude > 0f;
        bool running = Keyboard.current != null && (Keyboard.current.leftShiftKey.isPressed || Keyboard.current.rightShiftKey.isPressed);

        float targetSpeed = moving ? (running ? runSpeed : walkSpeed) : 0f;

        // Gradually increase or decrease movement speed.
        float speedChange = targetSpeed > currentSpeed ? acceleration : deceleration;
        currentSpeed = Mathf.MoveTowards(currentSpeed, targetSpeed, speedChange * Time.deltaTime);

        if (moving && mainCamera != null)
        {
            Vector3 forward = mainCamera.forward;
            Vector3 right = mainCamera.right;

            forward.y = 0f;
            right.y = 0f;

            forward.Normalize();
            right.Normalize();

            moveDirection = (forward * input.y + right * input.x).normalized;

            Quaternion targetRotation = Quaternion.LookRotation(moveDirection);
            transform.rotation = Quaternion.Slerp(transform.rotation, targetRotation, turnSpeed * Time.deltaTime);
        }

        // Blend animations based on current movement speed.
        float blend = currentSpeed <= walkSpeed ? Mathf.InverseLerp(0f, walkSpeed, currentSpeed) * 0.5f : 0.5f + Mathf.InverseLerp(walkSpeed, runSpeed, currentSpeed) * 0.5f;

        if (animator != null && animator.isActiveAndEnabled && animator.runtimeAnimatorController != null)
            animator.SetFloat(SpeedHash, blend);
    }

    private void JumpAndGravity()
    {
        // Keep the controller grounded.
        if (controller.isGrounded && verticalVelocity < 0f)
            verticalVelocity = -2f;

        if (Keyboard.current != null &&
            Keyboard.current.spaceKey.wasPressedThisFrame &&
            controller.isGrounded)
        {
            verticalVelocity = Mathf.Sqrt(jumpHeight * -2f * gravity);
        }

        verticalVelocity += gravity * Time.deltaTime;

        // Combine movement, gravity and edge sliding.
        Vector3 velocity = moveDirection * currentSpeed
            + Vector3.up * verticalVelocity
            + GetEdgeSlide();

        // Clear the previous contact before detecting new collisions.
        groundContact = null;

        CollisionFlags flags = controller.Move(velocity * Time.deltaTime);

        if ((flags & CollisionFlags.Above) != 0 && verticalVelocity > 0f)
            verticalVelocity = 0f;

        if (controller.isGrounded && verticalVelocity <= 0f)
        {
            fallTimer = 0f;
            PlayAnimation("Locomotion");
        }
        else if (verticalVelocity > 0f)
        {
            fallTimer = 0f;
            PlayAnimation("jump");
        }
        else
        {
            // Prevent fall animation from triggering on stairs and small drops.
            fallTimer += Time.deltaTime;

            if (fallTimer >= fallDelay)
                PlayAnimation("fall");
        }
    }

    private void PlayAnimation(string state)
    {
        // Avoid restarting the same animation every frame.
        if (animator == null || !animator.isActiveAndEnabled || animator.runtimeAnimatorController == null || currentAnimation == state)
            return;

        // Allow smooth transitions even when interrupting an animation.
        animator.CrossFadeInFixedTime(state, 0.25f, 0, 0f);
        currentAnimation = state;
    }

    private Vector3 GetEdgeSlide()
    {
        if (!controller.isGrounded || verticalVelocity > 0f)
        {
            edgeSlideDirection = Vector3.zero;
            return Vector3.zero;
        }

        Vector3 center = transform.TransformPoint(controller.center);

        float distance = controller.height * 0.5f
            + controller.skinWidth
            + controller.stepOffset
            + groundProbeTolerance;

        // Check for ground, including the next stair step.
        if (Physics.Raycast(center, Vector3.down, distance,
            groundLayers, QueryTriggerInteraction.Ignore))
        {
            edgeSlideDirection = Vector3.zero;
            return Vector3.zero;
        }

        // Determine the direction away from the supporting edge.
        if (edgeSlideDirection == Vector3.zero && groundContact != null)
        {
            Vector3 direction = center - groundContact.point;
            direction.y = 0f;

            edgeSlideDirection = direction.normalized;
        }

        return edgeSlideDirection * edgeSlideSpeed;
    }
    private void OnControllerColliderHit(ControllerColliderHit hit)
    {
        if (hit.moveDirection.y < 0f && hit.normal.y > 0f)
        {
            groundContact = hit;
        }
    }
    private void ConfigureCameraCollision()
    {
        if (cinemachineFollow == null)
            return;

        // Preserve the existing collision mask and Player ignore tag.
        // A smaller sphere reduces premature collision detection near ledges.
        var obstacles = cinemachineFollow.AvoidObstacles;
        obstacles.CameraRadius = cameraCollisionRadius;
        obstacles.DampingIntoCollision = cameraDampingIntoCollision;
        obstacles.DampingFromCollision = cameraDampingFromCollision;
        cinemachineFollow.AvoidObstacles = obstacles;
    }

    private void RotateCamera()
    {
        if (trackingTarget == null || Mouse.current == null)
            return;

        Vector2 mouseDelta = Mouse.current.delta.ReadValue();

        cameraYaw += mouseDelta.x * mouseSensitivity;
        cameraPitch -= mouseDelta.y * mouseSensitivity;

        // Limit how far the camera can look up and down.
        cameraPitch = Mathf.Clamp(cameraPitch, minPitch, maxPitch);

        trackingTarget.rotation = Quaternion.Euler(cameraPitch, cameraYaw, 0f);
    }

    private void ZoomCamera()
    {
        if (cinemachineFollow == null || Mouse.current == null)
            return;

        // Change camera distance using the scroll wheel.
        float scroll = Mouse.current.scroll.ReadValue().y;

        if (Mathf.Abs(scroll) > 0.01f)
            cinemachineFollow.CameraDistance = Mathf.Clamp(cinemachineFollow.CameraDistance - Mathf.Sign(scroll) * zoomSpeed, minZoom, maxZoom);
    }

    private void OnGUI()
    {
        GUI.Box(new Rect(10, 10, 260, 150), "");

        GUI.contentColor = footIK != null && footIK.IKEnabled ? Color.green : Color.red;
        GUI.Label(new Rect(20, 15, 200, 25), "Foot IK: " + (footIK == null ? "Unavailable" : footIK.IKEnabled ? "ON" : "OFF"));

        GUI.contentColor = Color.white;
        GUI.Label(new Rect(20, 40, 240, 25), "Space - Jump / Climb Up");
        GUI.Label(new Rect(20, 60, 240, 25), "C - Drop from Ledge");
        GUI.Label(new Rect(20, 80, 240, 25), "I - Toggle IK");
        GUI.Label(new Rect(20, 100, 240, 25), "R - Reset Position");
        GUI.Label(new Rect(20, 120, 240, 25), "Esc / P - Pause / Resume");

        if (isPaused)
            GUI.Box(new Rect(Screen.width / 2f - 100, Screen.height / 2f - 25, 200, 50), "PAUSED");
    }
}
