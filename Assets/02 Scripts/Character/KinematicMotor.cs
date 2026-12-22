using System;
using UnityEngine;
using UnityEngine.InputSystem.XR.Haptics;

[RequireComponent (typeof(Rigidbody))]
[RequireComponent (typeof(CapsuleCollider))]
public class KinematicMotor : MonoBehaviour
{
    [Header("Collision")]
    [SerializeField] private LayerMask collisionMask = ~0;
    [SerializeField] private float skinWidth = 0.02f;
    [SerializeField] private int maxSliderInterations = 4;

    [Header("Ground")]
    [SerializeField] private float groundCheckDistance = 0.05f;
    [SerializeField] private float maxGroundAngle = 50f;

    [Header("Surface Probe")]
    [Tooltip("몸 앞/뒤 끝에서 아래로 쏘는 법선 측정 레이의 추가 거리 (캡슐 반지름 바깥으로)")]
    [SerializeField] private float probeDistance = 0.15f;

    [Header("Rotation")]
    [Tooltip("켜면 Transform 피봇 대신 캡슐 콜라이더 중심(몸 중간)을 기준으로 회전")]
    [SerializeField] private bool rotateAroundColliderCenter = true;

    private Rigidbody rb;
    private CapsuleCollider capsule;
    private readonly Collider[] overlaps = new Collider[8];

    public Vector3 Up { get; set; } = Vector3.up;
    
    public bool IsGrounded { get; private set; }
    public Vector3 GroundNormal {  get; private set; } = Vector3.up;

    public bool CollideAbove {  get; private set; }

    public event Action<float> OnLanded;


    private void Awake()
    {
        rb = GetComponent<Rigidbody>();
        capsule = GetComponent<CapsuleCollider>();
        originalCenter = capsule.center;
        originalHeight = capsule.height;
        originalCapsuleSaved = true;

        rb.isKinematic = true; // Rigidbody 컴포넌트의 isKinematic 을 사용하겠다
        rb.useGravity = false; // Rigidbody 컴포넌트의 useGravity 을 사용하지 않겠다
        rb.interpolation = RigidbodyInterpolation.None; // Kinematic 기반이므로 보간은 없음 으로 설정
    }

    public void Move(Vector3 velocity, float deltaTime)
    {
        bool wasGrounded = IsGrounded; // 현재 땅에 닿아있는지에 대한 여부를 wasGrounded 에 대입
        CollideAbove = false; // 충돌여부는 기본적으로 false; /// 정확히 어떠한 역할을 위한 지역변수인지 모르겠음

        Depenetrate();

        Vector3 remaining = velocity * deltaTime;

        for (int i = 0; i < maxSliderInterations; i++)
        {
            float distance = remaining.magnitude;
            if (distance < 0.0001f) break;

            Vector3 direction = remaining / distance;
            GetCapsule(out Vector3 p1, out Vector3 p2, out float radius);

            if (Physics.CapsuleCast(p1, p2, radius, direction, out RaycastHit hit, distance + skinWidth, collisionMask, QueryTriggerInteraction.Ignore))
            {
                float allowed = Mathf.Max(0f, hit.distance - skinWidth);
                transform.position += direction * allowed;

                if (Vector3.Dot(hit.normal, Up) < -0.7f) CollideAbove = true;

                Vector3 leftover = direction * (distance - allowed);
                remaining = Vector3.ProjectOnPlane(leftover, hit.normal);
            }
            else
            {
                transform.position += remaining;
                remaining = Vector3.zero;
                break;
            }
        }

        CheckGround(velocity);

        if (!wasGrounded && IsGrounded)
        {
            float fallSpeed = Mathf.Max(0f, -Vector3.Dot(velocity, Up));
            OnLanded?.Invoke(fallSpeed);
        }
    }

    /// <summary>
    /// 캐릭터를 회전시킨다. rotateAroundColliderCenter 가 켜져 있으면
    /// Transform 피봇(엉덩이 끝)이 아니라 캡슐 콜라이더의 중심(몸 중간)을 기준으로 돈다.
    /// </summary>
    // ───────────────────────── Trail(머리 물리) 모드용 ─────────────────────────

    private bool originalCapsuleSaved;
    private Vector3 originalCenter;
    private float originalHeight;

    /// <summary>
    /// true: 캡슐을 몸 앞쪽 끝(머리)의 작은 구로 줄인다. 회전 기준(캡슐 중심)도 자동으로 머리가 된다.
    /// false: 원래 몸 전체 캡슐로 되돌린다.
    /// </summary>
    public void UseHeadCollider(bool useHead)
    {
        if (!originalCapsuleSaved)
        {
            originalCenter = capsule.center;
            originalHeight = capsule.height;
            originalCapsuleSaved = true;
        }

        if (useHead)
        {
            Vector3 axis = capsule.direction == 0 ? Vector3.right : capsule.direction == 1 ? Vector3.up : Vector3.forward;
            float headLength = capsule.radius * 2f;
            capsule.height = headLength;
            capsule.center = originalCenter + axis * (originalHeight * 0.5f - capsule.radius); // 앞쪽 끝에 붙임
        }
        else
        {
            capsule.center = originalCenter;
            capsule.height = originalHeight;
        }

        Depenetrate();
    }

    /// <summary>캡슐(머리 모드에선 머리 구)의 월드 중심과 반지름</summary>
    public Vector3 ColliderCenter => transform.TransformPoint(capsule.center);
    public float ColliderRadius
    {
        get
        {
            Vector3 s = transform.lossyScale;
            return capsule.radius * Mathf.Max(Mathf.Abs(s.x), Mathf.Abs(s.y), Mathf.Abs(s.z));
        }
    }

    /// <summary>진행 방향 앞에 붙을 수 있는 면(벽 등)이 있는지. 머리를 미리 벽에 붙이는 "/" 진입에 사용</summary>
    public bool ProbeAhead(Vector3 forward, float distance, out RaycastHit hit)
    {
        float r = ColliderRadius;
        return Physics.SphereCast(ColliderCenter, r * 0.5f, forward, out hit, r + distance, collisionMask, QueryTriggerInteraction.Ignore)
               && hit.collider != capsule;
    }

    /// <summary>현재 Up 기준 아래에 면이 있는지 (각도 제한 없음)</summary>
    public bool ProbeBelow(out RaycastHit hit)
    {
        float r = ColliderRadius;
        return Physics.Raycast(ColliderCenter, -Up, out hit, r + probeDistance, collisionMask, QueryTriggerInteraction.Ignore)
               && hit.collider != capsule;
    }

    /// <summary>
    /// 볼록한 모서리(벽 위 → 윗면, 바닥 끝 → 아래 벽면)를 넘어갈 때 사용.
    /// 머리 아래·앞쪽 지점에서 뒤쪽으로 레이를 쏴서 모서리 너머의 면을 찾는다.
    /// </summary>
    public bool ProbeEdgeWrap(Vector3 forward, out RaycastHit hit)
    {
        float r = ColliderRadius;
        Vector3 origin = ColliderCenter + forward * r - Up * (r + probeDistance);
        return Physics.Raycast(origin, -forward, out hit, r * 3f + probeDistance, collisionMask, QueryTriggerInteraction.Ignore)
               && hit.collider != capsule;
    }

    public void Rotate(Quaternion rotation)
    {
        if (rotateAroundColliderCenter)
        {
            Vector3 pivot = transform.TransformPoint(capsule.center);      // 회전 전 몸 중심 (월드)
            transform.rotation = rotation;
            transform.position += pivot - transform.TransformPoint(capsule.center); // 몸 중심이 제자리에 오도록 보정
        }
        else
        {
            transform.rotation = rotation;
        }

        Depenetrate();
    }


    /// <summary>
    /// 몸의 앞/뒤 끝(캡슐 양 끝 구의 중심)에서 캐릭터 아래 방향으로 레이를 쏴서
    /// 두 지점의 지면 법선 평균을 구한다. 몸이 길어서 한 점만 쓰면 경사 시작 모서리에서 기울기가 튀기 때문.
    /// maxGroundAngle 을 넘는 면(벽 등)은 무시한다.
    /// </summary>
    public bool TryGetSurfaceNormal(out Vector3 normal)
    {
        GetCapsule(out Vector3 p1, out Vector3 p2, out float radius);
        Vector3 down = -transform.up;
        Vector3 sum = Vector3.zero;
        int count = 0;

        // 레이 시작점이 캡슐 내부(구의 중심)라서 자기 콜라이더에는 맞지 않는다
        if (ProbeNormal(p1, down, radius, out Vector3 n1)) { sum += n1; count++; }
        if (ProbeNormal(p2, down, radius, out Vector3 n2)) { sum += n2; count++; }

        normal = count > 0 ? sum.normalized : Up;
        return count > 0;
    }

    private bool ProbeNormal(Vector3 origin, Vector3 direction, float radius, out Vector3 normal)
    {
        if (Physics.Raycast(origin, direction, out RaycastHit hit, radius + probeDistance, collisionMask, QueryTriggerInteraction.Ignore) &&
            hit.collider != capsule &&
            Vector3.Angle(hit.normal, Up) <= maxGroundAngle)
        {
            normal = hit.normal;
            return true;
        }

        normal = Up;
        return false;
    }

    private void CheckGround(Vector3 velocity)
    {
        bool movingUp = Vector3.Dot(velocity, Up) > 0.01f; // 기본상태는 -2 이므로 바닥에 붙어있다가 점프가 눌리면 +6.3으로 값이 양수로 치솟고 점점 중력값이 누적되어 바닥으로 잡아당기니 점차 다시 -2로 되돌아가 바닥에 떨어짐

        GetCapsule(out Vector3 p1, out Vector3 p2, out float radius);

        if (!movingUp && Physics.CapsuleCast(p1, p2, radius, -Up, out RaycastHit hit, groundCheckDistance + skinWidth, collisionMask, QueryTriggerInteraction.Ignore) &&
            Vector3.Angle(hit.normal, Up) <= maxGroundAngle) // movingUp = false, CapsuleCast = 씬 내의 모든 콜라이더를 대상으로 캡슐을 투사하고, 무엇과 충돌했는지에 대한 상세 정보를 반환 / Angle = hit.normal과 Up 사이의 각도를 계산하고 이 값이 maxGroundAngle 보다 작거나 같다면 if 스코프의 코드를 실행
        {
            IsGrounded = true; // 땅에 접지된 상태가 맞다는 판정
            GroundNormal = hit.normal; // 어떠한 행동도 하지 않는 상태
        }
        else // 위 if 문 조건이 전부 반대일 때 else 스코프 코드 실행
        {
            IsGrounded = false; // 땅에 접지된 상태 아님
            GroundNormal = Up; // 점프한 상태
        }
    }

    /// <summary>
    /// GetCapsule 이 반환한 p1, p2, radius 의 값을 이용하여 캐릭터의 위치 재계산
    /// </summary>
    private void Depenetrate()
    {
        GetCapsule(out Vector3 p1, out Vector3 p2, out float radius); // 현재 CapsuleCollider 필드값을 읽어와 계산
        int count = Physics.OverlapCapsuleNonAlloc(p1, p2, radius, overlaps, collisionMask, QueryTriggerInteraction.Ignore); // GetCapsule() 메서드로 계산하여 반환받은 p1, p2, radius 를 넣고 버퍼에 저장할overlaps, 캡슐을 검사할 콜라이더, 트리거는 현재 무시되도록 설정

        for (int i = 0; i < count; i++)
        {
            Collider other = overlaps[i]; // other 이라는 지역변수에 overlaps[i] 원소를 for문이 끝날 때 까지 하나씩 대입
            if (other == capsule) continue; // other 에 든 원소와 capsule 이 같다면 아래의 코드는 연산하지 않고 다시 for문으로 되돌아감

            if (Physics.ComputePenetration(capsule, transform.position, transform.rotation, other, other.transform.position, other.transform.rotation, out Vector3 pushDir, out float pushDistance)) // 캐릭터 오브젝트의 콜라이더 모양, 콜라이더 위치, 콜라이더 회전 값 을 전달 해주어 부딪힐 대상의 오브젝트의 콜라이더 모양, 콜라이더 위치, 콜라이더 회전 값 과 곂침을 비교하여 방향, 거리를 반환받음
            {
                transform.position += pushDir * pushDistance; // 캐릭터 "오브젝트" 의 위치/회전
            }
        }
    }

    /// <summary>
    /// CapsuleCollider를 현재 위치 기준의 월드 좌표(양 끝 구의 중심 p1, p2와 반지름)로 변환한다
    /// </summary>
    /// <param name="p1"></param>
    /// <param name="p2"></param>
    /// <param name="radius"></param>
    private void GetCapsule(out Vector3 p1, out Vector3 p2, out float radius)
    {
        Vector3 center = transform.TransformPoint(capsule.center); // center 라는 지역변수에 capsule 콜라이더의 중심좌표를 로컬 포지션 -> 월드 포지션으로 변환후 대입

        Vector3 s = transform.lossyScale; // 캐릭터의 전역 스케일을 s 변수에 대입
        float scale = Mathf.Max(Mathf.Abs(s.x), Mathf.Abs(s.y), Mathf.Abs(s.z)); // x, y, z 의 절대값 중 가장 큰 값을 scale 에 대입

        radius = capsule.radius * scale; // 캡슐의 반지름 값 X 스케일 값 을 계산하여 radius 지역변수에 대입 -> 캐릭터의 전역 scale 은 모두 1이니 사실상 값변동 없음
        float height = Mathf.Max(capsule.height * scale, radius * 2f); // 캡슐의 높이 X 스케일 값, 위에서 계산한 radius X 2 의 값중 큰값을 height 에 대입 -> 현재 capsule 의 height는 0.65, radius는 0.6 이므로 radius x 2f 의 값이 크므로 해당값 반환
        float halfSegment = height * 0.5f - radius; // height 의 절반값 - radius 를 halfSegment 에 대입 -> ## 지금의 halfSegment 는 음수가 되는 상황인데 왜 이렇게 되는지 모르겠음

        Vector3 axis; // Vector3 타입의 axis 지역변수 선언
        switch (capsule.direction) // CapsuleCollider 의 Direction 에 정의된 3가지(X-Axis, Y-Axis, Z-Axis 의 값들을 사용)
        {
            case 0:  axis = transform.right;   break; // Capsule Collider 컴포넌트의 Direction 중 X-Axis 를 case 0로 설정
            case 1:  axis = transform.up;      break; // Capsule Collider 컴포넌트의 Direction 중 Y-Axis 를 case 1로 설정
            default: axis = transform.forward; break; // Capsule Collider 컴포넌트의 Direction 중 Z-Axis 를 기본으로 설정
        }

        p1 = center + axis * halfSegment; // center + halfSegment 값을 p1 에 대입
        p2 = center - axis * halfSegment; // center - halfSegment 값을 p2 에 대입
    }
}
