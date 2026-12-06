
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

    [Header("Jump and Gravity")]
    [SerializeField] private float jumpHeight = 1.2f;
    [SerializeField] private float gravity = -15f;

    [Header("Camera")]
    [SerializeField] private Transform trackingTarget;
    [SerializeField] private CinemachineThirdPersonFollow cinemachineFollow;
    [SerializeField] private float mouseSensitivity = 0.15f;
    [SerializeField] private float minPitch = -60f;
    [SerializeField] private float maxPitch = 70f;

    [Header("Zoom")]
    [SerializeField] private float zoomSpeed = 0.5f;
    [SerializeField] private float minZoom = 1.5f;
    [SerializeField] private float maxZoom = 7f;

    private CharacterController controller;
    private Animator animator;
    private Transform mainCamera;

    private float verticalVelocity;
    private float cameraYaw;
    private float cameraPitch;

    private static readonly int SpeedHash = Animator.StringToHash("Speed");

    private void Awake()
    {
        controller = GetComponent<CharacterController>();
        animator = GetComponent<Animator>();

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
    }

    private void Update()
    {
        Move();
        JumpAndGravity();
        ZoomCamera();
    }

    private void LateUpdate()
    {
        RotateCamera();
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

        // Prevent faster diagonal movement.
        input = Vector2.ClampMagnitude(input, 1f);

        bool running = Keyboard.current != null && (Keyboard.current.leftShiftKey.isPressed || Keyboard.current.rightShiftKey.isPressed);
        float speed = running ? runSpeed : walkSpeed;

        if (input.sqrMagnitude > 0f && mainCamera != null)
        {
            // Move relative to the camera.
            Vector3 forward = mainCamera.forward;
            Vector3 right = mainCamera.right;

            // Ignore the vertical angle of the camera.
            forward.y = 0f;
            right.y = 0f;

            forward.Normalize();
            right.Normalize();

            Vector3 direction = (forward * input.y + right * input.x).normalized;

            // Turn towards the movement direction.
            Quaternion targetRotation = Quaternion.LookRotation(direction);
            transform.rotation = Quaternion.Slerp(transform.rotation, targetRotation, turnSpeed * Time.deltaTime);

            controller.Move(direction * speed * Time.deltaTime);
        }

        // Blend Tree: idle = 0, walk = 0.5, run = 1.
        if (animator != null && animator.isActiveAndEnabled && animator.runtimeAnimatorController != null)
            animator.SetFloat(SpeedHash, input.sqrMagnitude > 0f ? (running ? 1f : 0.5f) : 0f, 0.1f, Time.deltaTime);
    }

    private void JumpAndGravity()
    {
        // Keep the controller grounded.
        if (controller.isGrounded && verticalVelocity < 0f)
            verticalVelocity = -2f;

        // Calculate jump velocity based on height and gravity.
        if (Keyboard.current != null && Keyboard.current.spaceKey.wasPressedThisFrame && controller.isGrounded)
            verticalVelocity = Mathf.Sqrt(jumpHeight * -2f * gravity);

        verticalVelocity += gravity * Time.deltaTime;
        controller.Move(Vector3.up * verticalVelocity * Time.deltaTime);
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
}
