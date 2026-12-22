using System;
using UnityEngine;

[RequireComponent (typeof(KinematicMotor))]
public class CharacterDefaultMove : MonoBehaviour
{
    public enum MovementMode
    {
        SurfaceAlign, // 1단계: 몸 전체(긴 캡슐)가 지면 법선으로 기울어짐. 월드 중력
        Trail,        // 2단계: 머리(작은 구)만 물리로 이동, 벽/천장에 달라붙음. 몸은 SnakeTrailBody 가 경로를 따라 배치
    }

    [Header("Mode")]
    [Tooltip("플레이 중에도 바꿔서 비교 가능")]
    [SerializeField] private MovementMode mode = MovementMode.SurfaceAlign;

    [Header("Reference")]
    [SerializeField] private CharacterState characterState;
    [SerializeField] private Transform cameraTransform;

    [Header("Settings")]
    [SerializeField] private float moveSpeed = 1f;             // 움직이는 속도
    [SerializeField] private float turnSmoothTime = 0.1f;      // 캐릭터 회전 속도
    [SerializeField] private float gravity = -9.81f;           // 중력 값 (지구 중력 기준)
    [SerializeField] private float jumpHeight = 2f;            // 점프 높이 값
    [SerializeField] private float coyoteTime = 0.15f;         // 바닥을 떠난 직후에 점프를 허용하는 시간 값
    [SerializeField] private float groundStickSpeed = -2f;     //
    [SerializeField] private float maxFallSpeed = 30f;         // 낙하 속도 상한 값

    [Header("Surface Align (1단계)")]
    [Tooltip("몸 전체를 지면 법선에 맞춰 기울일지 여부")]
    [SerializeField] private bool alignToSurface = true;
    [Tooltip("지면에 있을 때 기울기를 따라가는 속도 (클수록 빠르게 붙음)")]
    [SerializeField] private float alignSpeed = 10f;
    [Tooltip("공중에 있을 때 원래 자세(Up)로 돌아오는 속도")]
    [SerializeField] private float airAlignSpeed = 3f;

    [Header("Trail / Climb (2단계)")]
    [Tooltip("머리가 방향을 트는 최대 속도 (도/초). 낮을수록 크게 돌아서 경로가 곡선이 됨")]
    [SerializeField] private float headTurnSpeed = 360f;
    [Tooltip("앞의 벽까지 이 거리 이내면 머리를 미리 벽에 붙임 (\"/\" 진입)")]
    [SerializeField] private float wallAttachDistance = 0.1f;
    [Tooltip("현재 면과 이 각도 이상 차이 나는 앞의 면만 '벽' 으로 취급")]
    [SerializeField] private float minWallAngle = 30f;
    [Tooltip("새 면의 법선으로 Up 이 돌아가는 속도")]
    [SerializeField] private float climbAlignSpeed = 12f;
    [Tooltip("면을 놓친 뒤 떨어지기 전까지 유예 시간 (모서리에서의 순간적인 끊김 방지)")]
    [SerializeField] private float detachGraceTime = 0.1f;
    [Tooltip("점프 직후 다시 달라붙지 않는 시간")]
    [SerializeField] private float jumpNoAttachTime = 0.25f;

    [Header("Fall Damage")]
    [SerializeField] private float safeFallSpeed = 8f;
    [SerializeField] private float damagePerSpeed = 5f;

    public event Action<float> OnFallDamage;

    /// <summary>현재 수평 이동 속도 (m/s). 몸통 웨이브 등 시각 연출에서 사용</summary>
    public float CurrentSpeed => horizontalVelocity.magnitude;
    /// <summary>설정된 최대 이동 속도</summary>
    public float MoveSpeed => moveSpeed;
    public MovementMode Mode => mode;

    private KinematicMotor motor;
    private Vector3 horizontalVelocity;
    private float verticalSpeed;
    private float lastGroundTime = float.NegativeInfinity;
    private float turnSmoothVelocity;
    private float heading;                    // 진행 방향 (Up 축 기준 Y 각도). 기울기와 분리해서 관리
    private Vector3 surfaceUp = Vector3.up;   // 보간된 몸의 위쪽 방향 (지면 법선을 따라감)

    // Trail 모드 상태
    private MovementMode? appliedMode;
    private Vector3 headForward = Vector3.forward; // 머리가 향하는 방향 (현재 면 위의 벡터)
    private Vector3 airVelocity;                   // 점프/낙하 속도 (월드)
    private bool attached;                         // 면에 붙어 있는지
    private float lastSurfaceTime = float.NegativeInfinity;
    private float noAttachUntil = float.NegativeInfinity;

    private void Awake()
    {
        motor = GetComponent<KinematicMotor>();
        heading = transform.eulerAngles.y;
        surfaceUp = transform.up;

        ResolveCamera();
    }

    /// <summary>
    /// 이동 기준이 될 카메라를 정한다.
    /// 캐릭터 자신이나 캐릭터의 자식은 캐릭터와 같이 회전하므로 기준으로 쓸 수 없다
    /// (쓰면 "카메라 각도 + 입력 각도" 가 매 프레임 누적되어 빙글빙글 돈다).
    /// 이런 경우 Main Camera 로 대체한다.
    /// </summary>
    private void ResolveCamera()
    {
        if (IsValidCamera(cameraTransform)) return;

        if (cameraTransform != null)
            Debug.LogWarning($"[{nameof(CharacterDefaultMove)}] cameraTransform('{cameraTransform.name}') 은 캐릭터 자신/자식이라 이동 기준으로 쓸 수 없어 Main Camera 로 대체합니다. " +
                             "Inspector 에서 Main Camera 를 지정해 주세요.", this);

        Camera main = Camera.main;
        cameraTransform = (main != null && IsValidCamera(main.transform)) ? main.transform : null;

        if (cameraTransform == null)
            Debug.LogWarning($"[{nameof(CharacterDefaultMove)}] 캐릭터와 독립된 카메라를 찾지 못했습니다 (MainCamera 태그 확인). 월드 축 기준으로 이동합니다.", this);
    }

    private bool IsValidCamera(Transform t) => t != null && !t.IsChildOf(transform);

    private void OnEnable()
    {
        motor.OnLanded += HandleLanded;
    }

    private void OnDisable()
    {
        motor.OnLanded -= HandleLanded;
    }

    private void Update()
    {
        ApplyModeIfChanged();

        if (mode == MovementMode.Trail)
        {
            UpdateTrail();
            return;
        }

        HandleHorizontal();
        UpdateOrientation();
        HandleVertical();

        Vector3 velocity = horizontalVelocity + motor.Up * verticalSpeed;
        motor.Move(velocity, Time.deltaTime);

        if (motor.CollideAbove && verticalSpeed > 0f)
            verticalSpeed = 0f;

        characterState.IsGrounded = motor.IsGrounded;
    }

    /// <summary>모드가 바뀌면 콜라이더/상태를 해당 모드에 맞게 전환</summary>
    private void ApplyModeIfChanged()
    {
        if (appliedMode == mode) return;
        appliedMode = mode;

        if (mode == MovementMode.Trail)
        {
            motor.UseHeadCollider(true);
            headForward = transform.forward;
            airVelocity = Vector3.zero;
            attached = motor.IsGrounded;
        }
        else
        {
            motor.UseHeadCollider(false);
            motor.Up = Vector3.up;
            Vector3 flat = Vector3.ProjectOnPlane(transform.forward, Vector3.up);
            if (flat.sqrMagnitude > 0.0001f)
                heading = Mathf.Atan2(flat.x, flat.z) * Mathf.Rad2Deg;
            surfaceUp = transform.up;
            verticalSpeed = 0f;
        }
    }


    // ═════════════════════════ 1단계: Surface Align ═════════════════════════

    private void HandleHorizontal()
    {
        float h = Input.GetAxis("Horizontal");
        float v = Input.GetAxis("Vertical");
        Vector3 direction = new Vector3(h, 0, v).normalized;

        if (characterState.IsAttacking && motor.IsGrounded)
        {
            horizontalVelocity = Vector3.zero;
            return;
        }
        if (characterState.IsAttacking)
        {
            return;
        }

        if (direction.magnitude >= 0.1f)
        {
            float targetAngle = Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg;
            if (cameraTransform == null && Camera.main != null && IsValidCamera(Camera.main.transform))
                cameraTransform = Camera.main.transform; // 카메라가 늦게 생성된 경우 대비
            if (cameraTransform != null)
                targetAngle += cameraTransform.eulerAngles.y; // 카메라가 바라보는 수평 방향을 "앞" 으로
            // 진행 방향만 보간해서 저장. 실제 회전(기울기 포함)은 UpdateOrientation 에서 적용
            heading = Mathf.SmoothDampAngle(heading, targetAngle, ref turnSmoothVelocity, turnSmoothTime);

            Vector3 moveDir = Quaternion.Euler(0, targetAngle, 0) * Vector3.forward;

            if (motor.IsGrounded)
                moveDir = Vector3.ProjectOnPlane(moveDir, motor.GroundNormal).normalized;

            horizontalVelocity = moveDir * moveSpeed;
        }
        else
        {
            horizontalVelocity = Vector3.zero;
        }
    }

    /// <summary>
    /// 진행 방향(heading)과 지면 법선(surfaceUp)을 합쳐 최종 회전을 만든다.
    /// 입력이 없어도 매 프레임 적용해서, 경사면에 가만히 있어도 몸이 면에 붙어 있게 한다.
    /// </summary>
    private void UpdateOrientation()
    {
        Vector3 targetUp = motor.Up;
        if (alignToSurface && motor.IsGrounded)
            targetUp = motor.TryGetSurfaceNormal(out Vector3 n) ? n : motor.GroundNormal;

        float speed = motor.IsGrounded ? alignSpeed : airAlignSpeed;
        float t = 1f - Mathf.Exp(-speed * Time.deltaTime); // 프레임레이트와 무관한 보간
        surfaceUp = Vector3.Slerp(surfaceUp, targetUp, t).normalized;

        // heading 방향을 기울어진 면 위로 투영 → 면을 따라 앞을 보도록
        Vector3 flatForward = Quaternion.AngleAxis(heading, motor.Up) * Vector3.forward;
        Vector3 forward = Vector3.ProjectOnPlane(flatForward, surfaceUp);
        if (forward.sqrMagnitude < 0.0001f) return; // 면과 진행 방향이 수직인 특수 상황은 건너뜀

        Quaternion target = Quaternion.LookRotation(forward.normalized, surfaceUp);
        if (Quaternion.Angle(transform.rotation, target) > 0.01f)
            motor.Rotate(target);
    }

    private void HandleVertical()
    {
        if (motor.IsGrounded)
        {
            lastGroundTime = Time.time;
            if (verticalSpeed < 0f)
                verticalSpeed = groundStickSpeed;
        }

        bool canJump = Time.time - lastGroundTime < coyoteTime;

        if (Input.GetKeyDown(KeyCode.Space) && canJump && !characterState.IsAttacking)
        {
            verticalSpeed = Mathf.Sqrt(jumpHeight * -2f * gravity);
            lastGroundTime = float.NegativeInfinity; // 연속점프 방지
        }

        verticalSpeed = Mathf.Max(verticalSpeed + gravity * Time.deltaTime, -maxFallSpeed);
    }


    // ═════════════════════════ 2단계: Trail / Climb ═════════════════════════

    /// <summary>
    /// 머리가 이끄는 이동.
    ///  - 머리(작은 구)만 KinematicMotor 로 이동한다
    ///  - motor.Up = 현재 붙어 있는 면의 법선. 붙어 있는 동안 중력은 -Up (면으로 달라붙음)
    ///  - 앞에 벽이 가까우면 미리 Up 을 벽 법선으로 돌려 머리를 들어 올린다 ("/" 진입)
    ///  - 볼록한 모서리는 모서리 너머 면을 찾아 넘어간다
    ///  - 몸통은 SnakeTrailBody 가 머리의 이동 경로를 따라 배치한다
    /// </summary>
    private void UpdateTrail()
    {
        float dt = Time.deltaTime;
        if (cameraTransform == null && Camera.main != null && IsValidCamera(Camera.main.transform))
            cameraTransform = Camera.main.transform;

        // 1) 입력 → 현재 면 위의 원하는 방향
        float h = Input.GetAxis("Horizontal");
        float v = Input.GetAxis("Vertical");
        Vector2 input = Vector2.ClampMagnitude(new Vector2(h, v), 1f);
        bool canMove = !characterState.IsAttacking;

        Vector3 up = motor.Up;
        if (canMove && input.sqrMagnitude >= 0.01f)
        {
            Vector3 desired = GetSurfaceInputDirection(input, up);
            // 머리는 즉시 돌지 않고 headTurnSpeed 로 돌면서 앞으로 나아간다 → 경로가 곡선이 됨
            // 반드시 면의 법선(up)을 축으로 회전시킨다.
            // (RotateTowards 는 정반대 방향일 때 임의의 축을 골라서, 벽에서는 면 밖으로 돌았다가
            //  다시 투영되며 원래 방향으로 되돌아감 → S 를 눌러도 W 방향으로 가던 원인)
            float turnAngle = Vector3.SignedAngle(headForward, desired, up);
            float maxStep = headTurnSpeed * dt;
            headForward = Quaternion.AngleAxis(Mathf.Clamp(turnAngle, -maxStep, maxStep), up) * headForward;
            headForward = Vector3.ProjectOnPlane(headForward, up).normalized;

            if (attached)
                horizontalVelocity = headForward * (moveSpeed * input.magnitude);
        }
        else if (attached || characterState.IsAttacking)
        {
            horizontalVelocity = Vector3.zero;
        }

        // 2) 붙어 있을 면 찾기 → 목표 Up
        bool surfaceFound = false;
        Vector3 targetUp = up;
        if (Time.time >= noAttachUntil)
        {
            if (motor.ProbeAhead(headForward, wallAttachDistance, out RaycastHit wall) &&
                Vector3.Angle(wall.normal, up) >= minWallAngle)
            {
                targetUp = wall.normal; surfaceFound = true;            // 앞의 벽에 미리 머리를 붙임
            }
            else if (motor.ProbeBelow(out RaycastHit below))
            {
                targetUp = below.normal; surfaceFound = true;           // 현재 면 유지 (경사 변화 포함)
            }
            else if (attached && motor.ProbeEdgeWrap(headForward, out RaycastHit edge))
            {
                targetUp = edge.normal; surfaceFound = true;            // 볼록 모서리 넘어가기
            }
        }

        if (surfaceFound) lastSurfaceTime = Time.time;
        bool wasAttached = attached;
        attached = Time.time >= noAttachUntil && (surfaceFound || motor.IsGrounded || Time.time - lastSurfaceTime < detachGraceTime);
        if (!attached) targetUp = Vector3.up; // 공중에서는 원래 자세로 복귀

        // 3) Up 회전 + 머리 방향을 같은 회전으로 옮김 (바닥→벽 진입 시 앞방향이 벽 위쪽으로 꺾임)
        float speed = attached ? climbAlignSpeed : airAlignSpeed;
        Vector3 newUp = Vector3.Slerp(up, targetUp, 1f - Mathf.Exp(-speed * dt)).normalized;
        headForward = Quaternion.FromToRotation(up, newUp) * headForward;
        headForward = Vector3.ProjectOnPlane(headForward, newUp).normalized;
        if (headForward.sqrMagnitude < 0.0001f) headForward = Vector3.ProjectOnPlane(transform.forward, newUp).normalized;
        motor.Up = newUp;

        // 이동 방향도 새 면에 맞춤
        if (attached && horizontalVelocity.sqrMagnitude > 0f)
            horizontalVelocity = headForward * horizontalVelocity.magnitude;

        // 4) 점프 / 달라붙기 / 낙하
        if (attached)
        {
            lastGroundTime = Time.time;
            airVelocity = newUp * groundStickSpeed; // 면 쪽으로 살짝 당김

            if (Input.GetKeyDown(KeyCode.Space) && canMove)
            {
                airVelocity = newUp * Mathf.Sqrt(jumpHeight * -2f * gravity); // 면의 법선 방향으로 점프
                noAttachUntil = Time.time + jumpNoAttachTime;
                attached = false;
            }
        }
        else
        {
            if (wasAttached) airVelocity = Vector3.zero; // 면에서 떨어진 순간: 달라붙던 속도 제거 후 낙하 시작
            airVelocity += Vector3.up * gravity * dt; // 공중에서는 월드 중력
            float down = -Vector3.Dot(airVelocity, Vector3.up);
            if (down > maxFallSpeed) airVelocity += Vector3.up * (down - maxFallSpeed);
        }

        // 5) 이동 + 회전 (콜라이더가 머리 구라서 회전 기준도 머리)
        motor.Move(horizontalVelocity + airVelocity, dt);
        if (motor.CollideAbove && Vector3.Dot(airVelocity, newUp) > 0f)
            airVelocity = Vector3.ProjectOnPlane(airVelocity, newUp);

        Quaternion target = Quaternion.LookRotation(headForward, newUp);
        if (Quaternion.Angle(transform.rotation, target) > 0.01f)
            motor.Rotate(target);

        characterState.IsGrounded = attached;
    }

    /// <summary>
    /// 카메라 기준 입력을 현재 면(Up) 위의 방향으로 바꾼다.
    /// 카메라 리그가 캐릭터의 Up 에 맞춰 기울어지므로(CameraRigController), 카메라 오른쪽은 항상 면 위에 있고
    /// forward = Cross(right, up) 가 곧 "화면 위쪽 = 앞" 이 된다. (바닥/벽/천장 공통)
    /// </summary>
    private Vector3 GetSurfaceInputDirection(Vector2 input, Vector3 up)
    {
        Vector3 camRight = cameraTransform != null ? cameraTransform.right : Vector3.right;
        Vector3 camForward = cameraTransform != null ? cameraTransform.forward : Vector3.forward;

        Vector3 right = Vector3.ProjectOnPlane(camRight, up);
        Vector3 forward;
        if (right.sqrMagnitude > 0.01f)
        {
            right.Normalize();
            forward = Vector3.Cross(right, up);
        }
        else
        {
            // 카메라 오른쪽이 면에 수직인 경우 (옆 벽) → 카메라 앞을 기준으로
            forward = Vector3.ProjectOnPlane(camForward, up).normalized;
            right = Vector3.Cross(up, forward);
        }

        Vector3 dir = forward * input.y + right * input.x;
        return dir.sqrMagnitude > 0.0001f ? dir.normalized : headForward;
    }

    private void HandleLanded(float fallSpeed)
    {
        if (fallSpeed <= safeFallSpeed) return;

        float damage = (fallSpeed - safeFallSpeed) * damagePerSpeed;
        OnFallDamage?.Invoke(damage);
    }
}
